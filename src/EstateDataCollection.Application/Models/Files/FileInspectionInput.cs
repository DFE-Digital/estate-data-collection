namespace EstateDataCollection.Application.Models.Files;

/// <summary>
/// Immutable input metadata and leading header bytes passed into <see cref="Abstraction.Files.IFileValidator"/>
/// and <see cref="Abstraction.Files.IFileInspector"/> plugins during clean file triage (ADR 0033).
/// </summary>
public sealed record FileInspectionInput(
    Guid FileId,
    Guid SubmissionId,
    string SanitisedFileName,
    string Extension,
    string DeclaredContentType,
    long ActualSizeBytes,
    ReadOnlyMemory<byte> HeaderBytes,
    int MaxOfficeZipEntries = 10_000,
    string? DetectedContentType = null);