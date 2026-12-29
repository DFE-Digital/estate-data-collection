using System.Text.Json.Nodes;
using AwesomeAssertions;
using EstateDataCollection.Application;
using EstateDataCollection.Application.Abstraction;
using EstateDataCollection.Application.Abstraction.Dialects;
using EstateDataCollection.Application.Abstraction.Dialects.Capabilities;
using EstateDataCollection.Application.Abstraction.Dialects.Contexts;
using EstateDataCollection.Application.Abstraction.Schemas;
using EstateDataCollection.Application.Models.Options;
using EstateDataCollection.Application.Models.Schemas;
using EstateDataCollection.Application.Models.Validation;
using EstateDataCollection.Application.Validation.Consistency;
using EstateDataCollection.Application.Validation.Dialects;
using EstateDataCollection.Application.Validation.Functions;
using EstateDataCollection.Application.Validation.Identifiers;
using EstateDataCollection.Application.Validation.Submissions;
using EstateDataCollection.Application.Workflow.Pipelines.Models;
using EstateDataCollection.Common.Results;
using EstateDataCollection.Dialects.EdcSurveyV1;
using EstateDataCollection.Domain.Schema;
using EstateDataCollection.Domain.Submission;
using EstateDataCollection.Infrastructure.Registry;
using EstateDataCollection.Tests.Common.Builders;
using EstateDataCollection.Tests.Common.Extensions;
using EstateDataCollection.Tests.Unit.TestHelpers;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using Xunit;

namespace EstateDataCollection.Tests.Unit.Agnostic;

/// <summary>
/// Proves that all Tier-1 capabilities (keyed array merge, server envelope stamping, indirect identifier
/// lookup, file-manifest cross-verification, ODCS primaryKey inference) and Tier-2 pluggable dialects
/// (<see cref="IContractDialect"/> / <see cref="IContractDialectRegistry"/>) operate purely generically
/// on arbitrary non-EDC schemas, and enforces compile-time / assembly isolation between core platform
/// projects (<c>Common</c>, <c>Domain</c>, <c>Application</c>, <c>Infrastructure</c>) and dialect plugins.
/// </summary>
public sealed class GenericSchemaCapabilitiesAndDialectTests
{
    [Fact]
    public void Core_Platform_Assemblies_Should_Have_Zero_References_Or_Types_Coupled_To_EdcSurveyV1_Dialect()
    {
        // Arrange
        var coreAssemblies = new[]
        {
            typeof(EstateDataCollection.Common.Results.Result).Assembly,
            typeof(SchemaValidationPolicy).Assembly,
            typeof(Application.DependencyInjection).Assembly,
            typeof(OdcsContractParser).Assembly
        };

        var dialectAssemblyName = typeof(EdcSurveyEnvelopeV1Dialect).Assembly.GetName().Name!;

        // Assert — zero assembly references & zero Edc* types inside core platform layers
        foreach (var assembly in coreAssemblies)
        {
            assembly.GetReferencedAssemblies()
                .Select(a => a.Name)
                .Should().NotContain(dialectAssemblyName,
                    $"core assembly {assembly.GetName().Name} must remain 100% agnostic of {dialectAssemblyName}");

            var edcTypes = assembly.GetTypes()
                .Where(t => t.Name.StartsWith("Edc", StringComparison.OrdinalIgnoreCase) ||
                            (t.Namespace?.Contains(".Edc", StringComparison.OrdinalIgnoreCase) == true))
                .Select(t => t.FullName)
                .ToList();

            edcTypes.Should().BeEmpty(
                $"core assembly {assembly.GetName().Name} must not contain DfE/EDC dialect types");
        }
    }

