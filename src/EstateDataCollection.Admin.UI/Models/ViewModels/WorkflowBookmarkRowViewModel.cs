using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using EstateDataCollection.Application.UseCases.Workflow.GetWorkflowBookmarks;
using EstateDataCollection.Common;
using EstateDataCollection.Common.Routing;
using EstateDataCollection.Domain.Workflow;

namespace EstateDataCollection.Admin.UI.Models.ViewModels;

/// <summary>
/// Read-only Admin Operator view model for a persisted <see cref="WorkflowSuspensionBookmark"/>
/// rendered on <c>/manage/workflow/bookmarks</c> (ADR 0018, ADR 0031).
/// </summary>
public sealed record WorkflowBookmarkRowViewModel(
    string PipelineName,
    string SuspendedAtStepId,
    string PausedAtStepDisplay,
    string WaitingForEvent,
    string CorrelationKey,
    string ShortCorrelationKey,
    string DetailUrl,
    string PrimaryLinkLabel,
    string AccessibleLinkSuffix,
    string SecondaryIdentifier,
    Node<WorkflowBookmarkStatus> Status,
    string StatusBadgeText,
    string StatusTagCssClass,
    bool IsOverdue,
    string ResumedPipelineName,
    bool HasSubmission,
    string SubmissionIdDisplay,
    string ShortSubmissionId,
    string SubmissionFilesUrl,
    string FileDisplay,
    string OrgKey,
    string OrgSubmissionsUrl,
    string OrgAlertsUrl,
    string SuspendedAtDisplay,
    string SuspendedAtShortDisplay,
    string ExpiresAtDisplay,
    string CompletedAtDisplay,
    string ElapsedDisplay,
    string OriginExecutionIdDisplay,
    string ResumedExecutionIdDisplay,
    string OriginTraceId,
    string ShortOriginTraceId,
    string ResumedTraceId,
    string ShortResumedTraceId,
    string FailureSummary,
    string Reason,
    string RawBookmarkJson)
{
    private static readonly JsonSerializerOptions PrettyJsonOptions = new()
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    public bool HasResumedPipeline => !string.IsNullOrWhiteSpace(ResumedPipelineName);
    public bool HasFile => !string.IsNullOrWhiteSpace(FileDisplay);
    public bool HasOrgKey => !string.IsNullOrWhiteSpace(OrgKey);
    public bool HasSecondaryIdentifier => !string.IsNullOrWhiteSpace(SecondaryIdentifier);
    public bool HasAccessibleLinkSuffix => !string.IsNullOrWhiteSpace(AccessibleLinkSuffix);
    public bool HasExpiresAt => !string.IsNullOrWhiteSpace(ExpiresAtDisplay) && ExpiresAtDisplay != "—";
    public bool HasCompletedAt => !string.IsNullOrWhiteSpace(CompletedAtDisplay) && CompletedAtDisplay != "—";
    public bool HasResumedExecutionId => !string.IsNullOrWhiteSpace(ResumedExecutionIdDisplay);
    public bool HasOriginTraceId => !string.IsNullOrWhiteSpace(OriginTraceId);
    public bool HasResumedTraceId => !string.IsNullOrWhiteSpace(ResumedTraceId);
    public bool HasNoTraceIds => !HasOriginTraceId && !HasResumedTraceId;
    public bool HasFailureSummary => !string.IsNullOrWhiteSpace(FailureSummary);
    public bool HasReason => !string.IsNullOrWhiteSpace(Reason);

    public static WorkflowBookmarkRowViewModel From(WorkflowBookmarkDiagnosticItem item)
    {
        var b = item.Bookmark;

        var statusBadgeText = ResolveStatusBadgeText(b.Status, item.IsOverdue);
        var statusCss = ResolveStatusTagCssClass(b.Status, item.IsOverdue);

        var hasSubmission = item.SubmissionId.HasValue && item.SubmissionId.Value != Guid.Empty;
        var submissionIdDisplay = hasSubmission ? item.SubmissionId!.Value.ToString() : string.Empty;
        var shortSubmissionId = ShortenIdentifier(submissionIdDisplay);
        var submissionFilesUrl = hasSubmission
            ? AppRoutes.AdminUi.SubmissionDetailFiles(item.SubmissionId!.Value)
            : AppRoutes.AdminUi.Submissions;

        var fileDisplay = !string.IsNullOrWhiteSpace(item.FileName)
            ? item.FileName
            : item.FileId.HasValue
                ? ShortenIdentifier(item.FileId.Value.ToString())
                : string.Empty;

        var shortCorrelationKey = ShortenIdentifier(b.CorrelationKey);
        var primaryLinkLabel = !string.IsNullOrWhiteSpace(item.FileName)
            ? item.FileName
            : shortCorrelationKey;
        var secondaryIdentifier = !string.IsNullOrWhiteSpace(item.FileName)
            ? shortCorrelationKey
            : b.PipelineName;
        var accessibleSuffix = !string.IsNullOrWhiteSpace(item.FileName)
            ? $" ({shortCorrelationKey})"
            : string.Empty;

        var orgKey = item.OrgKey ?? string.Empty;
        var orgSubmissionsUrl = !string.IsNullOrWhiteSpace(orgKey)
            ? AppRoutes.AdminUi.SubmissionsFiltered(orgKey: orgKey)
            : AppRoutes.AdminUi.Submissions;
        var orgAlertsUrl = !string.IsNullOrWhiteSpace(orgKey)
            ? AppRoutes.AdminUi.AlertOrganisationDetail(orgKey)
            : AppRoutes.AdminUi.Alerts;

        var originTrace = b.OriginTraceId?.Trim() ?? string.Empty;
        var resumedTrace = b.ResumedTraceId?.Trim() ?? string.Empty;

        var pausedAtStepDisplay = !string.IsNullOrWhiteSpace(item.SuspendedAtStepDisplayName)
            ? item.SuspendedAtStepDisplayName
            : HumaniseSlug(b.SuspendedAtStepId);

        return new WorkflowBookmarkRowViewModel(
            PipelineName: b.PipelineName,
            SuspendedAtStepId: b.SuspendedAtStepId,
            PausedAtStepDisplay: pausedAtStepDisplay,
            WaitingForEvent: b.WaitingForEvent,
            CorrelationKey: b.CorrelationKey,
            ShortCorrelationKey: shortCorrelationKey,
            DetailUrl: AppRoutes.AdminUi.WorkflowBookmarkDetail(b.PipelineName, b.CorrelationKey),
            PrimaryLinkLabel: primaryLinkLabel,
            AccessibleLinkSuffix: accessibleSuffix,
            SecondaryIdentifier: secondaryIdentifier,
            Status: item.Status,
            StatusBadgeText: statusBadgeText,
            StatusTagCssClass: statusCss,
            IsOverdue: item.IsOverdue,
            ResumedPipelineName: b.ResumedPipelineName ?? string.Empty,
            HasSubmission: hasSubmission,
            SubmissionIdDisplay: submissionIdDisplay,
            ShortSubmissionId: shortSubmissionId,
            SubmissionFilesUrl: submissionFilesUrl,
            FileDisplay: fileDisplay,
            OrgKey: orgKey,
            OrgSubmissionsUrl: orgSubmissionsUrl,
            OrgAlertsUrl: orgAlertsUrl,
            SuspendedAtDisplay: b.SuspendedAtUtc.ToUniversalTime()
                .ToString("d MMM yyyy, HH:mm:ss 'UTC'", CultureInfo.InvariantCulture),
            SuspendedAtShortDisplay: b.SuspendedAtUtc.ToUniversalTime()
                .ToString("d MMM yyyy, HH:mm 'UTC'", CultureInfo.InvariantCulture),
            ExpiresAtDisplay: b.ExpiresAtUtc.HasValue
                ? b.ExpiresAtUtc.Value.ToUniversalTime().ToString("d MMM yyyy, HH:mm 'UTC'", CultureInfo.InvariantCulture)
                : "—",
            CompletedAtDisplay: b.CompletedAtUtc.HasValue
                ? b.CompletedAtUtc.Value.ToUniversalTime().ToString("d MMM yyyy, HH:mm:ss 'UTC'", CultureInfo.InvariantCulture)
                : "—",
            ElapsedDisplay: FormatDuration(item.ElapsedDuration),
            OriginExecutionIdDisplay: b.OriginExecutionId.ToString(),
            ResumedExecutionIdDisplay: b.ResumedExecutionId?.ToString() ?? string.Empty,
            OriginTraceId: originTrace,
            ShortOriginTraceId: ShortenIdentifier(originTrace),
            ResumedTraceId: resumedTrace,
            ShortResumedTraceId: ShortenIdentifier(resumedTrace),
            FailureSummary: b.FailureSummary ?? string.Empty,
            Reason: b.Reason ?? string.Empty,
            RawBookmarkJson: JsonSerializer.Serialize(b, PrettyJsonOptions));
    }

    public static string ResolveStatusBadgeText(WorkflowBookmarkStatus status, bool isOverdue) =>
        status switch
        {
            WorkflowBookmarkStatus.Suspended when isOverdue => "Overdue",
            WorkflowBookmarkStatus.Suspended => "Waiting",
            WorkflowBookmarkStatus.Resumed => "Resumed",
            WorkflowBookmarkStatus.TimedOut => "Timed out",
            WorkflowBookmarkStatus.Failed => "Failed",
            WorkflowBookmarkStatus.Cancelled => "Cancelled",
            _ => status.ToString()
        };

    public static string ResolveStatusTagCssClass(WorkflowBookmarkStatus status, bool isOverdue) =>
        status switch
        {
            WorkflowBookmarkStatus.Resumed => "govuk-tag govuk-tag--green",
            WorkflowBookmarkStatus.Suspended when isOverdue => "govuk-tag govuk-tag--red",
            WorkflowBookmarkStatus.Suspended => "govuk-tag govuk-tag--blue",
            WorkflowBookmarkStatus.TimedOut => "govuk-tag govuk-tag--orange",
            WorkflowBookmarkStatus.Failed => "govuk-tag govuk-tag--red",
            WorkflowBookmarkStatus.Cancelled => "govuk-tag govuk-tag--grey",
            _ => "govuk-tag govuk-tag--grey"
        };

    public static string FormatDuration(TimeSpan elapsed)
    {
        if (elapsed <= TimeSpan.Zero)
        {
            return "< 1s";
        }

        if (elapsed.TotalSeconds < 60)
        {
            return $"{(int)elapsed.TotalSeconds}s";
        }

        if (elapsed.TotalHours < 1)
        {
            return $"{elapsed.Minutes}m {elapsed.Seconds:D2}s";
        }

        if (elapsed.TotalDays < 1)
        {
            return $"{(int)elapsed.TotalHours}h {elapsed.Minutes:D2}m";
        }

        return $"{(int)elapsed.TotalDays}d {elapsed.Hours}h {elapsed.Minutes:D2}m";
    }

    internal static string ShortenIdentifier(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return string.Empty;
        }

        return value.Length >= 16 ? $"{value[..8]}…{value[^6..]}" : value;
    }

    internal static string HumaniseSlug(string? slug)
    {
        if (string.IsNullOrWhiteSpace(slug))
        {
            return string.Empty;
        }

        var words = slug.Trim().Split(['-', '_'], StringSplitOptions.RemoveEmptyEntries);
        if (words.Length == 0)
        {
            return slug.Trim();
        }

        var joined = string.Join(' ', words).ToLowerInvariant();
        return char.ToUpperInvariant(joined[0]) + joined[1..];
    }
}
