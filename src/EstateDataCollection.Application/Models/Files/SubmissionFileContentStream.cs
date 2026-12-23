namespace EstateDataCollection.Application.Models.Files;

/// <summary>
/// Non-buffered readable content stream paired with its verified MIME type, length, and ETag.
/// </summary>
public sealed record SubmissionFileContentStream(
    Stream Content,
    string ContentType,
    long ContentLength,
    string FileName,
    string? ETag) : IAsyncDisposable
{
    public ValueTask DisposeAsync() => Content.DisposeAsync();
}