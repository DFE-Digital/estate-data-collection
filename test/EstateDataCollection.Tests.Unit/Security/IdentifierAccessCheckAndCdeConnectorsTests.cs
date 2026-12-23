using System.Text.Json.Nodes;
using AwesomeAssertions;
using Azure.Storage.Blobs;
using EstateDataCollection.Application.Abstraction.Cde;
using EstateDataCollection.Application.Execution;
using EstateDataCollection.Application.Models.Cde;
using EstateDataCollection.Application.Models.Options;
using EstateDataCollection.Application.Models.Schemas;
using EstateDataCollection.Application.Security.Policies;
using EstateDataCollection.Application.Workflow.ContextItems;
using EstateDataCollection.Application.Workflow.Dispatch;
using EstateDataCollection.Application.Workflow.Engine.Contexts;
using EstateDataCollection.Application.Workflow.Engine.Models;
using EstateDataCollection.Application.Workflow.Engine.Resolvers;
using EstateDataCollection.Application.Workflow.Engine.Runners;
using EstateDataCollection.Application.Workflow.Pipelines.Models;
using EstateDataCollection.Application.Workflow.Steps;
using EstateDataCollection.Common.Extensions;
using EstateDataCollection.Common.Results;
using EstateDataCollection.Common.Security;
using EstateDataCollection.Domain.Cde;
using EstateDataCollection.Domain.Organisations;
using EstateDataCollection.Domain.Schema;
using EstateDataCollection.Infrastructure.Workflow.Cde;
using EstateDataCollection.Tests.Unit.TestHelpers;
using Json.Schema;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NSubstitute;
using Xunit;

namespace EstateDataCollection.Tests.Unit.Security;

public sealed class IdentifierAccessCheckAndCdeConnectorsTests
{
    private sealed class StubConnector(string name, int priority, CdeViewResponse response) : ICdeViewConnector
    {
        public int CallCount { get; private set; }
        public CdeViewQueryRequest? LastRequest { get; private set; }
        public string ConnectorName => name;
        public int Priority => priority;
        public bool CanHandle(CdeViewQueryRequest request) => true;

        public Task<Result<CdeViewResponse>> QueryViewAsync(CdeViewQueryRequest request, CancellationToken cancellationToken = default)
        {
            CallCount++;
            LastRequest = request;
            return Task.FromResult(Result<CdeViewResponse>.Success(response));
        }
    }

    private static ResolvedSchema CreateUrnSchema(SchemaValidationPolicy? validationPolicy = null)
    {
        const string rawSchema = """{"type":"object","properties":{"urn":{"type":"string"}},"required":["urn"]}""";
        var meta = SchemaMetadata.CreateDraft(
            "school-survey",
            1,
            rawSchema,
            identifierConfig: new SchemaIdentifierConfig
            {
                Type = "URN",
                JsonPointer = "/urn",
                Required = true
            },
            validationPolicy: validationPolicy);
        return new ResolvedSchema(meta, JsonSchema.FromText(rawSchema));
    }

    private static ActorContext CreateSurveyor(string orgKey, IReadOnlyList<string>? allowedEstablishments = null)
    {
        var actor = new ActorContext();
        actor.SetActor("client-1", "FaUApiOAuth2");
        actor.SetActorEnvelope(new ActorEnvelope(
            OrgKey: orgKey,
            DisplayName: orgKey,
            Status: OrganisationStatus.Active,
            IsRegisteredEnvelope: true,
            ResolutionSource: "EnvelopeStore",
            AllowedEstablishmentIdentifiers: allowedEstablishments,
            ActorType: ActorType.Surveyor));
        actor.SetActorPolicy(new SurveyorActorPolicy());
        return actor;
    }

    [Fact]
    public async Task CompositeCdeViewProvider_Should_Route_By_UriPrefix_ExplicitConnector_ViewRoutes_And_DefaultConnector()
    {
        var blobStub = new StubConnector("blob-static", 100, CdeViewResponse.Empty("blob-res"));
        var futureStub = new StubConnector("databricks", 50, CdeViewResponse.Empty("db-res"));

        var options = Options.Create(new CdeViewOptions
        {
            Provider = CdeViewProviderKind.Composite,
            DefaultConnector = "blob-static",
            ViewRoutes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["so-allocations"] = "blob-static",
                ["cde.gold.*"] = "databricks"
            }
        });

        var composite = new CompositeCdeViewProvider([blobStub, futureStub], options);

        // 1. Exact ViewRoutes match -> blob-static
        await composite.QueryViewAsync(new CdeViewQueryRequest("so-allocations"));
        blobStub.CallCount.Should().Be(1);

        // 2. Prefix wildcard ViewRoutes match -> databricks
        await composite.QueryViewAsync(new CdeViewQueryRequest("cde.gold.estate_sites"));
        futureStub.CallCount.Should().Be(1);

        // 3. Explicit URI scheme prefix overrides routes & strips scheme
        await composite.QueryViewAsync(new CdeViewQueryRequest("blob-static://cde.gold.override"));
        blobStub.CallCount.Should().Be(2);
        blobStub.LastRequest!.ViewAddress.Should().Be("cde.gold.override");

