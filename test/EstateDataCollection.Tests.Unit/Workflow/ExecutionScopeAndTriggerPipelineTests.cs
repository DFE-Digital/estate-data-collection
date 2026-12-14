using System.Diagnostics;
using System.Diagnostics.Metrics;
using AwesomeAssertions;
using EstateDataCollection.Application;
using EstateDataCollection.Application.Abstraction.Schemas;
using EstateDataCollection.Application.Abstraction.Submissions;
using EstateDataCollection.Application.Abstraction.Validation;
using EstateDataCollection.Application.Execution;
using EstateDataCollection.Application.Models.Options;
using EstateDataCollection.Application.UseCases;
using EstateDataCollection.Application.UseCases.Submissions.Audit;
using EstateDataCollection.Application.Workflow.Dispatch;
using EstateDataCollection.Application.Workflow.Dispatch.Interfaces;
using EstateDataCollection.Application.Workflow.Dispatch.Models;
using EstateDataCollection.Application.Workflow.Engine;
using EstateDataCollection.Application.Workflow.Engine.Models;
using EstateDataCollection.Application.Workflow.Engine.Runners;
using EstateDataCollection.Application.Workflow.Pipelines;
using EstateDataCollection.Application.Workflow.Pipelines.Interfaces;
using EstateDataCollection.Application.Workflow.Pipelines.Models;
using EstateDataCollection.Application.Workflow.Steps;
using EstateDataCollection.Common.Results;
using EstateDataCollection.Common.Security;
using EstateDataCollection.Common.Telemetry;
using EstateDataCollection.Domain.Schema;
using EstateDataCollection.Domain.Submission;
using EstateDataCollection.Infrastructure;
using EstateDataCollection.Infrastructure.Workflow.Pipelines;
using EstateDataCollection.Tests.Common.Builders;
using EstateDataCollection.Tests.Common.Extensions;
using EstateDataCollection.Tests.Unit.TestHelpers;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using NSubstitute;
using Xunit;

namespace EstateDataCollection.Tests.Unit.Workflow;

public sealed class ExecutionScopeAndTriggerPipelineTests
{
    private const string SimpleSchemaJson = """{"type":"object","properties":{"urn":{"type":"integer"}}}""";

