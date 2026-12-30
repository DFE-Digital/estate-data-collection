using System.Text.Json;
using System.Text.Json.Nodes;
using AwesomeAssertions;
using EstateDataCollection.Application.Abstraction;
using EstateDataCollection.Application.Abstraction.Schemas;
using EstateDataCollection.Application.Abstraction.Submissions;
using EstateDataCollection.Application.Models.Options;
using EstateDataCollection.Application.Models.Schemas;
using EstateDataCollection.Application.Models.Validation;
using EstateDataCollection.Application.UseCases.Schemas.RunSchemaTests;
using EstateDataCollection.Application.UseCases.Schemas.UpdateSchemaTests;
using EstateDataCollection.Application.UseCases.Submissions;
using EstateDataCollection.Application.UseCases.Submissions.FinaliseSubmission;
using EstateDataCollection.Application.UseCases.Submissions.GetSubmissionDetail;
using EstateDataCollection.Application.UseCases.Submissions.GetSubmissionStatus;
using EstateDataCollection.Application.UseCases.Submissions.UpdateSubmission;
using EstateDataCollection.Application.Validation.Functions;
using EstateDataCollection.Application.Validation.Functions.BuiltIn;
using EstateDataCollection.Application.Validation.Rules;
using EstateDataCollection.Application.Workflow.Dispatch.Interfaces;
using EstateDataCollection.Application.Workflow.Pipelines.Models;
using EstateDataCollection.Common.Results;
using EstateDataCollection.Dialects.EdcSurveyV1;
using EstateDataCollection.Dialects.EdcSurveyV1.Functions;
using EstateDataCollection.Dialects.EdcSurveyV1.Models;
using EstateDataCollection.Domain.Schema;
using EstateDataCollection.Domain.Submission;
using EstateDataCollection.Infrastructure.Persistence.IdentifierIndexing;
using EstateDataCollection.Tests.Common.Builders;
using EstateDataCollection.Tests.Common.Extensions;
using EstateDataCollection.Tests.Unit.TestHelpers;
using Microsoft.Extensions.Options;
using NSubstitute;
using Xunit;

namespace EstateDataCollection.Tests.Unit.Edc;

