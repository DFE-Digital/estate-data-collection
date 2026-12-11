namespace EstateDataCollection.Application.Validators.Workflow;

/// <summary>
/// Result returned by <see cref="WorkflowStepBase.CanRun"/> indicating whether a workflow step
/// should execute or be skipped (with an optional human-readable skip reason and trace behaviour).
/// </summary>
public readonly record struct StepRunDecision(
    bool Allowed,
    string? SkipReason = null,
    bool RecordTrace = true,
    bool CountsAsFailure = false)
{
    public static StepRunDecision Allow() => new(true);

    public static StepRunDecision Skip(string reason, bool recordTrace = true, bool countsAsFailure = false) =>
        new(false, reason, recordTrace, countsAsFailure);

    public static StepRunDecision Disabled(string reason) =>
        new(false, reason, RecordTrace: false, CountsAsFailure: false);

    public static implicit operator StepRunDecision(bool allowed) =>
        allowed ? Allow() : new StepRunDecision(false);
}
