using EstateDataCollection.Application.Models.Files;
using EstateDataCollection.Application.Workflow.Engine.Interfaces;
using EstateDataCollection.Domain.Files;

namespace EstateDataCollection.Application.Workflow.ContextItems;

/// <summary>
/// Typed <see cref="IWorkflowContextItem"/> attached by <see cref="Steps.SubmissionFilesEnrichmentWorkflowStep"/>
/// carrying the submission's file envelopes and readiness summary for downstream steps and rules.
/// </summary>
public sealed record SubmissionFilesContextItem(
    IReadOnlyList<SubmissionFileEnvelope> Envelopes,
    SubmissionFilesSummaryDto Summary) : IWorkflowContextItem;
