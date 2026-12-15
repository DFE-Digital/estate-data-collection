using EstateDataCollection.Application.Workflow.Engine.Interfaces;
using EstateDataCollection.Domain.Workflow;

namespace EstateDataCollection.Application.Workflow.Engine.Models;

/// <summary>
/// Terminal outcome metadata for a workflow pipeline that ran to completion (ADR 0031).
/// </summary>
public sealed record WorkflowCompletedInfo(
    DateTimeOffset CompletedAtUtc,
    TimeSpan Duration,
    bool HasBlockingIssues,
    int StepsExecuted,
    int StepsSkipped,
    string? Summary = null
) : IWorkflowInfoState
{
    public WorkflowRunStatus Status => WorkflowRunStatus.Completed;

    public DateTimeOffset OccurredAtUtc => CompletedAtUtc;
}