    [Fact]
    public void DraftPayloadMerger_Should_Merge_Arbitrary_Nested_NonEdc_Arrays_Using_Declarative_Rules()
    {
        // Arrange — completely unrelated procurement/inventory schema (zero EDC concepts)
        var chunk1 = """
            {
              "batchName": "Q1",
              "departments": [
                {
                  "deptCode": "ENG",
                  "lead": "Alice",
                  "assets": [
                    { "assetCode": "A-1", "status": "Active", "qty": 2 },
                    { "assetCode": "A-2", "status": "Active", "qty": 5 }
                  ]
                }
              ]
            }
            """;

        var chunk2 = """
            {
              "departments": [
                {
                  "deptCode": "ENG",
                  "assets": [
                    { "assetCode": "A-1", "qty": 10 },
                    { "assetCode": "A-3", "status": "New", "qty": 1 }
                  ]
                },
                {
                  "deptCode": "OPS",
                  "lead": "Bob",
                  "assets": []
                }
              ]
            }
            """;

        IReadOnlyList<KeyedArrayMergeRule> rules =
        [
            new("/departments", ["deptCode"]),
            new("/departments/*/assets", ["assetCode"])
        ];

        // Act
        var merged = DraftPayloadMerger.MergeJsonPayloads([chunk1, chunk2], rules).ShouldSucceed();
        var doc = JsonNode.Parse(merged)!.AsObject();

        // Assert
        doc["batchName"]!.GetValue<string>().Should().Be("Q1");
        var depts = doc["departments"]!.AsArray();
        depts.Should().HaveCount(2);

        var eng = depts.First(d => d!["deptCode"]!.GetValue<string>() == "ENG")!.AsObject();
        eng["lead"]!.GetValue<string>().Should().Be("Alice");
        var assets = eng["assets"]!.AsArray();
        assets.Should().HaveCount(3);
        assets.First(a => a!["assetCode"]!.GetValue<string>() == "A-1")!["qty"]!.GetValue<int>().Should().Be(10);
        assets.First(a => a!["assetCode"]!.GetValue<string>() == "A-1")!["status"]!.GetValue<string>().Should().Be("Active");
        assets.First(a => a!["assetCode"]!.GetValue<string>() == "A-2")!["qty"]!.GetValue<int>().Should().Be(5);
        assets.First(a => a!["assetCode"]!.GetValue<string>() == "A-3")!["status"]!.GetValue<string>().Should().Be("New");
    }

    [Fact]
    public void OdcsContractParser_Should_AutoInfer_KeyedArrayMergeRules_From_Standard_Odcs_PrimaryKey()
    {
        // Arrange — standard non-EDC ODCS contract using primaryKey: true and draftMergeStrategy: KeyedArray
        var yaml = """
            apiVersion: v3.2.0
            kind: DataContract
            id: grant-application
            name: Grant Application
            version: "1.0.0"
            customProperties:
              - property: draftMergeStrategy
                value: KeyedArray
            schema:
              - name: grant
                logicalType: object
                properties:
                  - name: applicationId
                    logicalType: string
                    required: true
                  - name: milestones
                    logicalType: array
                    items:
                      name: milestone
                      logicalType: object
                      properties:
                        - name: milestoneCode
                          logicalType: string
                          required: true
                          primaryKey: true
                        - name: title
                          logicalType: string
            """;

        var parser = new OdcsContractParser();

        // Act
        var parsed = parser.Parse(yaml).ShouldSucceed();

        // Assert
        parsed.MatchedDialectId.Should().BeNull("this is a standard non-EDC ODCS contract");
        parsed.DialectAttachments.Should().BeNull();
        parsed.ValidationPolicy.Should().NotBeNull();
        parsed.ValidationPolicy!.DraftMergeStrategy.Should().Be(DraftMergeStrategy.KeyedArray);
        parsed.ValidationPolicy.KeyedArrayMergeRules.Should().ContainSingle(r =>
            r.ArrayPath == "/milestones" && r.KeyFields.Count == 1 && r.KeyFields[0] == "milestoneCode");
    }

