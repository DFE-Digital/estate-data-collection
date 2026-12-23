using System.Security.Claims;
using AwesomeAssertions;
using EstateDataCollection.Application.Abstraction;
using EstateDataCollection.Application.Abstraction.Files;
using EstateDataCollection.Application.Abstraction.Organisations;
using EstateDataCollection.Application.Abstraction.Schemas;
using EstateDataCollection.Application.Abstraction.Security;
using EstateDataCollection.Application.Abstraction.Submissions;
using EstateDataCollection.Application.Abstraction.Workflow;
using EstateDataCollection.Application.Execution;
using EstateDataCollection.Application.Extensions;
using EstateDataCollection.Application.Models.Options;
using EstateDataCollection.Application.Models.Schemas;
using EstateDataCollection.Application.Organisations;
using EstateDataCollection.Application.Security;
using EstateDataCollection.Application.Security.Context;
using EstateDataCollection.Application.Security.Decorators;
using EstateDataCollection.Application.Security.Guards;
using EstateDataCollection.Application.Security.Policies;
using EstateDataCollection.Application.Security.Resolvers;
using EstateDataCollection.Application.UseCases;
using EstateDataCollection.Application.UseCases.Files.DeleteSubmissionFile;
using EstateDataCollection.Application.UseCases.Files.DownloadSubmissionFileContent;
using EstateDataCollection.Application.UseCases.Files.GetSubmissionFile;
using EstateDataCollection.Application.UseCases.Files.InitFileUpload;
using EstateDataCollection.Application.UseCases.Files.ListSubmissionFiles;
using EstateDataCollection.Application.UseCases.Submissions.CreateSubmission;
using EstateDataCollection.Application.UseCases.Submissions.FinaliseSubmission;
using EstateDataCollection.Application.UseCases.Submissions.GetSubmissionStatus;
using EstateDataCollection.Application.UseCases.Submissions.UpdateSubmission;
using EstateDataCollection.Application.Workflow.Dispatch.Interfaces;
using EstateDataCollection.AzureFunctions.Public.Middleware;
using EstateDataCollection.AzureFunctions.Public.Options;
using EstateDataCollection.AzureFunctions.Public.Security;
using EstateDataCollection.Common.Extensions;
using EstateDataCollection.Common.Results;
using EstateDataCollection.Common.Security;
using EstateDataCollection.Common.Web.Security;
using EstateDataCollection.Domain.Organisations;
using EstateDataCollection.Domain.Schema;
using EstateDataCollection.Domain.Submission;
using EstateDataCollection.Tests.Unit.TestHelpers;
using Json.Schema;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NSubstitute;
using Xunit;

namespace EstateDataCollection.Tests.Unit.Organisations;

public sealed class ActorEnvelopeAndTenantIsolationTests
{
    private static ActorContext CreateAuthenticatedActor(
        string actorId,
        string? orgKey = null,
        string? orgName = null,
        OrganisationStatus status = OrganisationStatus.Active,
        IReadOnlyList<string>? allowedSchemas = null,
        ActorType actorType = ActorType.Surveyor,
        IReadOnlyList<string>? allowedContractGroups = null)
    {
        var actor = new ActorContext();
        actor.SetActor(actorId, "FaUApiOAuth2", actorName: orgName ?? actorId);
        if (!string.IsNullOrWhiteSpace(orgKey))
        {
            actor.SetActorEnvelope(new ActorEnvelope(
                OrgKey: orgKey,
                DisplayName: orgName ?? orgKey,
                Status: status,
                IsRegisteredEnvelope: true,
                ResolutionSource: "EnvelopeStore",
                AllowedSchemas: allowedSchemas,
                ActorType: actorType,
                AllowedContractGroups: allowedContractGroups));
        }

        return actor;
    }

