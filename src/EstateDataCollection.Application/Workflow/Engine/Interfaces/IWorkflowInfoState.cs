using EstateDataCollection.Domain.Workflow;

namespace EstateDataCollection.Application.Workflow.Engine.Interfaces;

/// <summary>
/// Typed discriminated state describing why a workflow pipeline run completed, failed, or suspended (ADR 0031).
/// Implemented by <see cref="Models.WorkflowCompletedInfo"/>, <see cref="Models.WorkflowFailedInfo"/>,
/// and <see cref="Models.WorkflowSuspendedInfo"/> for exhaustive pattern matching.
/// </summary>
public interface IWorkflowInfoState
{
    WorkflowRunStatus Status { get; }

    DateTimeOffset OccurredAtUtc { get; }

    string? Summary { get; }
}
