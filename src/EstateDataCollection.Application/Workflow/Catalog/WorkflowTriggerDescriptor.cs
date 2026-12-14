using EstateDataCollection.Application.Workflow.Pipelines.Models;

namespace EstateDataCollection.Application.Workflow.Catalog;

/// <summary>
/// API and catalog boundary representation of an event-based <see cref="WorkflowTriggerBinding"/>.
/// </summary>
public sealed record WorkflowTriggerDescriptor(string EventName);