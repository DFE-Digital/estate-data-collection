using System.Globalization;
using EstateDataCollection.Common.Messages;
using EstateDataCollection.Common.Routing;
using EstateDataCollection.Domain.Submission;

namespace EstateDataCollection.Admin.UI.Models.ViewModels;

public sealed record SubmissionListItemViewModel(
    Guid SubmissionId,
    string ShortSubmissionId,
    string SchemaName,
    int SchemaVersion,
    string SchemaVersionDisplay,
    string DetailUrl,
    string SchemaDetailUrl,
    string LifecycleStateText,
    string LifecycleTagCssClass,
    bool HasIdentifier,
    string IdentifierDisplay,
    int DraftCount,
    int AuditEventCount,
    bool HasLastAuditOutcome,
    string LastAuditSummaryDisplay,
    string LastAuditTagCssClass,
    string CreatedAtDisplay,
    string LastActivityDisplay,
    int FileCount = 0,
    int UnsafeOrFailedFileCount = 0,
    string TotalFileSizeDisplay = "—",
    string? OwnerOrgKey = null)
{
    public bool HasFiles => FileCount > 0;
    public bool HasUnsafeOrFailedFiles => UnsafeOrFailedFileCount > 0;
    public bool HasOwnerOrgKey => !string.IsNullOrWhiteSpace(OwnerOrgKey);
    public string OwnerOrgDisplay => HasOwnerOrgKey ? OwnerOrgKey! : "—";
    public string OwnerOrgFilterUrl => HasOwnerOrgKey
        ? AppRoutes.AdminUi.SubmissionsFiltered(orgKey: OwnerOrgKey)
        : AppRoutes.AdminUi.Submissions;
    public static string MapAuditOutcomeTagCss(SubmissionAuditOutcomeStatus? status)
    {
        return status switch
        {
            SubmissionAuditOutcomeStatus.Succeeded
                or SubmissionAuditOutcomeStatus.ReadyToFinalise
                or SubmissionAuditOutcomeStatus.Finalised => "govuk-tag govuk-tag--green",
            SubmissionAuditOutcomeStatus.AwaitingExternal => "govuk-tag govuk-tag--blue",
            SubmissionAuditOutcomeStatus.SavedWithPendingErrors
                or SubmissionAuditOutcomeStatus.DraftPendingErrors
                or SubmissionAuditOutcomeStatus.DraftAwaitingPayload => "govuk-tag govuk-tag--yellow",
            SubmissionAuditOutcomeStatus.Rejected
                or SubmissionAuditOutcomeStatus.Failed => "govuk-tag govuk-tag--red",
            _ => "govuk-tag govuk-tag--grey"
        };
    }

    public static SubmissionListItemViewModel From(SubmissionSummary summary)
    {
        var (stateText, stateCss) = summary.LifecycleState switch
        {
            SubmissionLifecycleState.Finalised => (AdminUiMessages.SubmissionFinalisedText, "govuk-tag govuk-tag--green"),
            SubmissionLifecycleState.Draft => (AdminUiMessages.SubmissionDraftPayloadSavedText, "govuk-tag govuk-tag--blue"),
            SubmissionLifecycleState.AwaitingPayload => (AdminUiMessages.SubmissionDraftAwaitingPayloadText, "govuk-tag govuk-tag--grey"),
            _ => (summary.LifecycleState.ToString(), "govuk-tag govuk-tag--grey")
        };

        var hasIdentifier = !string.IsNullOrWhiteSpace(summary.IdentifierValue);
        var identifierDisplay = hasIdentifier
            ? (!string.IsNullOrWhiteSpace(summary.IdentifierType)
                ? $"{summary.IdentifierType}: {summary.IdentifierValue}"
                : summary.IdentifierValue!)
            : AdminUiMessages.IdentifierUnassigned;

        var hasAudit = summary.LastAuditOutcome.HasValue;
        var auditSummary = hasAudit
            ? $"{summary.LastAuditAction}: {summary.LastAuditOutcome!.Value}" +
              (summary.LastAuditHttpStatus.HasValue ? $" ({summary.LastAuditHttpStatus.Value})" : string.Empty)
            : AdminUiMessages.NoneLabel;

        var auditCss = MapAuditOutcomeTagCss(summary.LastAuditOutcome);

        var idText = summary.SubmissionId.ToString();
        var shortId = idText.Length >= 13 ? $"{idText[..8]}…{idText[^4..]}" : idText;

        return new SubmissionListItemViewModel(
            SubmissionId: summary.SubmissionId,
            ShortSubmissionId: shortId,
            SchemaName: summary.SchemaName,
            SchemaVersion: summary.SchemaVersion,
            SchemaVersionDisplay: $"{summary.SchemaName} v{summary.SchemaVersion}",
            DetailUrl: AppRoutes.AdminUi.SubmissionDetail(summary.SubmissionId),
            SchemaDetailUrl: AppRoutes.AdminUi.SchemaDetail(summary.SchemaName, summary.SchemaVersion),
            LifecycleStateText: stateText,
            LifecycleTagCssClass: stateCss,
            HasIdentifier: hasIdentifier,
            IdentifierDisplay: identifierDisplay,
            DraftCount: summary.DraftCount,
            AuditEventCount: summary.AuditEventCount,
            HasLastAuditOutcome: hasAudit,
            LastAuditSummaryDisplay: auditSummary,
            LastAuditTagCssClass: auditCss,
            CreatedAtDisplay: summary.CreatedAtUtc.ToUniversalTime().ToString("yyyy-MM-dd HH:mm 'UTC'", CultureInfo.InvariantCulture),
            LastActivityDisplay: summary.LastActivityAtUtc.ToUniversalTime().ToString("yyyy-MM-dd HH:mm 'UTC'", CultureInfo.InvariantCulture),
            FileCount: summary.FileCount,
            UnsafeOrFailedFileCount: summary.UnsafeOrFailedFileCount,
            TotalFileSizeDisplay: summary.TotalFileBytes > 0 ? SubmissionDetailViewModel.FormatBytes(summary.TotalFileBytes) : "—",
            OwnerOrgKey: summary.OwnerOrgKey);
    }
}