public sealed class Phase0HardeningTests
{
    [Fact]
    public async Task FinaliseSubmission_With_KeyedArrayRules_And_No_ServerEnvelope_Should_Promote_KeyedMerged_Payload()
    {
        var session = new SubmissionSessionBuilder()
            .WithSchema("keyed-no-envelope", 1)
            .Build();
        var submissionId = session.SubmissionId;

        var schemaJson = """
            {
              "$schema": "https://json-schema.org/draft/2020-12/schema",
              "type": "object",
              "required": ["urn", "items"],
              "properties": {
                "urn": { "type": "string" },
                "items": {
                  "type": "array",
                  "minItems": 2,
                  "items": {
                    "type": "object",
                    "required": ["id", "name"],
                    "properties": { "id": { "type": "string" }, "name": { "type": "string" } }
                  }
                }
              }
            }
            """;

        var policy = new SchemaValidationPolicy
        {
            DraftMergeStrategy = DraftMergeStrategy.KeyedArray,
            KeyedArrayMergeRules = [new KeyedArrayMergeRule("/items", ["id"])]
        };

        var resolved = new ResolvedSchemaBuilder()
            .WithSchemaJson(schemaJson)
            .ConfigureMetadata(m => m
                .WithName("keyed-no-envelope")
                .WithVersion(1)
                .WithUrnPointer("/urn", required: true)
                .WithValidationPolicy(policy))
            .Build();

        var chunk1 = """{"urn":"104521","items":[{"id":"A","name":"Alpha"}]}""";
        var chunk2 = """{"items":[{"id":"B","name":"Beta"}]}""";

        var infra = Substitute.For<ISubmissionInfrastructure>();
        infra.GetSessionAsync(submissionId, Arg.Any<CancellationToken>()).Returns(Result<SubmissionSession>.Success(session));
        infra.GetDraftItemsAsync(submissionId, Arg.Any<CancellationToken>()).Returns(Result<IReadOnlyList<SubmissionDraftItem>>.Success([
            new SubmissionDraftItem("drafts/1.json", DateTimeOffset.UtcNow.AddMinutes(-2), chunk1, chunk1.Length),
            new SubmissionDraftItem("drafts/2.json", DateTimeOffset.UtcNow.AddMinutes(-1), chunk2, chunk2.Length)
        ]));

        string? promotedOverridePayload = null;
        infra.PromoteToProcessedAsync(
                submissionId,
                Arg.Any<string?>(),
                Arg.Any<string?>(),
                "keyed-no-envelope",
                1,
                Arg.Any<bool>(),
                Arg.Any<string?>(),
                Arg.Do<string?>(p => promotedOverridePayload = p),
                Arg.Any<CancellationToken>())
            .Returns(Result<string>.Success("https://storage.local/processed/urn=104521/payload.json"));

        var registry = Substitute.For<ISchemaRegistry>();
        registry.GetExplicitSchemaAsync("keyed-no-envelope", 1, Arg.Any<CancellationToken>()).Returns(Result<ResolvedSchema>.Success(resolved));

        var validationService = TestValidationFactory.CreatePayloadValidationService();
        var evaluationService = new SubmissionEvaluationService(infra, registry, validationService, TestValidationFactory.DefaultValidationOptions);
        var dispatcher = Substitute.For<IPipelineDispatcher>();
        var sut = new FinaliseSubmissionUseCase(
            infra,
            evaluationService,
            TestValidationFactory.DefaultValidationOptions,
            Options.Create(new ContractGroupOptions()),
            TestInstrumentation.FinaliseSubmissionUseCase,
            dispatcher);

        var result = (await sut.ExecuteAsync(new FinaliseSubmissionRequest(submissionId))).ShouldSucceed();

        result.Status.Key.Should().Be(SubmissionLifecycleState.Finalised);
        promotedOverridePayload.Should().NotBeNullOrWhiteSpace("keyed-merged payload must be passed as override so PromoteToProcessed does not clobber arrays via RFC 7396");
        var promotedItems = JsonNode.Parse(promotedOverridePayload!)!["items"]!.AsArray();
        promotedItems.Should().HaveCount(2);
    }

