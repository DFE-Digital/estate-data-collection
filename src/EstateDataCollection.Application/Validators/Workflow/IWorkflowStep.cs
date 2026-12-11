using EstateDataCollection.Application.Abstraction;
using EstateDataCollection.Common.Results;
using EstateDataCollection.Domain.Submission;

namespace EstateDataCollection.Application.Validators.Workflow;

public interface IWorkflowStep
{
    string StepId { get; }
    bool DefaultEnabled { get; }
    SubmissionProcessDescriptor ProcessDescriptor { get; }
    WorkflowEngineDescriptor EngineDescriptor { get; }

    StepRunDecision CanRun(
        WorkflowContext context,
        WorkflowStepExecutionContext stepContext);

    Task<Result<WorkflowStepOutcome>> ExecuteAsync(
        WorkflowContext context,
        WorkflowStepExecutionContext stepContext,
        CancellationToken cancellationToken = default);

    void RecordSkipped(
        WorkflowContext context,
        WorkflowStepExecutionContext stepContext,
        string reason) { }
}
