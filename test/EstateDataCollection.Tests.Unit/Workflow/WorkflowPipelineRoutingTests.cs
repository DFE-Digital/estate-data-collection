using AwesomeAssertions;
using EstateDataCollection.Application.Execution;
using EstateDataCollection.Application.Models.Validation;
using EstateDataCollection.Application.Workflow.Dispatch;
using EstateDataCollection.Application.Workflow.Dispatch.Models;
using EstateDataCollection.Application.Workflow.Engine;
using EstateDataCollection.Application.Workflow.Engine.Contexts;
using EstateDataCollection.Application.Workflow.Engine.Models;
using EstateDataCollection.Application.Workflow.Engine.Runners;
using EstateDataCollection.Application.Workflow.Pipelines;
using EstateDataCollection.Application.Workflow.Pipelines.Models;
using EstateDataCollection.Application.Workflow.Steps;
using EstateDataCollection.Common.Results;
using EstateDataCollection.Domain.Submission;
using EstateDataCollection.Tests.Common.Builders;
using EstateDataCollection.Tests.Common.Extensions;
using EstateDataCollection.Tests.Unit.TestHelpers;
using Xunit;

namespace EstateDataCollection.Tests.Unit.Workflow;

public sealed class WorkflowPipelineRoutingTests
{
    private const string SchemaJson = """{"type":"object","properties":{"urn":{"type":"integer"}}}""";

    private static (PipelineDispatcher Dispatcher, SpyWorkflowStep SpyStep) CreateDispatcherWithCustomPipeline()
    {
        var customStep = new SpyWorkflowStep("custom-fast-step");
        var customDef = new WorkflowDefinition(
            Name: "CustomFast",
            Mode: WorkflowExecutionMode.Direct,
            Triggers: [new(WorkflowTriggerKind.Endpoint, "CustomFastEndpoint")],
            Steps:
            [
                new WorkflowStepBinding(WorkflowStepIds.JsonSchema),
                new WorkflowStepBinding("custom-fast-step", WorkflowStepCondition.PreviousStepSucceeded)
            ],
            OperationKind: WorkflowOperationKind.SubmissionFinalise);

        var registry = PipelineRegistry.CreateDefault([customDef]);
        var runner = new WorkflowRunner(
            [
                new JsonSchemaWorkflowStep(TestValidationFactory.CreateJsonSchemaValidator()),
                new IdentifierExtractionWorkflowStep(),
                new QualityRulesWorkflowStep(TestValidationFactory.CreateQualityRuleCoordinator()),
                customStep
            ],
            registry,
            TestInstrumentation.ProcessExecution);

        var dispatcher = TestValidationFactory.CreatePipelineDispatcher(runner, registry: registry);
        return (dispatcher, customStep);
    }

    [Fact]
    public async Task Dispatcher_When_Triggering_BuiltIn_SubmissionFinalise_Should_Use_BuiltIn_Pipeline()
    {
        // Arrange
        var (dispatcher, spyStep) = CreateDispatcherWithCustomPipeline();
        var defaultSchema = new ResolvedSchemaBuilder()
            .WithSchemaJson(SchemaJson)
            .ConfigureMetadata(m => m.WithUrnPointer("/urn", required: true))
            .Build();

        // Act
        var report = (await dispatcher.RunDirectAsync(
            PipelineNames.SubmissionFinalise,
            new PipelineRunInput(defaultSchema, """{"urn":104521}"""))).ShouldSucceed();

        // Assert
        report.ProcessesExecuted.Select(p => p.ProcessName).Should().Equal("JsonSchemaValidator", "IdentifierExtractor");
        spyStep.Invocations.Should().Be(0);
    }

    [Fact]
    public async Task Dispatcher_When_Custom_Pipeline_Is_Targeted_Should_Execute_Matching_Custom_Pipeline()
    {
        // Arrange
        var (dispatcher, spyStep) = CreateDispatcherWithCustomPipeline();
        var schema = new ResolvedSchemaBuilder()
            .WithSchemaJson(SchemaJson)
            .ConfigureMetadata(m => m.WithUrnPointer("/urn", required: true))
            .Build();

        // Act
        var report = (await dispatcher.RunDirectForTriggerAsync(
            new WorkflowTriggerBinding(WorkflowTriggerKind.Endpoint, "CustomFastEndpoint"),
            new PipelineRunInput(schema, """{"urn":104521}"""))).ShouldSucceed();

        // Assert
        report.ProcessesExecuted.Select(p => p.ProcessName).Should().Equal("JsonSchemaValidator", "SpyStep");
        spyStep.Invocations.Should().Be(1);
    }

