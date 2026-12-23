using EstateDataCollection.Application.Workflow.Engine;
using EstateDataCollection.Application.Workflow.Engine.Models;
using EstateDataCollection.Application.Workflow.Pipelines.Models;
using EstateDataCollection.Domain.Workflow;

namespace EstateDataCollection.Application.Workflow.Pipelines.Interfaces;

/// <summary>
/// Declarative contract for an in-code workflow pipeline definition.
/// Each built-in pipeline lives in its own file declaring its <see cref="Name"/>, <see cref="Mode"/>,
/// <see cref="Triggers"/>, and inline <see cref="Steps"/>, and is auto-discovered via DI assembly scanning (ADR 0011).
/// </summary>
public interface IBuiltInPipeline
{
    /// <summary>
    /// Unique canonical pipeline name (e.g. <c>submission-draft</c>, <c>submission-finalise</c>, <c>schema-verify</c>).
    /// </summary>
    string Name { get; }

    /// <summary>
    /// Execution mode governing whether the pipeline runs inline (<see cref="WorkflowExecutionMode.Direct"/>)
    /// or asynchronously via queue (<see cref="WorkflowExecutionMode.Queued"/>).
    /// </summary>
    WorkflowExecutionMode Mode { get; }

    /// <summary>
    /// Triggers that invoke or subscribe to this pipeline.
    /// </summary>
    IReadOnlyList<WorkflowTriggerBinding> Triggers { get; }

    /// <summary>
    /// Ordered workflow step bindings executed by this pipeline.
    /// </summary>
    IReadOnlyList<WorkflowStepBinding> Steps { get; }

    /// <summary>
    /// Optional semantic operation stage tag used by step-level operation filters and draft-vs-finalise rules.
    /// </summary>
    WorkflowOperationKind? OperationKind => null;

    /// <summary>
    /// Declarative soft/hard error posture for blocking validation issues produced by this pipeline.
    /// </summary>
    WorkflowErrorPolicy ErrorPolicy => WorkflowErrorPolicy.Hard;

    /// <summary>
    /// Functional domain grouping surfaced in workflow catalog views (ADR 0031, ADR 0032).
    /// </summary>
    WorkflowPipelineDomain Domain => WorkflowPipelineDomain.SubmissionPayload;

    /// <summary>
    /// Optional declarative continuation links describing downstream pipelines awakened when this pipeline suspends (ADR 0031).
    /// </summary>
    IReadOnlyList<WorkflowContinuationBinding>? Continuations => null;
}
