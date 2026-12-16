using System.Text.Json.Serialization;
using EstateDataCollection.Application.Models.Files;

namespace EstateDataCollection.Application.UseCases.Files.InitFileUpload;

/// <summary>
/// Response returned by <c>POST /api/submissions/{submissionId}/files</c> (<c>202 Accepted</c>).
/// Supplies the short-lived direct-to-Landing SAS URL, required headers, permanent file envelope projection,
/// and status polling location.
/// </summary>
public sealed record InitFileUploadResult(
    SubmissionFilePublicDto File,
    Uri UploadUrl,
    string UploadHttpMethod,
    IReadOnlyDictionary<string, string> RequiredHeaders,
    DateTimeOffset UploadExpiresAtUtc,
    string StatusUrl,
    int RetryAfterSeconds,
    [property: JsonIgnore] string? ETag = null);