    [Fact]
    public async Task Dispatcher_When_PipelineName_Is_Unknown_Should_Fail_With_Descriptive_Error()
    {
        // Arrange
        var (dispatcher, _) = CreateDispatcherWithCustomPipeline();
        var schema = new ResolvedSchemaBuilder()
            .WithSchemaJson(SchemaJson)
            .Build();

        // Act
        var result = await dispatcher.RunDirectAsync(
            "DoesNotExist",
            new PipelineRunInput(schema, """{"urn":104521}"""));

        // Assert
        result.IsFailure.Should().BeTrue();
        result.Error.Description.Should().Contain("DoesNotExist");
    }

    [Fact]
    public async Task Runner_Should_Manage_Step_Timing_On_Context_And_Emit_Standard_Engine_Trace()
    {
        // Arrange
        var spyStep = new SpyWorkflowStep("spy-step");
        var customDef = new WorkflowDefinition(
            Name: "TimingPipeline",
            Mode: WorkflowExecutionMode.Direct,
            Triggers: [new(WorkflowTriggerKind.Manual, "Timing")],
            Steps: [new WorkflowStepBinding("spy-step")],
            OperationKind: WorkflowOperationKind.SubmissionFinalise);
        var runner = new WorkflowRunner([spyStep], PipelineRegistry.CreateDefault([customDef]), TestInstrumentation.ProcessExecution);
        var schema = new ResolvedSchemaBuilder().WithSchemaJson(SchemaJson).Build();
        var context = new WorkflowContext(
            WorkflowOperationKind.SubmissionFinalise,
            schema,
            """{"urn":104521}""",
            pipelineName: "TimingPipeline");

        // Act
        var report = (await runner.RunAsync(context)).ShouldSucceed();

        // Assert
        context.StartedTimestamp.Should().BeGreaterThan(0);
        spyStep.ObservedStartedTimestamp.Should().BeGreaterThan(0);
        context.StepDurations.Should().ContainKey("spy-step");
        context.StepDurations["spy-step"].Should().BeGreaterThanOrEqualTo(TimeSpan.Zero);

        var trace = report.EngineTraces.Should().ContainSingle(t => t.Descriptor.EngineId == "spy").Subject;
        trace.Outcome.Key.Should().Be(SubmissionProcessOutcome.Succeeded);
        trace.Summary.Should().Be("Spy ok");
        trace.RuntimeAddress.Should().Be("TimingPipeline.spy-step");
    }

    [Fact]
    public async Task Runner_When_Step_Returns_Failure_Should_Record_Duration_And_Failed_Engine_Trace()
    {
        // Arrange
        var failingStep = new FailingWorkflowStep("failing-step", throwException: false);
        var customDef = new WorkflowDefinition(
            Name: "FailurePipeline",
            Mode: WorkflowExecutionMode.Direct,
            Triggers: [new(WorkflowTriggerKind.Manual, "Failure")],
            Steps: [new WorkflowStepBinding("failing-step")],
            OperationKind: WorkflowOperationKind.SubmissionFinalise);
        var runner = new WorkflowRunner([failingStep], PipelineRegistry.CreateDefault([customDef]), TestInstrumentation.ProcessExecution);
        var schema = new ResolvedSchemaBuilder().WithSchemaJson(SchemaJson).Build();
        var context = new WorkflowContext(
            WorkflowOperationKind.SubmissionFinalise,
            schema,
            """{"urn":104521}""",
            pipelineName: "FailurePipeline");

        // Act
        var result = await runner.RunAsync(context);

        // Assert
        result.IsFailure.Should().BeTrue();
        context.StepDurations.Should().ContainKey("failing-step");

        var trace = context.EngineTraces.Should().ContainSingle(t => t.Descriptor.EngineId == "failing").Subject;
        trace.Outcome.Key.Should().Be(SubmissionProcessOutcome.Failed);
        trace.ViolationCount.Should().Be(1);
        trace.Summary.Should().Be("Simulated step failure");
        trace.RuntimeAddress.Should().Be("FailurePipeline.failing-step");
    }

