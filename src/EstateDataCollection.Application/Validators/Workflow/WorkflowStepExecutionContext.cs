using EstateDataCollection.Domain.Schema;

namespace EstateDataCollection.Application.Validators.Workflow;

/// <summary>
/// Per-step runtime invocation metadata computed by a workflow runner and passed to
/// <see cref="IWorkflowStep.CanRun"/>, <see cref="IWorkflowStep.ExecuteAsync"/>, and
/// <see cref="IWorkflowStep.RecordSkipped"/>.
/// </summary>
public sealed record WorkflowStepExecutionContext(
    WorkflowStepAddress Address,
    WorkflowStepBinding Binding,
    WorkflowStepPolicy? SchemaStepPolicy,
    bool EffectiveEnabled,
    bool PreviousStepSucceeded)
{
    public string RuntimeAddress => Address.ToString();

    public bool IsOperationAllowed(
        WorkflowOperationKind operationKind,
        IReadOnlySet<WorkflowOperationKind>? stepSupportedOperations = null)
    {
        if (stepSupportedOperations is { Count: > 0 } && !stepSupportedOperations.Contains(operationKind))
        {
            return false;
        }

        if (SchemaStepPolicy?.Operations is { Count: > 0 } allowedOperations)
        {
            var operationName = operationKind.ToString();
            return allowedOperations.Any(op => string.Equals(op, operationName, StringComparison.OrdinalIgnoreCase));
        }

        return true;
    }
}