    [Fact]
    public void ServerEnvelopeNormaliser_Should_Stamp_And_AntiSpoof_NonEdc_Schema_Purely_From_Policy()
    {
        // Arrange — flat grant-application JSON Schema (zero dialect attachments)
        var grantSchemaJson = """
            {
              "type": "object",
              "additionalProperties": false,
              "properties": {
                "meta": {
                  "type": "object",
                  "properties": {
                    "id": { "type": "string" },
                    "createdAt": { "type": "string" },
                    "submittedAt": { "type": "string" },
                    "authorId": { "type": "string" }
                  }
                },
                "workflowState": { "type": "string" },
                "amount": { "type": "number" }
              }
            }
            """;

        var policy = new ServerEnvelopePolicy
        {
            OnlyStampSchemaDeclaredProperties = true,
            ForbiddenClientPaths = ["/internalScore"],
            FieldBindings =
            [
                new ServerFieldBinding("/meta/id", ServerBindingTokens.SessionSubmissionId, ServerFieldConflictMode.RejectMismatch, CaseInsensitiveComparison: true),
                new ServerFieldBinding("/meta/createdAt", ServerBindingTokens.SessionCreatedAtUtc, ServerFieldConflictMode.Overwrite),
                new ServerFieldBinding("/meta/submittedAt", ServerBindingTokens.ClockUtcNow, ServerFieldConflictMode.Overwrite, FinaliseOnly: true),
                new ServerFieldBinding("/meta/authorId", ServerBindingTokens.ActorId, ServerFieldConflictMode.Overwrite, RequireAuthenticatedActor: true),
                new ServerFieldBinding("/undeclaredHeader", ServerBindingTokens.SchemaName, ServerFieldConflictMode.Overwrite)
            ],
            StatusBinding = new ServerStatusBinding(
                TargetPointer: "/workflowState",
                DraftValue: "IN_PROGRESS",
                FinaliseValue: "SUBMITTED",
                ForbiddenClientValues: ["APPROVED", "SUBMITTED"])
        };

        var sessionId = Guid.CreateVersion7();
        var createdAt = new DateTimeOffset(2026, 6, 1, 8, 0, 0, TimeSpan.Zero);
        var now = new DateTimeOffset(2026, 6, 2, 12, 30, 0, TimeSpan.Zero);
        var session = new SubmissionSession
        {
            SubmissionId = sessionId,
            SchemaName = "grant-app",
            SchemaVersion = 1,
            CreatedAtUtc = createdAt
        };
        var resolved = new ResolvedSchemaBuilder().WithSchemaJson(grantSchemaJson).Build();
        resolved.DialectAttachments.Should().BeNull();

        var actor = Substitute.For<IActorContext>();
        actor.IsAuthenticated.Returns(true);
        actor.ActorId.Returns("applicant-99");

        // Act 1 — Valid finalise stamps declared paths, ignores /undeclaredHeader
        var stamped = ServerEnvelopeNormaliser.Normalise(
            """{"amount":5000}""",
            policy, session, resolved, actor, isFinalise: true, utcNow: now).ShouldSucceed();

        var doc = JsonNode.Parse(stamped)!.AsObject();
        doc["meta"]!["id"]!.GetValue<string>().Should().Be(sessionId.ToString("D"));
        doc["meta"]!["createdAt"]!.GetValue<string>().Should().Be("2026-06-01T08:00:00Z");
        doc["meta"]!["submittedAt"]!.GetValue<string>().Should().Be("2026-06-02T12:30:00Z");
        doc["meta"]!["authorId"]!.GetValue<string>().Should().Be("applicant-99");
        doc["workflowState"]!.GetValue<string>().Should().Be("SUBMITTED");
        doc.ContainsKey("undeclaredHeader").Should().BeFalse("undeclared top-level fields must never violate additionalProperties:false");

        // Act 2 — Spoofed status & forbidden client path rejected with 422
        var spoofed = ServerEnvelopeNormaliser.Normalise(
            """{"workflowState":"APPROVED","internalScore":100,"amount":5000}""",
            policy, session, resolved, actor, isFinalise: false, utcNow: now);
        spoofed.IsFailure.Should().BeTrue();
        spoofed.Error.ValidationErrors.Should().Contain(e => e.PropertyPath == "/workflowState");
        spoofed.Error.ValidationErrors.Should().Contain(e => e.PropertyPath == "/internalScore");
    }

