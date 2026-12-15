using EstateDataCollection.Application.Models.Validation;
using EstateDataCollection.Application.Workflow.Engine.Contexts;
using EstateDataCollection.Application.Workflow.Engine.Models;
using EstateDataCollection.Application.Workflow.Pipelines.Models;
using EstateDataCollection.Common.Results;
using EstateDataCollection.Domain.Submission;
using EstateDataCollection.Domain.Workflow;

namespace EstateDataCollection.Application.Workflow.Engine.Interfaces;

public interface IWorkflowStep
{
    string StepId { get; }
    bool DefaultEnabled { get; }
    WorkflowStepGovernanceTier GovernanceTier => WorkflowStepGovernanceTier.SchemaConfigurable;
    IReadOnlySet<WorkflowOperationKind>? SupportedOperations => null;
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
