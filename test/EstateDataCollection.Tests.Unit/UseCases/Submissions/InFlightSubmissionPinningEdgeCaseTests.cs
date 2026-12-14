using System.Text.Json;
using AwesomeAssertions;
using Azure;
using Azure.Storage.Blobs;
using Azure.Storage.Blobs.Models;
using EstateDataCollection.Application.Abstraction;
using EstateDataCollection.Application.Abstraction.Schemas;
using EstateDataCollection.Application.Abstraction.Submissions;
using EstateDataCollection.Application.Abstraction.Validation;
using EstateDataCollection.Application.Execution;
using EstateDataCollection.Application.Models.Options;
using EstateDataCollection.Application.Models.Schemas;
using EstateDataCollection.Application.Models.Validation;
using EstateDataCollection.Application.UseCases.Submissions;
using EstateDataCollection.Application.UseCases.Submissions.CreateSubmission;
using EstateDataCollection.Application.UseCases.Submissions.FinaliseSubmission;
using EstateDataCollection.Application.UseCases.Submissions.GetSubmissionDetail;
using EstateDataCollection.Application.UseCases.Submissions.GetSubmissionStatus;
using EstateDataCollection.Application.UseCases.Submissions.UpdateSubmission;
using EstateDataCollection.Application.Workflow.Dispatch;
using EstateDataCollection.Application.Workflow.Dispatch.Interfaces;
using EstateDataCollection.Application.Workflow.Dispatch.Models;
using EstateDataCollection.Common.Extensions;
using EstateDataCollection.Common.Results;
using EstateDataCollection.Domain.Schema;
using EstateDataCollection.Domain.Submission;
using EstateDataCollection.Infrastructure.Persistence;
using EstateDataCollection.Tests.Common.Builders;
using EstateDataCollection.Tests.Common.Extensions;
using EstateDataCollection.Tests.Unit.TestHelpers;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NSubstitute;
using Xunit;

namespace EstateDataCollection.Tests.Unit.UseCases.Submissions;

public sealed class InFlightSubmissionPinningEdgeCaseTests
{
    private const string V1SchemaJson = """
    {
      "$schema": "https://json-schema.org/draft/2020-12/schema",
      "type": "object",
      "required": ["urn"],
      "properties": {
        "urn": { "type": "string" },
        "siteCode": { "type": "string" }
      }
    }
    """;

    private const string V2StricterSchemaJson = """
    {
      "$schema": "https://json-schema.org/draft/2020-12/schema",
      "type": "object",
      "required": ["urn", "siteCode"],
      "properties": {
        "urn": { "type": "string" },
        "siteCode": { "type": "string", "minLength": 3 }
      }
    }
    """;