    private static IUseCase<TResult, TRequest> WrapWithGuards<TResult, TRequest>(
        IUseCase<TResult, TRequest> inner,
        IActorContext? actor,
        ISubmissionInfrastructure infra,
        ISubmissionEvaluationService evalService,
        IOptions<FileManagementOptions>? fileOpts = null)
    {
        var resolver = new ActorPolicyResolver([new SurveyorActorPolicy()]);
        ISecurityGuard[] guards =
        [
            new FileDownloadEnabledGuard(fileOpts ?? Options.Create(new FileManagementOptions())),
            new ActorPolicyRequirementGuard(),
            new SchemaAccessSecurityGuard(TestValidationFactory.DefaultContractGroupOptions),
            new SubmissionAccessSecurityGuard(infra, evalService)
        ];

        var guarded = new SecurityGuardDecorator<TResult, TRequest>(inner, guards, resolver, actor);
        return new ExecutionScopeDecorator<TResult, TRequest>(guarded, actorContext: actor);
    }

    [Fact]
    public void OrganisationEnvelope_Should_Normalise_Match_Candidates_Validate_And_Transition_Lifecycle()
    {
        var now = DateTimeOffset.UtcNow;
        var envelope = OrganisationEnvelope.Create(
            orgKey: " SO:Acme.Estates / UK ",
            displayName: " Acme Estates Ltd ",
            utcNow: now,
            boundActorIds: ["client-app-1", "CLIENT-APP-1", "sub-key-99"],
            externalOrganisationId: "ext-org-12345",
            allowedSchemas: ["school-condition", "SCHOOL-CONDITION"],
            actorType: ActorType.Surveyor,
            allowedContractGroups: ["submission"]);

        envelope.ValidateDefinition().IsSuccess.Should().BeTrue();
        envelope.OrgKey.Should().Be("so-acme-estates-uk");
        envelope.DisplayName.Should().Be("Acme Estates Ltd");
        envelope.ActorType.Should().Be(ActorType.Surveyor);
        envelope.IsActive.Should().BeTrue();
        envelope.BoundActorIds.Should().Equal("client-app-1", "sub-key-99");
        envelope.AllowedSchemas.Should().Equal("school-condition");
        envelope.AllowedContractGroups.Should().Equal("submission");

        envelope.MatchesCandidate("client-app-1").Should().BeTrue();
        envelope.MatchesCandidate("SUB-KEY-99").Should().BeTrue();
        envelope.MatchesCandidate("ext-org-12345").Should().BeTrue();
        envelope.MatchesCandidate("so-acme-estates-uk").Should().BeTrue();
        envelope.MatchesCandidate("other-org").Should().BeFalse();

        envelope.IsSchemaAllowed("school-condition").Should().BeTrue();
        envelope.IsSchemaAllowed("SCHOOL-CONDITION").Should().BeTrue();
        envelope.IsSchemaAllowed("other-schema").Should().BeFalse();
        envelope.IsContractGroupAllowed("submission").Should().BeTrue();
        envelope.IsContractGroupAllowed("qa-ingest").Should().BeFalse();

        var suspended = envelope.Suspend("Malware spike", now.AddMinutes(5), "ops@education.gov.uk");
        suspended.Status.Should().Be(OrganisationStatus.Suspended);
        suspended.IsActive.Should().BeFalse();
        suspended.StatusReason.Should().Be("Malware spike");
        suspended.UpdatedBy.Should().Be("ops@education.gov.uk");

        var reactivated = suspended.Activate(now.AddMinutes(10), "ops@education.gov.uk");
        reactivated.Status.Should().Be(OrganisationStatus.Active);
        reactivated.IsActive.Should().BeTrue();
        reactivated.StatusReason.Should().BeNull();

        var revoked = reactivated.Revoke("Contract ended", now.AddMinutes(20));
        revoked.Status.Should().Be(OrganisationStatus.Revoked);
        revoked.IsActive.Should().BeFalse();

        var invalid = new OrganisationEnvelope { OrgKey = "!!!", DisplayName = "  " };
        var validation = invalid.ValidateDefinition();
        validation.IsFailure.Should().BeTrue();
        validation.Error.ValidationErrors.Select(e => e.PropertyPath).Should().Contain(["orgKey", "displayName"]);
    }

