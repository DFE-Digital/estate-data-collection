namespace EstateDataCollection.Application.Models.Files;

/// <summary>
/// Short-lived direct-to-Landing upload URL and required HTTP headers minted for a single file upload.
/// </summary>
public sealed record SasUploadToken(
    Uri UploadUrl,
    DateTimeOffset ExpiresAtUtc,
    string HttpMethod,
    IReadOnlyDictionary<string, string> RequiredHeaders);