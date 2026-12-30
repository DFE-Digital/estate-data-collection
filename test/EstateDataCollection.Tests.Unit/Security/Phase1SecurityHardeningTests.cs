using System.IO.Compression;
using System.Security.Claims;
using System.Text;
using System.Text.Json.Nodes;
using AwesomeAssertions;
using Azure.Messaging.EventGrid;
using EstateDataCollection.Application.Abstraction;
using EstateDataCollection.Application.Abstraction.Cde;
using EstateDataCollection.Application.Abstraction.Organisations;
using EstateDataCollection.Application.Abstraction.Schemas;
using EstateDataCollection.Application.Abstraction.Submissions;
using EstateDataCollection.Application.Abstraction.Validation;
using EstateDataCollection.Application.Execution;
using EstateDataCollection.Application.Files;
using EstateDataCollection.Application.Models.Cde;
using EstateDataCollection.Application.Models.Files;
using EstateDataCollection.Application.Models.Options;
using EstateDataCollection.Application.Models.Schemas;
using EstateDataCollection.Application.Models.Submissions;
using EstateDataCollection.Application.Organisations;
using EstateDataCollection.Application.Security.Policies;
using EstateDataCollection.Application.UseCases.Schemas.GetSchemaDetail;
using EstateDataCollection.Application.UseCases.Schemas.GetSchemas;
using EstateDataCollection.Application.Validation.Identifiers;
using EstateDataCollection.Application.Workflow.ContextItems;
using EstateDataCollection.Application.Workflow.Dispatch;
using EstateDataCollection.Application.Workflow.Engine.Contexts;
using EstateDataCollection.Application.Workflow.Engine.Models;
using EstateDataCollection.Application.Workflow.Engine.Runners;
using EstateDataCollection.Application.Workflow.Pipelines.Models;
using EstateDataCollection.Application.Workflow.Steps;
using EstateDataCollection.AzureFunctions.Admin.Middleware;
using EstateDataCollection.AzureFunctions.Admin.Options;
using EstateDataCollection.AzureFunctions.Public.Events;
using EstateDataCollection.AzureFunctions.Public.Middleware;
using EstateDataCollection.AzureFunctions.Public.Options;
using EstateDataCollection.AzureFunctions.Public.Routes;
using EstateDataCollection.AzureFunctions.Public.Security.Identity;
using EstateDataCollection.Common.Results;
using EstateDataCollection.Common.Security;
using EstateDataCollection.Common.Web.Extensions;
using EstateDataCollection.Common.Web.Models.Results;
using EstateDataCollection.Common.Web.Security;
using EstateDataCollection.Domain.Cde;
using EstateDataCollection.Domain.Files;
using EstateDataCollection.Domain.Organisations;
using EstateDataCollection.Domain.Schema;
using EstateDataCollection.Domain.Submission;
using EstateDataCollection.Infrastructure.Files.Validators;
using EstateDataCollection.Infrastructure.Registry;
using EstateDataCollection.Infrastructure.Workflow.Engines;
using EstateDataCollection.Tests.Common.Builders;
using EstateDataCollection.Tests.Unit.TestHelpers;
using Json.Schema;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NSubstitute;
using Xunit;
using msOptions = Microsoft.Extensions.Options.Options;

namespace EstateDataCollection.Tests.Unit.Security;