    [Fact]
    public async Task ActorEnvelopeResolver_Should_Consolidate_Rotated_And_Multiple_Credentials_Under_Canonical_OrgKey()
    {
        var now = DateTimeOffset.UtcNow;
        var orgEnvelope = OrganisationEnvelope.Create(
            orgKey: "so-acme",
            displayName: "Acme Surveyors",
            utcNow: now,
            boundActorIds: ["oauth-client-mobile", "fauapi-sub-desktop"],
            externalOrganisationId: "ext-9999",
            actorType: ActorType.Surveyor);

        var store = Substitute.For<IOrganisationEnvelopeStore>();
        store.FindByActorIdAsync(Arg.Any<IEnumerable<string>>(), Arg.Any<CancellationToken>())
            .Returns(ci =>
            {
                var ids = ci.Arg<IEnumerable<string>>();
                var matched = ids.Any(orgEnvelope.MatchesCandidate);
                return Task.FromResult(Result<OrganisationEnvelopeRecord?>.Success(
                    matched ? new OrganisationEnvelopeRecord(orgEnvelope, "\"etag-1\"") : null));
            });

        var resolver = new ActorEnvelopeResolver(store);

        var mobileActor = new ActorContext();
        mobileActor.SetActor("oauth-client-mobile", "FaUApiOAuth2");

        var desktopActor = new ActorContext();
        desktopActor.SetActor("fauapi-sub-desktop", "FaUApiSubscriptionKey", subscriptionId: "fauapi-sub-desktop");

        var mobileResolved = await resolver.ResolveAsync(mobileActor);
        var desktopResolved = await resolver.ResolveAsync(desktopActor);

        mobileResolved.IsSuccess.Should().BeTrue();
        desktopResolved.IsSuccess.Should().BeTrue();
        mobileResolved.Value.OrgKey.Should().Be("so-acme");
        desktopResolved.Value.OrgKey.Should().Be("so-acme");
        mobileResolved.Value.DisplayName.Should().Be("Acme Surveyors");
        mobileResolved.Value.ActorType.Should().Be(ActorType.Surveyor);
        mobileResolved.Value.IsRegisteredEnvelope.Should().BeTrue();
        mobileResolved.Value.ResolutionSource.Should().Be("EnvelopeStore");
    }

    [Fact]
    public async Task ActorEnvelopeResolver_Should_Fallback_Through_ConfigMap_OrganisationClaim_And_ActorId_And_FailClosed_On_Store_Error()
    {
        var resolver = new ActorEnvelopeResolver(NullOrganisationEnvelopeStore.Instance);

        // 1. ConfigMap fallback
        var configActor = new ActorContext();
        configActor.SetActor("client-1", "FaUApiOAuth2", actorName: "Client One");
        var map = new Dictionary<string, string>(StringComparer.Ordinal) { ["client-1"] = "SO.Beta" };
        var configResult = await resolver.ResolveAsync(configActor, map);
        configResult.IsSuccess.Should().BeTrue();
        configResult.Value.OrgKey.Should().Be("so-beta");
        configResult.Value.ResolutionSource.Should().Be("ConfigMap");
        configResult.Value.IsRegisteredEnvelope.Should().BeTrue();
        configResult.Value.ActorType.Should().Be(ActorType.Surveyor);

        // 2. Organisation claim fallback
        var claimActor = new ActorContext();
        claimActor.SetActor(
            "client-2",
            "FaUApiOAuth2",
            metadata: new Dictionary<string, string> { ["organisationId"] = "Org-42" });
        var claimResult = await resolver.ResolveAsync(claimActor);
        claimResult.IsSuccess.Should().BeTrue();
        claimResult.Value.OrgKey.Should().Be("org-42");
        claimResult.Value.ResolutionSource.Should().Be("OrganisationClaim");

        // 3. ActorId fallback (with strict defaultActorType = Unknown)
        var rawActor = new ActorContext();
        rawActor.SetActor("legacy-sub-123", "FaUApiSubscriptionKey");
        var fallbackResult = await resolver.ResolveAsync(rawActor, defaultActorType: ActorType.Unknown);
        fallbackResult.IsSuccess.Should().BeTrue();
        fallbackResult.Value.OrgKey.Should().Be("legacy-sub-123");
        fallbackResult.Value.ResolutionSource.Should().Be("ActorIdFallback");
        fallbackResult.Value.IsRegisteredEnvelope.Should().BeFalse();
        fallbackResult.Value.ActorType.Should().Be(ActorType.Unknown);

        // 4. Fail closed on storage failure
        var failingStore = Substitute.For<IOrganisationEnvelopeStore>();
        failingStore.FindByActorIdAsync(Arg.Any<IEnumerable<string>>(), Arg.Any<CancellationToken>())
            .Returns(Result<OrganisationEnvelopeRecord?>.Failure(Error.Failure(ErrorCodes.StorageReadFailed, new { Message = "Storage outage" })));
        var failingResolver = new ActorEnvelopeResolver(failingStore);

        var failed = await failingResolver.ResolveAsync(rawActor);
        failed.IsFailure.Should().BeTrue();
    }

