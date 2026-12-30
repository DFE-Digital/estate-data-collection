using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using EstateDataCollection.Application.UseCases.Workflow.GetWorkflowBookmarkDetail;
using EstateDataCollection.Application.UseCases.Workflow.GetWorkflowBookmarks;
using EstateDataCollection.Common.Results;
using EstateDataCollection.Common.Routing;
using EstateDataCollection.Domain.Workflow;

namespace EstateDataCollection.Admin.UI.Models.ViewModels;

public sealed record WorkflowStepListItemViewModel(
    string MarkerText,
    bool IsBranchAlternative,
    bool IsCurrentStep,
    string AccessiblePrefix,
    string Title,
    string Description,
    string StatusText,
    string StatusTagCssClass,
    string MarkerCssClass)
{
    public bool HasDescription => !string.IsNullOrWhiteSpace(Description);
    public string? AriaCurrentValue => IsCurrentStep ? "step" : null;
}

/// <summary>
/// Read-only Admin Operator presentation ViewModel for a single workflow bookmark detail view
/// rendered on <c>/manage/workflow/bookmarks/{pipelineName}/{correlationKey}</c> (ADR 0018, ADR 0031).
/// </summary>
public sealed record WorkflowBookmarkDetailViewModel(
    AdminPageMeta Page,
    GetWorkflowBookmarkDetailResult? Result,
    Error? PageError = null)
{
    private static readonly JsonSerializerOptions PrettyJsonOptions = new()
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    public ErrorSummaryViewModel? ErrorSummary => ErrorSummaryViewModel.From(PageError);

    public bool HasDetail => Result is not null;

    public bool ShowStorageDisabledNotice => Result is { IsStorageBacked: false };

    public string PipelineName => Result?.Item.Bookmark.PipelineName ?? string.Empty;

    public string Heading => Result is not null ? ResolveHeading(Result.Item) : string.Empty;

    public string StatusBadgeText =>
        Result is not null
            ? WorkflowBookmarkRowViewModel.ResolveStatusBadgeText(Result.Item.Bookmark.Status, Result.Item.IsOverdue)
            : string.Empty;

    public string StatusTagCssClass =>
        Result is not null
            ? WorkflowBookmarkRowViewModel.ResolveStatusTagCssClass(Result.Item.Bookmark.Status, Result.Item.IsOverdue)
            : "govuk-tag govuk-tag--grey";

    public string StatusDetailText => BuildStatusDetailText();

    public bool HasStatusDetailText => !string.IsNullOrWhiteSpace(StatusDetailText);

    public string PausedAtDisplay =>
        Result is not null
            ? Result.Item.Bookmark.SuspendedAtUtc.ToUniversalTime()
                .ToString("d MMM yyyy, HH:mm:ss 'UTC'", CultureInfo.InvariantCulture)
            : "—";

    public bool HasCompletedAt => Result?.Item.Bookmark.CompletedAtUtc.HasValue == true;

    public string CompletedAtDisplay =>
        Result?.Item.Bookmark.CompletedAtUtc is { } completed
            ? completed.ToUniversalTime().ToString("d MMM yyyy, HH:mm:ss 'UTC'", CultureInfo.InvariantCulture)
            : "—";

    public string WaitingForEvent => Result?.Item.Bookmark.WaitingForEvent ?? string.Empty;

    public bool HasWaitingForEvent => !string.IsNullOrWhiteSpace(WaitingForEvent);

    public string ResumedPipelineName => Result?.Item.Bookmark.ResumedPipelineName ?? string.Empty;

    public bool HasResumedPipeline => !string.IsNullOrWhiteSpace(ResumedPipelineName);

    public string OrgKey => Result?.Item.OrgKey ?? string.Empty;

    public bool HasOrgKey => !string.IsNullOrWhiteSpace(OrgKey);

    public string OrgSubmissionsUrl =>
        HasOrgKey
            ? AppRoutes.AdminUi.SubmissionsFiltered(orgKey: OrgKey)
            : AppRoutes.AdminUi.Submissions;

    public bool HasSubmission => Result?.Item.SubmissionId is { } id && id != Guid.Empty;

    public string SubmissionIdDisplay => HasSubmission ? Result!.Item.SubmissionId!.Value.ToString() : string.Empty;

    public string ShortSubmissionId => WorkflowBookmarkRowViewModel.ShortenIdentifier(SubmissionIdDisplay);

    public string SubmissionFilesUrl =>
        HasSubmission
            ? AppRoutes.AdminUi.SubmissionDetailFiles(Result!.Item.SubmissionId!.Value)
            : AppRoutes.AdminUi.Submissions;

    public string SuspendedAtStepId => Result?.Item.Bookmark.SuspendedAtStepId ?? string.Empty;

    public string CorrelationKey => Result?.Item.Bookmark.CorrelationKey ?? string.Empty;

    public string OriginExecutionIdDisplay => Result?.Item.Bookmark.OriginExecutionId.ToString() ?? string.Empty;

    public string ResumedExecutionIdDisplay => Result?.Item.Bookmark.ResumedExecutionId?.ToString() ?? string.Empty;

    public bool HasResumedExecutionId => !string.IsNullOrWhiteSpace(ResumedExecutionIdDisplay);

    public string OriginTraceId => Result?.Item.Bookmark.OriginTraceId?.Trim() ?? string.Empty;

    public bool HasOriginTraceId => !string.IsNullOrWhiteSpace(OriginTraceId);

    public string ResumedTraceId => Result?.Item.Bookmark.ResumedTraceId?.Trim() ?? string.Empty;

    public bool HasResumedTraceId => !string.IsNullOrWhiteSpace(ResumedTraceId);

    public string FailureSummary => Result?.Item.Bookmark.FailureSummary?.Trim() ?? string.Empty;

    public bool HasFailureSummary => !string.IsNullOrWhiteSpace(FailureSummary);

    public string Reason => Result?.Item.Bookmark.Reason?.Trim() ?? string.Empty;

    public bool HasReason => !string.IsNullOrWhiteSpace(Reason);

    public string RawBookmarkJson =>
        _rawJson ??= Result is not null
            ? JsonSerializer.Serialize(Result.Item.Bookmark, PrettyJsonOptions)
            : string.Empty;

    private string? _rawJson;

    public IReadOnlyList<WorkflowStepListItemViewModel> WorkflowSteps =>
        _workflowSteps ??= BuildWorkflowSteps();

    private IReadOnlyList<WorkflowStepListItemViewModel>? _workflowSteps;

    public bool HasWorkflowSteps => WorkflowSteps.Count > 0;

    public static string ResolveHeading(WorkflowBookmarkDiagnosticItem item) =>
        !string.IsNullOrWhiteSpace(item.FileName)
            ? item.FileName
            : WorkflowBookmarkRowViewModel.ShortenIdentifier(item.Bookmark.CorrelationKey);

    private string BuildStatusDetailText()
    {
        if (Result is null)
        {
            return string.Empty;
        }

        var item = Result.Item;
        var b = item.Bookmark;

        if (item.IsOverdue && b.ExpiresAtUtc.HasValue)
        {
            var overdueFor = Result.EvaluatedAtUtc > b.ExpiresAtUtc.Value
                ? Result.EvaluatedAtUtc - b.ExpiresAtUtc.Value
                : TimeSpan.Zero;
            var expiredAt = b.ExpiresAtUtc.Value.ToUniversalTime()
                .ToString("d MMM yyyy, HH:mm 'UTC'", CultureInfo.InvariantCulture);
            var overdueSpan = FormatOverdueSpan(overdueFor);
            return string.IsNullOrEmpty(overdueSpan)
                ? $"expired {expiredAt}"
                : $"by {overdueSpan} — expired {expiredAt}";
        }

        if (b.Status == WorkflowBookmarkStatus.Suspended)
        {
            var waitingFor = WorkflowBookmarkRowViewModel.FormatDuration(item.ElapsedDuration);
            if (b.ExpiresAtUtc.HasValue)
            {
                var expiresAt = b.ExpiresAtUtc.Value.ToUniversalTime()
                    .ToString("d MMM yyyy, HH:mm 'UTC'", CultureInfo.InvariantCulture);
                return $"for {waitingFor} — expires {expiresAt}";
            }

            return $"for {waitingFor}";
        }

        if (b.Status == WorkflowBookmarkStatus.Resumed)
        {
            var elapsed = WorkflowBookmarkRowViewModel.FormatDuration(item.ElapsedDuration);
            return !string.IsNullOrWhiteSpace(b.ResumedPipelineName)
                ? $"completed in {elapsed} via {b.ResumedPipelineName}"
                : $"completed in {elapsed}";
        }

        if (b.Status == WorkflowBookmarkStatus.TimedOut)
        {
            return b.CompletedAtUtc.HasValue
                ? $"at {b.CompletedAtUtc.Value.ToUniversalTime().ToString("d MMM yyyy, HH:mm 'UTC'", CultureInfo.InvariantCulture)}"
                : string.Empty;
        }

        if (b.Status == WorkflowBookmarkStatus.Failed)
        {
            var elapsed = WorkflowBookmarkRowViewModel.FormatDuration(item.ElapsedDuration);
            return !string.IsNullOrWhiteSpace(b.ResumedPipelineName)
                ? $"in {b.ResumedPipelineName} after {elapsed}"
                : $"after {elapsed}";
        }

        return string.Empty;
    }

    private IReadOnlyList<WorkflowStepListItemViewModel> BuildWorkflowSteps()
    {
        if (Result is null)
        {
            return [];
        }

        var list = new List<WorkflowStepListItemViewModel>(
            Result.Steps.Count + Result.ContinuationBranches.Count);

        var bookmark = Result.Item.Bookmark;
        var isOverdue = Result.Item.IsOverdue;

        foreach (var step in Result.Steps)
        {
            var stepStatus = step.Status.Key;
            var description = BuildStepDescription(step, bookmark, isOverdue);
            var (statusText, statusCss) = ResolveStepBadge(stepStatus, isOverdue);

            list.Add(new WorkflowStepListItemViewModel(
                MarkerText: step.Order.ToString(CultureInfo.InvariantCulture),
                IsBranchAlternative: false,
                IsCurrentStep: step.IsCurrentStep,
                AccessiblePrefix: $"Step {step.Order}: ",
                Title: step.DisplayName,
                Description: description,
                StatusText: statusText,
                StatusTagCssClass: statusCss,
                MarkerCssClass: step.IsCurrentStep
                    ? "dfe-step-list__circle dfe-step-list__circle--current"
                    : "dfe-step-list__circle"));
        }

        for (var i = 0; i < Result.ContinuationBranches.Count; i++)
        {
            var branch = Result.ContinuationBranches[i];
            var isAlternative = i > 0;
            var branchStatus = branch.Status.Key;
            var (statusText, statusCss) = ResolveStepBadge(branchStatus, isOverdue: false);

            var title = BuildBranchTitle(branch);
            var description = BuildBranchDescription(branch);
            var markerText = isAlternative
                ? "or"
                : branch.Order.ToString(CultureInfo.InvariantCulture);
            var accessiblePrefix = isAlternative
                ? "Or: "
                : $"Step {branch.Order}, option: ";
            var markerCss = isAlternative
                ? "dfe-step-list__branch-label"
                : branch.IsCurrentStep
                    ? "dfe-step-list__circle dfe-step-list__circle--current"
                    : "dfe-step-list__circle";

            list.Add(new WorkflowStepListItemViewModel(
                MarkerText: markerText,
                IsBranchAlternative: isAlternative,
                IsCurrentStep: branch.IsCurrentStep,
                AccessiblePrefix: accessiblePrefix,
                Title: title,
                Description: description,
                StatusText: statusText,
                StatusTagCssClass: statusCss,
                MarkerCssClass: markerCss));
        }

        return list;
    }

    private static string BuildStepDescription(
        WorkflowBookmarkStepItem step,
        WorkflowSuspensionBookmark bookmark,
        bool isOverdue)
    {
        var baseDesc = step.Description?.Trim() ?? string.Empty;

        if (!string.IsNullOrWhiteSpace(step.DetailNote))
        {
            return string.IsNullOrEmpty(baseDesc)
                ? step.DetailNote.Trim()
                : $"{baseDesc} {step.DetailNote.Trim()}";
        }

        if (step.Status.Key == WorkflowBookmarkStepStatus.Paused && bookmark.ExpiresAtUtc.HasValue)
        {
            var formatted = bookmark.ExpiresAtUtc.Value.ToUniversalTime()
                .ToString("d MMM yyyy, HH:mm 'UTC'", CultureInfo.InvariantCulture);
            var timingNote = isOverdue ? $"Expired {formatted}." : $"Expires {formatted}.";
            return string.IsNullOrEmpty(baseDesc)
                ? timingNote
                : $"{baseDesc} {timingNote}";
        }

        return baseDesc;
    }

    private static string BuildBranchTitle(WorkflowBookmarkContinuationBranchItem branch)
    {
        if (string.Equals(branch.TriggerEventName, "FileScanCleanEvent", StringComparison.OrdinalIgnoreCase))
        {
            return "If clean: clean triage";
        }

        if (string.Equals(branch.TriggerEventName, "FileScanMaliciousEvent", StringComparison.OrdinalIgnoreCase))
        {
            return "If malicious: malicious triage";
        }

        if (string.Equals(branch.TriggerEventName, "FileScanFailedEvent", StringComparison.OrdinalIgnoreCase))
        {
            return "If the scan fails: scan failed triage";
        }

        var friendlyPipeline = WorkflowBookmarkRowViewModel.HumaniseSlug(branch.PipelineName);
        return !string.IsNullOrWhiteSpace(branch.TriggerEventName)
            ? $"On {branch.TriggerEventName}: {friendlyPipeline}"
            : friendlyPipeline;
    }

    private static string BuildBranchDescription(WorkflowBookmarkContinuationBranchItem branch)
    {
        var stepList = branch.Steps.Count > 0
            ? string.Join(", ", branch.Steps.Select(s => s.IsOptIn ? $"{s.DisplayName} (opt-in)" : s.DisplayName))
            : branch.PipelineName;

        if (!string.IsNullOrWhiteSpace(branch.DetailNote))
        {
            return $"{stepList}. {branch.DetailNote.Trim()}";
        }

        return stepList;
    }

    private static (string Text, string CssClass) ResolveStepBadge(
        WorkflowBookmarkStepStatus status,
        bool isOverdue) =>
        status switch
        {
            WorkflowBookmarkStepStatus.Completed => ("Completed", "govuk-tag govuk-tag--green"),
            WorkflowBookmarkStepStatus.Paused when isOverdue => ("Paused here", "govuk-tag govuk-tag--red"),
            WorkflowBookmarkStepStatus.Paused => ("Paused here", "govuk-tag govuk-tag--blue"),
            WorkflowBookmarkStepStatus.Failed => ("Failed", "govuk-tag govuk-tag--red"),
            WorkflowBookmarkStepStatus.TimedOut => ("Timed out", "govuk-tag govuk-tag--orange"),
            WorkflowBookmarkStepStatus.Cancelled => ("Cancelled", "govuk-tag govuk-tag--grey"),
            WorkflowBookmarkStepStatus.NotTaken => ("Not taken", "govuk-tag govuk-tag--grey"),
            _ => ("Cannot start yet", "govuk-tag govuk-tag--grey")
        };

    private static string FormatOverdueSpan(TimeSpan overdueFor)
    {
        if (overdueFor.TotalDays >= 1)
        {
            var days = (int)overdueFor.TotalDays;
            return days == 1 ? "1 day" : $"{days} days";
        }

        if (overdueFor.TotalHours >= 1)
        {
            var hours = (int)overdueFor.TotalHours;
            return hours == 1 ? "1 hour" : $"{hours} hours";
        }

        if (overdueFor.TotalMinutes >= 1)
        {
            var minutes = (int)overdueFor.TotalMinutes;
            return minutes == 1 ? "1 minute" : $"{minutes} minutes";
        }

        return string.Empty;
    }
}
