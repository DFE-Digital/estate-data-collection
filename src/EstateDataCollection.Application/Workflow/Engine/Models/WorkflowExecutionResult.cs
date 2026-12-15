using EstateDataCollection.Application.Models.Validation;
using EstateDataCollection.Application.Workflow.Engine.Contexts;
using EstateDataCollection.Application.Workflow.Engine.Interfaces;
using EstateDataCollection.Application.Workflow.Pipelines.Models;
using EstateDataCollection.Common.Helpers;
using EstateDataCollection.Common.Results;
using EstateDataCollection.Domain.Submission;
using EstateDataCollection.Domain.Workflow;

namespace EstateDataCollection.Application.Workflow.Engine.Models;

/// <summary>
/// Pipeline-agnostic execution result returned by context-item workflow runs (ADR 0031).
/// Carries a typed <see cref="IWorkflowInfoState"/> (<see cref="WorkflowCompletedInfo"/>,
/// <see cref="WorkflowFailedInfo"/>, or <see cref="WorkflowSuspendedInfo"/>) alongside step traces,
/// validation issues, and the <see cref="WorkflowContext"/> containing typed <see cref="IWorkflowContextItem"/> outputs.
/// Dispose asynchronously (<c>await using</c>) when disposable context items (e.g. bounded stream spools) are attached.
/// </summary>
public sealed record WorkflowExecutionResult(
    string PipelineName,
    IWorkflowInfoState State,
    WorkflowContext Context,
    IReadOnlyList<SubmissionProcessExecution> ProcessesExecuted,
    IReadOnlyList<ValidationError> AllIssues,
    IReadOnlyList<ValidationError> BlockingIssues,
    IReadOnlyList<ValidationEngineTrace> EngineTraces,
    WorkflowErrorPolicy ErrorPolicy,
    WorkflowSuspensionBookmark? PersistedBookmark = null
) : IAsyncDisposable
{
    public WorkflowRunStatus Status => State.Status;

    public bool IsCompleted => State is WorkflowCompletedInfo;

    public bool IsFailed => State is WorkflowFailedInfo;

    public bool IsSuspended => State is WorkflowSuspendedInfo;

    public bool HasBlockingIssues => BlockingIssues.Count > 0;

    public bool ShouldReject => HasBlockingIssues && ErrorPolicy == WorkflowErrorPolicy.Hard;

    public PayloadValidationReport ToPayloadValidationReport()
    {
        var groupedIssues = ValidationIssuesHelper.GroupBySeverity(AllIssues);
        return new PayloadValidationReport(
            Errors: BlockingIssues,
            ProcessesExecuted: ProcessesExecuted,
            IdentifierEvaluation: Context.IdentifierEvaluation,
            EngineTraces: EngineTraces,
            Issues: groupedIssues,
            AllIssues: AllIssues,
            ErrorPolicy: ErrorPolicy);
    }

    public ValueTask DisposeAsync() => Context.DisposeAsync();
}