    [Fact]
    public async Task ExecutionScope_Should_Propagate_SubmissionId_And_Custom_Context_To_Spans_And_Execution_Metrics()
    {
        var recordedActivities = new List<Activity>();
        using var activityListener = new ActivityListener
        {
            ShouldListenTo = source => source.Name == EstateDataCollectionTelemetry.ApplicationSourceName,
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
            ActivityStopped = activity => recordedActivities.Add(activity)
        };
        ActivitySource.AddActivityListener(activityListener);

        var executionTags = new List<Dictionary<string, object?>>();
        using var meterListener = new MeterListener();
        meterListener.InstrumentPublished = (instrument, listener) =>
        {
            if (instrument.Meter.Name == EstateDataCollectionTelemetry.ApplicationMeterName &&
                instrument.Name == "edc.execution.process.executions")
            {
                listener.EnableMeasurementEvents(instrument);
            }
        };
        meterListener.SetMeasurementEventCallback<long>((_, _, tags, _) =>
        {
            var dict = new Dictionary<string, object?>(StringComparer.Ordinal);
            foreach (var tag in tags)
            {
                dict[tag.Key] = tag.Value;
            }
            executionTags.Add(dict);
        });
        meterListener.Start();

        var submissionId = Guid.NewGuid();
        var initialContext = new Dictionary<string, string>
        {
            ["schema.name"] = "school-site",
            ["batch.id"] = "BATCH-42"
        };

        using (var scope = ExecutionScope.Start(
                   action: "CustomPipelineRun",
                   submissionId: submissionId,
                   instrumentation: TestInstrumentation.ProcessExecution,
                   triggerKind: ExecutionTriggerKind.Pipeline,
                   pipelineName: "custom-pipeline",
                   context: initialContext))
        {
            scope.ExecutionId.Should().NotBe(Guid.Empty);
            scope.SubmissionId.Should().Be(submissionId);
            scope.PipelineName.Should().Be("custom-pipeline");
            scope.Context.Should().ContainKey("schema.name").WhoseValue.Should().Be("school-site");
            scope.Context.Should().ContainKey("batch.id").WhoseValue.Should().Be("BATCH-42");

            await ExecutionScope.StepAsync(
                SubmissionProcessCatalog.JsonSchemaValidator,
                () => Task.FromResult(Result.Success()),
                () => new ProcessStepDetails(Summary: "ok"),
                runtimeAddress: "custom-pipeline.json-schema");
        }

        var rootActivity = recordedActivities.Should().Contain(a => a.DisplayName == "Pipeline:custom-pipeline").Subject;
        rootActivity.GetTagItem("submission.id").Should().Be(submissionId.ToString());
        rootActivity.GetTagItem("workflow.pipeline").Should().Be("custom-pipeline");
        rootActivity.GetTagItem("execution.trigger_kind").Should().Be("Pipeline");
        rootActivity.GetTagItem("schema.name").Should().Be("school-site");
        rootActivity.GetTagItem("batch.id").Should().Be("BATCH-42");

        var stepActivity = recordedActivities.Should().Contain(a =>
            a.DisplayName == SubmissionProcessCatalog.JsonSchemaValidator.ProcessName &&
            Equals(a.GetTagItem("workflow.step.address"), "custom-pipeline.json-schema")).Subject;
        stepActivity.GetTagItem("submission.id").Should().Be(submissionId.ToString());
        stepActivity.GetTagItem("schema.name").Should().Be("school-site");
        stepActivity.GetTagItem("batch.id").Should().Be("BATCH-42");

        executionTags.Should().Contain(t =>
            Equals(t["workflow.pipeline"], "custom-pipeline") &&
            Equals(t["execution.trigger_kind"], "Pipeline") &&
            Equals(t["workflow.step.address"], "custom-pipeline.json-schema"));
    }

    [Fact]
    public void ExecutionScope_When_NonSubmission_Run_Should_Not_Tag_Empty_SubmissionId()
    {
        var recordedActivities = new List<Activity>();
        using var activityListener = new ActivityListener
        {
            ShouldListenTo = source => source.Name == EstateDataCollectionTelemetry.ApplicationSourceName,
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
            ActivityStopped = activity => recordedActivities.Add(activity)
        };
        ActivitySource.AddActivityListener(activityListener);

        using (var scope = ExecutionScope.Start(
                   action: "schema-verify",
                   triggerKind: ExecutionTriggerKind.Verification,
                   pipelineName: PipelineNames.SchemaVerify,
                   context: new Dictionary<string, string> { ["fixture.id"] = "valid-0" }))
        {
            scope.SubmissionId.Should().Be(Guid.Empty);
            scope.SetContext("schema.name", "estate-blocks");
        }

        var rootActivity = recordedActivities.Should().Contain(a => a.DisplayName == "Verify:schema-verify").Subject;
        rootActivity.GetTagItem("submission.id").Should().BeNull();
        rootActivity.GetTagItem("workflow.pipeline").Should().Be(PipelineNames.SchemaVerify);
        rootActivity.GetTagItem("fixture.id").Should().Be("valid-0");
        rootActivity.GetTagItem("schema.name").Should().Be("estate-blocks");
    }

