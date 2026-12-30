using System.Text.Json.Nodes;
using AwesomeAssertions;
using EstateDataCollection.Application.Abstraction;
using EstateDataCollection.Application.Abstraction.Files;
using EstateDataCollection.Application.Abstraction.Schemas;
using EstateDataCollection.Application.Abstraction.Submissions;
using EstateDataCollection.Application.Abstraction.Workflow;
using EstateDataCollection.Application.Models.Files;
using EstateDataCollection.Application.Models.Options;
using EstateDataCollection.Application.Models.Schemas;
using EstateDataCollection.Application.Models.Validation;
using EstateDataCollection.Application.UseCases.Files.InitFileUpload;
using EstateDataCollection.Application.UseCases.Submissions;
using EstateDataCollection.Application.UseCases.Submissions.FinaliseSubmission;
using EstateDataCollection.Application.UseCases.Submissions.UpdateSubmission;
using EstateDataCollection.Application.Validation.Identifiers;
using EstateDataCollection.Application.Validation.Rules;
using EstateDataCollection.Application.Validation.Submissions;
using EstateDataCollection.Application.Workflow.Dispatch.Interfaces;
using EstateDataCollection.Application.Workflow.Pipelines.Models;
using EstateDataCollection.Common.Results;
using EstateDataCollection.Dialects.EdcSurveyV1;
using EstateDataCollection.Domain.Files;
using EstateDataCollection.Domain.Schema;
using EstateDataCollection.Domain.Submission;
using EstateDataCollection.Infrastructure.Persistence.IdentifierIndexing;
using EstateDataCollection.Tests.Common.Builders;
using EstateDataCollection.Tests.Common.Builders.Payloads;
using EstateDataCollection.Tests.Common.Extensions;
using EstateDataCollection.Tests.Unit.TestHelpers;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NSubstitute;
using Xunit;

namespace EstateDataCollection.Tests.Unit.Edc;

public sealed class EdcBuiltInRuleFunctionsAndLifecycleTests
{
    [Fact]
    public void Plugin_RuleFunctionRegistry_Should_Register_All_35_Functions_With_Engine_Agnostic_Descriptors()
    {
        // Arrange & Act
        var registry = EdcTestDataLoader.FunctionRegistry;
        var all = registry.GetCatalog();
        var celFunctions = registry.GetFunctionsForEngine("cel");
        var jsonLogicFunctions = registry.GetFunctionsForEngine("jsonlogic");

        // Assert
        all.Should().HaveCount(35);
        celFunctions.Should().HaveCount(35);
        jsonLogicFunctions.Should().HaveCount(29, "14 std-core + 15 engine-agnostic edc-envelope-v1 functions are available to JsonLogic; 6 CEL-map helpers are CEL-only");
        registry.TryGetFunction("cel", "notBlank", out _).Should().BeTrue();
        registry.TryGetFunction("cel", "uniqueAcross", out _).Should().BeTrue();
        registry.TryGetFunction("cel", "tagsCascade", out _).Should().BeTrue();
        registry.TryGetFunction("jsonlogic", "notBlank", out _).Should().BeTrue();
    }

    [Fact]
    public void Shared_StdCore_Functions_Should_Execute_Identically_In_Both_Cel_And_JsonLogic()
    {
        // Arrange
        var cel = TestValidationFactory.CreateCelEngine();
        var jsonLogic = TestValidationFactory.CreateJsonLogicEngine();
        var payload = JsonNode.Parse("""{"title":"Hello brave new world","amount":12.34,"date":"2026-05-10","items":["A","B","C"]}""")!;

        // Act & Assert — CEL
        var celRule = new BusinessRule
        {
            Id = "CEL-STD",
            Path = "",
            Engine = "cel",
            Description = "Shared std-core in CEL",
            Implementation = JsonValue.Create("notBlank(title) && wordCount(title) == 4 && decimalPlaces(amount) == 2 && isDate(date) && isUnique(items)")
        };
        cel.Evaluate(celRule, payload, payload).ShouldSucceed().Should().BeTrue();

        // Act & Assert — JsonLogic using the exact same IBuiltInRuleFunction implementations!
        var jlRule = new BusinessRule
        {
            Id = "JL-STD",
            Path = "",
            Engine = "jsonlogic",
            Description = "Shared std-core in JsonLogic",
            Implementation = JsonNode.Parse("""
                {
                  "and": [
                    { "notBlank": [{ "var": "title" }] },
                    { "==": [{ "wordCount": [{ "var": "title" }] }, 4] },
                    { "==": [{ "decimalPlaces": [{ "var": "amount" }] }, 2] },
                    { "isDate": [{ "var": "date" }] },
                    { "isUnique": [{ "var": "items" }] }
                  ]
                }
                """)
        };
        jsonLogic.Evaluate(jlRule, payload, payload).ShouldSucceed().Should().BeTrue();
    }

