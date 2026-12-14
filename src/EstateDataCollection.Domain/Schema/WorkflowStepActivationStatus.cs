namespace EstateDataCollection.Domain.Schema;

/// <summary>
/// Effective default activation state of a workflow step, pipeline binding, or validation engine
/// in the current host environment.
/// </summary>
public enum WorkflowStepActivationStatus
{
    EnabledByDefault,
    EnabledByInstanceConfig,
    DisabledByDefault,
    DisabledByInstanceConfig,
    Unregistered,
    EnabledByContractGroup,
    DisabledByContractGroup
}
