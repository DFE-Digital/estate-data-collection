using System.Collections.Frozen;
using System.ComponentModel.DataAnnotations;
using EstateDataCollection.Common.Markers;
using EstateDataCollection.Domain.Files;
using EstateDataCollection.Domain.Schema;

namespace EstateDataCollection.Application.Models.Options;

/// <summary>
/// Consolidated platform configuration for submission binary file attachment management (ADR 0007, ADR 0023, ADR 0033).
/// Governs storage provider selection, global kill-switches, monotonic platform ceilings, SAS lifetimes,
/// download controls, read-audit verbosity, and the platform-wide security allowlist.
/// </summary>
public sealed class FileManagementOptions : IOption<FileManagementOptions>
{
    public static string SectionName => "Files";

    /// <summary>
    /// Extensions unconditionally blocked by platform security policy (executables, scripts, macro-enabled
    /// Office formats, active SVG markup, and raw/nested archives). Cannot be overridden by any schema or config.
    /// </summary>
    public static readonly FrozenSet<string> AlwaysDeniedExtensions = new[]
    {
        // Executables & libraries
        ".exe", ".dll", ".com", ".scr", ".pif", ".msi", ".msp", ".msu", ".cpl", ".ocx", ".sys", ".drv", ".apk", ".dmg", ".pkg", ".app",
        // Scripts & active shells
        ".bat", ".cmd", ".ps1", ".psm1", ".psd1", ".sh", ".bash", ".zsh", ".vbs", ".vbe", ".js", ".jse", ".mjs", ".cjs", ".wsf", ".wsh", ".hta", ".reg", ".inf", ".lnk",
        // Macro-enabled Office documents
        ".docm", ".dotm", ".xlsm", ".xltm", ".xlam", ".pptm", ".potm", ".ppam", ".ppsm", ".sldm",
        // Active web / vector XSS formats
        ".svg", ".svgz", ".html", ".htm", ".xhtml", ".mhtml", ".mht",
        // General / password-protectable archives
        ".zip", ".rar", ".7z", ".tar", ".gz", ".tgz", ".bz2", ".xz", ".cab", ".iso", ".jar", ".war", ".ear"
    }.ToFrozenSet(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Default platform-approved file extensions mapped to their allowed declared/detected MIME content types.
    /// </summary>
    public static readonly FrozenDictionary<string, IReadOnlyList<string>> DefaultAllowedFileTypes =
        new Dictionary<string, IReadOnlyList<string>>(StringComparer.OrdinalIgnoreCase)
        {
            // Images
            [".jpg"] = ["image/jpeg"],
            [".jpeg"] = ["image/jpeg"],
            [".png"] = ["image/png"],
            [".webp"] = ["image/webp"],
            [".heic"] = ["image/heic", "image/heif"],
            [".heif"] = ["image/heif", "image/heic"],
            [".tif"] = ["image/tiff"],
            [".tiff"] = ["image/tiff"],
            // Documents
            [".pdf"] = ["application/pdf"],
            // Office / Tabular
            [".docx"] = ["application/vnd.openxmlformats-officedocument.wordprocessingml.document"],
            [".xlsx"] = ["application/vnd.openxmlformats-officedocument.spreadsheetml.sheet"],
            [".pptx"] = ["application/vnd.openxmlformats-officedocument.presentationml.presentation"],
            [".csv"] = ["text/csv", "application/csv", "text/plain"],
            // Building / CAD / GIS
            [".dwg"] = ["application/acad", "image/vnd.dwg", "application/x-acad", "application/octet-stream"],
            [".dxf"] = ["image/vnd.dxf", "application/dxf", "text/plain"],
            [".ifc"] = ["application/x-step", "model/ifc", "text/plain"],
            [".geojson"] = ["application/geo+json", "application/json"]
        }.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase);

    [EnumDataType(typeof(FileStorageProviderKind))]
    public FileStorageProviderKind Provider { get; init; } = FileStorageProviderKind.AzureBlob;

