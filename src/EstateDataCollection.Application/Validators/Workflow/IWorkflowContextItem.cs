namespace EstateDataCollection.Application.Validators.Workflow;

/// <summary>
/// Marker interface for strongly-typed state attached to a <see cref="WorkflowContext"/>.
/// Allows workflows and runners to build up flow-specific state incrementally without
/// coupling unrelated steps to submission-specific properties.
/// </summary>
public interface IWorkflowContextItem;
