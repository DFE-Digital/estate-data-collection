using EstateDataCollection.Common.Messages;
using EstateDataCollection.Domain.Submission;

namespace EstateDataCollection.Application.Workflow.Engine.Models;

public sealed record WorkflowStepOutcome(
    bool Succeeded,
    bool HaltPipeline = false,
    string? Summary = null,
    bool WasSkipped = false,
    SubmissionProcessOutcome? TraceOutcome = null,
    int ItemsEvaluated = 0,
    int ViolationCount = 0,
    bool SuppressRunnerTrace = false,
    string? TraceSummary = null,
    WorkflowSuspensionRequest? Suspension = null,
    bool IsTransientFailure = false)
{
    public static WorkflowStepOutcome Suspend(
        string waitingForEvent,
        string correlationKey,
        string? resumeAtStepId = null,
        string? entityType = null,
        IReadOnlyDictionary<string, string>? entityRef = null,
        DateTimeOffset? expiresAtUtc = null,
        string? reason = null,
        string? summary = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(waitingForEvent);
        ArgumentException.ThrowIfNullOrWhiteSpace(correlationKey);

        var trimmedEvent = waitingForEvent.Trim();
        var trimmedKey = correlationKey.Trim();
        var effectiveSummary = string.IsNullOrWhiteSpace(summary)
            ? WorkflowMessages.StepSuspendedAwaitingExternal(trimmedEvent, trimmedKey)
            : summary.Trim();

        return new WorkflowStepOutcome(
            Succeeded: true,
            HaltPipeline: true,
            Summary: effectiveSummary,
            WasSkipped: false,
            TraceOutcome: SubmissionProcessOutcome.AwaitingExternal,
            ItemsEvaluated: 1,
            ViolationCount: 0,
            SuppressRunnerTrace: false,
            TraceSummary: effectiveSummary,
            Suspension: new WorkflowSuspensionRequest(
                WaitingForEvent: trimmedEvent,
                CorrelationKey: trimmedKey,
                ResumeAtStepId: string.IsNullOrWhiteSpace(resumeAtStepId) ? null : resumeAtStepId.Trim(),
                EntityType: string.IsNullOrWhiteSpace(entityType) ? null : entityType.Trim(),
                EntityRef: entityRef,
                ExpiresAtUtc: expiresAtUtc,
                Reason: string.IsNullOrWhiteSpace(reason) ? effectiveSummary : reason.Trim()));
    }
}