    [Fact]
    public void IndirectIdentifierLookup_Should_Align_And_Extract_On_Arbitrary_NonEdc_Schema()
    {
        // Arrange — non-EDC schema where identifier lives inside /organizations[] matched by /primaryOrgId
        var schemaJson = """
            {
              "type": "object",
              "required": ["primaryOrgId", "organizations"],
              "properties": {
                "primaryOrgId": { "type": "string" },
                "organizations": {
                  "type": "array",
                  "items": {
                    "type": "object",
                    "required": ["orgId", "companyNumber"],
                    "properties": {
                      "orgId": { "type": "string" },
                      "companyNumber": { "type": "string" }
                    }
                  }
                }
              }
            }
            """;

        var idConfig = new SchemaIdentifierConfig
        {
            Type = "CompanyNo",
            IndirectLookup = new IndirectIdentifierLookup
            {
                ArrayPointer = "/organizations",
                MatchKeyProperty = "orgId",
                MatchValuePointer = "/primaryOrgId",
                ValueProperty = "companyNumber"
            }
        };

        var payload = """
            {
              "primaryOrgId": "org-2",
              "organizations": [
                { "orgId": "org-1", "companyNumber": "00001111" },
                { "orgId": "org-2", "companyNumber": "09876543" }
              ]
            }
            """;

        // Act
        var alignment = IdentifierSchemaValidator.ValidateAndAlign(schemaJson, idConfig, ["/urn"]);
        var resolved = new ResolvedSchemaBuilder()
            .WithSchemaJson(schemaJson)
            .ConfigureMetadata(m => m.WithIdentifierConfig(alignment.EffectiveConfig))
            .Build();
        var extraction = PayloadIdentifierExtractor.Evaluate(payload, resolved, new ValidationOptions());

        // Assert
        alignment.IsValid.Should().BeTrue();
        alignment.IsRequiredInSchema.Should().BeTrue();
        extraction.IsValid.Should().BeTrue();
        extraction.Identifier!.Value.Type.Should().Be("CompanyNo");
        extraction.Identifier.Value.Value.Should().Be("09876543");
    }

    [Fact]
    public async Task Generic_FileManifestBinding_Should_CrossVerify_NonEdc_Attachments_Against_AmbientFiles()
    {
        // Arrange — non-EDC schema with /attachments[] using attachmentId + sha256Hex
        var coordinator = TestValidationFactory.CreateQualityRuleCoordinator();
        var fileId = Guid.CreateVersion7().ToString("D");
        var sha = new string('c', 64);

        var payload = $$"""
            {
              "attachments": [
                { "attachmentId": "{{fileId}}", "sha256Hex": "{{sha}}" }
              ]
            }
            """;

        var filePolicy = new SchemaFilePolicy
        {
            Enabled = true,
            ManifestBinding = new FileManifestBinding
            {
                ArrayPointer = "/attachments",
                FileIdProperty = "attachmentId",
                Sha256Property = "sha256Hex"
            }
        };

        var matchingAmbient = new Dictionary<string, JsonNode?>
        {
            ["ambient"] = JsonNode.Parse($$"""
                {
                  "files": {
                    "byId": {
                      "{{fileId}}": { "fileId": "{{fileId}}", "status": "Ready", "sha256": "{{sha}}" }
                    }
                  }
                }
                """)
        };

        // Act 1 — Ready & matching checksum succeeds (zero dialect attachments!)
        var passRes = (await coordinator.ValidateAsync(
            payload, [],
            new BusinessRuleValidationOptions(
                AdditionalAmbientContext: matchingAmbient,
                FilePolicy: filePolicy,
                OperationKind: WorkflowOperationKind.SubmissionFinalise))).ShouldSucceed();

        // Act 2 — Missing file fails cleanly with generic FILE-MANIFEST-MISSING rule ID
        var failRes = (await coordinator.ValidateAsync(
            payload, [],
            new BusinessRuleValidationOptions(
                FilePolicy: filePolicy,
                OperationKind: WorkflowOperationKind.SubmissionFinalise))).ShouldSucceed();

        // Assert
        passRes.Errors.Should().BeEmpty();
        failRes.Errors.Should().ContainSingle(e =>
            e.PropertyPath == "/attachments/0/attachmentId" && e.RuleId == "FILE-MANIFEST-MISSING");
    }

