using System.Text.Json.Nodes;
using AwesomeAssertions;
using EstateDataCollection.Application.Abstraction.Schemas;
using EstateDataCollection.Application.Models.Options;
using EstateDataCollection.Application.Models.Schemas;
using EstateDataCollection.Application.UseCases.Schemas.ScheduleSchema;
using EstateDataCollection.Application.UseCases.Schemas.SubmitSchema;
using EstateDataCollection.Application.UseCases.Schemas.VerifySchema;
using EstateDataCollection.Application.Validation.Schemas;
using EstateDataCollection.Application.Workflow.Engine.Models;
using EstateDataCollection.Common.Results;
using EstateDataCollection.Domain.Schema;
using EstateDataCollection.Infrastructure.Registry;
using EstateDataCollection.Tests.Common.Builders;
using EstateDataCollection.Tests.Common.Extensions;
using EstateDataCollection.Tests.Unit.TestHelpers;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NSubstitute;
using Xunit;

namespace EstateDataCollection.Tests.Unit.UseCases.Schemas;

public sealed class ContractPolicyPatchUseCaseTests
{
    private const string OdcsWithWorkflowAndServerEnvelope = """
        apiVersion: v3.2.0
        kind: DataContract
        id: school-survey
        name: school-survey
        version: "1.0.0"
        customProperties:
          - property: failOnMinimumSeverity
            value: Error
          - property: workflow.steps
            value:
              cross-submission-enrichment: true
          - property: serverEnvelope
            value:
              onlyStampSchemaDeclaredProperties: true
              forbiddenClientPaths:
                - /validationResults
        schema:
          - name: submission
            logicalType: object
            properties:
              - name: urn
                logicalType: string
                required: true
        """;

    [Fact]
    public void SchemaValidationPolicyPatch_ApplyTo_Should_Override_Only_Targeted_Sections_And_Preserve_Untouched_Odcs_Sections()
    {
        var basePolicy = new SchemaValidationPolicy
        {
            FailOnMinimumSeverity = RuleSeverity.Error,
            CrossSubmissionDraftPolicy = CrossSubmissionDraftPolicy.WarnOnDraftReferences,
            DraftMergeStrategy = DraftMergeStrategy.KeyedArray,
            KeyedArrayMergeRules = [new KeyedArrayMergeRule("/entities", ["entityId"])],
            Steps = new Dictionary<string, WorkflowStepPolicy>(StringComparer.OrdinalIgnoreCase)
            {
                [WorkflowStepIds.CrossSubmissionEnrichment] = new(true)
            },
            ServerEnvelope = new ServerEnvelopePolicy
            {
                ForbiddenClientPaths = ["/validationResults"]
            },
            DialectOptions = new Dictionary<string, JsonNode?>(StringComparer.OrdinalIgnoreCase)
            {
                ["allowEmptyCatalogueTagWarnings"] = JsonValue.Create(true)
            }
        }.Normalise();

        var patch = new SchemaValidationPolicyPatch
        {
            HasCoreOverride = true,
            FailOnMinimumSeverity = RuleSeverity.Warning,
            CrossSubmissionDraftPolicy = CrossSubmissionDraftPolicy.BlockFinaliseOnDraftReferences,
            NumericToleranceOverride = 0.005m
        };

        var merged = patch.ApplyTo(basePolicy)!;

        // Overridden core fields updated
        merged.FailOnMinimumSeverity.Should().Be(RuleSeverity.Warning);
        merged.CrossSubmissionDraftPolicy.Should().Be(CrossSubmissionDraftPolicy.BlockFinaliseOnDraftReferences);
        merged.NumericToleranceOverride.Should().Be(0.005m);

        // Untouched ODCS sections preserved verbatim
        merged.DraftMergeStrategy.Should().Be(DraftMergeStrategy.KeyedArray);
        merged.KeyedArrayMergeRules.Should().ContainSingle(r => r.ArrayPath == "/entities");
        merged.Steps.Should().ContainKey(WorkflowStepIds.CrossSubmissionEnrichment);
        merged.ServerEnvelope!.ForbiddenClientPaths.Should().Contain("/validationResults");
        merged.TryGetDialectOptionBool("allowEmptyCatalogueTagWarnings", out var flag).Should().BeTrue();
        flag.Should().BeTrue();
    }