    [Fact]
    public async Task GetSubmissionStatus_And_GetSubmissionDetail_Should_Apply_KeyedArrayMergeRules_Consistently()
    {
        var session = new SubmissionSessionBuilder()
            .WithSchema("keyed-status", 1)
            .Build();
        var submissionId = session.SubmissionId;

        var schemaJson = """
            {
              "$schema": "https://json-schema.org/draft/2020-12/schema",
              "type": "object",
              "required": ["urn", "items"],
              "properties": {
                "urn": { "type": "string" },
                "items": {
                  "type": "array",
                  "minItems": 2,
                  "items": { "type": "object", "required": ["id"], "properties": { "id": { "type": "string" } } }
                }
              }
            }
            """;

        var policy = new SchemaValidationPolicy
        {
            DraftMergeStrategy = DraftMergeStrategy.KeyedArray,
            KeyedArrayMergeRules = [new KeyedArrayMergeRule("/items", ["id"])]
        };

        var resolved = new ResolvedSchemaBuilder()
            .WithSchemaJson(schemaJson)
            .ConfigureMetadata(m => m
                .WithName("keyed-status")
                .WithVersion(1)
                .WithUrnPointer("/urn", required: true)
                .WithValidationPolicy(policy))
            .Build();

        var chunk1 = """{"urn":"104521","items":[{"id":"A"}]}""";
        var chunk2 = """{"items":[{"id":"B"}]}""";

        var infra = Substitute.For<ISubmissionInfrastructure>();
        infra.GetSessionAsync(submissionId, Arg.Any<CancellationToken>()).Returns(Result<SubmissionSession>.Success(session));
        infra.GetDraftItemsAsync(submissionId, Arg.Any<CancellationToken>()).Returns(Result<IReadOnlyList<SubmissionDraftItem>>.Success([
            new SubmissionDraftItem("drafts/1.json", DateTimeOffset.UtcNow.AddMinutes(-2), chunk1, chunk1.Length),
            new SubmissionDraftItem("drafts/2.json", DateTimeOffset.UtcNow.AddMinutes(-1), chunk2, chunk2.Length)
        ]));

        var registry = Substitute.For<ISchemaRegistry>();
        registry.GetExplicitSchemaAsync("keyed-status", 1, Arg.Any<CancellationToken>()).Returns(Result<ResolvedSchema>.Success(resolved));

        var validationService = TestValidationFactory.CreatePayloadValidationService();
        var evaluationService = new SubmissionEvaluationService(infra, registry, validationService, TestValidationFactory.DefaultValidationOptions);

        var statusUseCase = new GetSubmissionStatusUseCase(infra, evaluationService, TestInstrumentation.GetSubmissionStatusUseCase);
        var status = (await statusUseCase.ExecuteAsync(new GetSubmissionStatusRequest(submissionId))).ShouldSucceed();
        status.IsReadyToFinalise.Should().BeTrue();
        status.PendingErrors.Should().BeEmpty();

        var queryRepo = Substitute.For<ISubmissionQueryRepository>();
        var auditStore = Substitute.For<ISubmissionAuditStore>();
        auditStore.ListAsync(submissionId, Arg.Any<CancellationToken>()).Returns(Result<IReadOnlyList<SubmissionAuditEntry>>.Success([]));
        var detailUseCase = new GetSubmissionDetailUseCase(infra, queryRepo, auditStore, evaluationService);
        var detail = (await detailUseCase.ExecuteAsync(new GetSubmissionDetailRequest(submissionId))).ShouldSucceed();
        detail.IsReadyToFinalise.Should().BeTrue();
        JsonNode.Parse(detail.MergedDraftPayloadJson!)!["items"]!.AsArray().Should().HaveCount(2);
    }