    [Fact]
    public void DI_Should_Keep_Core_Clean_Without_Plugins_And_Discover_Plugins_When_Explicitly_Added()
    {
        // 1. Core AddApplication() alone has 0 dialects and only 14 generic std-core functions
        var bareServices = new ServiceCollection();
        bareServices.AddSingleton<ILoggerFactory>(NullLoggerFactory.Instance);
        bareServices.AddSingleton(typeof(ILogger<>), typeof(NullLogger<>));
        bareServices.AddApplication();

        using (var bareProvider = bareServices.BuildServiceProvider())
        {
            bareProvider.GetRequiredService<IContractDialectRegistry>().GetAll().Should().BeEmpty();
            bareProvider.GetRequiredService<IRuleFunctionRegistry>().GetCatalog().Should().HaveCount(14);
        }

        // 2. Adding EdcSurveyV1 + a custom third-party dialect registers both seamlessly
        var pluginServices = new ServiceCollection();
        pluginServices.AddSingleton<ILoggerFactory>(NullLoggerFactory.Instance);
        pluginServices.AddSingleton(typeof(ILogger<>), typeof(NullLogger<>));
        pluginServices.AddApplication();
        pluginServices.AddContractDialect<EdcSurveyEnvelopeV1Dialect>();
        pluginServices.AddSingleton<IContractDialect, SampleThirdPartyDialect>();

        using var pluginProvider = pluginServices.BuildServiceProvider();
        var registry = pluginProvider.GetRequiredService<IContractDialectRegistry>();
        var fnRegistry = pluginProvider.GetRequiredService<IRuleFunctionRegistry>();

        // Act
        var allDialects = registry.GetAll();
        var analyser = new ContractConsistencyAnalyser([], functionRegistry: fnRegistry, dialectRegistry: registry);
        var report = analyser.Analyse(new ContractConsistencyAnalysisRequest(
            RawSchemaJson: """{"type":"object","properties":{"thirdPartyMarker":{"type":"string"}}}""",
            Rules: []));

        // Assert
        allDialects.Should().Contain(d => d.DialectId == EdcSurveyEnvelopeV1Dialect.Id);
        allDialects.Should().Contain(d => d.DialectId == "sample-third-party-v1");
        fnRegistry.GetCatalog().Should().HaveCount(35);
        report.Warnings.Should().ContainSingle(w => w.RuleId == "THIRD-PARTY-CHECK");
    }

    private sealed class SampleThirdPartyDialect : ContractDialectBase, IDialectContractAnalyser
    {
        public override string DialectId => "sample-third-party-v1";

        public override string DisplayName => "Sample Third-Party Dialect";

        public override bool MatchesAnalysisRequest(ContractConsistencyAnalysisRequest request) =>
            request.RawSchemaJson?.Contains("thirdPartyMarker", StringComparison.Ordinal) == true;

        public void AnalyseContract(ContractDialectAnalysisContext context)
        {
            context.AddFinding(
                RuleSeverity.Warning,
                "/thirdPartyMarker",
                "Custom third-party dialect check executed cleanly via IContractDialect.",
                "THIRD-PARTY-CHECK",
                new Dictionary<string, object?> { ["check"] = "third_party_dialect_check" });
        }
    }
}
