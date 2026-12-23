using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using EstateDataCollection.Application.UseCases.Submissions.GetSubmissionDetail;
using EstateDataCollection.Common.Messages;
using EstateDataCollection.Common.Results;
using EstateDataCollection.Common.Routing;
using EstateDataCollection.Domain.Submission;

namespace EstateDataCollection.Admin.UI.Models.ViewModels;

public sealed record SubmissionDetailViewModel(
    AdminPageMeta Page,
    GetSubmissionDetailResult? Detail,
    Error? PageError = null)
{
    private static readonly JsonSerializerOptions PrettyOptions = new()
    {
        WriteIndented = true
    };

    private static readonly JsonSerializerOptions AuditPrettyOptions = new()
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    public ErrorSummaryViewModel? ErrorSummary => ErrorSummaryViewModel.From(PageError);

    public bool HasDetail => Detail is not null;

    public string SubmissionIdDisplay => Detail?.Session.SubmissionId.ToString() ?? string.Empty;

    public string SchemaName => Detail?.Session.SchemaName ?? string.Empty;

    public int SchemaVersion => Detail?.Session.SchemaVersion ?? 0;

    public string SchemaVersionDisplay => HasDetail ? $"{SchemaName} v{SchemaVersion}" : string.Empty;

    public string SchemaDetailUrl =>
        HasDetail
            ? AppRoutes.AdminUi.SchemaDetail(SchemaName, SchemaVersion)
            : AppRoutes.AdminUi.Dashboard;

    public string SchemaSubmissionsUrl =>
        HasDetail
            ? AppRoutes.AdminUi.SubmissionsFiltered(SchemaName, SchemaVersion)
            : AppRoutes.AdminUi.Submissions;

    public bool IsFinalised => Detail?.Session.IsFinalised ?? false;

    public string LifecycleTagText =>
        IsFinalised
            ? AdminUiMessages.SubmissionFinalisedText
            : Detail?.DraftItems.Count > 0 || !string.IsNullOrWhiteSpace(Detail?.MergedDraftPayloadJson)
                ? AdminUiMessages.SubmissionDraftPayloadSavedText
                : AdminUiMessages.SubmissionDraftAwaitingPayloadText;

    public string LifecycleTagCssClass =>
        IsFinalised
            ? "govuk-tag govuk-tag--green"
            : Detail?.DraftItems.Count > 0 || !string.IsNullOrWhiteSpace(Detail?.MergedDraftPayloadJson)
                ? "govuk-tag govuk-tag--blue"
                : "govuk-tag govuk-tag--grey";

    public bool IsReadyToFinalise => Detail?.IsReadyToFinalise ?? false;

    public string ReadinessTagText =>
        IsFinalised
            ? AdminUiMessages.SubmissionReadinessLocked
            : IsReadyToFinalise
                ? AdminUiMessages.SubmissionReadinessReady
                : AdminUiMessages.SubmissionReadinessNotReady;

    public string ReadinessTagCssClass =>
        IsFinalised
            ? "govuk-tag govuk-tag--green"
            : IsReadyToFinalise
                ? "govuk-tag govuk-tag--green"
                : "govuk-tag govuk-tag--yellow";

    public string CreatedAtDisplay =>
        Detail is not null
            ? Detail.Session.CreatedAtUtc.ToUniversalTime()
                .ToString("yyyy-MM-dd HH:mm:ss 'UTC'", CultureInfo.InvariantCulture)
            : "—";

    public string FinalisedAtDisplay =>
        Detail?.Session.FinalisedAtUtc is { } finalisedAt
            ? finalisedAt.ToUniversalTime().ToString("yyyy-MM-dd HH:mm:ss 'UTC'", CultureInfo.InvariantCulture)
            : "—";

    public string IdentifierDisplay
    {
        get
        {
            if (Detail is null)
            {
                return "—";
            }

            if (!string.IsNullOrWhiteSpace(Detail.ResolvedIdentifierValue))
            {
                return !string.IsNullOrWhiteSpace(Detail.ResolvedIdentifierType)
                    ? $"{Detail.ResolvedIdentifierType}: {Detail.ResolvedIdentifierValue}"
                    : Detail.ResolvedIdentifierValue;
            }

            return AdminUiMessages.IdentifierUnassigned;
        }
    }

    public bool HasOwnerOrgKey => !string.IsNullOrWhiteSpace(Detail?.Session.OwnerOrgKey);

    public string OwnerOrgKeyDisplay => HasOwnerOrgKey ? Detail!.Session.OwnerOrgKey! : "—";

    public string OwnerOrgSubmissionsUrl => HasOwnerOrgKey
        ? AppRoutes.AdminUi.SubmissionsFiltered(orgKey: Detail!.Session.OwnerOrgKey)
        : AppRoutes.AdminUi.Submissions;

    public string OwnerOrgAlertsUrl => HasOwnerOrgKey
        ? AppRoutes.AdminUi.AlertOrganisationDetail(Detail!.Session.OwnerOrgKey!)
        : AppRoutes.AdminUi.Alerts;

    public int DraftCount => Detail?.DraftItems.Count ?? 0;

    public int AuditCount => Detail?.AuditEntries.Count ?? 0;

    public int FileCount => Detail?.FileEnvelopes?.Count ?? 0;

    public IReadOnlyList<SubmissionFileDetailRowViewModel> FileItems
    {
        get
        {
            return field ??= (Detail?.FileEnvelopes ?? [])
                .Select(SubmissionFileDetailRowViewModel.From)
                .ToList();
        }
    }

    public bool HasFileItems => FileItems.Count > 0;

    public string NextStepsSummary => Detail?.NextStepsSummary ?? string.Empty;

    public IReadOnlyList<string> NextSteps => Detail?.NextSteps ?? [];

    public bool HasNextSteps => NextSteps.Count > 0;

    public IReadOnlyList<ValidationErrorItemViewModel> PendingErrors
    {
        get
        {
            return field ??= (Detail?.PendingErrors ?? [])
                .Select(SeverityIssueGroupViewModel.ToItem)
                .ToList();
        }
    }

    public IReadOnlyList<SeverityIssueGroupViewModel> PendingIssueGroups
    {
        get { return field ??= SeverityIssueGroupViewModel.FromErrors(Detail?.PendingErrors); }
    }

    public bool HasPendingErrors => PendingErrors.Count > 0;

    public bool HasMergedDraftPayload => !string.IsNullOrWhiteSpace(Detail?.MergedDraftPayloadJson);

    public string FormattedMergedDraftPayload => FormatJson(Detail?.MergedDraftPayloadJson);

    public bool HasProcessedArtifact => Detail?.ProcessedArtifact is not null;

    public string ProcessedBlobName => Detail?.ProcessedArtifact?.BlobName ?? string.Empty;

    public string ProcessedBundlePrefix
    {
        get
        {
            if (!string.IsNullOrWhiteSpace(Detail?.Session.ProcessedBundlePrefix))
            {
                return Detail.Session.ProcessedBundlePrefix;
            }

            var blobName = ProcessedBlobName;
            if (string.IsNullOrWhiteSpace(blobName))
            {
                return string.Empty;
            }

            const string payloadSuffix = "/payload.json";
            return blobName.EndsWith(payloadSuffix, StringComparison.OrdinalIgnoreCase)
                ? blobName[..(blobName.Length - "payload.json".Length)]
                : string.Empty;
        }
    }

    public bool HasProcessedBundlePrefix => !string.IsNullOrWhiteSpace(ProcessedBundlePrefix);

    public string ProcessedSha256 => Detail?.ProcessedArtifact?.Sha256Hash ?? "—";

    public ProcessedArtifactStatus ProcessedStatus =>
        Detail?.ProcessedArtifact?.Status ?? ProcessedArtifactStatus.ReadyForCde;

    public string ProcessedSizeDisplay => Detail?.ProcessedArtifact is { } art ? FormatBytes(art.SizeBytes) : "—";

    public string FormattedProcessedPayload => FormatJson(Detail?.ProcessedArtifact?.PayloadJson);

    public string RawSessionJson => Detail?.RawSessionJson ?? "{}";

    public IReadOnlyList<SubmissionDraftChunkViewModel> DraftChunks
    {
        get
        {
            return field ??= (Detail?.DraftItems ?? [])
                .Select((item, idx) =>
                {
                    var fileName = Path.GetFileName(item.BlobName);
                    return new SubmissionDraftChunkViewModel(
                        Index: idx + 1,
                        BlobName: item.BlobName,
                        ShortBlobName: string.IsNullOrWhiteSpace(fileName) ? item.BlobName : fileName,
                        CreatedAtDisplay: item.CreatedAtUtc.ToUniversalTime()
                            .ToString("yyyy-MM-dd HH:mm:ss.fff 'UTC'", CultureInfo.InvariantCulture),
                        SizeDisplay: FormatBytes(item.SizeBytes),
                        FormattedJson: FormatJson(item.PayloadJson));
                })
                .ToList();
        }
    }

    public bool HasDraftChunks => DraftChunks.Count > 0;

    public IReadOnlyList<SubmissionAuditItemViewModel> AuditItems
    {
        get
        {
            return field ??= (Detail?.AuditEntries ?? [])
                .Select((entry, idx) =>
                {
                    var outcomeCss = SubmissionListItemViewModel.MapAuditOutcomeTagCss(entry.Outcome.Status);

                    var processes = entry.ProcessesConsumed
                        .Select(p =>
                        {
                            var procCss = p.Outcome switch
                            {
                                SubmissionProcessOutcome.Succeeded => "govuk-tag govuk-tag--green",
                                SubmissionProcessOutcome.AwaitingExternal => "govuk-tag govuk-tag--blue",
                                SubmissionProcessOutcome.Skipped
                                    or SubmissionProcessOutcome.Missing
                                    or SubmissionProcessOutcome.ValidationErrorsFound => "govuk-tag govuk-tag--yellow",
                                SubmissionProcessOutcome.Failed => "govuk-tag govuk-tag--red",
                                _ => "govuk-tag govuk-tag--grey"
                            };

                            var processErrors = (p.Errors ?? [])
                                .Select(SeverityIssueGroupViewModel.ToItem)
                                .ToList();

                            return new AuditProcessRowViewModel(
                                ProcessName: p.ProcessName,
                                EngineDisplay: string.IsNullOrWhiteSpace(p.Engine) ? "—" : p.Engine,
                                OutcomeText: p.Outcome.ToString(),
                                OutcomeTagCssClass: procCss,
                                DurationDisplay: $"{p.DurationMs} ms",
                                ItemCountDisplay: p.ItemCount?.ToString(CultureInfo.InvariantCulture) ?? "—",
                                SummaryDisplay: string.IsNullOrWhiteSpace(p.Summary) ? "—" : p.Summary,
                                ErrorCode: string.IsNullOrWhiteSpace(p.ErrorCode) ? null : p.ErrorCode,
                                Errors: processErrors.Count > 0 ? processErrors : null);
                        })
                        .ToList();

                    var issues = (entry.Outcome.ValidationErrors ?? [])
                        .Select(SeverityIssueGroupViewModel.ToItem)
                        .ToList();

                    var issueGroups = SeverityIssueGroupViewModel.FromAuditIssues(entry.Outcome.ValidationErrors);

                    var idText = entry.Identifier is not null && !string.IsNullOrWhiteSpace(entry.Identifier.Value)
                        ? $"{entry.Identifier.Type ?? "ID"}: {entry.Identifier.Value}"
                        : string.Empty;

                    return new SubmissionAuditItemViewModel(
                        EventId: entry.EventId,
                        SequenceNumber: idx + 1,
                        TimestampDisplay: entry.TimestampUtc.ToUniversalTime()
                            .ToString("yyyy-MM-dd HH:mm:ss.fff 'UTC'", CultureInfo.InvariantCulture),
                        Action: entry.Action,
                        OutcomeStatusText: entry.Outcome.Status.ToString(),
                        OutcomeTagCssClass: outcomeCss,
                        HttpStatusDisplay: entry.Outcome.HttpStatus > 0
                            ? $"HTTP {entry.Outcome.HttpStatus}"
                            : "-",
                        Message: entry.Outcome.Message ?? string.Empty,
                        ErrorCode: entry.Outcome.ErrorCode ?? string.Empty,
                        TraceId: entry.TraceId ?? string.Empty,
                        IdentifierDisplay: idText,
                        Processes: processes,
                        ValidationIssues: issues,
                        RawAuditJson: JsonSerializer.Serialize(entry, AuditPrettyOptions),
                        ActorDisplay: entry.Actor ?? string.Empty,
                        ValidationIssueGroups: issueGroups);
                })
                .ToList();
        }
    }

    public bool HasAuditItems => AuditItems.Count > 0;

    public GovUkTabsViewModel Tabs
    {
        get
        {
            return field ??= GovUkTabsViewModel.Create(
                "submission-detail-tabs",
                [
                    ("submission-audit-trail", AdminUiMessages.SubmissionAuditTrailTabLabel(AuditCount), true),
                    ("submission-payload-session", AdminUiMessages.SubmissionPayloadSessionTabLabel, true),
                    ("submission-draft-uploads", AdminUiMessages.SubmissionDraftUploadsTabLabel(DraftCount), true),
                    ("submission-files", AdminUiMessages.SubmissionFilesTabLabel(FileCount), true)
                ]);
        }
    }

    public GovUkTabItemViewModel? AuditTrailTab => Tabs.Find("submission-audit-trail");

    public GovUkTabItemViewModel? PayloadSessionTab => Tabs.Find("submission-payload-session");

    public GovUkTabItemViewModel? DraftUploadsTab => Tabs.Find("submission-draft-uploads");

    public GovUkTabItemViewModel? FilesTab => Tabs.Find("submission-files");

    private static string FormatJson(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return string.Empty;
        }

        try
        {
            using var doc = JsonDocument.Parse(raw);
            return JsonSerializer.Serialize(doc.RootElement, PrettyOptions);
        }
        catch
        {
            return raw;
        }
    }

    public static string FormatBytes(long bytes)
    {
        const double kb = 1024.0;
        const double mb = kb * 1024.0;
        const double gb = mb * 1024.0;

        if (bytes < 1024)
        {
            return $"{bytes} B";
        }

        if (bytes < mb)
        {
            return $"{bytes / kb:F1} KB";
        }

        if (bytes < gb)
        {
            return $"{bytes / mb:F2} MB";
        }

        return $"{bytes / gb:F2} GB";
    }
}