    [Fact]
    public async Task UpdateSubmission_Chunk2_Should_Sanitise_Spoofed_ServerOwned_Fields_Before_Persistence()
    {
        var createdAt = new DateTimeOffset(2026, 10, 1, 9, 0, 0, TimeSpan.Zero);
        var submissionId = Guid.CreateVersion7();
        var session = new SubmissionSession
        {
            SubmissionId = submissionId,
            SchemaName = "envelope-chunk2",
            SchemaVersion = 1,
            CreatedAtUtc = createdAt
        };

        var schemaJson = """
            {
              "$schema": "https://json-schema.org/draft/2020-12/schema",
              "type": "object",
              "properties": {
                "urn": { "type": "string" },
                "createdAt": { "type": "string" },
                "submittedBy": { "type": "object", "properties": { "userId": { "type": "string" }, "role": { "type": "string" } } }
              }
            }
            """;

        var policy = new SchemaValidationPolicy
        {
            ServerEnvelope = new ServerEnvelopePolicy
            {
                FieldBindings =
                [
                    new ServerFieldBinding("/createdAt", ServerBindingTokens.SessionCreatedAtUtc, ServerFieldConflictMode.Overwrite),
                    new ServerFieldBinding("/submittedBy/userId", ServerBindingTokens.ActorId, ServerFieldConflictMode.Overwrite, RequireAuthenticatedActor: true),
                    new ServerFieldBinding("/submittedBy/role", ServerBindingTokens.ActorPrimaryRole, ServerFieldConflictMode.Overwrite, RequireAuthenticatedActor: true)
                ]
            }
        };

        var resolved = new ResolvedSchemaBuilder()
            .WithSchemaJson(schemaJson)
            .ConfigureMetadata(m => m
                .WithName("envelope-chunk2")
                .WithVersion(1)
                .WithUrnPointer("/urn", required: true)
                .WithValidationPolicy(policy))
            .Build();

        var chunk1 = """{"urn":"104521","createdAt":"2026-10-01T09:00:00Z","submittedBy":{"userId":"real-user"}}""";
        var spoofedChunk2 = """{"urn":"104521","createdAt":"1999-01-01T00:00:00Z","submittedBy":{"userId":"evil-admin","role":"DFE_ADMIN"}}""";

        var infra = Substitute.For<ISubmissionInfrastructure>();
        infra.GetSessionAsync(submissionId, Arg.Any<CancellationToken>()).Returns(Result<SubmissionSession>.Success(session));
        infra.GetDraftItemsAsync(submissionId, Arg.Any<CancellationToken>()).Returns(Result<IReadOnlyList<SubmissionDraftItem>>.Success([
            new SubmissionDraftItem("drafts/1.json", createdAt, chunk1, chunk1.Length)
        ]));

        string? savedChunk2 = null;
        infra.SaveDraftPayloadAsync(submissionId, Arg.Do<string>(s => savedChunk2 = s), Arg.Any<CancellationToken>())
            .Returns(Result.Success());

        var registry = Substitute.For<ISchemaRegistry>();
        registry.GetExplicitSchemaAsync("envelope-chunk2", 1, Arg.Any<CancellationToken>()).Returns(Result<ResolvedSchema>.Success(resolved));

        var actor = Substitute.For<IActorContext>();
        actor.IsAuthenticated.Returns(true);
        actor.ActorId.Returns("real-user");
        actor.Roles.Returns((IReadOnlyList<string>?)null);

        var validationService = TestValidationFactory.CreatePayloadValidationService();
        var evaluationService = new SubmissionEvaluationService(infra, registry, validationService, TestValidationFactory.DefaultValidationOptions);
        var sut = new UpdateSubmissionUseCase(
            infra,
            evaluationService,
            new NullIdentifierIndexRepository(),
            TestValidationFactory.DefaultValidationOptions,
            Options.Create(new ContractGroupOptions()),
            TestInstrumentation.UpdateSubmissionUseCase,
            actorContext: actor);

        (await sut.ExecuteAsync(new UpdateSubmissionRequest(submissionId, spoofedChunk2))).ShouldSucceed();

        savedChunk2.Should().NotBeNull();
        var savedObj = JsonNode.Parse(savedChunk2!)!.AsObject();
        savedObj["createdAt"]!.GetValue<string>().Should().Be("2026-10-01T09:00:00Z");
        savedObj["submittedBy"]!["userId"]!.GetValue<string>().Should().Be("real-user");
        savedObj["submittedBy"]!.AsObject().ContainsKey("role").Should().BeFalse();
    }

    [Fact]
    public void OdcsContractParser_Should_Deserialize_String_ServerFieldConflictMode_And_Reject_Malformed_ServerEnvelope_Cleanly()
    {
        var parser = EdcTestDataLoader.CreateParser();
        var validYaml = """
            apiVersion: v3.1.0
            kind: DataContract
            id: test-string-enum
            version: 1.0.0
            customProperties:
              - property: draftMergeStrategy
                value: KeyedArray
              - property: serverEnvelope
                value:
                  onlyStampSchemaDeclaredProperties: true
                  fieldBindings:
                    - targetPointer: /submissionId
                      sourceToken: session.submissionId
                      conflictMode: RejectMismatch
            schema:
              - name: payload
                properties:
                  - name: submissionId
                    logicalType: string
            """;

        var parsed = parser.Parse(validYaml).ShouldSucceed();
        parsed.ValidationPolicy.Should().NotBeNull();
        parsed.ValidationPolicy!.DraftMergeStrategy.Should().Be(DraftMergeStrategy.KeyedArray);
        parsed.ValidationPolicy.ServerEnvelope!.FieldBindings.Should().ContainSingle(b =>
            b.ConflictMode == ServerFieldConflictMode.RejectMismatch);

        var invalidYaml = """
            apiVersion: v3.1.0
            kind: DataContract
            id: test-bad-enum
            version: 1.0.0
            customProperties:
              - property: serverEnvelope
                value:
                  fieldBindings:
                    - targetPointer: /submissionId
                      sourceToken: session.submissionId
                      conflictMode: DefinitelyNotAnEnum
            schema:
              - name: payload
                properties:
                  - name: submissionId
                    logicalType: string
            """;

        var failed = parser.Parse(invalidYaml);
        failed.IsFailure.Should().BeTrue();
        failed.Error.Code.Should().Be("Schema.VerificationFailed");
    }

