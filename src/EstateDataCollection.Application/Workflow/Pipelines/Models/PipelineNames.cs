namespace EstateDataCollection.Application.Workflow.Pipelines.Models;

/// <summary>
/// Canonical names for built-in workflow pipelines.
/// </summary>
public static class PipelineNames
{
    public const string SubmissionDraft = "submission-draft";
    public const string SubmissionStatus = "submission-status";
    public const string SubmissionFinalise = "submission-finalise";
    public const string SchemaVerify = "schema-verify";
}