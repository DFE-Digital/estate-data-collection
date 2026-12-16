using EstateDataCollection.Domain.Files;

namespace EstateDataCollection.Application.Models.Files;

/// <summary>
/// Persisted file envelope paired with its Azure Blob Storage ETag for optimistic concurrency (<c>IfMatch</c>)
/// and HTTP <c>ETag</c> / <c>304 Not Modified</c> caching.
/// </summary>
public sealed record SubmissionFileRecord(
    SubmissionFileEnvelope Envelope,
    string? ETag);