    [Fact]
    public void Domain_Enum_Json_Serialization_Should_Use_Strings_And_Reject_Invalid_Values()
    {
        var policy = new SchemaValidationPolicy
        {
            DraftMergeStrategy = DraftMergeStrategy.KeyedArray,
            ServerEnvelope = new ServerEnvelopePolicy
            {
                FieldBindings = [new ServerFieldBinding("/id", ServerBindingTokens.SessionSubmissionId, ServerFieldConflictMode.RejectMismatch)]
            }
        };

        var json = JsonSerializer.Serialize(policy);
        json.Should().Contain("\"KeyedArray\"");
        json.Should().Contain("\"RejectMismatch\"");

        var stateJson = JsonSerializer.Serialize(SchemaLifecycleState.Active);
        stateJson.Should().Be("\"Active\"");

        var badPolicy = new SchemaValidationPolicy { DraftMergeStrategy = (DraftMergeStrategy)999 };
        badPolicy.ValidateDefinition().IsFailure.Should().BeTrue();

        var badBinding = new ServerFieldBinding("/id", ServerBindingTokens.SessionSubmissionId, (ServerFieldConflictMode)999);
        badBinding.ValidateDefinition("p").IsFailure.Should().BeTrue();
    }

    [Fact]
    public void InspectIndirectLookup_Should_Not_Fallback_When_Explicit_MatchValuePointer_Is_Dangling()
    {
        var lookup = new IndirectIdentifierLookup
        {
            ArrayPointer = "/entities",
            MatchKeyProperty = "entityId",
            MatchValuePointer = "/rootEntityId",
            FallbackMatchProperty = "levelCode",
            FallbackMatchValue = "ESTABLISHMENT",
            FallbackAbsentProperty = "parentEntityId",
            ValueProperty = "businessKey"
        };

        var tamperedPayload = """
            {
              "rootEntityId": "does-not-exist",
              "entities": [
                { "entityId": "est-real", "levelCode": "ESTABLISHMENT", "businessKey": "100000" }
              ]
            }
            """;

        var outcome = SubmissionIdentifier.InspectIndirectLookup(tamperedPayload, lookup, "URN").ShouldSucceed();
        outcome.Status.Should().Be(IdentifierExtractionStatus.NotPresent);
        outcome.Identifier.Should().BeNull();

        var validPayload = """
            {
              "rootEntityId": "est-real",
              "entities": [
                { "entityId": "est-real", "levelCode": "ESTABLISHMENT", "businessKey": "100000" }
              ]
            }
            """;
        var validOutcome = SubmissionIdentifier.InspectIndirectLookup(validPayload, lookup, "URN").ShouldSucceed();
        validOutcome.Status.Should().Be(IdentifierExtractionStatus.Found);
        validOutcome.Identifier!.Value.Value.Should().Be("100000");
        validOutcome.MatchedPath.Should().Be("/entities/0/businessKey");
    }

    [Fact]
    public void DraftPayloadMerger_Should_Isolate_Primary_Fallback_Keyspaces_And_Scalar_Types()
    {
        var rules = new[]
        {
            new KeyedArrayMergeRule("/items", ["key"], ["fallbackKey"])
        };

        var chunk1 = """
            {
              "items": [
                { "key": "1", "val": "string-one" },
                { "fallbackKey": "1", "val": "fallback-one" }
              ]
            }
            """;
        var chunk2 = """
            {
              "items": [
                { "key": 1, "val": "number-one" },
                { "key": "1", "val": "string-one-updated" }
              ]
            }
            """;

        var merged = DraftPayloadMerger.MergeJsonPayloads([chunk1, chunk2], rules).ShouldSucceed();
        var items = JsonNode.Parse(merged)!["items"]!.AsArray();
        items.Should().HaveCount(3);
        items[0]!["val"]!.GetValue<string>().Should().Be("string-one-updated");
        items[1]!["val"]!.GetValue<string>().Should().Be("fallback-one");
        items[2]!["val"]!.GetValue<string>().Should().Be("number-one");
    }

