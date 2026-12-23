namespace EstateDataCollection.Application.Workflow.Pipelines.Models;

/// <summary>
/// Declarative continuation metadata describing which downstream pipeline(s) continue processing
/// when an asynchronous external event wakes a suspended pipeline (ADR 0031).
/// Surfaced in <c>GET /api/workflows</c> and Admin UI to visualise multi-stage async workflows.
/// </summary>
public sealed record WorkflowContinuationBinding(
    string WaitingForEvent,
    IReadOnlyList<string> TargetPipelines,
    string? Description = null);
