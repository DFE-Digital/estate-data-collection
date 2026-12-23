using EstateDataCollection.Application.Workflow.Engine.Contexts;
using EstateDataCollection.Application.Workflow.Engine.Models;
using EstateDataCollection.Application.Workflow.Pipelines.Models;
using EstateDataCollection.Common.Markers;

namespace EstateDataCollection.Application.Workflow.Engine.Interfaces;

/// <summary>
/// Evaluates declarative pipeline-level and step-level actor/security guards during
/// <c>WorkflowRunner</c>'s <c>CanRun</c> phase, returning <see cref="StepRunDecision.Deny"/>
/// to fail closed on any unauthorised execution attempt.
/// </summary>
public interface IWorkflowSecurityEvaluator : IApplication
{
    ValueTask<StepRunDecision> EvaluatePipelineAsync(
        WorkflowDefinition definition,
        WorkflowContext context,
        CancellationToken cancellationToken = default);

    ValueTask<StepRunDecision> EvaluateStepAsync(
        IWorkflowStep step,
        WorkflowContext context,
        WorkflowStepExecutionContext stepContext,
        CancellationToken cancellationToken = default);
}
