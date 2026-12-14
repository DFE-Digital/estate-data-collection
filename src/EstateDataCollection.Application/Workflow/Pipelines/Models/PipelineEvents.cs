namespace EstateDataCollection.Application.Workflow.Pipelines.Models;

/// <summary>
/// Canonical domain and infrastructure event names that can trigger queued pipelines.
/// </summary>
public static class PipelineEvents
{
    public const string SubmissionFinalised = "SubmissionFinalised";
    public const string DraftSchemaUploaded = "IngestDraftSchemaOnBlobCreated";
}