    [Fact]
    public void RecordExistsFunction_Should_Not_Match_CrossSubmission_Files_Or_Property_Keys()
    {
        var fn = new RecordExistsFunction();
        var ctx = new RuleFunctionExecutionContext
        {
            RootPayload = new JsonObject(),
            AmbientContext = new Dictionary<string, JsonNode?>
            {
                ["ambient"] = new JsonObject
                {
                    ["reference"] = new JsonObject { ["schools"] = new JsonArray("SCH-001") },
                    ["cross_submission"] = new JsonObject { ["secret"] = "VICTIM-DATA" },
                    ["files"] = new JsonObject { ["status"] = "Ready" }
                },
                ["cross_submission"] = new JsonObject { ["secret"] = "VICTIM-DATA" },
                ["files"] = new JsonObject { ["status"] = "Ready" }
            }
        };

        fn.Invoke(["SCH-001"], ctx).Should().Be(true);
        fn.Invoke(["schools"], ctx).Should().Be(false, "object property keys must not match as register values");
        fn.Invoke(["VICTIM-DATA"], ctx).Should().Be(false, "cross_submission must never be searched by 1-arg recordExists");
        fn.Invoke(["Ready"], ctx).Should().Be(false, "files ambient data must never be searched by 1-arg recordExists");
    }

    [Fact]
    public void EdcCollectionContract_WithReferenceData_Should_Update_RawContractMap_And_Handle_Duplicate_ListIds()
    {
        var contract = new EdcCollectionContract
        {
            ContractId = "dup-test",
            Collection = new EdcCollectionInfo("C1", "C1", "1", "ACTIVE", "ANNUAL", []),
            Envelope = new EdcEnvelopeInfo("urn:test", "1.1.0", new Dictionary<string, string?>(), "cel"),
            RefDataLists =
            [
                new EdcRefDataList("L1", "List 1", "CODE", "referenceData", 0, []),
                new EdcRefDataList("L1", "Duplicate List 1", "CODE", "inline", 1, [new EdcRefDataValue("A", "Alpha", null, 1, string.Empty, string.Empty, true, null)])
            ]
        };

        var refData = new EdcReferenceData(
            Kind: "EdcReferenceData",
            ContractId: "dup-test",
            ContractVersion: "1.0.0",
            CollectionId: "C1",
            RawSha256: string.Empty,
            ElementCatalogueElements: [new EdcElementCatalogueEntry("EL-1", "Roof", "CDR", null, true)],
            RefDataLists: [new EdcRefDataList("L1", "External L1", "CODE", null, 1, [new EdcRefDataValue("EXT1", "Ext", null, 1, string.Empty, string.Empty, true, null)])]);

        var merged = contract.WithReferenceData(refData);
        merged.RawContractMap["refDataLists"]!.AsArray().Should().NotBeEmpty();
        merged.RawContractMap["elementCatalogue"]!["elements"]!.AsArray().Should().HaveCount(1);

        var analyser = EdcTestDataLoader.CreateConsistencyAnalyser();
        var report = analyser.Analyse(new ContractConsistencyAnalysisRequest(
            RawSchemaJson: """{"type":"object"}""",
            Rules: [])
        {
            DialectAttachments = EdcDialectAttachments.Create(contract, refData)
        });

        report.Errors.Should().Contain(e => e.RuleId == "EDC-REFDATA-DUPLICATE-LIST");
    }