    [Fact]
    public async Task UpdateSubmissionUseCase_When_Payload_Is_Invalid_Under_Floated_V2_Should_Reject_And_Stamp_ExecutionScope_With_Resolved_Schema()
    {
        // Arrange
        var registry = Substitute.For<ISchemaRegistry>();
        var infrastructure = Substitute.For<ISubmissionInfrastructure>();
        var indexRepo = Substitute.For<IIdentifierIndexRepository>();

        var v1 = BuildSchema("school-return", 1, ContractGroupNames.Submission, "1.0.0", V1SchemaJson);
        var v2 = BuildSchema("school-return", 2, ContractGroupNames.Submission, "1.0.1", V2StricterSchemaJson);

        registry.ListSchemasAsync("school-return", Arg.Any<CancellationToken>())
            .Returns(Result<IReadOnlyList<SchemaMetadata>>.Success([v1.Metadata, v2.Metadata]));
        registry.GetExplicitSchemaAsync("school-return", 2, Arg.Any<CancellationToken>())
            .Returns(Result<ResolvedSchema>.Success(v2));

        var session = SubmissionSession.Create(
            "school-return",
            schemaVersion: 1,
            schemaGroup: ContractGroupNames.Submission,
            initialSemanticVersion: "1.0.0",
            pinnedVersionPattern: "1.0.*");

        // Valid under v1, INVALID under floated v2 (missing required siteCode)
        const string payloadValidOnlyForV1 = """{"urn":"104521"}""";

        infrastructure.GetSessionAsync(session.SubmissionId, Arg.Any<CancellationToken>())
            .Returns(Result<SubmissionSession>.Success(session));
        infrastructure.GetDraftItemsAsync(session.SubmissionId, Arg.Any<CancellationToken>())
            .Returns(Result<IReadOnlyList<SubmissionDraftItem>>.Success([]));
        infrastructure.SaveDraftPayloadAsync(session.SubmissionId, payloadValidOnlyForV1, Arg.Any<CancellationToken>())
            .Returns(Result.Success());

        var evaluationService = new SubmissionEvaluationService(
            infrastructure,
            registry,
            TestValidationFactory.CreatePayloadValidationService(),
            TestValidationFactory.DefaultValidationOptions);

        var sut = new UpdateSubmissionUseCase(
            infrastructure,
            evaluationService,
            indexRepo,
            TestValidationFactory.DefaultValidationOptions,
            TestValidationFactory.DefaultContractGroupOptions,
            TestInstrumentation.UpdateSubmissionUseCase);

        // Act
        using var scope = ExecutionScope.Start("UpdateSubmission", session.SubmissionId);
        var result = (await sut.ExecuteAsync(
            new UpdateSubmissionRequest(session.SubmissionId, payloadValidOnlyForV1),
            CancellationToken.None)).ShouldSucceed();

        // Assert — rejected under floated v2 and scope stamped with resolved schema metadata
        result.IsSuccessful.Should().BeFalse();
        result.PendingErrors.Should().NotBeEmpty();

        session.SchemaVersion.Should().Be(1);
        session.ResolvedSchemaVersion.Should().Be(2);
        session.ResolvedSemanticVersion.Should().Be("1.0.1");
        session.EffectiveSchemaVersion.Should().Be(2);

        scope.SchemaVersion.Should().Be(2);
        scope.OutcomeStatus.Should().Be(SubmissionAuditOutcomeStatus.SavedWithPendingErrors);
        scope.Details.Should().NotBeNull();
        scope.Details!["resolvedSchemaVersion"].Should().Be("2");
        scope.Details["resolvedSemanticVersion"].Should().Be("1.0.1");
    }

    [Fact]
    public async Task FinaliseSubmissionUseCase_With_Floated_V2_Should_Stamp_ExecutionScope_On_Both_ValidationFailure_And_Success()
    {
        // Arrange
        var registry = Substitute.For<ISchemaRegistry>();
        var infrastructure = Substitute.For<ISubmissionInfrastructure>();

        var v1 = BuildSchema("school-return", 1, ContractGroupNames.Submission, "1.0.0", V1SchemaJson);
        var v2 = BuildSchema("school-return", 2, ContractGroupNames.Submission, "1.0.1", V2StricterSchemaJson);

        registry.ListSchemasAsync("school-return", Arg.Any<CancellationToken>())
            .Returns(Result<IReadOnlyList<SchemaMetadata>>.Success([v1.Metadata, v2.Metadata]));
        registry.GetExplicitSchemaAsync("school-return", 2, Arg.Any<CancellationToken>())
            .Returns(Result<ResolvedSchema>.Success(v2));

        var session = SubmissionSession.Create(
            "school-return",
            schemaVersion: 1,
            schemaGroup: ContractGroupNames.Submission,
            initialSemanticVersion: "1.0.0",
            pinnedVersionPattern: "1.0.*");

        const string invalidUnderV2 = """{"urn":"104521"}""";
        const string validUnderV2 = """{"urn":"104521","siteCode":"SITE-01"}""";

        infrastructure.GetSessionAsync(session.SubmissionId, Arg.Any<CancellationToken>())
            .Returns(Result<SubmissionSession>.Success(session));
        infrastructure.GetDraftItemsAsync(session.SubmissionId, Arg.Any<CancellationToken>())
            .Returns(
                Result<IReadOnlyList<SubmissionDraftItem>>.Success(
                    [new SubmissionDraftItem("draft-1.json", DateTimeOffset.UtcNow, invalidUnderV2, invalidUnderV2.Length)]),
                Result<IReadOnlyList<SubmissionDraftItem>>.Success(
                    [new SubmissionDraftItem("draft-2.json", DateTimeOffset.UtcNow, validUnderV2, validUnderV2.Length)]));
        infrastructure.PromoteToProcessedAsync(
                session.SubmissionId,
                "URN",
                "104521",
                "school-return",
                2,
                false,
                "1.0.1",
                Arg.Any<CancellationToken>())
            .Returns(Result<string>.Success("https://storage.local/processed/urn=104521/schema=school-return/v=2/payload.json"));

        var evaluationService = new SubmissionEvaluationService(
            infrastructure,
            registry,
            TestValidationFactory.CreatePayloadValidationService(),
            TestValidationFactory.DefaultValidationOptions);

        var sut = new FinaliseSubmissionUseCase(
            infrastructure,
            evaluationService,
            TestValidationFactory.DefaultValidationOptions,
            TestValidationFactory.DefaultContractGroupOptions,
            TestInstrumentation.FinaliseSubmissionUseCase,
            Substitute.For<IPipelineDispatcher>());

        // Act 1 — Finalise rejects payload invalid under floated v2, still stamping scope with v2
        using (var failedScope = ExecutionScope.Start("FinaliseSubmission", session.SubmissionId))
        {
            var failed = await sut.ExecuteAsync(new FinaliseSubmissionRequest(session.SubmissionId), CancellationToken.None);
            failed.ShouldFailWith(ErrorCodes.SchemaContractViolation.GetName());

            failedScope.SchemaVersion.Should().Be(2);
            failedScope.Details.Should().NotBeNull();
            failedScope.Details!["resolvedSchemaVersion"].Should().Be("2");
            failedScope.Details["resolvedSemanticVersion"].Should().Be("1.0.1");
        }

        // Act 2 — Finalise succeeds against floated v2, stamping scope and result with v2 / 1.0.1
        using (var successScope = ExecutionScope.Start("FinaliseSubmission", session.SubmissionId))
        {
            var succeeded = (await sut.ExecuteAsync(
                new FinaliseSubmissionRequest(session.SubmissionId),
                CancellationToken.None)).ShouldSucceed();

            succeeded.SchemaVersion.Should().Be(2);
            successScope.SchemaVersion.Should().Be(2);
            successScope.Details.Should().NotBeNull();
            successScope.Details!["resolvedSchemaVersion"].Should().Be("2");
            successScope.Details["resolvedSemanticVersion"].Should().Be("1.0.1");
            successScope.Details.Should().ContainKey("processedBlobUri");
        }
    }