    [Fact]
    public void FaUApiActorResolver_Should_Extract_OAuth_Claims_And_Only_Trust_Gateway_Headers_When_Enabled()
    {
        var oauthHttp = new DefaultHttpContext();
        oauthHttp.User = new ClaimsPrincipal(new ClaimsIdentity(
        [
            new Claim("azp", "client-oauth-1"),
            new Claim("organisation_id", "so-org-abc"),
            new Claim("actor_type", "Surveyor"),
            new Claim("name", "Surveyor App")
        ], "Bearer"));
        oauthHttp.Request.Headers["X-FaUAPI-Organisation-Id"] = "spoofed-gateway-org";

        var oauthOnlyOptions = new PublicAuthOptions { Mode = PublicAuthMode.OAuth2 };
        var oauthActor = FaUApiActorResolver.Resolve(oauthHttp, oauthOnlyOptions);

        oauthActor.IsAuthenticated.Should().BeTrue();
        oauthActor.AuthProvider.Should().Be("OAuth2");
        oauthActor.Metadata["organisationId"].Should().Be("so-org-abc");
        oauthActor.Metadata["actorType"].Should().Be("Surveyor");
        oauthActor.GetOwnerOrganisationKey().Should().Be("so-org-abc");

        // Untrusted gateway header ignored in OAuth2-only mode when no OAuth org claim exists
        var noOrgClaimHttp = new DefaultHttpContext();
        noOrgClaimHttp.User = new ClaimsPrincipal(new ClaimsIdentity([new Claim("azp", "client-oauth-2")], "Bearer"));
        noOrgClaimHttp.Request.Headers["X-FaUAPI-Organisation-Id"] = "spoofed-gateway-org";
        var noOrgActor = FaUApiActorResolver.Resolve(noOrgClaimHttp, oauthOnlyOptions);
        noOrgActor.Metadata.Should().NotContainKey("organisationId");

        // Trusted gateway headers honoured in GatewaySubscriptionKey mode
        var gatewayHttp = new DefaultHttpContext();
        gatewayHttp.Request.Headers["X-FaUAPI-Subscription-Id"] = "sub-1";
        gatewayHttp.Request.Headers["X-FaUAPI-Organisation-Id"] = "org-from-apim";
        gatewayHttp.Request.Headers["X-FaUAPI-Actor-Type"] = "Surveyor";
        var gatewayActor = FaUApiActorResolver.Resolve(
            gatewayHttp,
            new PublicAuthOptions { Mode = PublicAuthMode.GatewaySubscriptionKey });
        gatewayActor.AuthProvider.Should().Be("FaUApiSubscriptionKey");
        gatewayActor.Metadata["organisationId"].Should().Be("org-from-apim");
        gatewayActor.Metadata["actorType"].Should().Be("Surveyor");
        gatewayActor.GetOwnerOrganisationKey().Should().Be("org-from-apim");
    }

