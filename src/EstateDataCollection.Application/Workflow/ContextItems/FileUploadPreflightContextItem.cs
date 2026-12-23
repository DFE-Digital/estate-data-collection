using EstateDataCollection.Application.Abstraction.Files;
using EstateDataCollection.Application.Models.Files;
using EstateDataCollection.Application.Workflow.Engine.Interfaces;
using EstateDataCollection.Domain.Files;

namespace EstateDataCollection.Application.Workflow.ContextItems;

/// <summary>
/// Typed workflow context item carrying upload initiation inputs, existing submission envelopes,
/// and validated pre-flight results across <c>file-upload-preflight</c> steps (ADR 0031, ADR 0033).
/// </summary>
public sealed class FileUploadPreflightContextItem : IWorkflowContextItem
{
    public required Guid SubmissionId { get; init; }
    public required Guid FileId { get; init; }
    public required string? FileName { get; init; }
    public required string? ContentType { get; init; }
    public required long SizeBytes { get; init; }
    public string? Category { get; init; }
    public IReadOnlyDictionary<string, string>? ClientMetadata { get; init; }
    public required string OwnerOrgKey { get; init; }
    public string? UploadedByActorId { get; init; }
    public string? CorrelationId { get; init; }
    public required IReadOnlyList<SubmissionFileEnvelope> ExistingEnvelopes { get; init; }
    public required DateTimeOffset UtcNow { get; init; }

    /// <summary>
    /// Populated by <c>file-policy-validation</c> once policy checks succeed.
    /// </summary>
    public ValidatedFileUploadPolicyInput? ValidatedInput { get; set; }

    /// <summary>
    /// Populated by <c>file-await-external-scan</c> with the upload SAS expiry timestamp.
    /// </summary>
    public DateTimeOffset? UploadExpiresAtUtc { get; set; }
}