    [Fact]
    public async Task QuestionRules_Should_Skip_Placement_When_ConditionCel_Evaluates_False()
    {
        var contract = new EdcCollectionContract
        {
            ContractId = "cond-test",
            Collection = new EdcCollectionInfo("C1", "C1", "1", "ACTIVE", "ANNUAL", []),
            Envelope = new EdcEnvelopeInfo("urn:test", "1.1.0", new Dictionary<string, string?>(), "cel"),
            Questions =
            [
                new EdcQuestionPlacement(
                    Id: "QP-COND",
                    QuestionId: "Q-COND",
                    SectionId: "S1",
                    DisplayOrder: 1,
                    FieldRef: "S1.01",
                    DataItemName: "Conditional Question",
                    Text: "Conditional Question",
                    AnswerType: "TEXT",
                    ValueField: "valueText",
                    AnswerListId: null,
                    Unit: null,
                    Format: null,
                    Min: null,
                    Max: null,
                    AllowUnknown: false,
                    AllowMultiple: false,
                    TargetLevel: "ESTABLISHMENT",
                    AppliesToType: null,
                    Mandatory: "C",
                    Condition: "Q-GATE == YES",
                    ConditionCel: "answer('Q-GATE') == 'YES'",
                    DataSource: null,
                    Stage: null,
                    Evidence: null,
                    Validation:
                    [
                        new EdcQuestionValidationRule(
                            Id: "R-COND",
                            RuleId: "VR-MAND",
                            Name: "Mandatory",
                            RuleType: "MANDATORY",
                            Trigger: "ON_SUBMIT",
                            Severity: "ERROR",
                            Cel: "notBlank(answer('Q-COND'))",
                            CelIssue: null,
                            SourceExpression: null,
                            Message: "Q-COND required when Q-GATE is YES",
                            AppliesInSection: "S1",
                            OverrideAllowed: false,
                            Active: true,
                            Parameters: new Dictionary<string, string>())
                    ])
            ]
        };

        var payload = """
            {
              "rootEntityId": "est-1",
              "entities": [{ "entityId": "est-1", "levelCode": "ESTABLISHMENT", "businessKey": "100000" }],
              "answerSets": [{
                "answerSetId": "as-1",
                "entityId": "est-1",
                "sectionId": "S1",
                "answers": [{ "answerId": "a1", "questionId": "Q-GATE", "valueCode": "NO" }]
              }]
            }
            """;

        var coordinator = EdcTestDataLoader.CreateQualityRuleCoordinator();
        var options = new BusinessRuleValidationOptions
        {
            OperationKind = WorkflowOperationKind.SubmissionFinalise,
            DialectAttachments = EdcDialectAttachments.Create(contract)
        };

        var result = (await coordinator.ValidateAsync(payload, [], options)).ShouldSucceed();
        result.Errors.Should().BeEmpty("conditionCel evaluated false so placement validation rules must be skipped");
    }