    [Fact]
    public void ServerEnvelopeNormaliser_With_EdcDialect_Should_Stamp_Headers_Strip_Unresolved_Spoofs_And_Block_Tampering()
    {
        // Arrange
        var parsed = EdcTestDataLoader.ParsedNonCcd;
        var edcDialect = new EdcSurveyEnvelopeV1Dialect();
        var sessionId = Guid.Parse("7a1e5c3b-2d4f-4e6a-8b9c-0d1e2f3a4b5c");
        var createdAt = new DateTimeOffset(2026, 10, 1, 9, 0, 0, TimeSpan.Zero);
        var now = new DateTimeOffset(2026, 10, 20, 16, 45, 0, TimeSpan.Zero);
        var session = new SubmissionSession
        {
            SubmissionId = sessionId,
            SchemaName = "edc-nonccd",
            SchemaVersion = 1,
            CreatedAtUtc = createdAt
        };
        var resolved = new ResolvedSchemaBuilder()
            .WithSchemaJson(parsed.GeneratedSchemaJson)
            .WithRules(parsed.ExtractedRules)
            .ConfigureMetadata(m => m.WithName("edc-nonccd").WithSemanticVersion("2.0.0"))
            .Build() with { DialectAttachments = parsed.DialectAttachments };

        var policy = edcDialect.GetDefaultServerEnvelopePolicy(resolved);
        var extraTokens = edcDialect.GetServerBindingTokens(resolved);

        var actor = Substitute.For<IActorContext>();
        actor.IsAuthenticated.Returns(true);
        actor.ActorId.Returns("entra-user-42");
        actor.Roles.Returns(["TA_BS"]);
        actor.OrganisationKey.Returns("ta-org-1");

        // 1. Client payload omitting headers + trying to backdate createdAt & spoof submittedBy
        var minimalClientPayload = """
            {
              "rootEntityId": "est-1",
              "createdAt": "1999-01-01T00:00:00Z",
              "submittedBy": { "userId": "spoofed-admin", "role": "DFE" },
              "entities": [{ "entityId": "est-1", "levelCode": "ESTABLISHMENT", "businessKey": "100000" }],
              "answerSets": []
            }
            """;

        var stamped = ServerEnvelopeNormaliser.Normalise(
            minimalClientPayload, policy, session, resolved, actor, isFinalise: true, extraTokens, now).ShouldSucceed();

        var doc = JsonNode.Parse(stamped)!.AsObject();
        doc["submissionId"]!.GetValue<string>().Should().Be(sessionId.ToString("D"));
        doc["collectionId"]!.GetValue<string>().Should().Be("EDC-NONCCD");
        doc["contractId"]!.GetValue<string>().Should().Be("edc-nonccd");
        doc["contractVersion"]!.GetValue<string>().Should().Be("2.0.0");
        doc["schemaVersion"]!.GetValue<string>().Should().Be("1.1.0");
        doc["status"]!.GetValue<string>().Should().Be("VALIDATED");
        doc["createdAt"]!.GetValue<string>().Should().Be("2026-10-01T09:00:00Z");
        doc["submittedAt"]!.GetValue<string>().Should().Be("2026-10-20T16:45:00Z");
        doc["submittedBy"]!["userId"]!.GetValue<string>().Should().Be("entra-user-42");
        doc["submittedBy"]!["role"]!.GetValue<string>().Should().Be("TA_BS");
        doc["submittedBy"]!["organisation"]!.GetValue<string>().Should().Be("ta-org-1");
        doc.ContainsKey("validationResults").Should().BeFalse();

        // 2. Spoofed terminal status, mismatched submissionId, and client validationResults are rejected with 422
        var spoofedPayload = """
            {
              "submissionId": "11111111-1111-1111-1111-111111111111",
              "status": "ACCEPTED",
              "validationResults": [{ "ruleId": "FAKE", "severity": "WARNING", "targetType": "submission", "targetId": "x", "message": "ok" }],
              "rootEntityId": "est-1",
              "entities": [],
              "answerSets": []
            }
            """;
        var rejected = ServerEnvelopeNormaliser.Normalise(
            spoofedPayload, policy, session, resolved, actor, isFinalise: false, extraTokens, now);
        rejected.IsFailure.Should().BeTrue();
        rejected.Error.ValidationErrors.Should().Contain(e => e.PropertyPath == "/submissionId");
        rejected.Error.ValidationErrors.Should().Contain(e => e.PropertyPath == "/status");
        rejected.Error.ValidationErrors.Should().Contain(e => e.PropertyPath == "/validationResults");

        // 3. Authenticated actor WITHOUT roles claim must strip spoofed submittedBy.role (never leave client spoof intact)
        var rolelessActor = Substitute.For<IActorContext>();
        rolelessActor.IsAuthenticated.Returns(true);
        rolelessActor.ActorId.Returns("sub-key-actor");
        rolelessActor.Roles.Returns((IReadOnlyList<string>?)null);
        rolelessActor.OrganisationKey.Returns("ta-org-1");

        var strippedRole = ServerEnvelopeNormaliser.Normalise(
            minimalClientPayload, policy, session, resolved, rolelessActor, isFinalise: true, extraTokens, now).ShouldSucceed();
        var strippedRoleDoc = JsonNode.Parse(strippedRole)!.AsObject();
        strippedRoleDoc["submittedBy"]!.AsObject().ContainsKey("role").Should().BeFalse();

        // 4. Unauthenticated actor must strip all actor-owned fields rather than leaving spoofed client values
        var unauthActor = Substitute.For<IActorContext>();
        unauthActor.IsAuthenticated.Returns(false);

        var strippedUnauth = ServerEnvelopeNormaliser.Normalise(
            minimalClientPayload, policy, session, resolved, unauthActor, isFinalise: false, extraTokens, now).ShouldSucceed();
        var strippedUnauthDoc = JsonNode.Parse(strippedUnauth)!.AsObject();
        strippedUnauthDoc["submittedBy"]!.AsObject().ContainsKey("userId").Should().BeFalse();
        strippedUnauthDoc["submittedBy"]!.AsObject().ContainsKey("role").Should().BeFalse();

        // 5. Non-string type tampering on RejectMismatch / StatusBinding must be rejected
        var typeTampered = """
            {
              "submissionId": 12345,
              "status": {},
              "rootEntityId": "est-1",
              "entities": [],
              "answerSets": []
            }
            """;
        var typeRejected = ServerEnvelopeNormaliser.Normalise(
            typeTampered, policy, session, resolved, actor, isFinalise: false, extraTokens, now);
        typeRejected.IsFailure.Should().BeTrue();
        typeRejected.Error.ValidationErrors.Should().Contain(e => e.PropertyPath == "/submissionId");
        typeRejected.Error.ValidationErrors.Should().Contain(e => e.PropertyPath == "/status");
    }

