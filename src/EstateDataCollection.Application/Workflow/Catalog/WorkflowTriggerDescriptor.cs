using EstateDataCollection.Application.Workflow.Pipelines;
using EstateDataCollection.Application.Workflow.Pipelines.Models;
using EstateDataCollection.Common;

namespace EstateDataCollection.Application.Workflow.Catalog;

/// <summary>
/// API and catalog boundary representation of a <see cref="WorkflowTriggerBinding"/> using <see cref="Node{TEnum}"/> (ADR 0024).
/// </summary>
public sealed record WorkflowTriggerDescriptor(
    Node<WorkflowTriggerKind> Kind,
    string Name);