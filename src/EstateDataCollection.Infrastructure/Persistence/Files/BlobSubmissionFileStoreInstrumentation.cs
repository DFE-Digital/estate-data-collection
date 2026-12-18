using EstateDataCollection.Common.Markers;
using Microsoft.Extensions.Logging;

namespace EstateDataCollection.Infrastructure.Persistence.Files;

public sealed partial class BlobSubmissionFileStoreInstrumentation(
    ILogger<BlobSubmissionFileStore> logger
) : IInstrumentation
{
    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "Saved file envelope {FileId} for submission {SubmissionId} (status={Status}, size={SizeBytes}) at {BlobName}"
    )]
    public partial void EnvelopeSaved(Guid submissionId, Guid fileId, string status, long sizeBytes, string blobName);

    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "Optimistic concurrency conflict saving file envelope {FileId} for submission {SubmissionId}: {Error}"
    )]
    public partial void EnvelopeConcurrencyConflict(Guid submissionId, Guid fileId, string error);

    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "Failed to save file envelope {FileId} for submission {SubmissionId}: {Error}"
    )]
    public partial void EnvelopeSaveFailed(Guid submissionId, Guid fileId, string error);

    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "Failed to read file envelope {FileId} for submission {SubmissionId}: {Error}"
    )]
    public partial void EnvelopeReadFailed(Guid submissionId, Guid fileId, string error);

    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "Failed to list file envelopes for submission {SubmissionId}: {Error}"
    )]
    public partial void EnvelopeListFailed(Guid submissionId, string error);

    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "Failed to read file content {FileId} for submission {SubmissionId}: {Error}"
    )]
    public partial void ContentReadFailed(Guid submissionId, Guid fileId, string error);

    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "Saved verified clean binary content for file {FileId} in submission {SubmissionId} at {BlobName} (sha256={Sha256})"
    )]
    public partial void ContentSaved(Guid submissionId, Guid fileId, string blobName, string sha256);

    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "Failed to save file content {FileId} for submission {SubmissionId}: {Error}"
    )]
    public partial void ContentSaveFailed(Guid submissionId, Guid fileId, string error);

    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "Failed to delete Core draft content {FileId} for submission {SubmissionId}: {Error}"
    )]
    public partial void ContentDeleteFailed(Guid submissionId, Guid fileId, string error);

    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "Failed to read processed file manifest at {BlobName}: {Error}"
    )]
    public partial void ManifestReadFailed(string blobName, string error);
}