    public bool Enabled { get; init; } = true;

    public bool EnableEventGridTriggers { get; init; } = true;

    public bool DefaultSchemaFilesEnabled { get; init; } = false;

    [Range(1, 2048)]
    public int MaxFileSizeMb { get; init; } = 50;

    [Range(1, 20480)]
    public int MaxSubmissionTotalSizeMb { get; init; } = 500;

    [Range(1, 10000)]
    public int MaxFilesPerSubmission { get; init; } = 100;

    [Range(1, 50000)]
    public int MaxTotalEnvelopesPerSubmission { get; init; } = 500;

    [Range(5, 60)]
    public int SasExpiryMinutes { get; init; } = 15;

    [Range(5, 110)]
    public int UserDelegationKeyCacheMinutes { get; init; } = 45;

    [Range(1, 1440)]
    public int ScanTimeoutMinutes { get; init; } = 30;

    public bool AllowClientMetadata { get; init; } = true;

    [Range(0, 100)]
    public int MaxClientMetadataEntries { get; init; } = 20;

    [Range(10, 100000)]
    public int MaxOfficeZipEntries { get; init; } = 10000;

    public bool AllowGpsMetadataExtraction { get; init; } = false;

    public bool BlockOnPendingFiles { get; init; } = true;

    [EnumDataType(typeof(RejectedFileFinalisationPolicy))]
    public RejectedFileFinalisationPolicy DefaultUnsafeFilePolicy { get; init; } =
        RejectedFileFinalisationPolicy.AllowAutoDeleted;

    [EnumDataType(typeof(RejectedFileFinalisationPolicy))]
    public RejectedFileFinalisationPolicy DefaultInvalidFilePolicy { get; init; } =
        RejectedFileFinalisationPolicy.AllowAutoDeleted;

    public bool IncludeRejectedMentionsInManifest { get; init; } = true;

    [EnumDataType(typeof(FileReadAuditMode))]
    public FileReadAuditMode ReadAuditMode { get; init; } = FileReadAuditMode.ResponsesOnly;

    public FileDownloadOptions Download { get; init; } = new();

    /// <summary>
    /// Optional platform override map of allowed file extensions (e.g. <c>".pdf"</c>) to allowed MIME content types.
    /// When omitted or empty, <see cref="DefaultAllowedFileTypes"/> is used.
    /// Entries in <see cref="AlwaysDeniedExtensions"/> are never permitted.
    /// </summary>
    public Dictionary<string, string[]>? AllowedFileTypes { get; init; }

    public long EffectiveMaxFileSizeBytes => (long)MaxFileSizeMb * 1024L * 1024L;

    public long EffectiveMaxSubmissionTotalSizeBytes => (long)MaxSubmissionTotalSizeMb * 1024L * 1024L;

    public long EffectiveDownloadMaxStreamBytes =>
        (long)(Download.MaxStreamSizeMb ?? MaxFileSizeMb) * 1024L * 1024L;

    public IReadOnlyDictionary<string, IReadOnlyList<string>> GetEffectiveAllowedFileTypes()
    {
        if (AllowedFileTypes is not { Count: > 0 })
        {
            return DefaultAllowedFileTypes;
        }

        var result = new Dictionary<string, IReadOnlyList<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var (rawKey, rawMimes) in AllowedFileTypes)
        {
            if (string.IsNullOrWhiteSpace(rawKey))
            {
                continue;
            }

            var ext = SchemaFileCategoryPolicy.NormaliseExtension(rawKey);
            if (AlwaysDeniedExtensions.Contains(ext))
            {
                continue;
            }

            var mimes = (rawMimes ?? [])
                .Where(m => !string.IsNullOrWhiteSpace(m))
                .Select(m => m.Trim().ToLowerInvariant())
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();

            if (mimes.Length > 0)
            {
                result[ext] = mimes;
            }
        }

