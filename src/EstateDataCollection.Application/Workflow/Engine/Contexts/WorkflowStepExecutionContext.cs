using System.Diagnostics;
using EstateDataCollection.Application.Workflow.Engine.Interfaces;
using EstateDataCollection.Application.Workflow.Engine.Models;
using EstateDataCollection.Application.Workflow.Pipelines.Models;
using EstateDataCollection.Domain.Schema;

namespace EstateDataCollection.Application.Workflow.Engine.Contexts;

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
    bool PreviousStepSucceeded,
    long StartedTimestamp = 0,
    bool AllowSchemaOperationNarrowing = true)
{
    public string RuntimeAddress => Address.ToString();

    public TimeSpan Elapsed => StartedTimestamp > 0
        ? Stopwatch.GetElapsedTime(StartedTimestamp)
        : TimeSpan.Zero;

    public long ElapsedMilliseconds => (long)Elapsed.TotalMilliseconds;

    public bool IsOperationAllowed(
        WorkflowOperationKind operationKind,
        IReadOnlySet<WorkflowOperationKind>? stepSupportedOperations = null)
    {
        if (stepSupportedOperations is { Count: > 0 } && !stepSupportedOperations.Contains(operationKind))
        {
            return false;
        }

        if (AllowSchemaOperationNarrowing && SchemaStepPolicy?.Operations is { Count: > 0 } allowedOperations)
        {
            var operationName = operationKind.ToString();
            return allowedOperations.Any(op => string.Equals(op, operationName, StringComparison.OrdinalIgnoreCase));
        }

        return true;
    }
}
