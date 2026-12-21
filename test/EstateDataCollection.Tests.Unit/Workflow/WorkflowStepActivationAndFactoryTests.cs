using System.Text.Json.Nodes;
using AwesomeAssertions;
using EstateDataCollection.Application.Abstraction.Submissions;
using EstateDataCollection.Application.Abstraction.Validation;
using EstateDataCollection.Application.Models.Options;
using EstateDataCollection.Application.Models.Validation;
using EstateDataCollection.Application.Validation.Rules;
using EstateDataCollection.Application.Workflow.ContextItems;
using EstateDataCollection.Application.Workflow.Dispatch;
using EstateDataCollection.Application.Workflow.Dispatch.Models;
using EstateDataCollection.Application.Workflow.Engine;
using EstateDataCollection.Application.Workflow.Engine.Contexts;
using EstateDataCollection.Application.Workflow.Engine.Interfaces;
using EstateDataCollection.Application.Workflow.Engine.Models;
using EstateDataCollection.Application.Workflow.Engine.Resolvers;
using EstateDataCollection.Application.Workflow.Engine.Runners;
using EstateDataCollection.Application.Workflow.Pipelines;
using EstateDataCollection.Application.Workflow.Pipelines.Models;
using EstateDataCollection.Application.Workflow.Steps;
using EstateDataCollection.Common.Results;
using EstateDataCollection.Domain.Schema;
using EstateDataCollection.Domain.Submission;
using EstateDataCollection.Infrastructure.Registry;
using EstateDataCollection.Tests.Common.Builders;
using EstateDataCollection.Tests.Common.Extensions;
using EstateDataCollection.Tests.Unit.TestHelpers;
using NSubstitute;
using Xunit;

namespace EstateDataCollection.Tests.Unit.Workflow;

public sealed class WorkflowStepActivationAndFactoryTests
{
    private const string SimpleSchemaJson = """
    {
      "$schema": "https://json-schema.org/draft/2020-12/schema",
      "type": "object",
      "required": ["urn"],
      "properties": {
        "urn": { "type": "integer" }
      }
    }
    """;

    [Fact]
    public async Task OptionalEnrichmentSteps_DefaultOff_Should_Make_Zero_External_Calls_And_Emit_No_Enrichment_Traces()
    {
        // Arrange
        var indexRepo = Substitute.For<IIdentifierIndexRepository>();
        var refProvider = Substitute.For<IReferenceDataProvider>();

        var runner = TestValidationFactory.CreateWorkflowRunner(
            TestValidationFactory.CreateJsonSchemaValidator(),
            TestValidationFactory.CreateQualityRuleCoordinator(),
            identifierIndexRepository: indexRepo,
            referenceDataProvider: refProvider);
        var dispatcher = TestValidationFactory.CreatePipelineDispatcher(runner);
        var service = TestValidationFactory.CreatePayloadValidationService(pipelineDispatcher: dispatcher);

        var schema = new ResolvedSchemaBuilder()
            .WithSchemaJson(SimpleSchemaJson)
            .ConfigureMetadata(m => m.WithUrnPointer("/urn", required: true))
            .Build();

        // Act
        var report = (await service.ValidatePayloadWithTraceAsync(
            """{"urn":104521}""",
            schema,
            WorkflowOperationKind.SubmissionFinalise)).ShouldSucceed();

        // Assert
        report.Errors.Should().BeEmpty();
        report.EngineTraces!.Select(t => t.Descriptor.EngineId).Should().NotContain(CrossSubmissionEnrichmentWorkflowStep.Address);
        report.EngineTraces!.Select(t => t.Descriptor.EngineId).Should().NotContain(ReferenceDataEnrichmentWorkflowStep.Address);
        await indexRepo.DidNotReceive().GetEntriesAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<CancellationToken>());
        await refProvider.DidNotReceive().GetReferenceDatasetsAsync(Arg.Any<SchemaMetadata>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public void ActivationResolver_Should_Respect_StepDefault_InstanceDefault_And_SchemaOverride_Precedence()
    {
        var instanceOptions = new ValidationOptions
        {
            WorkflowStepDefaults = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase)
            {
                [CrossSubmissionEnrichmentWorkflowStep.Address] = true
            }
        };

        var schemaDisabling = new SchemaValidationPolicy
        {
            Steps = new Dictionary<string, WorkflowStepPolicy>(StringComparer.OrdinalIgnoreCase)
            {
                [CrossSubmissionEnrichmentWorkflowStep.Address] = new(enabled: false)
            }
        };

        var schemaEnabling = new SchemaValidationPolicy
        {
            Steps = new Dictionary<string, WorkflowStepPolicy>(StringComparer.OrdinalIgnoreCase)
            {
                [ReferenceDataEnrichmentWorkflowStep.Address] = new(enabled: true)
            }
        };

        // 1. Code default only (false)
        WorkflowStepActivationResolver.IsStepEnabled(
            CrossSubmissionEnrichmentWorkflowStep.Address,
            defaultEnabled: false,
            policy: null,
            options: null).Should().BeFalse();

        // 2. Instance default turns step on
        WorkflowStepActivationResolver.IsStepEnabled(
            CrossSubmissionEnrichmentWorkflowStep.Address,
            defaultEnabled: false,
            policy: SchemaValidationPolicy.Default,
            options: instanceOptions).Should().BeTrue();

        // 3. Schema policy overrides instance default back off
        WorkflowStepActivationResolver.IsStepEnabled(
            CrossSubmissionEnrichmentWorkflowStep.Address,
            defaultEnabled: false,
            policy: schemaDisabling,
            options: instanceOptions).Should().BeFalse();

        // 4. Schema policy turns step on when instance default is absent
        WorkflowStepActivationResolver.IsStepEnabled(
            ReferenceDataEnrichmentWorkflowStep.Address,
            defaultEnabled: false,
            policy: schemaEnabling,
            options: instanceOptions).Should().BeTrue();
    }

