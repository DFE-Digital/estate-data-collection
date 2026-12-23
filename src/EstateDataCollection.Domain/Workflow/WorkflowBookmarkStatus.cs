using System.Text.Json.Serialization;
using EstateDataCollection.Common.Converters;

namespace EstateDataCollection.Domain.Workflow;

/// <summary>
/// Lifecycle status for a persisted <see cref="WorkflowSuspensionBookmark"/> record (ADR 0031).
/// Bookmarks are retained past completion for support diagnostics and Application Insights trace correlation.
/// </summary>
[JsonConverter(typeof(FallbackStringEnumJsonConverter<WorkflowBookmarkStatus>))]
public enum WorkflowBookmarkStatus
{
    Suspended = 0,
    Resumed = 1,
    TimedOut = 2,
    Cancelled = 3,
    Failed = 4
}
