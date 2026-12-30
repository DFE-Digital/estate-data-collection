using EstateDataCollection.Application.UseCases.Workflow.GetWorkflowBookmarks;
using EstateDataCollection.Common;
using EstateDataCollection.Domain.Workflow;

namespace EstateDataCollection.Application.UseCases.Workflow.GetWorkflowBookmarkDetail;

public sealed record WorkflowBookmarkStepItem(
    int Order,
    string StepId,
    string DisplayName,
    string? Description,
    Node<WorkflowBookmarkStepStatus> Status,
    bool IsCurrentStep,
    bool IsOptIn,
    string? DetailNote = null);

public sealed record WorkflowBookmarkContinuationStepSummary(
    string StepId,
    string DisplayName,
    bool IsOptIn);

public sealed record WorkflowBookmarkContinuationBranchItem(
    int Order,
    string PipelineName,
    string? TriggerEventName,
    IReadOnlyList<WorkflowBookmarkContinuationStepSummary> Steps,
    Node<WorkflowBookmarkStepStatus> Status,
    bool IsCurrentStep,
    string? DetailNote = null);

public sealed record GetWorkflowBookmarkDetailResult(
    WorkflowBookmarkDiagnosticItem Item,
    IReadOnlyList<WorkflowBookmarkStepItem> Steps,
    IReadOnlyList<WorkflowBookmarkContinuationBranchItem> ContinuationBranches,
    bool IsStorageBacked,
    DateTimeOffset EvaluatedAtUtc);
