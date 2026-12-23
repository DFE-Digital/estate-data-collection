using System.Text.Json.Serialization;
using EstateDataCollection.Common.Converters;

namespace EstateDataCollection.Domain.Workflow;

/// <summary>
/// Terminal or paused execution status for a workflow pipeline run (ADR 0031).
/// </summary>
[JsonConverter(typeof(FallbackStringEnumJsonConverter<WorkflowRunStatus>))]
public enum WorkflowRunStatus
{
    Completed = 0,
    Failed = 1,
    Suspended = 2
}