    [Fact]
    public async Task Runner_When_Step_Throws_Exception_Should_Record_Duration_And_Failed_Engine_Trace_Before_Rethrowing()
    {
        // Arrange
        var throwingStep = new FailingWorkflowStep("throwing-step", throwException: true);
        var customDef = new WorkflowDefinition(
            Name: "ExceptionPipeline",
            Mode: WorkflowExecutionMode.Direct,
            Triggers: [new(WorkflowTriggerKind.Manual, "Exception")],
            Steps: [new WorkflowStepBinding("throwing-step")],
            OperationKind: WorkflowOperationKind.SubmissionFinalise);
        var runner = new WorkflowRunner([throwingStep], PipelineRegistry.CreateDefault([customDef]), TestInstrumentation.ProcessExecution);
        var schema = new ResolvedSchemaBuilder().WithSchemaJson(SchemaJson).Build();
        var context = new WorkflowContext(
            WorkflowOperationKind.SubmissionFinalise,
            schema,
            """{"urn":104521}""",
            pipelineName: "ExceptionPipeline");

        // Act
        var act = async () => await runner.RunAsync(context);

        // Assert
        await act.Should().ThrowAsync<InvalidOperationException>().WithMessage("Simulated unhandled failure");
        context.StepDurations.Should().ContainKey("throwing-step");

        var trace = context.EngineTraces.Should().ContainSingle(t => t.Descriptor.EngineId == "failing").Subject;
        trace.Outcome.Key.Should().Be(SubmissionProcessOutcome.Failed);
        trace.ViolationCount.Should().Be(1);
        trace.Summary.Should().Be("Simulated unhandled failure");
        trace.RuntimeAddress.Should().Be("ExceptionPipeline.throwing-step");
    }

    private sealed class SpyWorkflowStep(string stepId) : WorkflowStepBase
    {
        public int Invocations { get; private set; }
        public long ObservedStartedTimestamp { get; private set; }
        public override string StepName => stepId;
        public override bool DefaultEnabled => true;
        public override SubmissionProcessDescriptor ProcessDescriptor => new("SpyStep", "spy");
        public override WorkflowEngineDescriptor EngineDescriptor => new("spy", "Spy", ValidationEngineKinds.QualityRule, "Spy step");

        public override Task<Result<WorkflowStepOutcome>> ExecuteAsync(
            WorkflowContext context,
            WorkflowStepExecutionContext stepContext,
            CancellationToken cancellationToken = default)
        {
            Invocations++;
            ObservedStartedTimestamp = stepContext.StartedTimestamp;
            return Task.FromResult(ExecutionScope.StepSync(
                ProcessDescriptor,
                () => Result<WorkflowStepOutcome>.Success(new WorkflowStepOutcome(true, Summary: "Spy ok")),
                _ => new ProcessStepDetails(SubmissionProcessOutcome.Succeeded, Summary: "Spy ok")));
        }
    }

    private sealed class FailingWorkflowStep(string stepId, bool throwException) : WorkflowStepBase
    {
        public override string StepName => stepId;
        public override bool DefaultEnabled => true;
        public override SubmissionProcessDescriptor ProcessDescriptor => new("FailingStep", "failing");
        public override WorkflowEngineDescriptor EngineDescriptor => new("failing", "Failing", ValidationEngineKinds.ContextEnrichment, "Failing step");

        public override Task<Result<WorkflowStepOutcome>> ExecuteAsync(
            WorkflowContext context,
            WorkflowStepExecutionContext stepContext,
            CancellationToken cancellationToken = default)
        {
            if (throwException)
            {
                throw new InvalidOperationException("Simulated unhandled failure");
            }

            return Task.FromResult(Result<WorkflowStepOutcome>.Failure(
                Error.Failure("Step.Failed", "Simulated step failure")));
        }
    }
}