    [Fact]
    public async Task VerifySchemaUseCase_With_Odcs_And_Partial_Patch_Should_Merge_Onto_Parsed_Odcs_Policy()
    {
        SchemaValidationPolicy? capturedPolicy = null;
        var verifier = Substitute.For<ISchemaVerificationService>();
        verifier.VerifyCandidateSchemaAsync(
                Arg.Any<string?>(),
                Arg.Any<string?>(),
                Arg.Any<IReadOnlyList<string>>(),
                Arg.Any<IReadOnlyList<string>>(),
                Arg.Any<SchemaIdentifierConfig?>(),
                Arg.Any<CancellationToken>(),
                Arg.Do<SchemaValidationPolicy?>(p => capturedPolicy = p),
                Arg.Any<IReadOnlyDictionary<string, JsonNode?>?>(),
                Arg.Any<ContractGroupProfile?>())
            .Returns(Result<SchemaVerificationResult>.Success(new SchemaVerificationResult([], [])));

        var useCase = new VerifySchemaUseCase(
            verifier,
            new OdcsContractParser(),
            TestValidationFactory.DefaultContractGroupOptions,
            TestInstrumentation.VerifySchemaUseCase);

        var request = new VerifySchemaRequest(
            SchemaJson: null,
            SampleValidFixtures: [],
            SampleInvalidFixtures: [],
            OdcsYaml: OdcsWithWorkflowAndServerEnvelope)
        {
            ValidationPolicyPatch = new SchemaValidationPolicyPatch
            {
                HasCoreOverride = true,
                FailOnMinimumSeverity = RuleSeverity.Warning,
                CrossSubmissionDraftPolicy = CrossSubmissionDraftPolicy.BlockFinaliseOnDraftReferences
            }
        };

        var result = (await useCase.ExecuteAsync(request)).ShouldSucceed();

        result.IsSuccessful.Should().BeTrue();
        capturedPolicy.Should().NotBeNull();
        capturedPolicy!.FailOnMinimumSeverity.Should().Be(RuleSeverity.Warning);
        capturedPolicy.CrossSubmissionDraftPolicy.Should().Be(CrossSubmissionDraftPolicy.BlockFinaliseOnDraftReferences);
        capturedPolicy.Steps.Should().ContainKey(WorkflowStepIds.CrossSubmissionEnrichment);
        capturedPolicy.ServerEnvelope!.ForbiddenClientPaths.Should().Contain("/validationResults");
    }

    [Fact]
    public async Task SubmitSchemaUseCase_With_Odcs_And_Partial_Patch_Should_Persist_Merged_ValidationPolicy()
    {
        SchemaMetadata? savedMeta = null;
        var registry = Substitute.For<ISchemaRegistry>();
        registry.ExistsAsync("school-survey", 1, Arg.Any<CancellationToken>()).Returns(Result<bool>.Success(false));
        registry.ListSchemasAsync("school-survey", Arg.Any<CancellationToken>()).Returns(Result<IReadOnlyList<SchemaMetadata>>.Success([]));
        registry.SaveSchemaAsync(
                Arg.Do<SchemaMetadata>(m => savedMeta = m),
                Arg.Any<string?>(),
                Arg.Any<string?>(),
                Arg.Any<CancellationToken>())
            .Returns(Result.Success());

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
                Arg.Any<ContractGroupProfile?>())
            .Returns(Result<SchemaVerificationResult>.Success(new SchemaVerificationResult([], [])));

        var useCase = new SubmitSchemaUseCase(
            registry,
            verifier,
            new OdcsContractParser(),
            new SchemaUpdatePolicyEvaluator(),
            TestValidationFactory.DefaultContractGroupOptions,
            TestInstrumentation.SubmitSchemaUseCase);

        var request = new SubmitSchemaRequest(
            SchemaName: "school-survey",
            Version: 1,
            SchemaJson: string.Empty,
            OdcsYaml: OdcsWithWorkflowAndServerEnvelope)
        {
            ValidationPolicyPatch = new SchemaValidationPolicyPatch
            {
                HasDraftMergeOverride = true,
                DraftMergeStrategy = DraftMergeStrategy.KeyedArray,
                KeyedArrayMergeRules = [new KeyedArrayMergeRule("/items", ["id"])]
            }
        };

        var result = (await useCase.ExecuteAsync(request)).ShouldSucceed();

