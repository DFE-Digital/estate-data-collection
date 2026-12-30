using System.Text.Json.Serialization;
using EstateDataCollection.Common.Converters;

namespace EstateDataCollection.Domain.Workflow;

/// <summary>
/// Projected operational status of an individual pipeline step or continuation branch
/// when inspecting a durable <see cref="WorkflowSuspensionBookmark"/> (ADR 0024, ADR 0031).
/// </summary>
[JsonConverter(typeof(FallbackStringEnumJsonConverter<WorkflowBookmarkStepStatus>))]
public enum WorkflowBookmarkStepStatus
{
    Completed = 0,
    Paused = 1,
    Failed = 2,
    TimedOut = 3,
    Cancelled = 4,
    CannotStartYet = 5,
    NotTaken = 6
}
