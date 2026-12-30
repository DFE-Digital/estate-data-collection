namespace EstateDataCollection.Application.Models.Files;

/// <summary>
/// Public HTTP request body for <c>POST /api/submissions/{submissionId}/files</c>.
/// </summary>
/// <param name="FileName">Original file name including extension (e.g. <c>raac-photo.jpg</c>).</param>
/// <param name="ContentType">Declared MIME content type (e.g. <c>image/jpeg</c>, <c>application/pdf</c>).</param>
/// <param name="SizeBytes">Declared file size in bytes.</param>
/// <param name="Category">Optional evidence category / tag matching the contract's file policy.</param>
/// <param name="ClientMetadata">Optional key/value client metadata stored alongside the file envelope.</param>
/// <param name="CorrelationId">Optional caller correlation identifier for tracing.</param>
/// <param name="ClientFileId">Optional caller-supplied RFC 9562 UUID version 7 to use as the permanent <c>fileId</c> so payload evidence links can reference it before upload.</param>
public sealed record InitFileUploadBodyDto(
    string? FileName,
    string? ContentType,
    long SizeBytes,
    string? Category = null,
    IReadOnlyDictionary<string, string>? ClientMetadata = null,
    string? CorrelationId = null,
    Guid? ClientFileId = null);
