using EstateDataCollection.Common;
using EstateDataCollection.Domain.Schema;

namespace EstateDataCollection.Application.Validators.Workflow;

/// <summary>
/// Summary of a schema version that declares a custom pipeline key or workflow step overrides.
/// </summary>
public sealed record SchemaWorkflowOverrideSummary(
    string SchemaName,
    int Version,
    Node<SchemaLifecycleState> LifecycleState,
    string PipelineKey,
    IReadOnlyDictionary<string, bool> StepOverrides);