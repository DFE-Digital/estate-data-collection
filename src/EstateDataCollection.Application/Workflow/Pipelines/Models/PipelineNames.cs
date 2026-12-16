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
    public const string FileUploadPreflight = "file-upload-preflight";
    public const string FileCleanTriage = "file-clean-triage";
    public const string FileMaliciousTriage = "file-malicious-triage";
    public const string FileScanFailedTriage = "file-scan-failed-triage";
}