        // 4. DefaultConnector fallback for unrouted view
        await composite.QueryViewAsync(new CdeViewQueryRequest("unrouted-table"));
        blobStub.CallCount.Should().Be(3);

        // 5. Unknown requested connector returns Unconfigured (fail-closed)
        var missing = await composite.QueryViewAsync(new CdeViewQueryRequest("some-view", Connector: "nonexistent"));
        missing.IsSuccess.Should().BeTrue();
        missing.Value.Status.Should().Be(CdeViewResponseStatus.Unconfigured);
    }

    [Fact]
    public async Task IdentifierAccessCheckWorkflowStep_Should_Authorise_And_Reject_Against_Hosted_Csv_Via_BlobStaticCdeViewProvider()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"edc-cde-access-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            var csvPath = Path.Combine(tempDir, "so-allocations.csv");
            await File.WriteAllTextAsync(csvPath, """
                org_key,urn,active
                so-acme,100001,true
                so-acme,100002,false
                so-beta,100003,true
                """);

            var cdeOpts = Options.Create(new CdeViewOptions
            {
                Provider = CdeViewProviderKind.Composite,
                ContainerName = string.Empty,
                LocalPath = tempDir,
                DefaultConnector = BlobStaticCdeViewProvider.ConnectorId,
                IdentifierAccessCheck = new IdentifierAccessCheckOptions
                {
                    ViewAddress = "so-allocations",
                    IdentifierColumn = "urn",
                    ActorOrgColumn = "org_key",
                    Filters = new Dictionary<string, string> { ["active"] = "true" },
                    OnUnavailable = CdeViewUnavailablePolicy.Fail
                }
            });

            using var cache = new MemoryCache(new MemoryCacheOptions());
            var blobStatic = new BlobStaticCdeViewProvider(Substitute.For<BlobServiceClient>(), cdeOpts, cache);
            var composite = new CompositeCdeViewProvider([blobStatic], cdeOpts);

            var idStep = new IdentifierExtractionWorkflowStep();
            var accessStep = new IdentifierAccessCheckWorkflowStep(composite, cdeOpts);

            var pipeline = new WorkflowDefinition(
                Name: "test-id-access",
                Mode: WorkflowExecutionMode.Direct,
                Triggers: [],
                Steps:
                [
                    new(idStep.StepId),
                    new(accessStep.StepId, DependsOnSteps: [idStep.StepId])
                ],
                OperationKind: WorkflowOperationKind.SubmissionFinalise);

            var registry = new PipelineRegistry([new InMemoryWorkflowDefinitionProvider([pipeline])]);
            var runner = new WorkflowRunner(
                [idStep, accessStep],
                registry,
                new ProcessExecutionInstrumentation(NullLogger<ProcessExecutionInstrumentation>.Instance));

            var validationOpts = new ValidationOptions
            {
                WorkflowStepDefaults = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase)
                {
                    [WorkflowStepIds.IdentifierAccessCheck] = true
                }
            };

            // Schema attempts to disable PlatformGoverned identifier-access-check -> governance blocks opt-out!
            var sneakySchema = CreateUrnSchema(new SchemaValidationPolicy
            {
                Steps = new Dictionary<string, WorkflowStepPolicy>
                {
                    [WorkflowStepIds.IdentifierAccessCheck] = new() { Enabled = false }
                }
            });

            // 1. Authorised active allocation (so-acme + 100001) -> Succeeds
            var acme = CreateSurveyor("so-acme");
            await using var okCtx = new WorkflowContext(WorkflowOperationKind.SubmissionFinalise, sneakySchema, """{"urn":"100001"}""", validationOpts, pipelineName: pipeline.Name);
            okCtx.SetItem(new ActorContextItem(acme, new SurveyorActorPolicy()));

            var okExec = await runner.ExecuteAsync(pipeline, okCtx);
            okExec.IsSuccess.Should().BeTrue();
            okExec.Value.State.Should().BeOfType<WorkflowCompletedInfo>();

            // 2. Inactive allocation row (so-acme + 100002, active=false) -> Rejected 403
            await using var inactiveCtx = new WorkflowContext(WorkflowOperationKind.SubmissionFinalise, sneakySchema, """{"urn":"100002"}""", validationOpts, pipelineName: pipeline.Name);
            inactiveCtx.SetItem(new ActorContextItem(acme, new SurveyorActorPolicy()));

            var inactiveExec = await runner.ExecuteAsync(pipeline, inactiveCtx);
            inactiveExec.IsSuccess.Should().BeTrue();
            inactiveExec.Value.State.Should().BeOfType<WorkflowFailedInfo>();
            ((WorkflowFailedInfo)inactiveExec.Value.State).Error.Code.Should().Be(ErrorCodes.OrganisationEstablishmentNotAllowed.GetName());

            // 3. Another org's URN (so-acme submitting 100003 belonging to so-beta) -> Rejected 403
            await using var wrongOrgCtx = new WorkflowContext(WorkflowOperationKind.SubmissionFinalise, sneakySchema, """{"urn":"100003"}""", validationOpts, pipelineName: pipeline.Name);
            wrongOrgCtx.SetItem(new ActorContextItem(acme, new SurveyorActorPolicy()));

            var wrongOrgExec = await runner.ExecuteAsync(pipeline, wrongOrgCtx);
            wrongOrgExec.IsSuccess.Should().BeTrue();
            wrongOrgExec.Value.State.Should().BeOfType<WorkflowFailedInfo>();
            ((WorkflowFailedInfo)wrongOrgExec.Value.State).Error.Type.Should().Be(ErrorType.Forbidden);
            ((WorkflowFailedInfo)wrongOrgExec.Value.State).Error.Code.Should().Be(ErrorCodes.OrganisationEstablishmentNotAllowed.GetName());
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    [Fact]
    public async Task IdentifierAccessCheckWorkflowStep_Should_Support_Schema_Step_Settings_And_Unavailable_Policies()
    {
        var schemaWithCustomView = CreateUrnSchema(new SchemaValidationPolicy
        {
            Steps = new Dictionary<string, WorkflowStepPolicy>
            {
                [WorkflowStepIds.IdentifierAccessCheck] = new()
                {
                    Enabled = true,
                    Settings = new Dictionary<string, JsonNode?>
                    {
                        ["viewAddress"] = JsonValue.Create("missing-view"),
                        ["onUnavailable"] = JsonValue.Create("Fail")
                    }
                }
            }
        });

        var cdeOpts = Options.Create(new CdeViewOptions());
        var idStep = new IdentifierExtractionWorkflowStep();
        var accessStep = new IdentifierAccessCheckWorkflowStep(NullCdeViewProvider.Instance, cdeOpts);

        var pipeline = new WorkflowDefinition(
            Name: "test-unavailable",
            Mode: WorkflowExecutionMode.Direct,
            Triggers: [],
            Steps: [new(idStep.StepId), new(accessStep.StepId, DependsOnSteps: [idStep.StepId])],
            OperationKind: WorkflowOperationKind.SubmissionFinalise);

        var registry = new PipelineRegistry([new InMemoryWorkflowDefinitionProvider([pipeline])]);
        var runner = new WorkflowRunner(
            [idStep, accessStep],
            registry,
            new ProcessExecutionInstrumentation(NullLogger<ProcessExecutionInstrumentation>.Instance));

        var validationOpts = new ValidationOptions
        {
            WorkflowStepDefaults = new Dictionary<string, bool> { [WorkflowStepIds.IdentifierAccessCheck] = true }
        };

        var acme = CreateSurveyor("so-acme");
        await using var ctx = new WorkflowContext(WorkflowOperationKind.SubmissionFinalise, schemaWithCustomView, """{"urn":"100001"}""", validationOpts, pipelineName: pipeline.Name);
        ctx.SetItem(new ActorContextItem(acme, new SurveyorActorPolicy()));

        // NullCdeViewProvider + OnUnavailable=Fail -> fails closed with 503 ServiceUnavailable
        var result = await runner.ExecuteAsync(pipeline, ctx);
        result.IsSuccess.Should().BeTrue();
        result.Value.State.Should().BeOfType<WorkflowFailedInfo>();
        ((WorkflowFailedInfo)result.Value.State).Error.Type.Should().Be(ErrorType.ServiceUnavailable);
    }

    [Fact]
    public async Task IdentifierAccessCheckWorkflowStep_Should_Skip_Cleanly_When_No_Actor_Or_No_View_Configured()
    {
        var cdeOpts = Options.Create(new CdeViewOptions());
        var idStep = new IdentifierExtractionWorkflowStep();
        var accessStep = new IdentifierAccessCheckWorkflowStep(NullCdeViewProvider.Instance, cdeOpts);

        var pipeline = new WorkflowDefinition(
            Name: "test-skip",
            Mode: WorkflowExecutionMode.Direct,
            Triggers: [],
            Steps: [new(idStep.StepId), new(accessStep.StepId, DependsOnSteps: [idStep.StepId])],
            OperationKind: WorkflowOperationKind.SubmissionFinalise);

        var registry = new PipelineRegistry([new InMemoryWorkflowDefinitionProvider([pipeline])]);
        var runner = new WorkflowRunner(
            [idStep, accessStep],
            registry,
            new ProcessExecutionInstrumentation(NullLogger<ProcessExecutionInstrumentation>.Instance));

        var validationOpts = new ValidationOptions
        {
            WorkflowStepDefaults = new Dictionary<string, bool> { [WorkflowStepIds.IdentifierAccessCheck] = true }
        };

        var schema = CreateUrnSchema();
        await using var noActorCtx = new WorkflowContext(WorkflowOperationKind.SubmissionFinalise, schema, """{"urn":"100001"}""", validationOpts, pipelineName: pipeline.Name);
        var exec = await runner.ExecuteAsync(pipeline, noActorCtx);
        exec.IsSuccess.Should().BeTrue();
        exec.Value.State.Should().BeOfType<WorkflowCompletedInfo>();
        noActorCtx.StepOutcomes[WorkflowStepIds.IdentifierAccessCheck].WasSkipped.Should().BeTrue();
    }
}
