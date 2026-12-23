using EstateDataCollection.Application.Workflow.Engine.Interfaces;
using EstateDataCollection.Common.Results;
using EstateDataCollection.Domain.Workflow;

namespace EstateDataCollection.Application.Workflow.Engine.Models;

/// <summary>
/// Terminal outcome metadata for a workflow pipeline that failed during execution (ADR 0031).
/// Carries <see cref="IsTransient"/> so event-driven hosts can separate retryable infrastructure outages
/// from permanent poison-message failures.
/// </summary>
public sealed record WorkflowFailedInfo(
    DateTimeOffset FailedAtUtc,
    Error Error,
    string? FailedStepId = null,
    string? RuntimeAddress = null,
    bool IsTransient = false,
    string? Summary = null
) : IWorkflowInfoState
{
    public WorkflowRunStatus Status => WorkflowRunStatus.Failed;

    public DateTimeOffset OccurredAtUtc => FailedAtUtc;
}