    [Fact]
    public async Task ActorContextMiddleware_Should_Attach_Envelope_And_Policy_Reject_Suspended_Or_Revoked_With_403_And_FailClosed_503()
    {
        var authOptions = Options.Create(new PublicAuthOptions { Mode = PublicAuthMode.GatewaySubscriptionKey });
        var middleware = new ActorContextMiddleware(authOptions, NullLogger<ActorContextMiddleware>.Instance);
        var policyResolver = new ActorPolicyResolver([new SurveyorActorPolicy()]);

        async Task<(int StatusCode, string Body, bool NextCalled, ActorContext Actor)> RunAsync(
            Result<ActorEnvelope> envelopeOutcome,
            bool allowAnonymous = false)
        {
            var http = new DefaultHttpContext();
            http.Request.Method = "POST";
            http.Request.Path = "/api/submissions/school";
            http.Request.Headers["X-FaUAPI-Subscription-Id"] = "sub-1";
            http.Response.Body = new MemoryStream();

            var actor = new ActorContext();
            var resolver = Substitute.For<IActorEnvelopeResolver>();
            resolver.ResolveAsync(
                    Arg.Any<IActorContext>(),
                    Arg.Any<IReadOnlyDictionary<string, string>?>(),
                    Arg.Any<IReadOnlyDictionary<string, string>?>(),
                    Arg.Any<ActorType>(),
                    Arg.Any<CancellationToken>())
                .Returns(envelopeOutcome);

            var nextCalled = false;
            await middleware.InvokeHttpAsync(
                http,
                () =>
                {
                    nextCalled = true;
                    return Task.CompletedTask;
                },
                actorContext: actor,
                metadata: allowAnonymous
                    ? new EndpointAuthMetadata("VersionAbout", "GetVersionAboutEndpoint.HandleAsync", AllowAnonymous: true, [], [])
                    : EndpointAuthMetadata.DefaultProtected,
                envelopeResolver: resolver,
                policyResolver: policyResolver);

            http.Response.Body.Position = 0;
            var body = await new StreamReader(http.Response.Body).ReadToEndAsync();
            return (http.Response.StatusCode, body, nextCalled, actor);
        }

        // 1. Active Surveyor envelope passes and projects into ActorContextDto
        var active = await RunAsync(new ActorEnvelope("so-acme", "Acme Estates", OrganisationStatus.Active, true, "EnvelopeStore", ActorType: ActorType.Surveyor));
        active.NextCalled.Should().BeTrue();
        active.Actor.OrganisationKey.Should().Be("so-acme");
        active.Actor.ActorType.Should().Be(ActorType.Surveyor);
        active.Actor.ActorPolicy.Should().BeOfType<SurveyorActorPolicy>();
        active.Actor.AuditActorDisplay.Should().Be("Acme Estates (sub-1)");
        var dto = active.Actor.ToDto();
        dto!.OrganisationKey.Should().Be("so-acme");
        dto.OrganisationName.Should().Be("Acme Estates");
        dto.ActorType.Should().Be("Surveyor");
        dto.ActorPolicy.Should().Be("surveyor");

        // 2. Suspended organisation blocked with 403 Organisation.Suspended
        var suspended = await RunAsync(new ActorEnvelope("so-acme", "Acme Estates", OrganisationStatus.Suspended, true, "EnvelopeStore", StatusReason: "Incident", ActorType: ActorType.Surveyor));
        suspended.NextCalled.Should().BeFalse();
        suspended.StatusCode.Should().Be(StatusCodes.Status403Forbidden);
        suspended.Body.Should().Contain(ErrorCodes.OrganisationSuspended.GetName());

        // 3. Revoked organisation blocked with 403 Organisation.Revoked
        var revoked = await RunAsync(new ActorEnvelope("so-acme", "Acme Estates", OrganisationStatus.Revoked, true, "EnvelopeStore", ActorType: ActorType.Surveyor));
        revoked.NextCalled.Should().BeFalse();
        revoked.StatusCode.Should().Be(StatusCodes.Status403Forbidden);
        revoked.Body.Should().Contain(ErrorCodes.OrganisationRevoked.GetName());

        // 4. Store failure fails closed with 503 on protected route
        var failed = await RunAsync(Error.Failure(ErrorCodes.StorageReadFailed, new { Message = "Blob timeout" }));
        failed.NextCalled.Should().BeFalse();
        failed.StatusCode.Should().Be(StatusCodes.Status503ServiceUnavailable);
        failed.Body.Should().Contain("Auth.OrganisationStoreUnavailable");

        // 5. Anonymous route (e.g. GET /api/about) still succeeds even if org is suspended or store fails
        var anon = await RunAsync(new ActorEnvelope("so-acme", "Acme Estates", OrganisationStatus.Suspended, true, "EnvelopeStore", ActorType: ActorType.Surveyor), allowAnonymous: true);
        anon.NextCalled.Should().BeTrue();
    }

