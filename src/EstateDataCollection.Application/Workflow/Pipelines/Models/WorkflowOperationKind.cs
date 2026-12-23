using EstateDataCollection.Application.Workflow.Engine;
using EstateDataCollection.Application.Workflow.Engine.Contexts;

namespace EstateDataCollection.Application.Workflow.Pipelines.Models;

/// <summary>
/// Semantic lifecycle stage tag carried on <see cref="WorkflowContext"/> for step-level operation filters
/// and draft-versus-finalisation rules.
/// </summary>
public enum WorkflowOperationKind
{
    /// <summary>
    /// Incremental draft payload upload and soft validation prior to finalisation.
    /// </summary>
    SubmissionDraft = 0,

    /// <summary>
    /// Strict submission validation prior to promoting a submission into processed storage.
    /// </summary>
    SubmissionFinalise = 1,

    /// <summary>
    /// Dry-run candidate schema verification and regression fixture evaluation.
    /// </summary>
    SchemaVerify = 2,

    /// <summary>
    /// Automated draft schema ingestion validation.
    /// </summary>
    SchemaIngest = 3,

    /// <summary>
    /// Read-only submission readiness and status inspection against merged draft payloads.
    /// </summary>
    SubmissionStatus = 4,

    /// <summary>
    /// Pre-flight policy, quota, and suspension check executed before minting a file upload SAS token.
    /// </summary>
    FileUploadPreflight = 5,

    /// <summary>
    /// Asynchronous post-upload malware and content triage pipeline triggered by Event Grid verdicts.
    /// </summary>
    FileTriage = 6
}