    [Fact]
    public void IdentifierAlignment_And_Extraction_Should_Extract_Urn_From_Edc_RootEntity_BusinessKey()
    {
        // Arrange
        var parsed = EdcTestDataLoader.ParsedNonCcd;
        var validPayload = EdcSurveyV1PayloadBuilder.BuildMinimalPayloadJson();

        // Act — Schema alignment recognizes EDC envelope via pluggable dialect registry without requiring flat /urn
        var alignment = IdentifierSchemaValidator.ValidateAndAlign(
            parsed.GeneratedSchemaJson,
            requestedConfig: null,
            defaultPaths: ["/school/urn", "/urn"],
            requireDefaultIdentifier: true,
            dialectRegistry: EdcTestDataLoader.DialectRegistry);

        var resolved = new ResolvedSchemaBuilder()
            .WithSchemaJson(parsed.GeneratedSchemaJson)
            .ConfigureMetadata(m => m.WithIdentifierConfig(alignment.EffectiveConfig))
            .Build() with { DialectAttachments = parsed.DialectAttachments };

        var eval = PayloadIdentifierExtractor.Evaluate(validPayload, resolved, new ValidationOptions(), EdcTestDataLoader.DialectRegistry);

        // Assert
        alignment.IsValid.Should().BeTrue();
        alignment.IsEnabled.Should().BeTrue();
        alignment.ResolvedPaths.Should().Contain("/rootEntityId");
        eval.IsValid.Should().BeTrue();
        eval.Identifier.Should().NotBeNull();
        eval.Identifier!.Value.Type.Should().Be("URN");
        eval.Identifier.Value.Value.Should().Be("100000");

        // Unsafe path-traversal businessKey on root entity fails cleanly
        var badUrnPayload = validPayload.Replace("\"businessKey\":\"100000\"", "\"businessKey\":\"../evil\"");
        var badEval = PayloadIdentifierExtractor.Evaluate(badUrnPayload, resolved, new ValidationOptions(), EdcTestDataLoader.DialectRegistry);
        badEval.IsValid.Should().BeFalse();
    }

