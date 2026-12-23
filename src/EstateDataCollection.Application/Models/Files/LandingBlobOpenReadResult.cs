namespace EstateDataCollection.Application.Models.Files;

/// <summary>
/// Result of opening a landing blob pinned to Microsoft Defender's scanned ETag (<c>IfMatch</c>).
/// Distinguishes clean reads from TOCTOU ETag mismatches (<c>412</c>), missing blobs (<c>404</c>),
/// and retryable transient storage faults (<c>5xx</c>/<c>429</c>).
/// </summary>
public sealed record LandingBlobOpenReadResult(
    Stream? Content,
    long ContentLength,
    string? ETag,
    bool IsETagMismatch = false,
    bool IsNotFound = false) : IAsyncDisposable
{
    public async ValueTask DisposeAsync()
    {
        if (Content is not null)
        {
            await Content.DisposeAsync();
        }
    }
}