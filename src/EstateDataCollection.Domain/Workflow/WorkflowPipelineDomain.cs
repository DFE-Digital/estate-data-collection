using System.Text.Json.Serialization;
using EstateDataCollection.Common.Converters;

namespace EstateDataCollection.Domain.Workflow;

/// <summary>
/// High-level functional domain grouping for registered workflow pipelines (ADR 0031, ADR 0032).
/// Used to organise pipeline catalogs in <c>GET /api/workflows</c> and Admin UI.
/// </summary>
[JsonConverter(typeof(FallbackStringEnumJsonConverter<WorkflowPipelineDomain>))]
public enum WorkflowPipelineDomain
{
    SubmissionPayload = 0,
    FileIngestion = 1,
    FileTriage = 2,
    SchemaGovernance = 3,
    General = 4
}