        savedMeta.Should().NotBeNull();
        result.ValidationPolicy.Should().NotBeNull();
        result.ValidationPolicy!.DraftMergeStrategy.Should().Be(DraftMergeStrategy.KeyedArray);
        result.ValidationPolicy.KeyedArrayMergeRules.Should().ContainSingle(r => r.ArrayPath == "/items");
        result.ValidationPolicy.Steps.Should().ContainKey(WorkflowStepIds.CrossSubmissionEnrichment);
        result.ValidationPolicy.ServerEnvelope!.ForbiddenClientPaths.Should().Contain("/validationResults");
    }

    [Fact]
    public async Task ScheduleSchemaUseCase_Should_Apply_Patch_Clear_And_Enforce_Workflow_Governance()
    {
        var existingPolicy = new SchemaValidationPolicy
        {
            FailOnMinimumSeverity = RuleSeverity.Warning,
            Steps = new Dictionary<string, WorkflowStepPolicy>(StringComparer.OrdinalIgnoreCase)
            {
                [WorkflowStepIds.CrossSubmissionEnrichment] = new(true)
            }
        };

        var resolved = new ResolvedSchemaBuilder()
            .ConfigureMetadata(m => m
                .WithName("school-survey")
                .WithVersion(1)
                .WithValidationPolicy(existingPolicy)
                .WithEffectiveFrom(DateTimeOffset.UtcNow.AddDays(-1)))
            .Build();

        var registry = Substitute.For<ISchemaRegistry>();
        registry.GetExplicitSchemaAsync("school-survey", 1, Arg.Any<CancellationToken>())
            .Returns(Result<ResolvedSchema>.Success(resolved));
        registry.UpdateSchemaMetadataAsync(Arg.Any<SchemaMetadata>(), Arg.Any<CancellationToken>())
            .Returns(Result.Success());

        var useCase = new ScheduleSchemaUseCase(
            registry,
            new SchemaUpdatePolicyEvaluator(),
            TestValidationFactory.DefaultValidationOptions,
            TestValidationFactory.DefaultContractGroupOptions,
            new ScheduleSchemaUseCaseInstrumentation(NullLogger<ScheduleSchemaUseCase>.Instance),
            TestValidationFactory.CreateContractConsistencyAnalyser(),
            Options.Create(new FileManagementOptions()));

        // 1. Partial patch adds DraftMergeStrategy while preserving existing FailOnMinimumSeverity and Steps
        var patched = (await useCase.ExecuteAsync(new ScheduleSchemaRequest("school-survey", 1)
        {
            ValidationPolicyPatch = new SchemaValidationPolicyPatch
            {
                HasDraftMergeOverride = true,
                DraftMergeStrategy = DraftMergeStrategy.KeyedArray,
                KeyedArrayMergeRules = [new KeyedArrayMergeRule("/entities", ["entityId"])]
            }
        })).ShouldSucceed();

        patched.ValidationPolicy.Should().NotBeNull();
        patched.ValidationPolicy!.FailOnMinimumSeverity.Should().Be(RuleSeverity.Warning);
        patched.ValidationPolicy.Steps.Should().ContainKey(WorkflowStepIds.CrossSubmissionEnrichment);
        patched.ValidationPolicy.DraftMergeStrategy.Should().Be(DraftMergeStrategy.KeyedArray);

        // 2. Attempting to disable a SecurityInvariant workflow step is blocked by governance analyser
        var blocked = await useCase.ExecuteAsync(new ScheduleSchemaRequest("school-survey", 1)
        {
            ValidationPolicyPatch = new SchemaValidationPolicyPatch
            {
                HasWorkflowStepsOverride = true,
                Steps = new Dictionary<string, WorkflowStepPolicy>(StringComparer.OrdinalIgnoreCase)
                {
                    [WorkflowStepIds.FileAwaitExternalScan] = new(false)
                }
            }
        });

        blocked.IsFailure.Should().BeTrue();
        blocked.Error.ValidationErrors.Should().Contain(e => e.RuleId == "GOVERNANCE-STEP-DISABLE");

        // 3. ClearValidationPolicy resets metadata.ValidationPolicy to null
        var cleared = (await useCase.ExecuteAsync(new ScheduleSchemaRequest("school-survey", 1)
        {
            ClearValidationPolicy = true
        })).ShouldSucceed();

        cleared.ValidationPolicy.Should().BeNull();
    }

    [Fact]
    public void SchemaMetadata_Clone_Should_DeepClone_All_ValidationPolicy_Sections()
    {
        var original = SchemaMetadata.CreateDraft(
            "clone-test",
            1,
            """{"type":"object"}""",
            validationPolicy: new SchemaValidationPolicy
            {
                DraftMergeStrategy = DraftMergeStrategy.KeyedArray,
                KeyedArrayMergeRules = [new KeyedArrayMergeRule("/entities", ["entityId"])],
                ServerEnvelope = new ServerEnvelopePolicy
                {
                    ForbiddenClientPaths = ["/validationResults"],
                    StatusBinding = new ServerStatusBinding("/status", "DRAFT", "VALIDATED", ["VALIDATED"]),
                    FieldBindings = [new ServerFieldBinding("/submissionId", ServerBindingTokens.SessionSubmissionId)]
                },
                DialectOptions = new Dictionary<string, JsonNode?>(StringComparer.OrdinalIgnoreCase)
                {
                    ["nested"] = new JsonObject { ["enabled"] = true }
                }
            });

        var clone = original.Clone();

        clone.ValidationPolicy.Should().NotBeNull();
        clone.ValidationPolicy!.KeyedArrayMergeRules.Should().NotBeSameAs(original.ValidationPolicy!.KeyedArrayMergeRules);
        clone.ValidationPolicy.ServerEnvelope.Should().NotBeSameAs(original.ValidationPolicy.ServerEnvelope);
        clone.ValidationPolicy.DialectOptions.Should().NotBeSameAs(original.ValidationPolicy.DialectOptions);

        // Mutating nested JsonNode in clone does not affect original
        clone.ValidationPolicy.DialectOptions!["nested"]!.AsObject()["enabled"] = false;
        original.ValidationPolicy.DialectOptions!["nested"]!.AsObject()["enabled"]!.GetValue<bool>().Should().BeTrue();
    }
}