    [Fact]
    public async Task InstanceWorkflowStepDefaults_Should_Enable_Optional_Step_When_Schema_Omits_Workflow_Steps()
    {
        // Arrange
        var refProvider = Substitute.For<IReferenceDataProvider>();
        refProvider.GetReferenceDatasetsAsync(Arg.Any<SchemaMetadata>(), Arg.Any<CancellationToken>())
            .Returns(Result<IReadOnlyDictionary<string, JsonNode?>>.Success(
                new Dictionary<string, JsonNode?> { ["codes"] = JsonNode.Parse("""["A","B"]""") }));

        var options = new ValidationOptions
        {
            WorkflowStepDefaults = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase)
            {
                [ReferenceDataEnrichmentWorkflowStep.Address] = true
            }
        };

        var runner = TestValidationFactory.CreateWorkflowRunner(
            TestValidationFactory.CreateJsonSchemaValidator(),
            TestValidationFactory.CreateQualityRuleCoordinator(),
            referenceDataProvider: refProvider);
        var service = TestValidationFactory.CreatePayloadValidationService(
            options: options,
            pipelineDispatcher: TestValidationFactory.CreatePipelineDispatcher(runner));

        var schema = new ResolvedSchemaBuilder()
            .WithSchemaJson(SimpleSchemaJson)
            .ConfigureMetadata(m => m.WithUrnPointer("/urn", required: true))
            .Build();

        // Act
        var report = (await service.ValidatePayloadWithTraceAsync(
            """{"urn":104521}""",
            schema,
            WorkflowOperationKind.SubmissionFinalise)).ShouldSucceed();