    [Fact]
    public async Task SurveyorActorPolicy_Should_Enforce_Same_Org_Across_Rotated_Credentials_And_Allow_Legacy_Sessions()
    {
        var ownedSession = SubmissionSession.Create("school-survey", 1, ownerOrgKey: "so-acme", createdByActorId: "client-old");
        var legacySession = SubmissionSession.Create("school-survey", 1);

        var policy = new SurveyorActorPolicy();
        var sameOrgRotatedClient = CreateAuthenticatedActor("client-new", orgKey: "SO-ACME");
        var otherOrgClient = CreateAuthenticatedActor("client-other", orgKey: "so-other");
        var anonymousClient = new ActorContext();

        var ownedResource = new SecurityResource(
            OwnerOrgKey: ownedSession.OwnerOrgKey,
            ContractGroup: ownedSession.SchemaGroup,
            Entity: ownedSession);
        var legacyResource = new SecurityResource(
            OwnerOrgKey: legacySession.OwnerOrgKey,
            ContractGroup: legacySession.SchemaGroup,
            Entity: legacySession);

        var sameOrgResult = await policy.AuthoriseAsync(sameOrgRotatedClient, ownedResource);
        sameOrgResult.IsSuccess.Should().BeTrue();

        var crossOrg = await policy.AuthoriseAsync(otherOrgClient, ownedResource);
        crossOrg.IsFailure.Should().BeTrue();
        crossOrg.Error.Type.Should().Be(ErrorType.Forbidden);
        crossOrg.Error.Code.Should().Be(ErrorCodes.SubmissionAccessDenied.GetName());

        var unauth = await policy.AuthoriseAsync(anonymousClient, ownedResource);
        unauth.IsFailure.Should().BeTrue();
        unauth.Error.Type.Should().Be(ErrorType.Unauthorized);

        // Legacy sessions with null OwnerOrgKey remain backwards-compatible for authenticated Surveyors
        var legacyResult = await policy.AuthoriseAsync(otherOrgClient, legacyResource);
        legacyResult.IsSuccess.Should().BeTrue();
    }

