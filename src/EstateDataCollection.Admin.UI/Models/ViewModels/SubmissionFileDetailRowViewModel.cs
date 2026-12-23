using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using EstateDataCollection.Common;
using EstateDataCollection.Domain.Files;

namespace EstateDataCollection.Admin.UI.Models.ViewModels;

/// <summary>
/// Read-only Admin Operator view model for a permanent <see cref="SubmissionFileEnvelope"/>
/// rendered inside the 4th (<c>Files</c>) tab of <c>/manage/submissions/{id}</c> (ADR 0018, ADR 0023, ADR 0024).
/// </summary>
public sealed record SubmissionFileDetailRowViewModel(
    Guid FileId,
    string FileName,
    string Extension,
    string ContentType,
    string SizeDisplay,
    string CategoryDisplay,
    Node<SubmissionFileStatus> Status,
    string StatusTagCssClass,
    Node<FileScanVerdict> Verdict,
    string VerdictTagCssClass,
    string Sha256Display,
    string DefenderCorrelationId,
    string MalwareNamesDisplay,
    string QuarantinePathDisplay,
    string FailureDetailDisplay,
    string ExtractedMetadataSummary,
    string CreatedAtDisplay,
    string UpdatedAtDisplay,
    string RawEnvelopeJson)
{
    private static readonly JsonSerializerOptions PrettyJsonOptions = new()
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    public bool HasMalwareNames => !string.IsNullOrWhiteSpace(MalwareNamesDisplay);
    public bool HasQuarantinePath => !string.IsNullOrWhiteSpace(QuarantinePathDisplay);
    public bool HasFailureDetail => !string.IsNullOrWhiteSpace(FailureDetailDisplay);
    public bool HasExtractedMetadata => !string.IsNullOrWhiteSpace(ExtractedMetadataSummary);
    public bool HasDefenderCorrelationId => !string.IsNullOrWhiteSpace(DefenderCorrelationId);

    public static SubmissionFileDetailRowViewModel From(SubmissionFileEnvelope env)
    {
        var effectiveStatus = env.GetEffectiveStatus(DateTimeOffset.UtcNow);
        var statusCss = effectiveStatus switch
        {
            SubmissionFileStatus.Ready or SubmissionFileStatus.Promoted => "govuk-tag govuk-tag--green",
            SubmissionFileStatus.AwaitingUpload or SubmissionFileStatus.Scanning or SubmissionFileStatus.PostProcessing => "govuk-tag govuk-tag--blue",
            SubmissionFileStatus.Unsafe or SubmissionFileStatus.Invalid or SubmissionFileStatus.ScanFailed => "govuk-tag govuk-tag--red",
            SubmissionFileStatus.Expired or SubmissionFileStatus.Deleted => "govuk-tag govuk-tag--grey",
            _ => "govuk-tag govuk-tag--grey"
        };

        var verdictCss = env.ScanVerdict switch
        {
            FileScanVerdict.Clean => "govuk-tag govuk-tag--green",
            FileScanVerdict.Malicious => "govuk-tag govuk-tag--red",
            FileScanVerdict.Pending => "govuk-tag govuk-tag--blue",
            _ => "govuk-tag govuk-tag--orange"
        };

        var metadataParts = new List<string>();
        if (env.ExtractedMetadata is { } meta)
        {
            if (meta.Width.HasValue && meta.Height.HasValue)
            {
                metadataParts.Add($"{meta.Width.Value}×{meta.Height.Value}px");
            }
            if (!string.IsNullOrWhiteSpace(meta.Orientation))
            {
                metadataParts.Add($"Orientation: {meta.Orientation}");
            }
            if (meta.PageCount.HasValue)
            {
                metadataParts.Add($"{meta.PageCount.Value} page(s)");
            }
            if (meta.IsEncrypted == true)
            {
                metadataParts.Add("Encrypted");
            }
            if (meta.HasDigitalSignature == true)
            {
                metadataParts.Add("Digitally signed");
            }
            if (!string.IsNullOrWhiteSpace(meta.CameraMake) || !string.IsNullOrWhiteSpace(meta.CameraModel))
            {
                metadataParts.Add($"Camera: {string.Join(" ", new[] { meta.CameraMake, meta.CameraModel }.Where(s => !string.IsNullOrWhiteSpace(s)))}");
            }
            if (meta.Latitude.HasValue && meta.Longitude.HasValue)
            {
                metadataParts.Add($"GPS: {meta.Latitude.Value:F5}, {meta.Longitude.Value:F5}");
            }
        }

        return new SubmissionFileDetailRowViewModel(
            FileId: env.FileId,
            FileName: env.SanitisedFileName,
            Extension: env.Extension,
            ContentType: env.DetectedContentType ?? env.DeclaredContentType,
            SizeDisplay: SubmissionDetailViewModel.FormatBytes(env.EffectiveSizeBytes),
            CategoryDisplay: string.IsNullOrWhiteSpace(env.Category) ? "—" : env.Category,
            Status: (Node<SubmissionFileStatus>)effectiveStatus,
            StatusTagCssClass: statusCss,
            Verdict: (Node<FileScanVerdict>)env.ScanVerdict,
            VerdictTagCssClass: verdictCss,
            Sha256Display: string.IsNullOrWhiteSpace(env.OriginalSha256) ? "—" : env.OriginalSha256,
            DefenderCorrelationId: env.DefenderCorrelationId ?? string.Empty,
            MalwareNamesDisplay: env.MalwareNamesFound is { Count: > 0 } ? string.Join(", ", env.MalwareNamesFound) : string.Empty,
            QuarantinePathDisplay: env.QuarantineBlobName ?? string.Empty,
            FailureDetailDisplay: env.InternalFailureDetail ?? env.PublicFailureReason ?? string.Empty,
            ExtractedMetadataSummary: string.Join(" · ", metadataParts),
            CreatedAtDisplay: env.CreatedAtUtc.ToUniversalTime().ToString("yyyy-MM-dd HH:mm:ss 'UTC'", CultureInfo.InvariantCulture),
            UpdatedAtDisplay: env.UpdatedAtUtc.ToUniversalTime().ToString("yyyy-MM-dd HH:mm:ss 'UTC'", CultureInfo.InvariantCulture),
            RawEnvelopeJson: JsonSerializer.Serialize(env, PrettyJsonOptions));
    }
}
