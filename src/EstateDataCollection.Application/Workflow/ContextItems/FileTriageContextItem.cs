using EstateDataCollection.Application.Models.Options;
using EstateDataCollection.Application.Workflow.Engine.Interfaces;
using EstateDataCollection.Domain.Files;
using EstateDataCollection.Domain.Schema;

namespace EstateDataCollection.Application.Workflow.ContextItems;

/// <summary>
/// Typed <see cref="IWorkflowContextItem"/> carried through the <c>file-clean-triage</c>,
/// <c>file-malicious-triage</c>, and <c>file-scan-failed-triage</c> pipelines (ADR 0031, ADR 0033).
/// Implements <see cref="IAsyncDisposable"/> so any bounded local spool stream/temp file is deterministically
/// cleaned up when <see cref="Engine.Runners.WorkflowRunner"/> completes.
/// </summary>
public sealed class FileTriageContextItem : IWorkflowContextItem, IAsyncDisposable
{
    public const int InMemoryBufferThresholdBytes = 4 * 1024 * 1024; // 4 MB
    public const int MaxHeaderBytes = 64 * 1024; // 64 KB

    private Stream? _bufferedContentStream;
    private string? _tempFilePath;

    public required SubmissionFileEnvelope Envelope { get; init; }
    public IReadOnlyList<SubmissionFileEnvelope> ExistingSubmissionEnvelopes { get; init; } = [];
    public SchemaFilePolicy? EffectiveFilePolicy { get; init; }
    public required FileManagementOptions FileOptions { get; init; }

    // Defender verdict inputs
    public FileScanVerdict Verdict { get; init; }
    public string? ScannedETag { get; init; }
    public string? DefenderCorrelationId { get; init; }
    public IReadOnlyList<string>? MalwareNames { get; init; }
    public string? ScanFailureDetail { get; init; }
    public DateTimeOffset OccurredAtUtc { get; init; } = DateTimeOffset.UtcNow;

    // Populated by file-stream-integrity
    public long? VerifiedSizeBytes { get; set; }
    public string? VerifiedSha256 { get; set; }
    public ReadOnlyMemory<byte> HeaderBytes { get; set; } = ReadOnlyMemory<byte>.Empty;
    public bool IsETagMismatch { get; set; }
    public bool IsMissingFromLanding { get; set; }

    // Populated by file-content-validation & file-metadata-inspection
    public string? DetectedContentType { get; set; }
    public FileExtractedMetadata? ExtractedMetadata { get; set; }

    // Populated by malicious / cleanup / flag steps
    public string? QuarantineBlobName { get; set; }
    public bool LandingDeleted { get; set; }
    public bool SecurityFlagRecorded { get; set; }

    // Rejection & failure classification
    public bool IsTransientFailure { get; set; }
    public FilePublicFailureCode? RejectionCode { get; set; }
    public string? RejectionPublicReason { get; set; }
    public string? RejectionInternalDetail { get; set; }

    public bool HasBufferedContent => _bufferedContentStream is not null;

    public void AttachBufferedContent(Stream seekableStream, string? tempFilePath = null)
    {
        ArgumentNullException.ThrowIfNull(seekableStream);
        _bufferedContentStream = seekableStream;
        _tempFilePath = tempFilePath;
    }

    /// <summary>
    /// Returns a non-owning seekable view over the verified binary content (rewound to position 0).
    /// Closing the returned wrapper leaves the underlying buffered stream open for subsequent steps and Core upload.
    /// </summary>
    public Stream? OpenSeekableContentView()
    {
        if (_bufferedContentStream is null)
        {
            return null;
        }

        if (_bufferedContentStream.CanSeek)
        {
            _bufferedContentStream.Position = 0;
        }

        return new NonClosingStreamWrapper(_bufferedContentStream);
    }

    public async ValueTask DisposeAsync()
    {
        if (_bufferedContentStream is not null)
        {
            await _bufferedContentStream.DisposeAsync();
            _bufferedContentStream = null;
        }

        if (!string.IsNullOrWhiteSpace(_tempFilePath))
        {
            try
            {
                if (File.Exists(_tempFilePath))
                {
                    File.Delete(_tempFilePath);
                }
            }
            catch
            {
                // Best-effort cleanup of temp spool file.
            }
            finally
            {
                _tempFilePath = null;
            }
        }
    }

    private sealed class NonClosingStreamWrapper(Stream inner) : Stream
    {
        public override bool CanRead => inner.CanRead;
        public override bool CanSeek => inner.CanSeek;
        public override bool CanWrite => false;
        public override long Length => inner.Length;

        public override long Position
        {
            get => inner.Position;
            set => inner.Position = value;
        }

        public override void Flush() => inner.Flush();
        public override int Read(byte[] buffer, int offset, int count) => inner.Read(buffer, offset, count);
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
            inner.ReadAsync(buffer, cancellationToken);
        public override long Seek(long offset, SeekOrigin origin) => inner.Seek(offset, origin);
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
