namespace EstateDataCollection.Application.Models.Files;

/// <summary>
/// Public HTTP request body for <c>POST /api/submissions/{submissionId}/files</c>.
/// </summary>
public sealed record InitFileUploadBodyDto(
    string? FileName,
    string? ContentType,
    long SizeBytes,
    string? Category = null,
    IReadOnlyDictionary<string, string>? ClientMetadata = null,
    string? CorrelationId = null,
    Guid? ClientFileId = null);
