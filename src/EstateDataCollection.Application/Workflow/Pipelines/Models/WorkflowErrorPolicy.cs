namespace EstateDataCollection.Application.Workflow.Pipelines.Models;

/// <summary>
/// Declarative error-handling posture for a workflow pipeline.
/// The pipeline declares whether blocking validation issues are advisory (<see cref="Soft"/>) or
/// rejection-triggering (<see cref="Hard"/>), while the invoking UseCase enforces HTTP and persistence outcomes.
/// </summary>
public enum WorkflowErrorPolicy
{
    /// <summary>
    /// Non-blocking / advisory posture: blocking validation issues are reported back to the caller
    /// without rejecting the operation (e.g. incremental draft updates, status/readiness checks, or dry-run verification).
    /// </summary>
    Soft = 0,

    /// <summary>
    /// Strict / blocking posture: blocking validation issues signal that the invoking UseCase should reject
    /// the operation (e.g. finalising a submission into processed storage).
    /// </summary>
    Hard = 1
}