        return result;
    }

    public EffectiveSchemaFilePolicy ResolveEffectivePolicy(SchemaFilePolicy? schemaPolicy)
    {
        var enabled = schemaPolicy?.Enabled ?? DefaultSchemaFilesEnabled;
        var maxFileSizeMb = Math.Min(schemaPolicy?.MaxFileSizeMb ?? MaxFileSizeMb, MaxFileSizeMb);
        var maxSubmissionTotalSizeMb = Math.Min(
            schemaPolicy?.MaxSubmissionTotalSizeMb ?? MaxSubmissionTotalSizeMb,
            MaxSubmissionTotalSizeMb);
        maxFileSizeMb = Math.Min(maxFileSizeMb, maxSubmissionTotalSizeMb);

        var maxFilesPerSubmission = Math.Min(
            schemaPolicy?.MaxFilesPerSubmission ?? MaxFilesPerSubmission,
            MaxFilesPerSubmission);

        // Monotonic floor: schemas can tighten AllowAutoDeleted -> BlockUntilDismissed, never weaken below platform floor.
        var unsafePolicy = ResolveMonotonicRejectedPolicy(
            DefaultUnsafeFilePolicy,
            schemaPolicy?.UnsafeFileFinalisationPolicy);
        var invalidPolicy = ResolveMonotonicRejectedPolicy(
            DefaultInvalidFilePolicy,
            schemaPolicy?.InvalidFileFinalisationPolicy);

        // Dual opt-in AND gate for GPS extraction.
        var extractGps = AllowGpsMetadataExtraction && (schemaPolicy?.ExtractGpsCoordinates == true);

        return new EffectiveSchemaFilePolicy(
            Enabled: enabled,
            MaxFileSizeMb: maxFileSizeMb,
            MaxFileSizeBytes: (long)maxFileSizeMb * 1024L * 1024L,
            MaxSubmissionTotalSizeMb: maxSubmissionTotalSizeMb,
            MaxSubmissionTotalSizeBytes: (long)maxSubmissionTotalSizeMb * 1024L * 1024L,
            MaxFilesPerSubmission: maxFilesPerSubmission,
            MaxTotalEnvelopesPerSubmission: MaxTotalEnvelopesPerSubmission,
            UnsafeFileFinalisationPolicy: unsafePolicy,
            InvalidFileFinalisationPolicy: invalidPolicy,
            ExtractGpsCoordinates: extractGps,
            SchemaAllowedExtensions: schemaPolicy?.AllowedExtensions,
            Categories: schemaPolicy?.Categories);
    }

    public static RejectedFileFinalisationPolicy ResolveMonotonicRejectedPolicy(
        RejectedFileFinalisationPolicy platformFloor,
        RejectedFileFinalisationPolicy? schemaRequested)
    {
        if (platformFloor == RejectedFileFinalisationPolicy.BlockUntilDismissed)
        {
            return RejectedFileFinalisationPolicy.BlockUntilDismissed;
        }

        return schemaRequested ?? platformFloor;
    }
}

public sealed class FileDownloadOptions
{
    public bool Enabled { get; init; } = false;
    public bool DraftOnly { get; init; } = true;
    public int? MaxStreamSizeMb { get; init; }
}

public sealed record EffectiveSchemaFilePolicy(
    bool Enabled,
    int MaxFileSizeMb,
    long MaxFileSizeBytes,
    int MaxSubmissionTotalSizeMb,
    long MaxSubmissionTotalSizeBytes,
    int MaxFilesPerSubmission,
    int MaxTotalEnvelopesPerSubmission,
    RejectedFileFinalisationPolicy UnsafeFileFinalisationPolicy,
    RejectedFileFinalisationPolicy InvalidFileFinalisationPolicy,
    bool ExtractGpsCoordinates,
    IReadOnlyList<string>? SchemaAllowedExtensions,
    IReadOnlyList<SchemaFileCategoryPolicy>? Categories);