    [Fact]
    public async Task RunSchemaTests_And_UpdateSchemaTests_Should_Forward_DialectAttachments_And_FilePolicy()
    {
        var attachments = EdcDialectAttachments.Create(EdcTestDataLoader.NonCcdContract);
        var filePolicy = new SchemaFilePolicy { Enabled = true };
        var meta = SchemaMetadata.CreateDraft(
            name: "edc-test",
            version: 1,
            rawJsonSchema: """{"type":"object"}""",
            filePolicy: filePolicy);
        meta.MarkValidated();
        var resolved = new ResolvedSchemaBuilder()
            .WithMetadata(meta)
            .Build() with { DialectAttachments = attachments };

        var registry = Substitute.For<ISchemaRegistry>();
        registry.GetExplicitSchemaAsync("edc-test", 1, Arg.Any<CancellationToken>()).Returns(Result<ResolvedSchema>.Success(resolved));
        registry.UpdateSchemaMetadataAsync(Arg.Any<SchemaMetadata>(), Arg.Any<CancellationToken>()).Returns(Result.Success());
        registry.UpdateSchemaFixturesAsync("edc-test", 1, Arg.Any<IReadOnlyList<string>>(), Arg.Any<IReadOnlyList<string>>(), Arg.Any<CancellationToken>()).Returns(Result.Success());

        SchemaVerificationExtras? capturedRunExtras = null;
        SchemaFilePolicy? capturedRunFilePolicy = null;
        var verifier = Substitute.For<ISchemaVerificationService>();
        verifier.VerifyCandidateSchemaAsync(
                Arg.Any<string?>(),
                Arg.Any<string?>(),
                Arg.Any<IReadOnlyList<string>>(),
                Arg.Any<IReadOnlyList<string>>(),
                Arg.Any<SchemaIdentifierConfig?>(),
                Arg.Any<CancellationToken>(),
                Arg.Any<SchemaValidationPolicy?>(),
                Arg.Any<IReadOnlyDictionary<string, JsonNode?>?>(),
                Arg.Any<ContractGroupProfile?>(),
                Arg.Do<SchemaFilePolicy?>(fp => capturedRunFilePolicy = fp),
                Arg.Do<SchemaVerificationExtras?>(ex => capturedRunExtras = ex))
            .Returns(Result<SchemaVerificationResult>.Success(new SchemaVerificationResult([], [])));

        var runSut = new RunSchemaTestsUseCase(registry, verifier, Options.Create(new ContractGroupOptions()), TestInstrumentation.RunSchemaTestsUseCase);
        (await runSut.ExecuteAsync(new RunSchemaTestsRequest("edc-test", 1))).ShouldSucceed();
        capturedRunFilePolicy.Should().Be(filePolicy);
        capturedRunExtras?.DialectAttachments.Should().Be(attachments);

        capturedRunExtras = null;
        capturedRunFilePolicy = null;
        var updateSut = new UpdateSchemaTestsUseCase(registry, verifier, Options.Create(new ContractGroupOptions()), TestInstrumentation.UpdateSchemaTestsUseCase);
        (await updateSut.ExecuteAsync(new UpdateSchemaTestsRequest("edc-test", 1, [], []))).ShouldSucceed();
        capturedRunFilePolicy.Should().Be(filePolicy);
        capturedRunExtras?.DialectAttachments.Should().Be(attachments);
    }

    [Fact]
    public void JsonLogic_Should_Enforce_Function_Arity_And_StdCore_EdgeCases_Should_Be_Safe()
    {
        var jsonLogic = TestValidationFactory.CreateJsonLogicEngine();
        var badArityRule = new BusinessRule
        {
            Id = "JL-ARITY",
            Path = "",
            Engine = "jsonlogic",
            Description = "Too many args for isUnique",
            Implementation = JsonNode.Parse("""{"isUnique": [1, 1, 1]}""")
        };
        var eval = jsonLogic.Evaluate(badArityRule, new JsonObject(), new JsonObject());
        eval.IsFailure.Should().BeTrue("passing 3 scalar args to 1-arg isUnique must fail arity validation");

        var yearsAgo = new YearsAgoFunction();
        yearsAgo.Invoke([1_000_000L], null).Should().BeOfType<string>();

        var isUnique = new IsUniqueFunction();
        isUnique.Invoke([new List<object?> { "1", 1L }], null).Should().Be(true, "string '1' and integer 1 are distinct scalar types");
        isUnique.Invoke([new List<object?> { new Dictionary<string, object?> { ["a"] = 1 }, new Dictionary<string, object?> { ["a"] = 2 } }], null)
            .Should().Be(true, "distinct objects must not collide on ToString() type names");
    }

    [Fact]
    public void CelQualityEngine_Should_Compare_Mixed_Int_And_Double_When_Tolerance_Is_Zero()
    {
        var cel = TestValidationFactory.CreateCelEngine(Options.Create(new ValidationOptions { FloatArtifactEpsilon = 0d }));
        var rule = new BusinessRule
        {
            Id = "CEL-ZERO-EPS",
            Path = "",
            Engine = "cel",
            Description = "Mixed int/double comparison at zero tolerance",
            Implementation = JsonValue.Create("a == b")
        };
        var payload = JsonNode.Parse("""{"a": 10, "b": 10.0}""")!;
        cel.Evaluate(rule, payload, payload).ShouldSucceed().Should().BeTrue();
    }
}