        // Assert
        await refProvider.Received(1).GetReferenceDatasetsAsync(Arg.Any<SchemaMetadata>(), Arg.Any<CancellationToken>());
        var refTrace = report.EngineTraces!.Single(t => t.Descriptor.EngineId == ReferenceDataEnrichmentWorkflowStep.Address);
        refTrace.Outcome.Key.Should().Be(SubmissionProcessOutcome.Succeeded);
        refTrace.RuntimeAddress.Should().Be("submission-finalise.reference-data-enrichment");
    }

    [Fact]
    public async Task WorkflowStepPolicy_Operations_Should_Restrict_Step_To_Configured_Operations()
    {
        // Arrange
        var refProvider = Substitute.For<IReferenceDataProvider>();
        refProvider.GetReferenceDatasetsAsync(Arg.Any<SchemaMetadata>(), Arg.Any<CancellationToken>())
            .Returns(Result<IReadOnlyDictionary<string, JsonNode?>>.Success(
                new Dictionary<string, JsonNode?> { ["codes"] = JsonNode.Parse("""["A"]""") }));

        var runner = TestValidationFactory.CreateWorkflowRunner(
            TestValidationFactory.CreateJsonSchemaValidator(),
            TestValidationFactory.CreateQualityRuleCoordinator(),
            referenceDataProvider: refProvider);
        var service = TestValidationFactory.CreatePayloadValidationService(
            pipelineDispatcher: TestValidationFactory.CreatePipelineDispatcher(runner));

        var schema = new ResolvedSchemaBuilder()
            .WithSchemaJson(SimpleSchemaJson)
            .ConfigureMetadata(m => m
                .WithUrnPointer("/urn", required: true)
                .WithValidationPolicy(new SchemaValidationPolicy
                {
                    Steps = new Dictionary<string, WorkflowStepPolicy>(StringComparer.OrdinalIgnoreCase)
                    {
                        [ReferenceDataEnrichmentWorkflowStep.Address] = new(
                            enabled: true,
                            operations: [nameof(WorkflowOperationKind.SubmissionFinalise)])
                    }
                }))
            .Build();

        // Act
        var draftReport = (await service.ValidatePayloadWithTraceAsync(
            """{"urn":104521}""",
            schema,
            WorkflowOperationKind.SubmissionDraft)).ShouldSucceed();

        var finaliseReport = (await service.ValidatePayloadWithTraceAsync(
            """{"urn":104521}""",
            schema,
            WorkflowOperationKind.SubmissionFinalise)).ShouldSucceed();

        // Assert
        draftReport.EngineTraces!.Should().NotContain(t => t.Descriptor.EngineId == ReferenceDataEnrichmentWorkflowStep.Address);
        finaliseReport.EngineTraces!.Should().ContainSingle(t =>
            t.Descriptor.EngineId == ReferenceDataEnrichmentWorkflowStep.Address &&
            t.Outcome.Key == SubmissionProcessOutcome.Succeeded);
        await refProvider.Received(1).GetReferenceDatasetsAsync(Arg.Any<SchemaMetadata>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task WorkflowStepBase_CanRun_Override_Returning_False_Should_Veto_Execution_And_Keep_Downstream_Steps_Running()
    {
        // Arrange
        var vetoStep = new VetoStep("veto-step");
        var trailingStep = new CountingStep("trailing-step", defaultEnabled: true);
        var customDef = new WorkflowDefinition(
            Name: "VetoPipeline",
            Mode: WorkflowExecutionMode.Direct,
            Triggers: [],
            Steps:
            [
                new WorkflowStepBinding(JsonSchemaWorkflowStep.Address),
                new WorkflowStepBinding("veto-step"),
                new WorkflowStepBinding("trailing-step", RunCondition: WorkflowStepCondition.PreviousStepSucceeded)
            ],
            OperationKind: WorkflowOperationKind.SubmissionFinalise);

        var registry = TestValidationFactory.CreatePipelineRegistry([customDef], includeBuiltIns: false);
        var runner = new WorkflowRunner(
            [
                new JsonSchemaWorkflowStep(TestValidationFactory.CreateJsonSchemaValidator()),
                vetoStep,
                trailingStep
            ],
            registry,
            TestInstrumentation.ProcessExecution);

        var dispatcher = TestValidationFactory.CreatePipelineDispatcher(runner, registry: registry);
        var schema = new ResolvedSchemaBuilder()
            .WithSchemaJson(SimpleSchemaJson)
            .Build();

        // Act
        var report = (await dispatcher.RunDirectAsync(
            "VetoPipeline",
            new PipelineRunInput(
                schema,
                """{"urn":104521}"""))).ShouldSucceed();

        // Assert
        vetoStep.Executed.Should().BeFalse();
        trailingStep.Invocations.Should().Be(1);
        var vetoTrace = report.EngineTraces!.Single(t => t.Descriptor.EngineId == "veto-step");
        vetoTrace.Outcome.Key.Should().Be(SubmissionProcessOutcome.Skipped);
        vetoTrace.RuntimeAddress.Should().Be("VetoPipeline.veto-step");
    }

    [Fact]
    public async Task RuntimeAddress_Should_Be_Stamped_On_All_Executed_Step_Traces_And_Format_With_Optional_Version_And_Runtime()
    {
        // Arrange
        new WorkflowStepAddress("submission", "json-schema").ToString().Should().Be("submission.json-schema");
        new WorkflowStepAddress("custom-pipeline", "quality-rules", Version: "v2", Runtime: "cel")
            .ToString().Should().Be("custom-pipeline.quality-rules@v2cel");

        var runner = TestValidationFactory.CreateWorkflowRunner(
            TestValidationFactory.CreateJsonSchemaValidator(),
            TestValidationFactory.CreateQualityRuleCoordinator());
        var dispatcher = TestValidationFactory.CreatePipelineDispatcher(runner);

        IReadOnlyList<BusinessRule> rules =
        [
            new()
            {
                Id = "URN-MIN",
                Engine = "cel",
                Path = "",
                Severity = RuleSeverity.Error,
                Description = "URN must be positive",
                Implementation = JsonValue.Create("this.urn > 0")
            }
        ];

        var schema = new ResolvedSchemaBuilder()
            .WithSchemaJson(SimpleSchemaJson)
            .WithRules(rules)
            .ConfigureMetadata(m => m.WithUrnPointer("/urn", required: true))
            .Build();

        // Act
        var report = (await dispatcher.RunDirectAsync(
            PipelineNames.SubmissionFinalise,
            new PipelineRunInput(
                schema,
                """{"urn":104521}"""))).ShouldSucceed();

        // Assert
        report.EngineTraces!.Single(t => t.Descriptor.EngineId == "json-schema").RuntimeAddress
            .Should().Be("submission-finalise.json-schema");
        report.EngineTraces!.Single(t => t.Descriptor.EngineId == "identifier-extractor").RuntimeAddress
            .Should().Be("submission-finalise.identifier-extraction");
        report.EngineTraces!.Single(t => t.Descriptor.EngineId == "cel").RuntimeAddress
            .Should().Be("submission-finalise.quality-rules");
    }

    [Fact]
    public void WorkflowContext_Should_Populate_Default_And_Custom_Typed_ContextItems()
    {
        // Arrange
        var submissionId = Guid.NewGuid();
        var customItem = new SampleCustomContextItem("batch-42");

        var schema = new ResolvedSchemaBuilder()
            .WithSchemaJson(SimpleSchemaJson)
            .Build();

        // Act
        var context = new WorkflowContext(
            WorkflowOperationKind.SubmissionDraft,
            schema,
            """{"urn":104521}""",
            submissionId: submissionId,
            pipelineName: "custom-pipeline");
        context.SetItem(customItem);

        // Assert
        context.PipelineName.Should().Be("custom-pipeline");
        context.GetRequiredItem<PayloadContextItem>().RawPayloadJson.Should().Be("""{"urn":104521}""");
        var flowItem = context.GetRequiredItem<SubmissionFlowContextItem>();
        flowItem.SubmissionId.Should().Be(submissionId);
        flowItem.IsDraftUpdate.Should().BeTrue();
        context.TryGetItem<SampleCustomContextItem>(out var retrieved).Should().BeTrue();
        retrieved!.BatchId.Should().Be("batch-42");
        context.GetItem<IdentifierContextItem>().Should().BeNull();

        var act = () => context.GetRequiredItem<IdentifierContextItem>();
        act.Should().Throw<InvalidOperationException>();
    }

    [Fact]
    public void OdcsContractParser_Should_Parse_WorkflowSteps_Object_And_Shorthand_Bool_Forms()
    {
        // Arrange
        const string yaml = """
        version: "1.0.0"
        kind: DataContract
        apiVersion: v3.2.0
        id: workflow-steps-test
        name: workflow-steps-test
        customProperties:
          - property: workflow.steps
            value:
              cross-submission-enrichment:
                enabled: true
                operations:
                  - SubmissionFinalise
                settings:
                  maxSiblings: 25
              reference-data-enrichment: true
              quality-rules: false
        schema:
          - name: submission
            logicalType: object
            properties:
              - name: urn
                logicalType: integer
                required: true
        """;

        // Act
        var parsed = new OdcsContractParser().Parse(yaml).ShouldSucceed();

        // Assert
        parsed.ValidationPolicy.Should().NotBeNull();
        parsed.ValidationPolicy!.TryGetStepPolicy(CrossSubmissionEnrichmentWorkflowStep.Address, out var crossPolicy).Should().BeTrue();
        crossPolicy!.Enabled.Should().BeTrue();
        crossPolicy.Operations.Should().ContainSingle().Which.Should().Be("SubmissionFinalise");
        crossPolicy.Settings.Should().ContainKey("maxSiblings");

        parsed.ValidationPolicy.TryGetStepPolicy(ReferenceDataEnrichmentWorkflowStep.Address, out var refPolicy).Should().BeTrue();
        refPolicy!.Enabled.Should().BeTrue();

        parsed.ValidationPolicy.TryGetStepPolicy(QualityRulesWorkflowStep.Address, out var rulesPolicy).Should().BeTrue();
        rulesPolicy!.Enabled.Should().BeFalse();
    }

    [Fact]
    public void SchemaValidationPolicy_ValidateDefinition_Should_Reject_Empty_StepKey_Or_Operation()
    {
        var invalidKeyPolicy = new SchemaValidationPolicy
        {
            Steps = new Dictionary<string, WorkflowStepPolicy>
            {
                ["   "] = new(enabled: true)
            }
        };
        invalidKeyPolicy.ValidateDefinition().IsFailure.Should().BeTrue();

        var invalidOpPolicy = new SchemaValidationPolicy
        {
            Steps = new Dictionary<string, WorkflowStepPolicy>
            {
                [CrossSubmissionEnrichmentWorkflowStep.Address] = new(enabled: true, operations: ["SubmissionFinalise", " "])
            }
        };
        invalidOpPolicy.ValidateDefinition().IsFailure.Should().BeTrue();
    }

    private sealed record SampleCustomContextItem(string BatchId) : IWorkflowContextItem;

    private sealed class VetoStep(string stepName) : WorkflowStepBase
    {
        public bool Executed { get; private set; }
        public override string StepName => stepName;
        public override bool DefaultEnabled => true;
        public override SubmissionProcessDescriptor ProcessDescriptor => new("VetoStep", stepName);
        public override WorkflowEngineDescriptor EngineDescriptor => new(stepName, "Veto Step", ValidationEngineKinds.ContextEnrichment, "Veto test step");

        public override StepRunDecision CanRun(WorkflowContext context, WorkflowStepExecutionContext stepContext) => false;

        public override Task<Result<WorkflowStepOutcome>> ExecuteAsync(
            WorkflowContext context,
            WorkflowStepExecutionContext stepContext,
            CancellationToken cancellationToken = default)
        {
            Executed = true;
            return Task.FromResult(Result<WorkflowStepOutcome>.Success(new WorkflowStepOutcome(true)));
        }
    }

    private sealed class CountingStep(string stepName, bool defaultEnabled) : WorkflowStepBase
    {
        public int Invocations { get; private set; }
        public override string StepName => stepName;
        public override bool DefaultEnabled => defaultEnabled;
        public override SubmissionProcessDescriptor ProcessDescriptor => new("CountingStep", stepName);
        public override WorkflowEngineDescriptor EngineDescriptor => new(stepName, "Counting Step", ValidationEngineKinds.QualityRule, "Counting test step");

        public override Task<Result<WorkflowStepOutcome>> ExecuteAsync(
            WorkflowContext context,
            WorkflowStepExecutionContext stepContext,
            CancellationToken cancellationToken = default)
        {
            Invocations++;
            return Task.FromResult(Result<WorkflowStepOutcome>.Success(new WorkflowStepOutcome(true)));
        }
    }
}
