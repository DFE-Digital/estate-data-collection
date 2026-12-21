using System.Text.Json.Nodes;
using AwesomeAssertions;
using EstateDataCollection.Application.Abstraction.Submissions;
using EstateDataCollection.Application.Execution;
using EstateDataCollection.Application.Models.Schemas;
using EstateDataCollection.Application.Models.Submissions;
using EstateDataCollection.Application.Validation;
using EstateDataCollection.Application.Validation.Rules;
using EstateDataCollection.Application.Workflow.Engine;
using EstateDataCollection.Application.Workflow.Engine.Models;
using EstateDataCollection.Application.Workflow.Engine.Runners;
using EstateDataCollection.Application.Workflow.Pipelines;
using EstateDataCollection.Application.Workflow.Pipelines.Models;
using EstateDataCollection.Common.Results;
using EstateDataCollection.Domain.Schema;
using EstateDataCollection.Domain.Submission;
using EstateDataCollection.Tests.Common.Builders;
using EstateDataCollection.Tests.Common.Extensions;
using EstateDataCollection.Tests.Unit.TestHelpers;
using NSubstitute;
using Xunit;

namespace EstateDataCollection.Tests.Unit.Workflow;

public sealed class CrossSubmissionEnrichmentTests
{
    private const string SchemaJson = """
    {
      "$schema": "https://json-schema.org/draft/2020-12/schema",
      "type": "object",
      "required": ["establishment", "siteId"],
      "properties": {
        "establishment": {
          "type": "object",
          "required": ["laestab"],
          "properties": { "laestab": { "type": "string" } }
        },
        "siteId": { "type": "string" }
      }
    }
    """;

    private const string ValidPayload = """{"establishment":{"laestab":"201-3614"},"siteId":"SITE-1"}""";

    private static (PayloadValidationService Service, Guid CurrentSubId, Guid DraftSiblingId) CreateHarness()
    {
        var currentSubId = Guid.NewGuid();
        var draftSiblingId = Guid.NewGuid();
        var finalisedSiblingId = Guid.NewGuid();

        var indexRepo = Substitute.For<IIdentifierIndexRepository>();
        var draftSibling = new IdentifierIndexEntry(
            draftSiblingId, "site-baseline", 1, SubmissionLifecycleState.Draft, DateTimeOffset.UtcNow.AddMinutes(-2), $"{draftSiblingId}/draft.json");
        var finalisedSibling = new IdentifierIndexEntry(
            finalisedSiblingId, "block-baseline", 1, SubmissionLifecycleState.Finalised, DateTimeOffset.UtcNow.AddMinutes(-10),
            ProcessedBundlePrefix: $"laestab=201-3614/schema=block-baseline/v=1/{finalisedSiblingId}/");
        var selfEntry = new IdentifierIndexEntry(
            currentSubId, "elemental-survey", 1, SubmissionLifecycleState.Draft, DateTimeOffset.UtcNow);

        indexRepo.GetEntriesAsync("LAEstab", "201-3614", Arg.Any<CancellationToken>())
            .Returns(Result<IReadOnlyList<IdentifierIndexEntry>>.Success([selfEntry, draftSibling, finalisedSibling]));
        indexRepo.ReadSiblingPayloadAsync(draftSibling, Arg.Any<CancellationToken>())
            .Returns(Result<string?>.Success("""{"sites":[{"id":"SITE-1","blocks":[{"id":"BLK-A"}]}]}"""));
        indexRepo.ReadSiblingPayloadAsync(finalisedSibling, Arg.Any<CancellationToken>())
            .Returns(Result<string?>.Success("""{"blocks":[{"id":"BLK-B"}]}"""));

        var runner = TestValidationFactory.CreateWorkflowRunner(
            TestValidationFactory.CreateJsonSchemaValidator(),
            TestValidationFactory.CreateQualityRuleCoordinator(),
            identifierIndexRepository: indexRepo);
        var service = TestValidationFactory.CreatePayloadValidationService(workflowRunner: runner);

        return (service, currentSubId, draftSiblingId);
    }

    private static ResolvedSchema BuildSchemaWithPolicy(SchemaValidationPolicy policy)
    {
        IReadOnlyList<BusinessRule> rules =
        [
            new()
            {
                Id = "CROSS-SITE-EXISTS",
                Engine = "cel",
                Path = "",
                Severity = RuleSeverity.Error,
                Description = "Site must exist in cross-submission baseline",
                Implementation = JsonValue.Create("this.siteId in ambient.cross_submission.known_site_ids")
            }
        ];

        var steps = new Dictionary<string, WorkflowStepPolicy>(policy.Steps, StringComparer.OrdinalIgnoreCase);
        if (!steps.ContainsKey(WorkflowStepIds.CrossSubmissionEnrichment))
        {
            steps[WorkflowStepIds.CrossSubmissionEnrichment] = new WorkflowStepPolicy(enabled: true);
        }

        var effectivePolicy = policy with { Steps = steps };

        return new ResolvedSchemaBuilder()
            .WithSchemaJson(SchemaJson)
            .WithRules(rules)
            .ConfigureMetadata(m => m
                .WithIdentifierConfig(new SchemaIdentifierConfig { Type = "LAEstab", JsonPointer = "/establishment/laestab", Required = true })
                .WithValidationPolicy(effectivePolicy))
            .Build();
    }

