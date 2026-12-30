using System.Text.Json.Serialization;
using EstateDataCollection.Common.Converters;

namespace EstateDataCollection.Domain.Workflow;

/// <summary>
/// Lightweight durable routing and support-forensics bookmark persisted when a workflow step suspends
/// awaiting an external background service or event (ADR 0031).
/// Stores only routing metadata, domain entity references, and W3C trace correlation identifiers
/// (never serialised C# memory graphs or open streams) and is retained via Storage Lifecycle Management
/// for operational investigation and Application Insights correlation.
/// </summary>
public sealed record WorkflowSuspensionBookmark
{
    public const string CurrentBookmarkVersion = "1.0";

    public string BookmarkVersion { get; init; } = CurrentBookmarkVersion;

    public Guid OriginExecutionId { get; init; }

    /// <summary>
    /// W3C distributed trace identifier (<c>Activity.Current?.TraceId</c>) captured when the pipeline suspended,
    /// enabling direct jump-to-trace correlation in Application Insights.
    /// </summary>
    public string? OriginTraceId { get; init; }

    public string PipelineName { get; init; } = string.Empty;

    public string SuspendedAtStepId { get; init; } = string.Empty;

    /// <summary>
    /// Optional target step ID within <see cref="PipelineName"/> for linear mid-pipeline resumption.
    /// Null when resumption branches into a separate continuation pipeline.
    /// </summary>
    public string? ResumeAtStepId { get; init; }

    public string WaitingForEvent { get; init; } = string.Empty;

    public string CorrelationKey { get; init; } = string.Empty;

    public string? EntityType { get; init; }

    public IReadOnlyDictionary<string, string>? EntityRef { get; init; }

    public IReadOnlyDictionary<string, string>? ScopeContext { get; init; }

    public DateTimeOffset SuspendedAtUtc { get; init; }

    public DateTimeOffset? ExpiresAtUtc { get; init; }

    [JsonConverter(typeof(FallbackStringEnumJsonConverter<WorkflowBookmarkStatus>))]
    public WorkflowBookmarkStatus Status { get; init; } = WorkflowBookmarkStatus.Suspended;

    public Guid? ResumedExecutionId { get; init; }

    /// <summary>
    /// W3C trace identifier captured when the bookmark resumed, timed out, cancelled, or failed.
    /// </summary>
    public string? ResumedTraceId { get; init; }

    public string? ResumedPipelineName { get; init; }

    public DateTimeOffset UpdatedAtUtc { get; init; }

    public DateTimeOffset? CompletedAtUtc { get; init; }

    public string? Reason { get; init; }

    public string? FailureSummary { get; init; }

    public bool IsExpiredAt(DateTimeOffset nowUtc) =>
        Status == WorkflowBookmarkStatus.Suspended &&
        ExpiresAtUtc.HasValue &&
        nowUtc >= ExpiresAtUtc.Value;

    public WorkflowSuspensionBookmark MarkResumed(
        Guid resumedExecutionId,
        string? resumedTraceId,
        string? resumedPipelineName,
        DateTimeOffset completedAtUtc,
        string? summary = null) =>
        this with
        {
            Status = WorkflowBookmarkStatus.Resumed,
            ResumedExecutionId = resumedExecutionId,
            ResumedTraceId = resumedTraceId,
            ResumedPipelineName = string.IsNullOrWhiteSpace(resumedPipelineName) ? PipelineName : resumedPipelineName.Trim(),
            UpdatedAtUtc = completedAtUtc,
            CompletedAtUtc = completedAtUtc,
            Reason = summary ?? Reason
        };

    public WorkflowSuspensionBookmark MarkTimedOut(
        DateTimeOffset nowUtc,
        string? traceId = null,
        string? failureSummary = null) =>
        this with
        {
            Status = WorkflowBookmarkStatus.TimedOut,
            ResumedTraceId = traceId ?? ResumedTraceId,
            UpdatedAtUtc = nowUtc,
            CompletedAtUtc = nowUtc,
            FailureSummary = failureSummary ?? "Suspended workflow bookmark expired before external event arrived."
        };

    public WorkflowSuspensionBookmark MarkCancelled(
        DateTimeOffset nowUtc,
        string? traceId = null,
        string? reason = null) =>
        this with
        {
            Status = WorkflowBookmarkStatus.Cancelled,
            ResumedTraceId = traceId ?? ResumedTraceId,
            UpdatedAtUtc = nowUtc,
            CompletedAtUtc = nowUtc,
            Reason = reason ?? "Workflow bookmark was cancelled."
        };

    public WorkflowSuspensionBookmark MarkFailed(
        Guid? executionId,
        string? traceId,
        DateTimeOffset nowUtc,
        string failureSummary,
        string? resumedPipelineName = null) =>
        this with
        {
            Status = WorkflowBookmarkStatus.Failed,
            ResumedExecutionId = executionId ?? ResumedExecutionId,
            ResumedTraceId = traceId ?? ResumedTraceId,
            ResumedPipelineName = string.IsNullOrWhiteSpace(resumedPipelineName)
                ? ResumedPipelineName
                : resumedPipelineName.Trim(),
            UpdatedAtUtc = nowUtc,
            CompletedAtUtc = nowUtc,
            FailureSummary = failureSummary
        };
}
