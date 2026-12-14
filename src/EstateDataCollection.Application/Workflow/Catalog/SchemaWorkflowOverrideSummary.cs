using EstateDataCollection.Common;
using EstateDataCollection.Domain.Schema;

namespace EstateDataCollection.Application.Workflow.Catalog;

/// <summary>
/// Summary of a schema version that declares per-step workflow activation or configuration overrides.
/// </summary>
public sealed record SchemaWorkflowOverrideSummary(
    string SchemaName,
    int Version,
    Node<SchemaLifecycleState> LifecycleState,
    string ContractGroup,
    IReadOnlyDictionary<string, bool> StepOverrides);
