using EstateDataCollection.Common.Results;

namespace EstateDataCollection.Application.Workflow.Engine.Models;

/// <summary>
/// Result returned by <see cref="WorkflowStepBase.CanRun"/> and workflow security guards indicating
/// whether a workflow step should execute, be skipped, or fail closed (<see cref="IsDenied"/>).
/// </summary>
public readonly record struct StepRunDecision(
    bool Allowed,
    string? SkipReason = null,
    bool RecordTrace = true,
    bool CountsAsFailure = false,
    bool IsDenied = false,
    Error? DenialError = null)
{
    public static StepRunDecision Allow()
    {
        return new StepRunDecision(true);
    }

    public static StepRunDecision Skip(string reason, bool recordTrace = true, bool countsAsFailure = false)
    {
        return new StepRunDecision(false, reason, recordTrace, countsAsFailure);
    }

    public static StepRunDecision Disabled(string reason)
    {
        return new StepRunDecision(false, reason, RecordTrace: false, CountsAsFailure: false);
    }

    /// <summary>
    /// Fail-closed security denial. Causes <c>WorkflowRunner</c> to halt the pipeline immediately
    /// with <c>WorkflowFailedInfo</c> carrying <paramref name="error"/> rather than skipping the step.
    /// </summary>
    public static StepRunDecision Deny(Error error, string? reason = null)
    {
        ArgumentNullException.ThrowIfNull(error);
        var effectiveReason = string.IsNullOrWhiteSpace(reason)
            ? error.Description ?? error.Code
            : reason.Trim();

        return new StepRunDecision(
            Allowed: false,
            SkipReason: effectiveReason,
            RecordTrace: true,
            CountsAsFailure: true,
            IsDenied: true,
            DenialError: error);
    }

    public static implicit operator StepRunDecision(bool allowed)
    {
        return allowed ? Allow() : new StepRunDecision(false);
    }
}
