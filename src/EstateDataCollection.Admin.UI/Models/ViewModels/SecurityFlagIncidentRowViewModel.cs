using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using EstateDataCollection.Common;
using EstateDataCollection.Common.Routing;
using EstateDataCollection.Domain.Files;

namespace EstateDataCollection.Admin.UI.Models.ViewModels;

/// <summary>
/// Read-only Admin Operator view model for an individual append-only <see cref="OrganisationSecurityFlag"/>
/// incident record. Quarantine blob references are displayed strictly as non-clickable text (never downloaded from Admin).
/// </summary>
public sealed record SecurityFlagIncidentRowViewModel(
    Guid EventId,
    string OccurredAtDisplay,
    string OrgKey,
    Guid SubmissionId,
    string ShortSubmissionId,
    string SubmissionFilesUrl,
    Guid FileId,
    string FileName,
    string Extension,
    Node<FileScanVerdict> Verdict,
    string VerdictTagCssClass,
    string DefenderCorrelationId,
    IReadOnlyList<string> MalwareNames,
    string QuarantineBlobName,
    string UploadedByActorId,
    string RawIncidentJson)
{
    private static readonly JsonSerializerOptions PrettyJsonOptions = new()
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    public bool HasDefenderCorrelationId => !string.IsNullOrWhiteSpace(DefenderCorrelationId);
    public bool HasMalwareNames => MalwareNames.Count > 0;
    public bool HasQuarantinePath => !string.IsNullOrWhiteSpace(QuarantineBlobName);
    public bool HasUploadedByActorId => !string.IsNullOrWhiteSpace(UploadedByActorId);

    public static SecurityFlagIncidentRowViewModel From(OrganisationSecurityFlag flag)
    {
        var verdictCss = flag.Verdict switch
        {
            FileScanVerdict.Malicious => "govuk-tag govuk-tag--red",
            FileScanVerdict.Clean => "govuk-tag govuk-tag--green",
            FileScanVerdict.Pending => "govuk-tag govuk-tag--blue",
            _ => "govuk-tag govuk-tag--orange"
        };

        var subText = flag.SubmissionId.ToString();
        var shortSubId = subText.Length >= 13 ? $"{subText[..8]}…{subText[^4..]}" : subText;

        var malwareNames = (flag.MalwareNamesFound ?? [])
            .Where(m => !string.IsNullOrWhiteSpace(m))
            .Select(m => m.Trim())
            .ToArray();

        return new SecurityFlagIncidentRowViewModel(
            EventId: flag.EventId,
            OccurredAtDisplay: flag.OccurredAtUtc.ToUniversalTime()
                .ToString("yyyy-MM-dd HH:mm:ss 'UTC'", CultureInfo.InvariantCulture),
            OrgKey: flag.OrgKey,
            SubmissionId: flag.SubmissionId,
            ShortSubmissionId: shortSubId,
            SubmissionFilesUrl: AppRoutes.AdminUi.SubmissionDetailFiles(flag.SubmissionId),
            FileId: flag.FileId,
            FileName: flag.SanitisedFileName,
            Extension: flag.Extension,
            Verdict: flag.Verdict.ToNode(),
            VerdictTagCssClass: verdictCss,
            DefenderCorrelationId: flag.DefenderCorrelationId ?? string.Empty,
            MalwareNames: malwareNames,
            QuarantineBlobName: flag.QuarantineBlobName ?? string.Empty,
            UploadedByActorId: flag.UploadedByActorId ?? string.Empty,
            RawIncidentJson: JsonSerializer.Serialize(flag, PrettyJsonOptions));
    }
}