    [Fact]
    public async Task CreateSubmissionUseCase_With_SecurityGuardDecorator_Should_Stamp_OwnerOrgKey_And_Enforce_AllowedSchemas()
    {
        var rawSchema = """{"type":"object","properties":{"urn":{"type":"integer"}}}""";
        var schemaMeta = SchemaMetadata.CreateDraft("school-survey", 1, rawSchema);
        var resolved = new ResolvedSchema(schemaMeta, JsonSchema.FromText(rawSchema));

        var registry = Substitute.For<ISchemaRegistry>();
        registry.ResolveActiveSchemaAsync("school-survey", Arg.Any<DateTimeOffset>(), Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(Result<ResolvedSchema>.Success(resolved));

        SubmissionSession? persistedSession = null;
        var infra = Substitute.For<ISubmissionInfrastructure>();
        infra.CreateSessionAsync(Arg.Do<SubmissionSession>(s => persistedSession = s), Arg.Any<CancellationToken>())
            .Returns(ci => Result<Guid>.Success(ci.Arg<SubmissionSession>().SubmissionId));
        var evalService = Substitute.For<ISubmissionEvaluationService>();

        // 1. Allowed schema stamps canonical OwnerOrgKey & CreatedByActorId
        var allowedActor = CreateAuthenticatedActor(
            "client-mobile-1",
            orgKey: "so-acme",
            allowedSchemas: ["school-survey"]);

        var createAllowed = WrapWithGuards(
            new CreateSubmissionUseCase(
                registry,
                infra,
                TestValidationFactory.DefaultContractGroupOptions,
                new CreateSubmissionUseCaseInstrumentation(NullLogger<CreateSubmissionUseCase>.Instance),
                allowedActor),
            allowedActor,
            infra,
            evalService);

        var okResult = await createAllowed.ExecuteAsync(new CreateSubmissionRequest("school-survey", null));
        okResult.IsSuccess.Should().BeTrue();
        persistedSession.Should().NotBeNull();
        persistedSession!.OwnerOrgKey.Should().Be("so-acme");
        persistedSession.CreatedByActorId.Should().Be("client-mobile-1");

        // 2. Disallowed schema rejected automatically by SchemaAccessSecurityGuard with 403 Organisation.SchemaNotAllowed
        var restrictedActor = CreateAuthenticatedActor(
            "client-restricted",
            orgKey: "so-restricted",
            allowedSchemas: ["other-schema"]);

        var createRestricted = WrapWithGuards(
            new CreateSubmissionUseCase(
                registry,
                infra,
                TestValidationFactory.DefaultContractGroupOptions,
                new CreateSubmissionUseCaseInstrumentation(NullLogger<CreateSubmissionUseCase>.Instance),
                restrictedActor),
            restrictedActor,
            infra,
            evalService);

        var deniedResult = await createRestricted.ExecuteAsync(new CreateSubmissionRequest("school-survey", null));
        deniedResult.IsFailure.Should().BeTrue();
        deniedResult.Error.Type.Should().Be(ErrorType.Forbidden);
        deniedResult.Error.Code.Should().Be(ErrorCodes.OrganisationSchemaNotAllowed.GetName());
    }

    [Fact]
    public async Task All_Public_Submission_And_File_UseCases_With_SecurityGuardDecorator_Should_Reject_Cross_Organisation_Access_With_403()
    {
        var ownedSession = SubmissionSession.Create("school-survey", 1, ownerOrgKey: "so-owner", createdByActorId: "client-owner");
        var intruderActor = CreateAuthenticatedActor("client-intruder", orgKey: "so-intruder");
        var fileId = Guid.CreateVersion7();

        var infra = Substitute.For<ISubmissionInfrastructure>();
        infra.GetSessionAsync(ownedSession.SubmissionId, Arg.Any<CancellationToken>())
            .Returns(Result<SubmissionSession>.Success(ownedSession));

        var evalService = Substitute.For<ISubmissionEvaluationService>();
        var fileStore = Substitute.For<ISubmissionFileStore>();
        var landingStore = Substitute.For<ILandingBlobStore>();
        var sasGen = Substitute.For<ISasTokenGenerator>();
        var dispatcher = Substitute.For<IPipelineDispatcher>();
        var readiness = Substitute.For<ISubmissionFileReadinessEvaluator>();
        var bookmarkStore = Substitute.For<IWorkflowBookmarkStore>();
        var fileOpts = Options.Create(new FileManagementOptions { Download = new FileDownloadOptions { Enabled = true } });

        var updateResult = await WrapWithGuards(
            new UpdateSubmissionUseCase(
                infra,
                evalService,
                Substitute.For<IIdentifierIndexRepository>(),
                TestValidationFactory.DefaultValidationOptions,
                TestValidationFactory.DefaultContractGroupOptions,
                new UpdateSubmissionUseCaseInstrumentation(NullLogger<UpdateSubmissionUseCase>.Instance)),
            intruderActor, infra, evalService, fileOpts)
            .ExecuteAsync(new UpdateSubmissionRequest(ownedSession.SubmissionId, "{}"));

        var statusResult = await WrapWithGuards(
            new GetSubmissionStatusUseCase(
                infra,
                evalService,
                new GetSubmissionStatusUseCaseInstrumentation(NullLogger<GetSubmissionStatusUseCase>.Instance),
                readiness),
            intruderActor, infra, evalService, fileOpts)
            .ExecuteAsync(new GetSubmissionStatusRequest(ownedSession.SubmissionId));

        var finaliseResult = await WrapWithGuards(
            new FinaliseSubmissionUseCase(
                infra,
                evalService,
                TestValidationFactory.DefaultValidationOptions,
                TestValidationFactory.DefaultContractGroupOptions,
                new FinaliseSubmissionUseCaseInstrumentation(NullLogger<FinaliseSubmissionUseCase>.Instance),
                dispatcher,
                readiness,
                fileStore),
            intruderActor, infra, evalService, fileOpts)
            .ExecuteAsync(new FinaliseSubmissionRequest(ownedSession.SubmissionId));

        var initFileResult = await WrapWithGuards(
            new InitFileUploadUseCase(
                infra,
                evalService,
                fileStore,
                landingStore,
                sasGen,
                dispatcher,
                bookmarkStore,
                TestValidationFactory.DefaultValidationOptions,
                fileOpts,
                new InitFileUploadUseCaseInstrumentation(NullLogger<InitFileUploadUseCase>.Instance),
                intruderActor),
            intruderActor, infra, evalService, fileOpts)
            .ExecuteAsync(new InitFileUploadRequest(ownedSession.SubmissionId, "photo.jpg", "image/jpeg", 1024));

        var listFilesResult = await WrapWithGuards(
            new ListSubmissionFilesUseCase(
                infra,
                evalService,
                fileStore,
                readiness,
                fileOpts,
                new ListSubmissionFilesUseCaseInstrumentation(NullLogger<ListSubmissionFilesUseCase>.Instance)),
            intruderActor, infra, evalService, fileOpts)
            .ExecuteAsync(new ListSubmissionFilesRequest(ownedSession.SubmissionId));

        var getFileResult = await WrapWithGuards(
            new GetSubmissionFileUseCase(
                infra,
                evalService,
                fileStore,
                fileOpts,
                new GetSubmissionFileUseCaseInstrumentation(NullLogger<GetSubmissionFileUseCase>.Instance)),
            intruderActor, infra, evalService, fileOpts)
            .ExecuteAsync(new GetSubmissionFileRequest(ownedSession.SubmissionId, fileId));

        var deleteFileResult = await WrapWithGuards(
            new DeleteSubmissionFileUseCase(
                infra,
                evalService,
                fileStore,
                landingStore,
                bookmarkStore,
                fileOpts,
                new DeleteSubmissionFileUseCaseInstrumentation(NullLogger<DeleteSubmissionFileUseCase>.Instance)),
            intruderActor, infra, evalService, fileOpts)
            .ExecuteAsync(new DeleteSubmissionFileRequest(ownedSession.SubmissionId, fileId));

        var downloadFileResult = await WrapWithGuards(
            new DownloadSubmissionFileContentUseCase(
                infra,
                evalService,
                fileStore,
                fileOpts,
                new DownloadSubmissionFileContentUseCaseInstrumentation(NullLogger<DownloadSubmissionFileContentUseCase>.Instance)),
            intruderActor, infra, evalService, fileOpts)
            .ExecuteAsync(new DownloadSubmissionFileContentRequest(ownedSession.SubmissionId, fileId));

        Error[] errors =
        [
            updateResult.Error,
            statusResult.Error,
            finaliseResult.Error,
            initFileResult.Error,
            listFilesResult.Error,
            getFileResult.Error,
            deleteFileResult.Error,
            downloadFileResult.Error
        ];

        foreach (var err in errors)
        {
            err.Type.Should().Be(ErrorType.Forbidden);
            err.Code.Should().Be(ErrorCodes.SubmissionAccessDenied.GetName());
        }
    }
}