    [Fact]
    public async Task GetSubmissionStatusUseCase_And_GetSubmissionDetailUseCase_Should_Evaluate_And_Report_Floated_EffectiveSchemaVersion()
    {
        // Arrange
        var registry = Substitute.For<ISchemaRegistry>();
        var infrastructure = Substitute.For<ISubmissionInfrastructure>();
        var queryRepo = Substitute.For<ISubmissionQueryRepository>();
        var auditStore = Substitute.For<ISubmissionAuditStore>();

        var v1 = BuildSchema("school-return", 1, ContractGroupNames.Submission, "1.0.0", V1SchemaJson);
        var v2 = BuildSchema("school-return", 2, ContractGroupNames.Submission, "1.0.1", V2StricterSchemaJson);

        registry.ListSchemasAsync("school-return", Arg.Any<CancellationToken>())
            .Returns(Result<IReadOnlyList<SchemaMetadata>>.Success([v1.Metadata, v2.Metadata]));
        registry.GetExplicitSchemaAsync("school-return", 2, Arg.Any<CancellationToken>())
            .Returns(Result<ResolvedSchema>.Success(v2));

        const string payloadMissingSiteCode = """{"urn":"104521"}""";

        var draftSessionForStatus = SubmissionSession.Create(
            "school-return",
            schemaVersion: 1,
            schemaGroup: ContractGroupNames.Submission,
            initialSemanticVersion: "1.0.0",
            pinnedVersionPattern: "1.0.*");

        var draftSessionForDetail = SubmissionSession.Create(
            "school-return",
            schemaVersion: 1,
            schemaGroup: ContractGroupNames.Submission,
            initialSemanticVersion: "1.0.0",
            pinnedVersionPattern: "1.0.*");

        var finalisedSession = SubmissionSession.Create(
            "school-return",
            schemaVersion: 1,
            schemaGroup: ContractGroupNames.Submission,
            initialSemanticVersion: "1.0.0",
            pinnedVersionPattern: "1.0.*");
        finalisedSession.RecordResolvedSchemaVersion(2, "1.0.1");
        finalisedSession.Finalise("urn=104521/schema=school-return/v=2/sub/");

        infrastructure.GetSessionAsync(draftSessionForStatus.SubmissionId, Arg.Any<CancellationToken>())
            .Returns(Result<SubmissionSession>.Success(draftSessionForStatus));
        infrastructure.GetSessionAsync(draftSessionForDetail.SubmissionId, Arg.Any<CancellationToken>())
            .Returns(Result<SubmissionSession>.Success(draftSessionForDetail));
        infrastructure.GetSessionAsync(finalisedSession.SubmissionId, Arg.Any<CancellationToken>())
            .Returns(Result<SubmissionSession>.Success(finalisedSession));

        infrastructure.GetDraftItemsAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>())
            .Returns(Result<IReadOnlyList<SubmissionDraftItem>>.Success(
                [new SubmissionDraftItem("draft-1.json", DateTimeOffset.UtcNow, payloadMissingSiteCode, payloadMissingSiteCode.Length)]));
        auditStore.ListAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>())
            .Returns(Result<IReadOnlyList<SubmissionAuditEntry>>.Success([]));

        var evaluationService = new SubmissionEvaluationService(
            infrastructure,
            registry,
            TestValidationFactory.CreatePayloadValidationService(),
            TestValidationFactory.DefaultValidationOptions);

        var statusUseCase = new GetSubmissionStatusUseCase(infrastructure, evaluationService, TestInstrumentation.GetSubmissionStatusUseCase);
        var detailUseCase = new GetSubmissionDetailUseCase(infrastructure, queryRepo, auditStore, evaluationService);

        // Act 1 — GetSubmissionStatusUseCase on Draft session evaluates floated v2 and reports SchemaVersion == 2
        using (var statusScope = ExecutionScope.Start("GetSubmissionStatus", draftSessionForStatus.SubmissionId))
        {
            var draftStatus = (await statusUseCase.ExecuteAsync(
                new GetSubmissionStatusRequest(draftSessionForStatus.SubmissionId),
                CancellationToken.None)).ShouldSucceed();

            draftStatus.SchemaVersion.Should().Be(2);
            draftStatus.IsReadyToFinalise.Should().BeFalse();
            draftStatus.PendingErrors.Should().NotBeEmpty();

            statusScope.SchemaVersion.Should().Be(2);
            statusScope.Details.Should().NotBeNull();
            statusScope.Details!["resolvedSchemaVersion"].Should().Be("2");
            statusScope.Details["resolvedSemanticVersion"].Should().Be("1.0.1");
        }

        // Act 2 — GetSubmissionStatusUseCase on Finalised session reports EffectiveSchemaVersion == 2
        var finalisedStatus = (await statusUseCase.ExecuteAsync(
            new GetSubmissionStatusRequest(finalisedSession.SubmissionId),
            CancellationToken.None)).ShouldSucceed();
        finalisedStatus.SchemaVersion.Should().Be(2);
        finalisedStatus.Status.Key.Should().Be(SubmissionLifecycleState.Finalised);

        // Act 3 — GetSubmissionDetailUseCase evaluates floated v2 and updates session EffectiveSchemaVersion
        var detail = (await detailUseCase.ExecuteAsync(
            new GetSubmissionDetailRequest(draftSessionForDetail.SubmissionId),
            CancellationToken.None)).ShouldSucceed();

        detail.Session.SchemaVersion.Should().Be(1);
        detail.Session.ResolvedSchemaVersion.Should().Be(2);
        detail.Session.ResolvedSemanticVersion.Should().Be("1.0.1");
        detail.Session.EffectiveSchemaVersion.Should().Be(2);
        detail.IsReadyToFinalise.Should().BeFalse();
        detail.PendingErrors.Should().NotBeEmpty();
    }

    [Fact]
    public async Task BlobSubmissionQueryRepository_ListSubmissionsAsync_Should_Map_And_Filter_By_EffectiveSchemaVersion()
    {
        // Arrange
        var floatedSession = SubmissionSession.Create(
            "school-return",
            schemaVersion: 1,
            schemaGroup: ContractGroupNames.Submission,
            initialSemanticVersion: "1.0.0",
            pinnedVersionPattern: "1.0.*");
        floatedSession.RecordResolvedSchemaVersion(2, "1.0.1");
        floatedSession.AssignIdentifier("URN", "104521");
        floatedSession.Finalise();

        var submissionId = floatedSession.SubmissionId;
        var sessionBlobName = $"{submissionId}/session.json";
        var sessionJson = JsonSerializer.Serialize(floatedSession);

        var blobServiceClient = Substitute.For<BlobServiceClient>();
        var payloadContainer = Substitute.For<BlobContainerClient>();
        var sessionBlob = Substitute.For<BlobClient>();

        blobServiceClient.GetBlobContainerClient("payloads").Returns(payloadContainer);
        payloadContainer.ExistsAsync(Arg.Any<CancellationToken>())
            .Returns(Response.FromValue(true, Substitute.For<Response>()));

        // Omit schema_version from blob metadata so ListSubmissionsAsync must rely on deserialized session.EffectiveSchemaVersion
        var blobItem = BlobsModelFactory.BlobItem(
            name: sessionBlobName,
            metadata: new Dictionary<string, string> { ["schema_name"] = "school-return" });

        payloadContainer.GetBlobsAsync(
                BlobTraits.Metadata,
                BlobStates.None,
                prefix: null,
                Arg.Any<CancellationToken>())
            .Returns(_ => AsyncPageable<BlobItem>.FromPages(
                [Page<BlobItem>.FromValues([blobItem], continuationToken: null, Substitute.For<Response>())]));

        payloadContainer.GetBlobClient(sessionBlobName).Returns(sessionBlob);
        sessionBlob.DownloadContentAsync(Arg.Any<CancellationToken>())
            .Returns(Response.FromValue(
                BlobsModelFactory.BlobDownloadResult(BinaryData.FromString(sessionJson)),
                Substitute.For<Response>()));

        var sut = new BlobSubmissionQueryRepository(
            blobServiceClient,
            Options.Create(new BlobSubmissionRepositoryOptions()),
            new BlobSubmissionQueryRepositoryInstrumentation(NullLogger<BlobSubmissionQueryRepository>.Instance));

        // Act
        var all = (await sut.ListSubmissionsAsync(cancellationToken: CancellationToken.None)).ShouldSucceed();
        var filteredByEffectiveV2 = (await sut.ListSubmissionsAsync(
            schemaName: "school-return",
            schemaVersion: 2,
            cancellationToken: CancellationToken.None)).ShouldSucceed();
        var filteredByInitialV1 = (await sut.ListSubmissionsAsync(
            schemaName: "school-return",
            schemaVersion: 1,
            cancellationToken: CancellationToken.None)).ShouldSucceed();

        // Assert
        all.Should().ContainSingle();
        all[0].SubmissionId.Should().Be(submissionId);
        all[0].SchemaVersion.Should().Be(2);

        filteredByEffectiveV2.Should().ContainSingle(s => s.SubmissionId == submissionId && s.SchemaVersion == 2);
        filteredByInitialV1.Should().BeEmpty();
    }

    [Fact]
    public async Task ResolveSchemaForSessionAsync_With_Wildcard_And_Mixed_SemVer_And_Null_Should_Select_Newer_NonSemVer_V2()
    {
        // Arrange
        var registry = Substitute.For<ISchemaRegistry>();
        var infrastructure = Substitute.For<ISubmissionInfrastructure>();
        var validator = Substitute.For<IPayloadValidationService>();

        var v1WithSemVer = BuildSchema("school-return", 1, ContractGroupNames.Submission, "1.0.0", V1SchemaJson);
        var v2WithoutSemVer = BuildSchema("school-return", 2, ContractGroupNames.Submission, semanticVersion: null, V1SchemaJson);

        registry.ListSchemasAsync("school-return", Arg.Any<CancellationToken>())
            .Returns(Result<IReadOnlyList<SchemaMetadata>>.Success([v1WithSemVer.Metadata, v2WithoutSemVer.Metadata]));
        registry.GetExplicitSchemaAsync("school-return", 2, Arg.Any<CancellationToken>())
            .Returns(Result<ResolvedSchema>.Success(v2WithoutSemVer));

        var session = SubmissionSession.Create(
            "school-return",
            schemaVersion: 1,
            schemaGroup: ContractGroupNames.Submission,
            initialSemanticVersion: "1.0.0",
            pinnedVersionPattern: "*");

        var sut = new SubmissionEvaluationService(
            infrastructure,
            registry,
            validator,
            TestValidationFactory.DefaultValidationOptions);

        // Act
        var resolved = (await sut.ResolveSchemaForSessionAsync(session, CancellationToken.None)).ShouldSucceed();

        // Assert — monotonic fallback picks v2 rather than ranking null below "1.0.0"
        resolved.Metadata.Version.Should().Be(2);
        resolved.Metadata.SemanticVersion.Should().BeNull();
        session.ResolvedSchemaVersion.Should().Be(2);
        session.ResolvedSemanticVersion.Should().BeNull();
        session.EffectiveSchemaVersion.Should().Be(2);
    }

    [Fact]
    public async Task ResolveSchemaForSessionAsync_When_All_Floated_Versions_Are_Retired_Should_Fall_Back_To_Initial_Pinned_Version()
    {
        // Arrange
        var registry = Substitute.For<ISchemaRegistry>();
        var infrastructure = Substitute.For<ISubmissionInfrastructure>();
        var validator = Substitute.For<IPayloadValidationService>();

        var retiredV1 = BuildSchema("school-return", 1, ContractGroupNames.Submission, "1.2.0", V1SchemaJson, retired: true);
        var retiredV2 = BuildSchema("school-return", 2, ContractGroupNames.Submission, "1.2.1", V1SchemaJson, retired: true);

        registry.ListSchemasAsync("school-return", Arg.Any<CancellationToken>())
            .Returns(Result<IReadOnlyList<SchemaMetadata>>.Success([retiredV1.Metadata, retiredV2.Metadata]));
        registry.GetExplicitSchemaAsync("school-return", 1, Arg.Any<CancellationToken>())
            .Returns(Result<ResolvedSchema>.Success(retiredV1));

        var session = SubmissionSession.Create(
            "school-return",
            schemaVersion: 1,
            schemaGroup: ContractGroupNames.Submission,
            initialSemanticVersion: "1.2.0",
            pinnedVersionPattern: "1.2.*");

        var sut = new SubmissionEvaluationService(
            infrastructure,
            registry,
            validator,
            TestValidationFactory.DefaultValidationOptions);

        // Act
        var resolved = (await sut.ResolveSchemaForSessionAsync(session, CancellationToken.None)).ShouldSucceed();

        // Assert
        resolved.Metadata.Version.Should().Be(1);
        resolved.Metadata.IsRetired.Should().BeTrue();
        session.ResolvedSchemaVersion.Should().Be(1);
        session.EffectiveSchemaVersion.Should().Be(1);
        await registry.Received(1).GetExplicitSchemaAsync("school-return", 1, Arg.Any<CancellationToken>());
        await registry.DidNotReceive().GetExplicitSchemaAsync("school-return", 2, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task CreateSubmissionUseCase_With_Explicit_Version_Under_FloatPatch_Should_Leave_PinPattern_Null_And_Reject_Wrong_Group()
    {
        // Arrange
        var registry = Substitute.For<ISchemaRegistry>();
        var infrastructure = Substitute.For<ISubmissionInfrastructure>();

        var submissionV1 = BuildSchema("school-return", 1, ContractGroupNames.Submission, "1.2.0", V1SchemaJson);
        var qaIngestV1 = BuildSchema("qa-only-form", 1, TestContractGroups.InternalGoverned, "1.0.0", V1SchemaJson);

        registry.GetExplicitSchemaAsync("school-return", 1, Arg.Any<CancellationToken>())
            .Returns(Result<ResolvedSchema>.Success(submissionV1));
        registry.GetExplicitSchemaAsync("qa-only-form", 1, Arg.Any<CancellationToken>())
            .Returns(Result<ResolvedSchema>.Success(qaIngestV1));

        SubmissionSession? capturedSession = null;
        infrastructure.CreateSessionAsync(Arg.Do<SubmissionSession>(s => capturedSession = s), Arg.Any<CancellationToken>())
            .Returns(call => Result<Guid>.Success(call.ArgAt<SubmissionSession>(0).SubmissionId));

        var submissionProfile = ContractGroupProfile.CreateSubmissionDefault();
        submissionProfile.UpdatePolicy.InFlightPinning = InFlightPinningStrategy.FloatPatch;
        var groupOptions = Options.Create(new ContractGroupOptions
        {
            DefaultGroup = ContractGroupNames.Submission,
            Groups = new Dictionary<string, ContractGroupProfile>(StringComparer.OrdinalIgnoreCase)
            {
                [ContractGroupNames.Submission] = submissionProfile,
                [TestContractGroups.InternalGoverned] = TestContractGroups.CreateInternalGovernedProfile()
            }
        });

        var sut = new CreateSubmissionUseCase(registry, infrastructure, groupOptions, TestInstrumentation.CreateSubmissionUseCase);

        // Act 1 — Explicit Version = 1 in matching FloatPatch group pins exactly (PinnedVersionPattern == null)
        var created = (await sut.ExecuteAsync(
            new CreateSubmissionRequest("school-return", Version: 1),
            CancellationToken.None)).ShouldSucceed();

        // Assert 1
        created.Version.Should().Be(1);
        capturedSession.Should().NotBeNull();
        capturedSession!.SchemaVersion.Should().Be(1);
        capturedSession.InitialSemanticVersion.Should().Be("1.2.0");
        capturedSession.PinnedVersionPattern.Should().BeNull();

        // Act 2 — Explicit Version = 1 targeting a schema in a different group (qa-ingest) is rejected with SchemaNotFound
        var wrongGroupResult = await sut.ExecuteAsync(
            new CreateSubmissionRequest("qa-only-form", Version: 1),
            CancellationToken.None);

        // Assert 2
        wrongGroupResult.ShouldFailWith(ErrorCodes.SchemaNotFound.GetName());
        await infrastructure.Received(1).CreateSessionAsync(Arg.Any<SubmissionSession>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task SchemaVerificationService_InvalidFixture_When_WorkflowRunner_Returns_StorageReadFailed_Should_Not_Falsely_Pass()
    {
        // Arrange
        var pipelineDispatcher = Substitute.For<IPipelineDispatcher>();
        pipelineDispatcher.GetRegisteredEngineDescriptors().Returns([]);
        pipelineDispatcher.RunDirectForEventAsync(Arg.Any<IEvent>(), Arg.Any<PipelineRunInput>(), Arg.Any<CancellationToken>())
            .Returns(Result<PayloadValidationReport>.Failure(
                Error.Failure(ErrorCodes.StorageReadFailed, new { Reason = "Simulated storage outage" })));

        var sut = TestValidationFactory.CreateSchemaVerificationService(pipelineDispatcher: pipelineDispatcher);

        // Act
        var verification = (await sut.VerifyCandidateSchemaAsync(
            rawSchemaJson: V1SchemaJson,
            rawRulesJson: null,
            sampleValidPayloads: [],
            sampleInvalidPayloads: ["""{"urn":12345}"""],
            identifierConfig: new SchemaIdentifierConfig { Type = "URN", JsonPointer = "/urn", Required = true })).ShouldSucceed();

        // Assert — non-JSON workflow failure must never count as expected validation failure
        verification.IsSuccessful.Should().BeFalse();
        verification.InvalidFixtureOutcomes.Should().NotBeNull();
        verification.InvalidFixtureOutcomes.Should().ContainSingle();
        verification.InvalidFixtureOutcomes![0].FailedAsExpected.Should().BeFalse();

        verification.FixtureErrors.Should().ContainSingle(e =>
            e.Source == ValidationSources.Verification &&
            e.Message.Contains("workflow execution failed", StringComparison.OrdinalIgnoreCase));
        verification.FixtureErrors.Single().Metadata!["errorCode"].Should()
            .Be(ErrorCodes.StorageReadFailed.GetName());
    }

    private static ResolvedSchema BuildSchema(
        string name,
        int version,
        string group,
        string? semanticVersion,
        string schemaJson,
        bool retired = false)
    {
        return new ResolvedSchemaBuilder()
            .WithSchemaJson(schemaJson)
            .ConfigureMetadata(m =>
            {
                m.WithName(name)
                    .WithVersion(version)
                    .WithGroup(group)
                    .WithSemanticVersion(semanticVersion)
                    .WithSchema(schemaJson)
                    .WithUrnPointer("/urn", required: true)
                    .WithEffectiveFrom(DateTimeOffset.UtcNow.AddDays(-1));

                if (retired)
                {
                    m.Retired();
                }
            })
            .Build();
    }
}