    [Fact]
    public void DraftPayloadMerger_KeyedArray_Should_Upsert_Entities_AnswerSets_Answers_And_Evidence_By_Key()
    {
        // Arrange
        var chunk1 = """
            {
              "rootEntityId": "est-1",
              "entities": [
                { "entityId": "est-1", "levelCode": "ESTABLISHMENT", "businessKey": "100000" },
                { "entityId": "site-1", "levelCode": "SITE", "parentEntityId": "est-1", "businessKey": "100000-EFA1" }
              ],
              "answerSets": [
                {
                  "answerSetId": "as-1",
                  "entityId": "est-1",
                  "sectionId": "NC-01",
                  "answers": [
                    { "answerId": "ans-1", "questionId": "Q-NC001", "placementId": "QP-NC001", "valueText": "Old Name" },
                    { "answerId": "ans-2", "questionId": "Q-NC002", "placementId": "QP-NC002", "valueText": "100000" }
                  ]
                }
              ],
              "evidence": [
                { "evidenceId": "01941234-5678-7abc-8def-012345678901", "fileName": "a.jpg" }
              ]
            }
            """;

        var chunk2 = """
            {
              "entities": [
                { "entityId": "block-1", "levelCode": "BLOCK", "parentEntityId": "site-1", "businessKey": "100000-EFA1-EFAA" }
              ],
              "answerSets": [
                {
                  "answerSetId": "as-1",
                  "entityId": "est-1",
                  "sectionId": "NC-01",
                  "answers": [
                    { "answerId": "ans-1", "questionId": "Q-NC001", "placementId": "QP-NC001", "valueText": "Updated School Name" }
                  ]
                }
              ],
              "evidence": [
                { "evidenceId": "01941234-5678-7abc-8def-012345678902", "fileName": "b.jpg" }
              ]
            }
            """;

        // Act
        var merged = DraftPayloadMerger.MergeJsonPayloads(
            [chunk1, chunk2],
            EdcSurveyEnvelopeV1Dialect.DefaultKeyedArrayMergeRules).ShouldSucceed();
        var doc = JsonNode.Parse(merged)!.AsObject();

        // Assert
        doc["entities"]!.AsArray().Should().HaveCount(3);
        var answers = doc["answerSets"]!.AsArray()[0]!["answers"]!.AsArray();
        answers.Should().HaveCount(2);
        answers.First(a => a!["answerId"]!.GetValue<string>() == "ans-1")!["valueText"]!.GetValue<string>()
            .Should().Be("Updated School Name");
        answers.First(a => a!["answerId"]!.GetValue<string>() == "ans-2")!["valueText"]!.GetValue<string>()
            .Should().Be("100000");
        doc["evidence"]!.AsArray().Should().HaveCount(2);
    }