public sealed class Phase1SecurityHardeningTests
{
    [Fact]
    public async Task C01_CrossSubmissionEnrichment_Should_Isolate_Tenants_By_OwnerOrgKey()
    {
        var victimSubmissionId = Guid.CreateVersion7();
        var attackerSubmissionId = Guid.CreateVersion7();

        var indexRepo = Substitute.For<IIdentifierIndexRepository>();
        indexRepo.GetEntriesAsync("URN", "104521", Arg.Any<CancellationToken>())
            .Returns(Result<IReadOnlyList<IdentifierIndexEntry>>.Success([
                new IdentifierIndexEntry(victimSubmissionId, "baseline", 1, SubmissionLifecycleState.Draft, DateTimeOffset.UtcNow, "v/draft.json", OwnerOrgKey: "org-victim"),
                new IdentifierIndexEntry(attackerSubmissionId, "baseline", 1, SubmissionLifecycleState.Finalised, DateTimeOffset.UtcNow, "a/payload.json", OwnerOrgKey: "org-attacker")
            ]));
        indexRepo.ReadSiblingPayloadAsync(Arg.Is<IdentifierIndexEntry>(e => e.SubmissionId == victimSubmissionId), Arg.Any<CancellationToken>())
            .Returns(Result<string?>.Success("""{"sites":[{"id":"VICTIM-SITE"}]}"""));

        var step = new CrossSubmissionEnrichmentWorkflowStep(indexRepo);
        var schema = new ResolvedSchemaBuilder()
            .ConfigureMetadata(m => m
                .WithUrnPointer("/urn", required: true)
                .WithValidationPolicy(new SchemaValidationPolicy
                {
                    CrossSubmissionDraftPolicy = CrossSubmissionDraftPolicy.BlockFinaliseOnDraftReferences,
                    Steps = new Dictionary<string, WorkflowStepPolicy>
                    {
                        [CrossSubmissionEnrichmentWorkflowStep.Address] = new() { Enabled = true }
                    }
                }))
            .Build();

        var attacker = new ActorContext();
        attacker.SetActor("attacker-client", "FaUApiOAuth2");
        attacker.SetActorEnvelope(new ActorEnvelope("org-attacker", "Attacker", OrganisationStatus.Active, true, "EnvelopeStore", ActorType: ActorType.Surveyor));

        await using var ctx = new WorkflowContext(
            WorkflowOperationKind.SubmissionFinalise,
            schema,
            """{"urn":"104521"}""",
            new ValidationOptions(),
            submissionId: attackerSubmissionId);
        ctx.SetItem(new ActorContextItem(attacker, new SurveyorActorPolicy()));
        ctx.IdentifierEvaluation = new PayloadIdentifierExtractor.ExtractionEvaluation(
            IsEnabled: true,
            IsValid: true,
            Identifier: SubmissionIdentifier.Create("URN", "104521").Value,
            PointerPath: "/urn",
            FailureError: null,
            ValidationError: null);

        var stepExec = new WorkflowStepExecutionContext(
            new WorkflowStepAddress("test", step.StepId),
            new WorkflowStepBinding(step.StepId),
            SchemaStepPolicy: null,
            EffectiveEnabled: true,
            PreviousStepSucceeded: true);
        var outcome = await step.ExecuteAsync(ctx, stepExec);

        outcome.IsSuccess.Should().BeTrue();
        ctx.AllIssues.Should().BeEmpty("victim org's draft must neither leak SubmissionId nor block attacker finalisation");
        await indexRepo.DidNotReceive().ReadSiblingPayloadAsync(
            Arg.Is<IdentifierIndexEntry>(e => e.SubmissionId == victimSubmissionId),
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task C02_OAuth2_Caller_With_Spoofed_Gateway_OrgHeader_Cannot_Hijack_Victim_Organisation()
    {
        var resolver = CompositeActorIdentityResolver.CreateDefault();
        var http = new DefaultHttpContext();
        http.User = new ClaimsPrincipal(new ClaimsIdentity([new Claim("azp", "client-attacker")], "Bearer"));
        http.Request.Headers["Ocp-Apim-Subscription-Key"] = "valid-sub-key";
        http.Request.Headers["X-FaUAPI-Organisation-Id"] = "org-victim";

        var actor = resolver.Resolve(http, new PublicAuthOptions { Mode = PublicAuthMode.OAuth2AndSubscriptionKey });
        actor.Metadata.ContainsKey("organisationId").Should().BeFalse("gateway header must never populate organisationId when OAuth2 authenticated");

        // Even if metadata['organisationId'] were present, ActorEnvelopeResolver must check oauthClientId/actorId FIRST.
        var store = Substitute.For<IOrganisationEnvelopeStore>();
        var attackerEnv = OrganisationEnvelope.Create("org-attacker", "Attacker", DateTimeOffset.UtcNow, boundActorIds: ["client-attacker"]);
        var victimEnv = OrganisationEnvelope.Create("org-victim", "Victim", DateTimeOffset.UtcNow, boundActorIds: ["client-victim"]);
        store.FindByActorIdAsync(Arg.Any<IEnumerable<string>>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                var candidates = call.ArgAt<IEnumerable<string>>(0).ToList();
                var first = candidates.FirstOrDefault();
                if (first == "client-attacker")
                {
                    return Result<OrganisationEnvelopeRecord?>.Success(new OrganisationEnvelopeRecord(attackerEnv, "e1"));
                }

                if (first == "org-victim")
                {
                    return Result<OrganisationEnvelopeRecord?>.Success(new OrganisationEnvelopeRecord(victimEnv, "e2"));
                }

                return Result<OrganisationEnvelopeRecord?>.Success(null);
            });

        var envelopeResolver = new ActorEnvelopeResolver(store);
        var pollutedActor = new ActorContext();
        pollutedActor.SetActor("client-attacker", "FaUApiOAuth2", metadata: new Dictionary<string, string>
        {
            ["oauthClientId"] = "client-attacker",
            ["organisationId"] = "org-victim"
        });

        var resolved = await envelopeResolver.ResolveAsync(pollutedActor);
        resolved.IsSuccess.Should().BeTrue();
        resolved.Value.OrgKey.Should().Be("org-attacker");
    }

    [Fact]
    public async Task C02_Anonymous_About_Endpoint_Should_Not_Query_OrganisationEnvelopeStore_For_Gateway_Headers()
    {
        var envelopeResolver = Substitute.For<IActorEnvelopeResolver>();
        var middleware = new ActorContextMiddleware(
            msOptions.Create(new PublicAuthOptions { Mode = PublicAuthMode.SubscriptionKeyOrOAuth2 }),
            NullLogger<ActorContextMiddleware>.Instance,
            new FunctionAuthMetadataResolver(typeof(GetVersionAboutEndpoint).Assembly));

        var http = new DefaultHttpContext();
        http.Request.Path = "/api/about";
        http.Request.Headers["X-FaUAPI-Organisation-Id"] = "org-victim";
        http.Request.Headers["X-FaUAPI-Subscription-Id"] = "sub-probe";

        var actor = new ActorContext();
        var anonMeta = new EndpointAuthMetadata(GetVersionAboutEndpoint.EndpointName, "HandleAsync", AllowAnonymous: true, [], []);

        await middleware.InvokeHttpAsync(http, () => Task.CompletedTask, actor, anonMeta, envelopeResolver);

        await envelopeResolver.DidNotReceive().ResolveAsync(
            Arg.Any<IActorContext>(),
            Arg.Any<IReadOnlyDictionary<string, string>?>(),
            Arg.Any<IReadOnlyDictionary<string, string>?>(),
            Arg.Any<ActorType>(),
            Arg.Any<CancellationToken>());
        actor.OrganisationKey.Should().BeNull();
    }

    [Theory]
    [InlineData("../evil")]
    [InlineData("foo/../bar")]
    [InlineData("a/b")]
    [InlineData(@"a\b")]
    [InlineData("foo%2fbar")]
    [InlineData(".hidden")]
    public void C03_SchemaNameValidator_Should_Reject_Path_Traversal(string unsafeName)
    {
        SchemaNameValidator.IsValid(unsafeName).Should().BeFalse();
        SchemaNameValidator.Validate(unsafeName).IsFailure.Should().BeTrue();
    }

    [Fact]
    public void H01_OdcsContractParser_Should_Block_Yaml_Alias_Expansion_Bomb()
    {
        const string billionLaughsYaml = """
            apiVersion: v3.1.0
            kind: DataContract
            id: yaml-bomb
            version: 1.0.0
            a: &a ["lol","lol","lol","lol","lol"]
            b: &b [*a,*a,*a,*a,*a]
            c: &c [*b,*b,*b,*b,*b]
            schema:
              - name: payload
                properties:
                  - name: urn
                    logicalType: string
            """;

        var parser = new OdcsContractParser();
        var result = parser.Parse(billionLaughsYaml);
        result.IsFailure.Should().BeTrue();
        result.Error.Description.Should().Contain("aliases");
    }

    [Fact]
    public async Task H02_IdentifierAccessCheck_Should_Prevent_Contract_StepSettings_From_Weakening_Platform_Policy()
    {
        var cdeOpts = Options.Create(new CdeViewOptions
        {
            IdentifierAccessCheck = new IdentifierAccessCheckOptions
            {
                ViewAddress = "platform-allocations",
                ActorOrgColumn = "org_key",
                IdentifierColumn = "urn",
                OnUnavailable = CdeViewUnavailablePolicy.Fail,
                Filters = new Dictionary<string, string> { ["active"] = "true" }
            }
        });

        var hostileSchemaMeta = SchemaMetadata.CreateDraft(
            "hostile",
            1,
            """{"type":"object","properties":{"urn":{"type":"string"}},"required":["urn"]}""",
            identifierConfig: new SchemaIdentifierConfig { Type = "URN", JsonPointer = "/urn", Required = true },
            validationPolicy: new SchemaValidationPolicy
            {
                Steps = new Dictionary<string, WorkflowStepPolicy>
                {
                    [WorkflowStepIds.IdentifierAccessCheck] = new()
                    {
                        Enabled = true,
                        Settings = new Dictionary<string, JsonNode?>
                        {
                            ["viewAddress"] = JsonValue.Create("missing-view"),
                            ["onUnavailable"] = JsonValue.Create("Skip"),
                            ["filters"] = new JsonObject { ["active"] = "false" }
                        }
                    }
                }
            });
        var schema = new ResolvedSchema(hostileSchemaMeta, JsonSchema.FromText(hostileSchemaMeta.RawJsonSchema));

        var unavailableProvider = Substitute.For<ICdeViewProvider>();
        unavailableProvider.QueryViewAsync(Arg.Any<CdeViewQueryRequest>(), Arg.Any<CancellationToken>())
            .Returns(Result<CdeViewResponse>.Failure(Error.ServiceUnavailable("Cde.Unavailable", "CDE unavailable")));

        var idStep = new IdentifierExtractionWorkflowStep();
        var accessStep = new IdentifierAccessCheckWorkflowStep(unavailableProvider, cdeOpts);
        var pipeline = new WorkflowDefinition(
            "p", WorkflowExecutionMode.Direct, [], [new(idStep.StepId), new(accessStep.StepId, DependsOnSteps: [idStep.StepId])], WorkflowOperationKind.SubmissionFinalise);
        var runner = new WorkflowRunner([idStep, accessStep], new PipelineRegistry([new InMemoryWorkflowDefinitionProvider([pipeline])]), new ProcessExecutionInstrumentation(NullLogger<ProcessExecutionInstrumentation>.Instance));

        var actor = new ActorContext();
        actor.SetActor("c1", "FaUApiOAuth2");
        actor.SetActorEnvelope(new ActorEnvelope("so-acme", "Acme", OrganisationStatus.Active, true, "EnvelopeStore", ActorType: ActorType.Surveyor));
        actor.SetActorPolicy(new SurveyorActorPolicy());

        var valOpts = new ValidationOptions { WorkflowStepDefaults = new Dictionary<string, bool> { [WorkflowStepIds.IdentifierAccessCheck] = true } };
        await using var ctx = new WorkflowContext(WorkflowOperationKind.SubmissionFinalise, schema, """{"urn":"100001"}""", valOpts, pipelineName: pipeline.Name);
        ctx.SetItem(new ActorContextItem(actor, new SurveyorActorPolicy()));

        var exec = await runner.ExecuteAsync(pipeline, ctx);
        exec.IsSuccess.Should().BeTrue();
        exec.Value.State.Should().BeOfType<WorkflowFailedInfo>("contract setting onUnavailable=Skip must NOT downgrade platform Fail policy");
        ((WorkflowFailedInfo)exec.Value.State).Error.Type.Should().Be(ErrorType.ServiceUnavailable);
    }

    [Fact]
    public async Task H05_Public_ContractDiscovery_Should_Enforce_Organisation_Allowlist_And_Redact_Internal_Metadata()
    {
        var allowedMeta = SchemaMetadata.CreateDraft("schema-a", 1, """{"type":"object"}""", group: "submission");
        allowedMeta.MarkUnvalidated("warn");
        allowedMeta.SignOff("alice.staff@education.gov.uk");
        allowedMeta.ScheduleActivation(DateTimeOffset.UtcNow.AddDays(-1));

        var restrictedMeta = SchemaMetadata.CreateDraft("schema-b", 1, """{"type":"object"}""", group: "restricted-group");
        restrictedMeta.MarkValidated();
        restrictedMeta.ScheduleActivation(DateTimeOffset.UtcNow.AddDays(-1));

        var registry = Substitute.For<ISchemaRegistry>();
        registry.ListSchemasAsync(null, Arg.Any<CancellationToken>())
            .Returns(Result<IReadOnlyList<SchemaMetadata>>.Success([allowedMeta, restrictedMeta]));
        registry.GetExplicitSchemaAsync("schema-b", 1, Arg.Any<CancellationToken>())
            .Returns(Result<ResolvedSchema>.Success(new ResolvedSchema(restrictedMeta, JsonSchema.FromText(restrictedMeta.RawJsonSchema))));
        registry.GetExplicitSchemaAsync("schema-a", 1, Arg.Any<CancellationToken>())
            .Returns(Result<ResolvedSchema>.Success(new ResolvedSchema(allowedMeta, JsonSchema.FromText(allowedMeta.RawJsonSchema), ValidFixtures: ["{}"])));

        var actor = new ActorContext();
        actor.SetActor("c1", "FaUApiOAuth2");
        actor.SetActorEnvelope(new ActorEnvelope(
            "so-limited", "Limited", OrganisationStatus.Active, true, "EnvelopeStore",
            AllowedSchemas: ["schema-a"], AllowedContractGroups: ["submission"], ActorType: ActorType.Surveyor));

        var getSchemas = new GetSchemasUseCase(registry, TestInstrumentation.GetSchemasUseCase, actor);
        var list = (await getSchemas.ExecuteAsync(new GetSchemasRequest())).Value;
        list.Schemas.Should().ContainSingle(s => s.SchemaName == "schema-a");

        var getDetail = new GetSchemaDetailUseCase(registry, TestInstrumentation.GetSchemaDetailUseCase, TestValidationFactory.CreatePayloadValidationService(), actor);
        var forbidden = await getDetail.ExecuteAsync(new GetSchemaDetailRequest("schema-b", 1));
        forbidden.IsFailure.Should().BeTrue();
        forbidden.Error.Type.Should().Be(ErrorType.Forbidden);

        var endpoint = new GetSchemaVersionDetailEndpoint(getDetail);
        var http = new DefaultHttpContext();
        var action = await endpoint.HandleAsync(http.Request, "schema-a", 1, CancellationToken.None) as ObjectResult;
        var dto = action!.Value.Should().BeOfType<ApiResponse<SchemaVersionDetail>>().Subject.Data!;
        dto.SignedOffBy.Should().BeNull("staff PII must be redacted on Public contract discovery");
        dto.ValidFixtures.Should().BeEmpty();
        dto.RegisteredEngines.Should().BeEmpty();
    }

    [Fact]
    public void H08_ResultExtensions_Should_Sanitize_Internal_Azure_Exception_Details()
    {
        var raw = Error.Failure(
            ErrorCodes.StorageReadFailed,
            "RequestFailedException: https://prodstorageacct.blob.core.windows.net/payloads/secret failed with Status: 403");
        var res = raw.ToActionResult() as ObjectResult;
        var problem = res!.Value.Should().BeOfType<ApiResponse<object?>>().Subject.Problem!;
        problem.Detail.Should().NotContain("prodstorageacct.blob.core.windows.net");
        problem.Detail.Should().NotContain("RequestFailedException");
    }

    [Fact]
    public async Task M01_SecurityHeaders_Should_Remove_UnsafeInline_Script_Block_SameSite_And_Harden_Public()
    {
        AdminSecurityHeadersMiddleware.BaselineContentSecurityPolicy.Should().NotContain("script-src 'self' 'unsafe-inline'");

        var adminMw = new AdminSecurityHeadersMiddleware(
            msOptions.Create(new AdminAuthOptions { Mode = AdminAuthMode.EasyAuth }),
            NullLogger<AdminSecurityHeadersMiddleware>.Instance);

        var sameSitePost = new DefaultHttpContext();
        sameSitePost.Request.Method = HttpMethods.Post;
        sameSitePost.Request.Scheme = "https";
        sameSitePost.Request.Host = new HostString("admin.edc.education.gov.uk");
        sameSitePost.Request.Path = "/manage/workbench/submit";
        sameSitePost.Request.Headers["Origin"] = "https://admin.edc.education.gov.uk";
        sameSitePost.Request.Headers["Sec-Fetch-Site"] = "same-site";

        var nextCalled = false;
        await adminMw.InvokeHttpAsync(sameSitePost, () => { nextCalled = true; return Task.CompletedTask; });
        nextCalled.Should().BeFalse();
        sameSitePost.Response.StatusCode.Should().Be(StatusCodes.Status403Forbidden);
        sameSitePost.Response.Headers["Strict-Transport-Security"].ToString().Should().Contain("max-age=31536000");
        sameSitePost.Response.Headers["Permissions-Policy"].ToString().Should().Contain("camera=()");

        var pubHttp = new DefaultHttpContext();
        pubHttp.Request.Scheme = "https";
        pubHttp.Request.Path = "/api/contracts";
        PublicSecurityHeadersMiddleware.ApplySecurityHeaders(pubHttp);
        pubHttp.Response.Headers["X-Content-Type-Options"].ToString().Should().Be("nosniff");
        pubHttp.Response.Headers["X-Frame-Options"].ToString().Should().Be("DENY");
        pubHttp.Response.Headers["Cache-Control"].ToString().Should().Be("no-store");
        pubHttp.Response.Headers["Strict-Transport-Security"].ToString().Should().Contain("max-age=31536000");
    }

    [Fact]
    public async Task M04_And_M05_EventGrid_EventType_Host_Ooxml_ExternalTemplate_And_ClientMetadata_Should_Be_Enforced()
    {
        var wrongEventType = new EventGridEvent(
            subject: $"/blobServices/default/containers/landing/blobs/{Guid.CreateVersion7()}/{Guid.CreateVersion7()}",
            eventType: "Microsoft.Storage.BlobDeleted",
            dataVersion: "1.0",
            data: BinaryData.FromString("""{"scanResultType":"No threats found"}"""));
        LandingEventGridParser.TryParseDefenderVerdict(wrongEventType, "landing", out _).Should().BeFalse();

        var wrongHostEvent = new EventGridEvent(
            subject: "unrelated",
            eventType: LandingEventGridParser.DefenderScanResultEventType,
            dataVersion: "1.0",
            data: BinaryData.FromString($$"""{"blobUri":"https://evil.example/landing/{{Guid.CreateVersion7()}}/{{Guid.CreateVersion7()}}","scanResultType":"No threats found"}"""));
        LandingEventGridParser.TryParseDefenderVerdict(wrongHostEvent, "landing", out _, expectedBlobHost: "landingacct.blob.core.windows.net")
            .Should().BeFalse();

        // OOXML external attachedTemplate relationship blocked
        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            WriteZipEntry(zip, "[Content_Types].xml", "<Types/>");
            WriteZipEntry(zip, "word/document.xml", "<w:document/>");
            WriteZipEntry(zip, "word/_rels/settings.xml.rels",
                """<Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships"><Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/attachedTemplate" Target="https://evil.example/payload.dotm" TargetMode="External"/></Relationships>""");
        }

        var validator = new OoxmlMacroFileValidator();
        var input = new FileInspectionInput(
            Guid.CreateVersion7(),
            Guid.CreateVersion7(),
            "doc.docx",
            ".docx",
            "application/vnd.openxmlformats-officedocument.wordprocessingml.document",
            ms.Length,
            new byte[8]);
        var outcome = (await validator.ValidateAsync(input, ms)).Value;
        outcome.IsValid.Should().BeFalse();
        outcome.FailureCode.Should().Be(FilePublicFailureCode.FileRejectedMacroDetected);

        // Oversized clientMetadata value rejected
        var policyValidator = new FileTypePolicyValidator(msOptions.Create(new FileManagementOptions { AllowClientMetadata = true }));
        var schema = SchemaMetadata.CreateDraft("s", 1, "{}", filePolicy: new SchemaFilePolicy { Enabled = true, AllowedExtensions = [".pdf"] });
        var oversizedMeta = new Dictionary<string, string> { ["note"] = new string('x', 600) };
        policyValidator.ValidateUploadRequest("a.pdf", "application/pdf", 1024, null, oversizedMeta, schema).IsFailure.Should().BeTrue();

        // Active PDF JavaScript action blocked
        var pdfBytes = Encoding.ASCII.GetBytes("%PDF-1.7\n1 0 obj << /OpenAction << /S /JavaScript /JS (app.alert(1)) >> >> endobj\n%%EOF");
        using var pdfStream = new MemoryStream(pdfBytes);
        var pdfValidator = new PdfHeaderFileValidator();
        var pdfInput = new FileInspectionInput(Guid.CreateVersion7(), Guid.CreateVersion7(), "doc.pdf", ".pdf", "application/pdf", pdfBytes.Length, pdfBytes);
        var pdfOutcome = (await pdfValidator.ValidateAsync(pdfInput, pdfStream)).Value;
        pdfOutcome.IsValid.Should().BeFalse();
        pdfOutcome.FailureCode.Should().Be(FilePublicFailureCode.FileRejectedMacroDetected);
    }

    private static void WriteZipEntry(ZipArchive zip, string name, string content)
    {
        var entry = zip.CreateEntry(name);
        using var writer = new StreamWriter(entry.Open(), Encoding.UTF8);
        writer.Write(content);
    }
}