    [Fact]
    public async Task ExecutionScopeDecorator_Should_Trace_ITracedExecutionRequest_Without_Invoking_SubmissionAuditSink()
    {
        var auditStore = Substitute.For<ISubmissionAuditStore>();
        var sink = new SubmissionExecutionAuditSink(auditStore);
        string? observedAction = null;
        string? observedContextVal = null;

        var inner = Substitute.For<IUseCase<string, SampleTracedRequest>>();
        inner.ExecuteAsync(Arg.Any<SampleTracedRequest>(), Arg.Any<CancellationToken>())
            .Returns(_ =>
            {
                observedAction = ExecutionScope.Current?.Action;
                ExecutionScope.Current?.Context.TryGetValue("source", out observedContextVal);
                return Task.FromResult(Result<string>.Success("done"));
            });

        var decorator = new ExecutionScopeDecorator<string, SampleTracedRequest>(
            inner,
            auditSinks: [sink],
            processInstrumentation: TestInstrumentation.ProcessExecution);

        var result = (await decorator.ExecuteAsync(new SampleTracedRequest("unit-test"))).ShouldSucceed();

        result.Should().Be("done");
        observedAction.Should().Be("SampleTracedOp");
        observedContextVal.Should().Be("unit-test");
        await auditStore.DidNotReceive().AppendAsync(Arg.Any<SubmissionAuditEntry>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public void AddApplication_Should_AutoDiscover_BuiltInPipelines_And_Default_Only_Submission_ContractGroup()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddApplication();
        services.AddNullWorkflowProviders();
        services.AddScoped(_ => Substitute.For<ISchemaValidator>());
        services.AddScoped(_ => Substitute.For<IBusinessLogicValidator>());

        using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();

        var builtIns = scope.ServiceProvider.GetServices<IBuiltInPipeline>().ToList();
        builtIns.Select(p => p.Name).Should().BeEquivalentTo(
            PipelineNames.SubmissionDraft,
            PipelineNames.SubmissionStatus,
            PipelineNames.SubmissionFinalise,
            PipelineNames.SchemaVerify);

        var registry = scope.ServiceProvider.GetRequiredService<IPipelineRegistry>();
        registry.GetAll().Select(d => d.Name).Should().BeEquivalentTo(
            PipelineNames.SubmissionDraft,
            PipelineNames.SubmissionStatus,
            PipelineNames.SubmissionFinalise,
            PipelineNames.SchemaVerify);

        registry.GetByName(PipelineNames.SubmissionDraft)!.ErrorPolicy.Should().Be(WorkflowErrorPolicy.Soft);
        registry.GetByName(PipelineNames.SubmissionStatus)!.ErrorPolicy.Should().Be(WorkflowErrorPolicy.Soft);
        registry.GetByName(PipelineNames.SubmissionFinalise)!.ErrorPolicy.Should().Be(WorkflowErrorPolicy.Hard);
        registry.GetByName(PipelineNames.SchemaVerify)!.ErrorPolicy.Should().Be(WorkflowErrorPolicy.Soft);

        registry.ResolveDirectForTrigger(new WorkflowTriggerBinding(WorkflowTriggerKind.Endpoint, "FinaliseSubmission"))
            ?.Name.Should().Be(PipelineNames.SubmissionFinalise);
        registry.ResolveDirectForTrigger(new WorkflowTriggerBinding(WorkflowTriggerKind.Endpoint, "UpdateSubmission"))
            ?.Name.Should().Be(PipelineNames.SubmissionDraft);
        registry.ResolveDirectForTrigger(new WorkflowTriggerBinding(WorkflowTriggerKind.Endpoint, "GetSubmissionStatus"))
            ?.Name.Should().Be(PipelineNames.SubmissionStatus);
        registry.ResolveDirectForTrigger(new WorkflowTriggerBinding(WorkflowTriggerKind.Endpoint, "CheckSubmission"))
            ?.Name.Should().Be(PipelineNames.SubmissionStatus);
        registry.ResolveDirectForTrigger(new WorkflowTriggerBinding(WorkflowTriggerKind.Endpoint, "GetSubmissionDetail"))
            ?.Name.Should().Be(PipelineNames.SubmissionStatus);
        registry.ResolveDirectForTrigger(new WorkflowTriggerBinding(WorkflowTriggerKind.Endpoint, "VerifySchema"))
            ?.Name.Should().Be(PipelineNames.SchemaVerify);

        var groupOptions = scope.ServiceProvider.GetRequiredService<IOptions<ContractGroupOptions>>().Value;
        groupOptions.Groups.Keys.Should().ContainSingle().Which.Should().Be(ContractGroupNames.Submission);
    }

    [Fact]
    public async Task PipelineDispatcher_Should_Run_Direct_Pipeline_By_Trigger_And_Reject_Queued_Pipeline_On_RunDirectAsync()
    {
        var queuedDef = new WorkflowDefinition(
            Name: "post-finalise-export",
            Mode: WorkflowExecutionMode.Queued,
            Triggers: [new(WorkflowTriggerKind.Event, PipelineEvents.SubmissionFinalised)],
            Steps: [new(WorkflowStepIds.JsonSchema)]);

        var registry = PipelineRegistry.CreateDefault([queuedDef]);
        var runner = new WorkflowRunner(
            [
                new JsonSchemaWorkflowStep(TestValidationFactory.CreateJsonSchemaValidator()),
                new IdentifierExtractionWorkflowStep(),
                new QualityRulesWorkflowStep(TestValidationFactory.CreateQualityRuleCoordinator())
            ],
            registry,
            TestInstrumentation.ProcessExecution);

        var queue = Substitute.For<IPipelineQueue>();
        var dispatcher = new PipelineDispatcher(
            registry,
            runner,
            queue,
            Options.Create(new ContractGroupOptions()),
            TestInstrumentation.ProcessExecution);

        var schema = new ResolvedSchemaBuilder()
            .WithSchemaJson(SimpleSchemaJson)
            .ConfigureMetadata(m => m.WithUrnPointer("/urn", required: true))
            .Build();

        var input = new PipelineRunInput(
            Schema: schema,
            RawPayloadJson: """{"urn":104521}""",
            ScopeContext: new Dictionary<string, string> { ["schema.name"] = "test-schema" });

        // Direct run by endpoint trigger succeeds
        var directReport = (await dispatcher.RunDirectForTriggerAsync(
            new WorkflowTriggerBinding(WorkflowTriggerKind.Endpoint, "FinaliseSubmission"),
            input)).ShouldSucceed();

        directReport.Errors.Should().BeEmpty();
        directReport.EngineTraces.Should().Contain(t => t.RuntimeAddress == "submission-finalise.json-schema");

        // Attempting RunDirectAsync against a Queued pipeline fails with validation error
        var wrongModeResult = await dispatcher.RunDirectAsync("post-finalise-export", input);
        wrongModeResult.IsFailure.Should().BeTrue();
        wrongModeResult.Error.Description.Should().Contain("Queued");
    }

    [Fact]
    public async Task PipelineDispatcher_DispatchEventAsync_Should_Enqueue_All_Subscribed_Queued_Pipelines_With_Context()
    {
        var queuedA = new WorkflowDefinition(
            Name: "cde-export",
            Mode: WorkflowExecutionMode.Queued,
            Triggers: [new(WorkflowTriggerKind.Event, PipelineEvents.SubmissionFinalised)],
            Steps: [new(WorkflowStepIds.JsonSchema)]);

        var queuedB = new WorkflowDefinition(
            Name: "notification-dispatch",
            Mode: WorkflowExecutionMode.Queued,
            Triggers: [new(WorkflowTriggerKind.Event, PipelineEvents.SubmissionFinalised)],
            Steps: [new(WorkflowStepIds.JsonSchema)]);

        var registry = PipelineRegistry.CreateDefault([queuedA, queuedB]);
        var runner = WorkflowRunner.CreateDefault(
            TestValidationFactory.CreateJsonSchemaValidator(),
            TestValidationFactory.CreateQualityRuleCoordinator());

        var enqueuedMessages = new List<PipelineRunMessage>();
        var queue = Substitute.For<IPipelineQueue>();
        queue.EnqueueAsync(Arg.Do<PipelineRunMessage>(m => enqueuedMessages.Add(m)), Arg.Any<CancellationToken>())
            .Returns(Result.Success());

        var actor = new ActorContext();
        actor.SetActor("user-1", "EasyAuth", actorName: "Ada Lovelace", roles: ["Admin"]);

        var dispatcher = new PipelineDispatcher(
            registry,
            runner,
            queue,
            Options.Create(new ContractGroupOptions()),
            TestInstrumentation.ProcessExecution,
            actorContext: actor);

        var submissionId = Guid.NewGuid();
        using var scope = ExecutionScope.Start(
            action: "FinaliseSubmission",
            submissionId: submissionId,
            triggerKind: ExecutionTriggerKind.HttpEndpoint,
            context: new Dictionary<string, string> { ["schema.name"] = "survey-v1" });

        var receipt = (await dispatcher.DispatchEventAsync(
            new PipelineEvent(
                EventName: PipelineEvents.SubmissionFinalised,
                SubmissionId: submissionId,
                ScopeContext: new Dictionary<string, string> { ["processed.blob"] = "processed/1.json" }))).ShouldSucceed();

        receipt.OriginExecutionId.Should().Be(scope.ExecutionId);
        receipt.EnqueuedPipelines.Should().Equal("cde-export", "notification-dispatch");

        enqueuedMessages.Should().HaveCount(2);
        enqueuedMessages.Should().OnlyContain(m =>
            m.OriginExecutionId == scope.ExecutionId &&
            m.SubmissionId == submissionId &&
            m.TriggerName == PipelineEvents.SubmissionFinalised &&
            m.ActorDisplay != null &&
            m.ScopeContext != null &&
            m.ScopeContext["schema.name"] == "survey-v1" &&
            m.ScopeContext["processed.blob"] == "processed/1.json");
        scope.Context["workflow.enqueued_pipelines"].Should().Be("cde-export,notification-dispatch");
    }

    [Fact]
    public async Task PipelineDispatcher_Should_Propagate_Soft_And_Hard_ErrorPolicy_Onto_Report()
    {
        var registry = PipelineRegistry.CreateDefault();
        var runner = WorkflowRunner.CreateDefault(
            TestValidationFactory.CreateJsonSchemaValidator(),
            TestValidationFactory.CreateQualityRuleCoordinator());
        var dispatcher = new PipelineDispatcher(
            registry,
            runner,
            NullPipelineQueue.Instance,
            Options.Create(new ContractGroupOptions()),
            TestInstrumentation.ProcessExecution);

        var schema = new ResolvedSchemaBuilder()
            .WithSchemaJson("""{"type":"object","required":["urn"],"properties":{"urn":{"type":"integer"}}}""")
            .ConfigureMetadata(m => m.WithUrnPointer("/urn", required: true))
            .Build();

        var invalidInput = new PipelineRunInput(schema, "{}");

        var statusReport = (await dispatcher.RunDirectAsync(PipelineNames.SubmissionStatus, invalidInput)).ShouldSucceed();
        statusReport.ErrorPolicy.Should().Be(WorkflowErrorPolicy.Soft);
        statusReport.HasBlockingErrors.Should().BeTrue();
        statusReport.ShouldReject.Should().BeFalse();
        statusReport.EngineTraces.Should().Contain(t => t.RuntimeAddress == "submission-status.json-schema");

        var finaliseReport = (await dispatcher.RunDirectAsync(PipelineNames.SubmissionFinalise, invalidInput)).ShouldSucceed();
        finaliseReport.ErrorPolicy.Should().Be(WorkflowErrorPolicy.Hard);
        finaliseReport.HasBlockingErrors.Should().BeTrue();
        finaliseReport.ShouldReject.Should().BeTrue();
        finaliseReport.EngineTraces.Should().Contain(t => t.RuntimeAddress == "submission-finalise.json-schema");
    }

    public sealed record SampleTracedRequest(string Source) : ITracedExecutionRequest
    {
        public string ExecutionActionName => "SampleTracedOp";
        public ExecutionTriggerKind TriggerKind => ExecutionTriggerKind.Event;
        public IReadOnlyDictionary<string, string> InitialExecutionContext =>
            new Dictionary<string, string> { ["source"] = Source };
    }
}