    [Fact]
    public async Task InitFileUploadUseCase_Should_Reject_NonUuidV7_And_Duplicate_ClientFileId()
    {
        // Arrange
        var submissionId = Guid.CreateVersion7();
        var existingFileId = Guid.CreateVersion7();
        var session = new SubmissionSession
        {
            SubmissionId = submissionId,
            SchemaName = "edc-nonccd",
            SchemaVersion = 1
        };
        var resolved = new ResolvedSchemaBuilder().Build();

        var subInfra = Substitute.For<ISubmissionInfrastructure>();
        subInfra.GetSessionAsync(submissionId, Arg.Any<CancellationToken>()).Returns(Result<SubmissionSession>.Success(session));

        var evalSvc = Substitute.For<ISubmissionEvaluationService>();
        evalSvc.ResolveSchemaForSessionAsync(session, Arg.Any<CancellationToken>()).Returns(Result<ResolvedSchema>.Success(resolved));

        var existingEnv = SubmissionFileEnvelope.Create(
            submissionId, "org", "a.jpg", "a.jpg", ".jpg", "image/jpeg", 100,
            DateTimeOffset.UtcNow, DateTimeOffset.UtcNow.AddMinutes(10), "landing/blob", fileId: existingFileId);
        var fileStore = Substitute.For<ISubmissionFileStore>();
        fileStore.ListEnvelopesAsync(submissionId, Arg.Any<CancellationToken>())
            .Returns(Result<IReadOnlyList<SubmissionFileRecord>>.Success([new SubmissionFileRecord(existingEnv, "etag-1")]));

        var sut = new InitFileUploadUseCase(
            subInfra,
            evalSvc,
            fileStore,
            Substitute.For<ILandingBlobStore>(),
            Substitute.For<ISasTokenGenerator>(),
            Substitute.For<IPipelineDispatcher>(),
            Substitute.For<IWorkflowBookmarkStore>(),
            TestValidationFactory.DefaultValidationOptions,
            Options.Create(new FileManagementOptions()),
            new InitFileUploadUseCaseInstrumentation(NullLogger<InitFileUploadUseCase>.Instance));

        // Act 1 — UUIDv4 rejected
        var nonV7Result = await sut.ExecuteAsync(new InitFileUploadRequest(
            submissionId, "photo.jpg", "image/jpeg", 1024, ClientFileId: Guid.NewGuid()));

        // Act 2 — Duplicate UUIDv7 rejected
        var dupResult = await sut.ExecuteAsync(new InitFileUploadRequest(
            submissionId, "photo.jpg", "image/jpeg", 1024, ClientFileId: existingFileId));

        // Assert
        nonV7Result.IsFailure.Should().BeTrue();
        nonV7Result.Error.Description.Should().Contain("UUID version 7");
        dupResult.IsFailure.Should().BeTrue();
        dupResult.Error.Description.Should().Contain("already exists");
    }