    [Fact]
    public async Task DraftOperation_Should_Allow_DraftSiblings_And_Exclude_Self()
    {
        // Arrange
        var (service, currentSubId, _) = CreateHarness();
        var schema = BuildSchemaWithPolicy(new SchemaValidationPolicy
        {
            CrossSubmissionDraftPolicy = CrossSubmissionDraftPolicy.BlockFinaliseOnDraftReferences
        });
        using var scope = ExecutionScope.Start("DraftCheck", currentSubId);

        // Act
        var report = (await service.ValidatePayloadWithTraceAsync(
            ValidPayload,
            schema,
            WorkflowOperationKind.SubmissionDraft)).ShouldSucceed();

        // Assert
        report.Errors.Should().BeEmpty();
        var crossTrace = report.EngineTraces!.Single(t => t.Descriptor.EngineId == WorkflowStepIds.CrossSubmissionEnrichment);
        crossTrace.Outcome.Key.Should().Be(SubmissionProcessOutcome.Succeeded);
        crossTrace.ItemsEvaluated.Should().Be(2);
    }

    [Fact]
    public async Task FinaliseOperation_Under_BlockPolicy_Should_Block_DraftReferences()
    {
        // Arrange
        var (service, currentSubId, draftSiblingId) = CreateHarness();
        var schema = BuildSchemaWithPolicy(new SchemaValidationPolicy
        {
            CrossSubmissionDraftPolicy = CrossSubmissionDraftPolicy.BlockFinaliseOnDraftReferences
        });
        using var scope = ExecutionScope.Start("FinaliseCheck", currentSubId);

        // Act
        var report = (await service.ValidatePayloadWithTraceAsync(
            ValidPayload,
            schema,
            WorkflowOperationKind.SubmissionFinalise)).ShouldSucceed();

        // Assert
        report.Errors.Should().ContainSingle(e =>
            e.RuleId == "CrossSubmission.DraftReferenceBlocked" &&
            e.Severity == RuleSeverity.Error &&
            e.Message.Contains(draftSiblingId.ToString()));
    }

    [Fact]
    public async Task FinaliseOperation_Under_WarnPolicy_And_ErrorGate_Should_Emit_NonBlocking_Warning()
    {
        // Arrange
        var (service, currentSubId, _) = CreateHarness();
        var schema = BuildSchemaWithPolicy(new SchemaValidationPolicy
        {
            CrossSubmissionDraftPolicy = CrossSubmissionDraftPolicy.WarnOnDraftReferences,
            FailOnMinimumSeverity = RuleSeverity.Error
        });
        using var scope = ExecutionScope.Start("WarnCheck", currentSubId);

        // Act
        var report = (await service.ValidatePayloadWithTraceAsync(
            ValidPayload,
            schema,
            WorkflowOperationKind.SubmissionFinalise)).ShouldSucceed();

        // Assert
        report.Errors.Should().BeEmpty();
        report.EffectiveIssues[RuleSeverity.Warning].Should().ContainSingle(e =>
            e.RuleId == "CrossSubmission.DraftReferenceWarning");
    }

    [Fact]
    public async Task FinaliseOperation_Under_WarnPolicy_And_WarningGate_Should_Block_Finalisation()
    {
        // Arrange
        var (service, currentSubId, _) = CreateHarness();
        var schema = BuildSchemaWithPolicy(new SchemaValidationPolicy
        {
            CrossSubmissionDraftPolicy = CrossSubmissionDraftPolicy.WarnOnDraftReferences,
            FailOnMinimumSeverity = RuleSeverity.Warning
        });
        using var scope = ExecutionScope.Start("StrictWarnCheck", currentSubId);

        // Act
        var report = (await service.ValidatePayloadWithTraceAsync(
            ValidPayload,
            schema,
            WorkflowOperationKind.SubmissionFinalise)).ShouldSucceed();

        // Assert
        report.Errors.Should().ContainSingle(e => e.RuleId == "CrossSubmission.DraftReferenceWarning");
    }

    [Fact]
    public async Task FinaliseOperation_Under_AllowPolicy_Should_Emit_No_DraftReference_Issues()
    {
        // Arrange
        var (service, currentSubId, _) = CreateHarness();
        var schema = BuildSchemaWithPolicy(new SchemaValidationPolicy
        {
            CrossSubmissionDraftPolicy = CrossSubmissionDraftPolicy.AllowDraftReferences
        });
        using var scope = ExecutionScope.Start("AllowCheck", currentSubId);

        // Act
        var report = (await service.ValidatePayloadWithTraceAsync(
            ValidPayload,
            schema,
            WorkflowOperationKind.SubmissionFinalise)).ShouldSucceed();

        // Assert
        report.Errors.Should().BeEmpty();
        report.EffectiveIssues.Values.SelectMany(x => x).Should().BeEmpty();
    }

    [Fact]
    public async Task StatusOperation_Under_BlockPolicy_Should_Report_Blocking_Issue_With_Soft_ErrorPolicy()
    {
        // Arrange
        var (service, currentSubId, _) = CreateHarness();
        var schema = BuildSchemaWithPolicy(new SchemaValidationPolicy
        {
            CrossSubmissionDraftPolicy = CrossSubmissionDraftPolicy.BlockFinaliseOnDraftReferences
        });
        using var scope = ExecutionScope.Start("StatusBlockCheck", currentSubId);

        // Act
        var report = (await service.ValidatePayloadWithTraceAsync(
            ValidPayload,
            schema,
            WorkflowOperationKind.SubmissionStatus)).ShouldSucceed();

        // Assert
        report.ErrorPolicy.Should().Be(WorkflowErrorPolicy.Soft);
        report.HasBlockingErrors.Should().BeTrue();
        report.ShouldReject.Should().BeFalse();
        report.Errors.Should().ContainSingle(e => e.RuleId == "CrossSubmission.DraftReferenceBlocked");
        scope.PipelineName.Should().Be(PipelineNames.SubmissionStatus);
    }
}
