using EstateDataCollection.Application.Abstraction;
using EstateDataCollection.Application.Workflow.Dispatch.Models;
using EstateDataCollection.Common.Markers;
using EstateDataCollection.Common.Results;
using EstateDataCollection.Domain.Workflow;

namespace EstateDataCollection.Application.Workflow.Dispatch.Interfaces;

/// <summary>
/// Rehydrates fresh domain-backed <see cref="PipelineContextRunInput"/> state from storage when a
/// suspended <see cref="WorkflowSuspensionBookmark"/> resumes (ADR 0031).
/// Avoids fragile serialisation of arbitrary in-memory <c>WorkflowContext</c> object graphs across deployments.
/// </summary>
public interface IWorkflowContextRehydrator : IApplication
{
    /// <summary>
    /// Case-insensitive domain entity discriminator matching <see cref="WorkflowSuspensionBookmark.EntityType"/>
    /// (e.g. <c>"SubmissionFile"</c>).
    /// </summary>
    string EntityType { get; }

    Task<Result<PipelineContextRunInput>> RehydrateAsync(
        WorkflowSuspensionBookmark bookmark,
        IEvent? resumeEvent = null,
        CancellationToken cancellationToken = default);
}