    [Fact]
    public async Task QualityRuleCoordinator_Should_CrossVerify_Evidence_Manifest_Against_AmbientFiles_When_FilePolicy_Enabled()
    {
        // Arrange
        var coordinator = EdcTestDataLoader.CreateQualityRuleCoordinator();
        var evId = "01941234-5678-7abc-8def-012345678901";
        var sha = new string('a', 64);
        var wrongSha = new string('b', 64);

        var payload = $$"""
            {
              "rootEntityId": "est-1",
              "entities": [{ "entityId": "est-1", "levelCode": "ESTABLISHMENT", "businessKey": "100000" }],
              "answerSets": [],
              "evidence": [
                {
                  "evidenceId": "{{evId}}",
                  "evidenceTag": "RAAC",
                  "fileName": "raac.jpg",
                  "mediaType": "image/jpeg",
                  "sizeBytes": 1234,
                  "checksumSha256": "{{sha}}",
                  "storageUri": "blob://x",
                  "links": [{ "targetType": "entity", "targetId": "est-1" }]
                }
              ]
            }
            """;

        var edcAttachments = EdcDialectAttachments.Create(EdcTestDataLoader.NonCcdContract with { Questions = [] });
        var enabledPolicy = new SchemaFilePolicy { Enabled = true };
        var disabledPolicy = new SchemaFilePolicy { Enabled = false };

        IReadOnlyDictionary<string, JsonNode?> BuildAmbient(string status, string uploadedSha) =>
            new Dictionary<string, JsonNode?>
            {
                ["ambient"] = JsonNode.Parse($$"""
                    {
                      "files": {
                        "byId": {
                          "{{evId}}": {
                            "fileId": "{{evId}}",
                            "status": "{{status}}",
                            "sha256": "{{uploadedSha}}"
                          }
                        }
                      }
                    }
                    """)
            };

        // 1. FilePolicy disabled -> manifest-only (0 errors even with no uploaded files)
        var disabledRes = (await coordinator.ValidateAsync(
            payload, [],
            new BusinessRuleValidationOptions(
                DialectAttachments: edcAttachments,
                FilePolicy: disabledPolicy,
                OperationKind: WorkflowOperationKind.SubmissionFinalise))).ShouldSucceed();
        disabledRes.Errors.Should().BeEmpty();

        // 2. FilePolicy enabled + Ready + matching SHA -> 0 errors
        var readyRes = (await coordinator.ValidateAsync(
            payload, [],
            new BusinessRuleValidationOptions(
                AdditionalAmbientContext: BuildAmbient("Ready", sha),
                DialectAttachments: edcAttachments,
                FilePolicy: enabledPolicy,
                OperationKind: WorkflowOperationKind.SubmissionFinalise))).ShouldSucceed();
        readyRes.Errors.Should().BeEmpty();

        // 3. FilePolicy enabled + missing upload -> FILE-MANIFEST-MISSING
        var missingRes = (await coordinator.ValidateAsync(
            payload, [],
            new BusinessRuleValidationOptions(
                DialectAttachments: edcAttachments,
                FilePolicy: enabledPolicy,
                OperationKind: WorkflowOperationKind.SubmissionFinalise))).ShouldSucceed();
        missingRes.Errors.Should().Contain(e => e.RuleId == "FILE-MANIFEST-MISSING");

        // 4. FilePolicy enabled + PendingScan + mismatched SHA -> NOT-READY + CHECKSUM-MISMATCH
        var mismatchRes = (await coordinator.ValidateAsync(
            payload, [],
            new BusinessRuleValidationOptions(
                AdditionalAmbientContext: BuildAmbient("PendingScan", wrongSha),
                DialectAttachments: edcAttachments,
                FilePolicy: enabledPolicy,
                OperationKind: WorkflowOperationKind.SubmissionFinalise))).ShouldSucceed();
        mismatchRes.Errors.Should().Contain(e => e.RuleId == "FILE-MANIFEST-NOT-READY");
        mismatchRes.Errors.Should().Contain(e => e.RuleId == "FILE-MANIFEST-CHECKSUM-MISMATCH");
    }

