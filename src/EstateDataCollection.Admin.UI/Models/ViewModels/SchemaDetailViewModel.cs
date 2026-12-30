using System.Globalization;
using EstateDataCollection.Application.Models.Schemas;
using EstateDataCollection.Common.Messages;
using EstateDataCollection.Common.Results;
using EstateDataCollection.Common.Routing;
using EstateDataCollection.Domain.Schema;

namespace EstateDataCollection.Admin.UI.Models.ViewModels;

public sealed record SchemaDetailViewModel(
    AdminPageMeta Page,
    SchemaVersionDetail? Detail,
    string? SuccessBanner = null,
    Error? PageError = null)
{
    public NotificationBannerViewModel? SuccessBannerModel => NotificationBannerViewModel.Success(SuccessBanner);

    public ErrorSummaryViewModel? ErrorSummary => ErrorSummaryViewModel.From(PageError);

    public bool HasDetail => Detail is not null;

    public string SchemaName => Detail?.SchemaName ?? string.Empty;

    public string VersionDisplay => Detail is null 
        ? string.Empty 
        : $"v{Detail.Version}";

    public string NextVersionDisplay => Detail is null 
        ? string.Empty 
        : $"v{Detail.Version + 1}";

    public string BackToSchemaUrl => Detail is null 
        ? AppRoutes.AdminUi.Dashboard 
        : AppRoutes.AdminUi.SchemaVersions(Detail.SchemaName);

    public bool IsRetired => Detail is not null && Detail.State.Key == SchemaLifecycleState.Retired;

    public bool IsInvalid => Detail is not null && Detail.State.Key == SchemaLifecycleState.Invalid;

    public bool IsUnvalidated => Detail is not null && Detail.State.Key == SchemaLifecycleState.Unvalidated;

    public bool IsDeleted =>
        Detail is not null &&
        (Detail.State.Key == SchemaLifecycleState.Deleted || Detail.DeletedAtUtc.HasValue);

    public bool CanModifyLifecycle => Detail is not null && !IsRetired && !IsDeleted && !IsInvalid && !IsUnvalidated;

    public bool CanRunTests => Detail is not null && !IsDeleted;

    public bool CanSignOff => Detail is not null && IsUnvalidated;

    public bool CanDelete => Detail is not null && !IsDeleted;

    public string ScheduleUrl =>
        Detail is null
            ? string.Empty
            : AppRoutes.AdminUi.SchemaSchedule(Detail.SchemaName, Detail.Version);

    public string TestsUrl =>
        Detail is null
            ? string.Empty
            : AppRoutes.AdminUi.SchemaTests(Detail.SchemaName, Detail.Version);

    public string RunTestsActionUrl =>
        Detail is null
            ? string.Empty
            : AppRoutes.AdminUi.SchemaTestsRun(Detail.SchemaName, Detail.Version);

    public string SignOffActionUrl =>
        Detail is null
            ? string.Empty
            : AppRoutes.AdminUi.SchemaSignOff(Detail.SchemaName, Detail.Version);

    public string DeleteActionUrl =>
        Detail is null
            ? string.Empty
            : AppRoutes.AdminUi.SchemaDelete(Detail.SchemaName, Detail.Version);

    public int ValidFixturesCount => Detail?.ValidFixtures?.Count ?? 0;

    public int InvalidFixturesCount => Detail?.InvalidFixtures?.Count ?? 0;

    public int StoredTestsCount => ValidFixturesCount + InvalidFixturesCount;

    public LifecycleTagViewModel? StateTag => Detail is not null 
        ? LifecycleTagViewModel.From(Detail.State) 
        : null;

    public string AcceptsTrafficDisplay =>
        Detail?.CanAcceptTraffic == true
            ? AdminUiMessages.AcceptsTrafficYes
            : AdminUiMessages.AcceptsTrafficNo;

    public string EffectiveFromDisplay => Detail?.EffectiveFromUtc?.ToString("yyyy-MM-dd HH:mm:ss 'UTC'") ?? AdminUiMessages.UnscheduledLabel;

    public string EffectiveToDisplay => Detail?.EffectiveToUtc?.ToString("yyyy-MM-dd HH:mm:ss 'UTC'") ?? AdminUiMessages.OpenEndedLabel;

    public bool HasIdentifierConfig => Detail?.IdentifierConfig is not null;

    public bool NoIdentifierConfig => !HasIdentifierConfig;

    public string IdentifierType => Detail?.IdentifierConfig?.Type ?? string.Empty;

    public string IdentifierPointerDisplay => Detail?.IdentifierConfig?.JsonPointer ?? "none";

    public string IdentifierRequiredDisplay
    {
        get
        {
            return Detail?.IdentifierConfig?.Required switch
            {
                true => AdminUiMessages.IdentifierRequiredYes,
                false => AdminUiMessages.IdentifierRequiredNo,
                null => AdminUiMessages.IdentifierRequiredDefault
            };
        }
    }

    private SchemaValidationPolicy EffectivePolicy => Detail?.ValidationPolicy ?? SchemaValidationPolicy.Default;

    public string FailOnMinimumSeverityDisplay => EffectivePolicy.FailOnMinimumSeverity.ToString();

    public string CrossSubmissionDraftPolicyDisplay => EffectivePolicy.CrossSubmissionDraftPolicy.ToString();

    public string NumericToleranceOverrideDisplay => EffectivePolicy.NumericToleranceOverride?.ToString(CultureInfo.InvariantCulture) ?? AdminUiMessages.NoneLabel;

    public string DraftMergeStrategyDisplay => EffectivePolicy.DraftMergeStrategy.ToString();

    public bool HasKeyedArrayMergeRules => EffectivePolicy.KeyedArrayMergeRules is { Count: > 0 };

    public string KeyedArrayMergeRulesSummaryDisplay =>
        EffectivePolicy.KeyedArrayMergeRules is { Count: > 0 } rules
            ? string.Join(", ", rules.Select(r => $"{r.ArrayPath} [{string.Join("+", r.KeyFields)}]"))
            : AdminUiMessages.NoneLabel;

    public bool HasWorkflowStepOverrides => EffectivePolicy.Steps is { Count: > 0 };

    public IReadOnlyList<WorkflowStepOverrideSummaryViewModel> WorkflowStepOverrideSummaries =>
        _workflowStepOverrideSummaries ??= EffectivePolicy.Steps is { Count: > 0 } steps
            ? steps
                .OrderBy(kv => kv.Key, StringComparer.OrdinalIgnoreCase)
                .Select(kv =>
                {
                    var label = $"{kv.Key}: {(kv.Value.Enabled ? "Enabled" : "Disabled")}";
                    if (kv.Value.Operations is { Count: > 0 } ops)
                    {
                        label += $" ({string.Join(", ", ops)})";
                    }
                    else if (kv.Value.Settings is { Count: > 0 })
                    {
                        label += " (with settings)";
                    }

                    return new WorkflowStepOverrideSummaryViewModel(
                        DisplayText: label,
                        TagCssClass: kv.Value.Enabled ? "govuk-tag govuk-tag--green" : "govuk-tag govuk-tag--grey");
                })
                .ToArray()
            : [];

    private IReadOnlyList<WorkflowStepOverrideSummaryViewModel>? _workflowStepOverrideSummaries;

    public string ServerEnvelopeTagText
    {
        get
        {
            var env = Detail?.ValidationPolicy?.ServerEnvelope;
            if (env is null)
            {
                return AdminUiMessages.DefaultLabel;
            }

            var isEmpty = (env.FieldBindings is null || env.FieldBindings.Count == 0) &&
                          env.StatusBinding is null &&
                          (env.ForbiddenClientPaths is null || env.ForbiddenClientPaths.Count == 0);
            return isEmpty ? "Disabled" : "Custom";
        }
    }

    public string ServerEnvelopeTagCssClass => ServerEnvelopeTagText switch
    {
        "Custom" => "govuk-tag govuk-tag--blue",
        "Disabled" => "govuk-tag govuk-tag--grey",
        _ => "govuk-tag govuk-tag--grey"
    };

    public IReadOnlyList<PolicySummaryLineViewModel> ServerEnvelopeSummaryLines
    {
        get
        {
            var env = Detail?.ValidationPolicy?.ServerEnvelope;
            if (env is null)
            {
                return [new PolicySummaryLineViewModel(string.Empty, "Inheriting contract or dialect default.", HasLabel: false)];
            }

            var isEmpty = (env.FieldBindings is null || env.FieldBindings.Count == 0) &&
                          env.StatusBinding is null &&
                          (env.ForbiddenClientPaths is null || env.ForbiddenClientPaths.Count == 0);
            if (isEmpty)
            {
                return [new PolicySummaryLineViewModel(string.Empty, "Server envelope stamping explicitly disabled.", HasLabel: false)];
            }

            var parts = new List<PolicySummaryLineViewModel>
            {
                new("Only stamp schema-declared properties:", env.OnlyStampSchemaDeclaredProperties ? "Yes" : "No", HasLabel: true)
            };

            if (env.FieldBindings is { Count: > 0 })
            {
                parts.Add(new("Field bindings:", $"{env.FieldBindings.Count} binding(s)", HasLabel: true));
            }

            if (env.StatusBinding is { } sb)
            {
                parts.Add(new("Status binding:", $"{sb.TargetPointer} ({sb.DraftValue} \u2192 {sb.FinaliseValue})", HasLabel: true));
            }

            if (env.ForbiddenClientPaths is { Count: > 0 })
            {
                parts.Add(new("Forbidden client paths:", string.Join(", ", env.ForbiddenClientPaths), HasLabel: true));
            }

            return parts;
        }
    }

    public bool HasDialectOptions => Detail?.ValidationPolicy?.DialectOptions is { Count: > 0 };

    public string DialectOptionsSummaryDisplay =>
        Detail?.ValidationPolicy?.DialectOptions is { Count: > 0 } opts
            ? string.Join(", ", opts.OrderBy(kv => kv.Key, StringComparer.OrdinalIgnoreCase)
                .Select(kv => $"{kv.Key}={kv.Value?.ToJsonString() ?? "null"}"))
            : AdminUiMessages.NoneLabel;

    public bool IsFileAttachmentsEnabled => Detail?.FilePolicy?.Enabled == true;

    public string FilePolicyTagText => IsFileAttachmentsEnabled ? "Enabled" : "Disabled";

    public string FilePolicyTagCssClass => IsFileAttachmentsEnabled ? "govuk-tag govuk-tag--green" : "govuk-tag govuk-tag--grey";

    public List<(string? Key, string Value)> FilePolicySummaryDisplay
    {
        get
        {
            if (Detail?.FilePolicy is not { Enabled: true } fp)
            {
                return [(string.Empty, "File attachments disabled.")];
            }

            var parts = new List<(string?, string)>();
            if (fp.AllowedExtensions is { Count: > 0 })
            {
                parts.Add(("Extensions", string.Join(", ", fp.AllowedExtensions)));
            }
            if (fp.MaxFileSizeMb.HasValue)
            {
                parts.Add(("Max file", $"{fp.MaxFileSizeMb.Value} MB"));
            }
            if (fp.MaxSubmissionTotalSizeMb.HasValue)
            {
                parts.Add(("Max total", $"{fp.MaxSubmissionTotalSizeMb.Value} MB"));
            }
            if (fp.MaxFilesPerSubmission.HasValue)
            {
                parts.Add(("Max files", fp.MaxFilesPerSubmission.Value.ToString()));
            }
            if (fp.UnsafeFileFinalisationPolicy.HasValue)
            {
                parts.Add(("Unsafe file policy", fp.UnsafeFileFinalisationPolicy.Value.ToString()));
            }
            if (fp.InvalidFileFinalisationPolicy.HasValue)
            {
                parts.Add(("Invalid file policy", fp.InvalidFileFinalisationPolicy.Value.ToString()));
            }
            if (fp.Categories is { Count: > 0 })
            {
                parts.Add(("Categories", string.Join(", ", fp.Categories.Select(c => c.Name))));
            }
            if (fp.ManifestBinding is { } mb)
            {
                parts.Add(("Manifest binding", $"{mb.ArrayPointer} ({mb.FileIdProperty})"));
            }
            parts.Add(("GPS extraction", fp.ExtractGpsCoordinates ? "Requested (subject to environment gate)" : "Off"));
            
            return parts;
        }
    }

    public bool HasSignedOff => !string.IsNullOrWhiteSpace(Detail?.SignedOffBy);

    public string SignedOffDisplay
    {
        get
        {
            if (!HasSignedOff)
            {
                return string.Empty;
            }

            return Detail?.SignedOffAtUtc is { } atUtc
                ? $"{Detail.SignedOffBy} ({atUtc:yyyy-MM-dd HH:mm:ss 'UTC'})"
                : Detail!.SignedOffBy!;
        }
    }

    public string DeletedAtDisplay => Detail?.DeletedAtUtc?.ToString("yyyy-MM-dd HH:mm:ss 'UTC'") ?? "Deleted";

    public bool HasErrorReport => Detail?.HasErrorReport == true || Detail?.ErrorReport is not null;

    public bool HasErrorReportErrors
    {
        get
        {
            if (IsInvalid || HasErrorReportSyntaxErrors || HasErrorReportFixtureErrors)
            {
                return true;
            }

            var issues = Detail?.ErrorReport?.Issues;
            return issues is not null &&
                   ((issues.TryGetValue(RuleSeverity.Critical, out var critical) && critical.Count > 0) ||
                    (issues.TryGetValue(RuleSeverity.Error, out var errors) && errors.Count > 0));
        }
    }

    public string ErrorReportHeading =>
        HasErrorReportErrors
            ? AdminUiMessages.ErrorReportHeadingFailed
            : AdminUiMessages.ErrorReportHeadingWarnings;

    public string ErrorReportTagText
    {
        get
        {
            if (IsInvalid)
            {
                return AdminUiMessages.ErrorReportTagInvalid;
            }

            return HasErrorReportErrors ? AdminUiMessages.ErrorReportTagErrors : AdminUiMessages.ErrorReportTagWarnings;
        }
    }

    public string ErrorReportTagCssClass => HasErrorReportErrors ? "govuk-tag govuk-tag--red" : "govuk-tag govuk-tag--yellow";

    public string ErrorReportSummaryText => Detail?.ErrorReport?.Summary ?? Detail?.ErrorSummary ?? string.Empty;

    public bool HasErrorReportSummary => !string.IsNullOrWhiteSpace(ErrorReportSummaryText);

    public bool HasErrorReportRecordedAt => Detail?.ErrorReport is not null;

    public string ErrorReportRecordedAtDisplay => Detail?.ErrorReport?.RecordedAtUtc.ToString("yyyy-MM-dd HH:mm:ss 'UTC'") ?? string.Empty;

    public IReadOnlyList<string> ErrorReportSyntaxErrors => Detail?.ErrorReport?.SyntaxErrors ?? [];

    public bool HasErrorReportSyntaxErrors => ErrorReportSyntaxErrors.Count > 0;

    public IReadOnlyList<string> ErrorReportFixtureErrors => Detail?.ErrorReport?.FixtureErrors ?? [];

    public bool HasErrorReportFixtureErrors => ErrorReportFixtureErrors.Count > 0;

    public IReadOnlyList<string> ErrorReportWarnings => Detail?.ErrorReport?.Warnings ?? [];

    public bool HasErrorReportWarnings => ErrorReportWarnings.Count > 0;

    public IReadOnlyList<SeverityIssueGroupViewModel> ErrorReportIssueGroups
    {
        get { return field ??= SeverityIssueGroupViewModel.FromDictionary(Detail?.ErrorReport?.Issues); }
    }

    public bool HasErrorReportIssues => ErrorReportIssueGroups.Count > 0;

    public bool HasLastTestRun => Detail?.LastTestRunAtUtc.HasValue == true;

    public string LastTestRunTagText => Detail?.LastTestRunPassed == true ? AdminUiMessages.TagPassed : AdminUiMessages.TagFailed;

    public string LastTestRunTagCssClass =>
        Detail?.LastTestRunPassed == true
            ? "govuk-tag govuk-tag--green"
            : "govuk-tag govuk-tag--red";

    public string LastTestRunTimestampDisplay =>
        Detail?.LastTestRunAtUtc is { } atUtc
            ? $"({atUtc:yyyy-MM-dd HH:mm} UTC)"
            : string.Empty;

    public string Sha256Hash => Detail?.Sha256Hash ?? string.Empty;

    public string CreatedAtDisplay => Detail?.CreatedAtUtc.ToString("yyyy-MM-dd HH:mm:ss 'UTC'") ?? string.Empty;

    public FieldsViewerViewModel FieldsViewer
    {
        get { return field ??= FieldsViewerViewModel.From(Detail?.Fields); }
    }

    public QualityRulesViewerViewModel QualityRulesViewer
    {
        get { return field ??= QualityRulesViewerViewModel.From(Detail?.QualityRules); }
    }

    public ValidationEngineDiagnosticsViewModel EngineDiagnostics
    {
        get
        {
            return field ??= ValidationEngineDiagnosticsViewModel.FromDetail(
                Detail?.LastTestRunEngineTraces,
                Detail?.RegisteredEngines,
                Detail?.QualityRules,
                Detail?.IdentifierConfig);
        }
    }

    public bool HasRawJsonSchema => !string.IsNullOrWhiteSpace(Detail?.RawJsonSchema);

    public string RawJsonSchema => Detail?.RawJsonSchema ?? string.Empty;
    
    public static class TabIds
    {
        public const string Fields = "schema-fields";
        public const string QualityRules = "schema-quality-rules";
        public const string ValidationEngines = "schema-validation-engines";
        public const string RawJson = "schema-raw-json";
    }

    public GovUkTabsViewModel Tabs
    {
        get
        {
            return field ??= GovUkTabsViewModel.Create(
                "schema-detail-tabs",
                [
                    (TabIds.Fields, AdminUiMessages.SchemaFieldsTabLabel(FieldsViewer.TopLevelFieldCount), true),
                    (TabIds.QualityRules, AdminUiMessages.SchemaQualityRulesTabLabel(QualityRulesViewer.RuleCount), true),
                    (TabIds.ValidationEngines, AdminUiMessages.SchemaValidationEnginesTabLabel, EngineDiagnostics.HasContent),
                    (TabIds.RawJson, AdminUiMessages.SchemaRawJsonTabLabel, HasRawJsonSchema)
                ]);
        }
    }

    public GovUkTabItemViewModel? FieldsTab => Tabs.Find(TabIds.Fields);

    public GovUkTabItemViewModel? QualityRulesTab => Tabs.Find(TabIds.QualityRules);

    public GovUkTabItemViewModel? ValidationEnginesTab => Tabs.Find(TabIds.ValidationEngines);

    public GovUkTabItemViewModel? RawJsonSchemaTab => Tabs.Find(TabIds.RawJson);
}