    [Fact]
    public async Task UpdateAndFinaliseSubmissionUseCases_Should_Enforce_AntiSpoofing_Stamp_Headers_And_Promote_Canonical_Payload()
    {
        // Arrange
        var parsed = EdcTestDataLoader.ParsedNonCcd;
        var submissionId = Guid.CreateVersion7();
        var createdAt = new DateTimeOffset(2026, 10, 1, 9, 0, 0, TimeSpan.Zero);
        var session = new SubmissionSession
        {
            SubmissionId = submissionId,
            SchemaName = "edc-nonccd",
            SchemaVersion = 1,
            CreatedAtUtc = createdAt
        };

        var policy = new SchemaValidationPolicy
        {
            DraftMergeStrategy = DraftMergeStrategy.KeyedArray
        }.WithAllowEmptyCatalogueTagWarnings();

        var resolvedSchema = new ResolvedSchemaBuilder()
            .WithSchemaJson(parsed.GeneratedSchemaJson)
            .WithRules(parsed.ExtractedRules)
            .ConfigureMetadata(m => m
                .WithName("edc-nonccd")
                .WithVersion(1)
                .WithSemanticVersion("2.0.0")
                .WithValidationPolicy(policy)
                .WithIdentifierConfig(new SchemaIdentifierConfig { Type = "URN", JsonPointer = null, Required = true }))
            .Build() with
            {
                DialectAttachments = EdcTestDataLoader.NonCcdMergedAttachments
            };

        var actor = Substitute.For<IActorContext>();
        actor.IsAuthenticated.Returns(true);
        actor.ActorId.Returns("ta-live-user");
        actor.Roles.Returns(["TA_BS"]);
        actor.OrganisationKey.Returns("ta-org-live");

        var infra = Substitute.For<ISubmissionInfrastructure>();
        infra.GetSessionAsync(submissionId, Arg.Any<CancellationToken>())
            .Returns(Result<SubmissionSession>.Success(session));
        infra.GetDraftItemsAsync(submissionId, Arg.Any<CancellationToken>())
            .Returns(Result<IReadOnlyList<SubmissionDraftItem>>.Success([]));

        string? capturedSavedDraft = null;
        infra.SaveDraftPayloadAsync(
                submissionId,
                Arg.Any<string>(),
                Arg.Any<IReadOnlyList<KeyedArrayMergeRule>?>(),
                Arg.Any<CancellationToken>())
            .Returns(ci =>
            {
                capturedSavedDraft = ci.ArgAt<string>(1);
                return Result.Success();
            });

        string? capturedPromotedOverride = null;
        infra.PromoteToProcessedAsync(
                submissionId,
                "URN",
                "100000",
                "edc-nonccd",
                1,
                Arg.Any<bool>(),
                "2.0.0",
                Arg.Any<string?>(),
                Arg.Any<CancellationToken>())
            .Returns(ci =>
            {
                capturedPromotedOverride = ci.ArgAt<string?>(7);
                return Result<string>.Success("https://storage.local/processed/100000/payload.json");
            });

        var registry = Substitute.For<ISchemaRegistry>();
        registry.GetExplicitSchemaAsync("edc-nonccd", 1, Arg.Any<CancellationToken>())
            .Returns(Result<ResolvedSchema>.Success(resolvedSchema));

        var validationService = EdcTestDataLoader.CreatePayloadValidationService();
        var evalService = new SubmissionEvaluationService(infra, registry, validationService, TestValidationFactory.DefaultValidationOptions);

        var updateSut = new UpdateSubmissionUseCase(
            infra,
            evalService,
            NullIdentifierIndexRepository.Instance,
            TestValidationFactory.DefaultValidationOptions,
            TestValidationFactory.DefaultContractGroupOptions,
            TestInstrumentation.UpdateSubmissionUseCase,
            actor,
            EdcTestDataLoader.DialectRegistry);

        // 1. Update with spoofed terminal status must be rejected (422) before saving
        var minimalNode = EdcSurveyV1PayloadBuilder.BuildMinimalPayload();
        minimalNode.Remove("submissionId");
        minimalNode.Remove("collectionId");
        minimalNode.Remove("contractId");
        minimalNode.Remove("contractVersion");
        minimalNode.Remove("schemaVersion");
        minimalNode.Remove("createdAt");
        minimalNode.Remove("submittedAt");
        minimalNode.Remove("submittedBy");
        minimalNode["status"] = "ACCEPTED";

        var spoofedUpdate = await updateSut.ExecuteAsync(new UpdateSubmissionRequest(submissionId, minimalNode.ToJsonString()));
        spoofedUpdate.IsFailure.Should().BeTrue();
        spoofedUpdate.Error.ValidationErrors.Should().Contain(e => e.PropertyPath == "/status");
        capturedSavedDraft.Should().BeNull("spoofed drafts must not be persisted");

        // 2. Valid update omitting server-owned headers succeeds and stamps DRAFT + session headers
        minimalNode.Remove("status");
        var validUpdate = (await updateSut.ExecuteAsync(new UpdateSubmissionRequest(submissionId, minimalNode.ToJsonString()))).ShouldSucceed();
        validUpdate.IsSuccessful.Should().BeTrue();
        capturedSavedDraft.Should().NotBeNull();

        var savedDoc = JsonNode.Parse(capturedSavedDraft!)!.AsObject();
        savedDoc["submissionId"]!.GetValue<string>().Should().Be(submissionId.ToString("D"));
        savedDoc["status"]!.GetValue<string>().Should().Be("DRAFT");
        savedDoc["submittedBy"]!["userId"]!.GetValue<string>().Should().Be("ta-live-user");

        // 3. Finalise stamps status=VALIDATED, submittedAt, extracts URN 100000, and promotes stamped canonical payload
        infra.GetDraftPayloadAsync(submissionId, Arg.Any<CancellationToken>())
            .Returns(Result<string>.Success(capturedSavedDraft!));

        var finaliseSut = new FinaliseSubmissionUseCase(
            infra,
            evalService,
            TestValidationFactory.DefaultValidationOptions,
            TestValidationFactory.DefaultContractGroupOptions,
            TestInstrumentation.FinaliseSubmissionUseCase,
            Substitute.For<IPipelineDispatcher>(),
            actorContext: actor,
            dialectRegistry: EdcTestDataLoader.DialectRegistry);

        var finalRes = (await finaliseSut.ExecuteAsync(new FinaliseSubmissionRequest(submissionId))).ShouldSucceed();
        finalRes.Identifier.Should().Be("100000");
        finalRes.IdentifierType.Should().Be("URN");

        capturedPromotedOverride.Should().NotBeNull("EDC finalisation must write the server-stamped canonical payload to processed/.../payload.json");
        var promotedDoc = JsonNode.Parse(capturedPromotedOverride!)!.AsObject();
        promotedDoc["submissionId"]!.GetValue<string>().Should().Be(submissionId.ToString("D"));
        promotedDoc["collectionId"]!.GetValue<string>().Should().Be("EDC-NONCCD");
        promotedDoc["status"]!.GetValue<string>().Should().Be("VALIDATED");
        promotedDoc["createdAt"]!.GetValue<string>().Should().Be("2026-10-01T09:00:00Z");
        promotedDoc["submittedAt"]!.GetValue<string>().Should().NotBeNullOrWhiteSpace();
        promotedDoc["submittedBy"]!["userId"]!.GetValue<string>().Should().Be("ta-live-user");
        promotedDoc.ContainsKey("validationResults").Should().BeFalse("validationResults must be omitted from processed payload.json");

        // 4. Lean future schema omitting server headers does not inject undeclared keys under ServerEnvelopeNormaliser
        var edcDialect = new EdcSurveyEnvelopeV1Dialect();
        var leanSchema = new ResolvedSchemaBuilder()
            .WithSchemaJson("""{"type":"object","additionalProperties":false,"properties":{"rootEntityId":{"type":"string"},"entities":{"type":"array"},"answerSets":{"type":"array"}}}""")
            .ConfigureMetadata(m => m.WithName("edc-nonccd").WithSemanticVersion("2.0.0"))
            .Build() with { DialectAttachments = parsed.DialectAttachments };
        var leanStamped = ServerEnvelopeNormaliser.Normalise(
            """{"rootEntityId":"est-1","entities":[],"answerSets":[]}""",
            edcDialect.GetDefaultServerEnvelopePolicy(leanSchema),
            session,
            leanSchema,
            actor,
            isFinalise: true,
            extraTokens: edcDialect.GetServerBindingTokens(leanSchema)).ShouldSucceed();
        var leanDoc = JsonNode.Parse(leanStamped)!.AsObject();
        leanDoc.ContainsKey("submissionId").Should().BeFalse();
        leanDoc.ContainsKey("submittedBy").Should().BeFalse();
        leanDoc.ContainsKey("status").Should().BeFalse();
    }
}
