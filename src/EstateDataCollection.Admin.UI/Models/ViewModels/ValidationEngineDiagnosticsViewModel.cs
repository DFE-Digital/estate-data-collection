using System.Globalization;
using EstateDataCollection.Application.Models.Schemas;
using EstateDataCollection.Application.Models.Validation;
using EstateDataCollection.Common.Messages;
using EstateDataCollection.Domain.Schema;
using EstateDataCollection.Domain.Submission;

namespace EstateDataCollection.Admin.UI.Models.ViewModels;

public sealed record ValidationEngineDiagnosticsViewModel(
    string Heading,
    string? Subtitle,
    IReadOnlyList<ValidationEngineTraceRowViewModel> TraceRows,
    string RegisteredHeading,
    IReadOnlyList<RegisteredValidationEngineRowViewModel> RegisteredEngines,
    string? RegisteredSubtitle = null)
{
    public static readonly ValidationEngineDiagnosticsViewModel Empty = new(
        Heading: AdminUiMessages.EngineDiagnosticsDefaultHeading,
        Subtitle: null,
        TraceRows: [],
        RegisteredHeading: AdminUiMessages.RegisteredEnginesDefaultHeading,
        RegisteredEngines: [],
        RegisteredSubtitle: null);

    public bool HasTraces => TraceRows.Count > 0;

    public bool HasSubtitle => !string.IsNullOrWhiteSpace(Subtitle);

    public bool HasRegisteredEngines => RegisteredEngines.Count > 0;

    public bool HasRegisteredSubtitle => !string.IsNullOrWhiteSpace(RegisteredSubtitle);

    public bool HasContent => HasTraces || HasRegisteredEngines;

    public static ValidationEngineDiagnosticsViewModel FromTraces(
        IReadOnlyList<ValidationEngineTrace>? traces,
        string heading = AdminUiMessages.EngineDiagnosticsDefaultHeading,
        string? subtitle = null)
    {
        var rows = MapTraceRows(traces);
        var resolvedSubtitle = subtitle ?? (rows.Count > 0
            ? AdminUiMessages.EngineDiagnosticsTraceCountSubtitle(rows.Count)
            : null);

        return new ValidationEngineDiagnosticsViewModel(
            Heading: heading,
            Subtitle: resolvedSubtitle,
            TraceRows: rows,
            RegisteredHeading: AdminUiMessages.RegisteredEnginesDefaultHeading,
            RegisteredEngines: [],
            RegisteredSubtitle: null);
    }

    public static ValidationEngineDiagnosticsViewModel FromDetail(
        IReadOnlyList<ValidationEngineTrace>? traces,
        IReadOnlyList<WorkflowEngineDescriptor>? registeredEngines,
        IReadOnlyList<SchemaQualityRuleSummary>? qualityRules,
        SchemaIdentifierConfig? identifierConfig,
        string traceHeading = AdminUiMessages.LastTestRunEngineDiagnosticsHeading,
        string? traceSubtitle = null,
        string registeredHeading = AdminUiMessages.RegisteredEnginesDefaultHeading,
        string? registeredSubtitle = null)
    {
        var traceRows = MapTraceRows(traces);
        var registeredRows = MapRegisteredEngines(registeredEngines, qualityRules, identifierConfig);
        var resolvedTraceSubtitle = traceSubtitle ?? (traceRows.Count > 0
            ? AdminUiMessages.LastTestRunEngineDiagnosticsSubtitle(traceRows.Count)
            : null);
        var applicableCount = registeredRows.Count(r => r.IsApplicable);
        var resolvedRegisteredSubtitle = registeredSubtitle ?? (registeredRows.Count > 0
            ? AdminUiMessages.RegisteredEnginesApplicabilitySubtitle(applicableCount, registeredRows.Count)
            : null);

        return new ValidationEngineDiagnosticsViewModel(
            Heading: traceHeading,
            Subtitle: resolvedTraceSubtitle,
            TraceRows: traceRows,
            RegisteredHeading: registeredHeading,
            RegisteredEngines: registeredRows,
            RegisteredSubtitle: resolvedRegisteredSubtitle);
    }

    public static string? FormatCompactSummary(IReadOnlyList<ValidationEngineTrace>? traces)
    {
        if (traces is not { Count: > 0 })
        {
            return null;
        }

        var active = traces
            .Where(t => t.Outcome.Key != SubmissionProcessOutcome.Skipped)
            .ToList();
        var selected = active.Count > 0 ? active : traces;

        return string.Join(", ", selected.Select(t => $"{t.Descriptor.EngineId}: {t.Outcome}"));
    }

    private static IReadOnlyList<ValidationEngineTraceRowViewModel> MapTraceRows(
        IReadOnlyList<ValidationEngineTrace>? traces)
    {
        if (traces is not { Count: > 0 })
        {
            return [];
        }

        return traces
            .Select(t => new ValidationEngineTraceRowViewModel(
                EngineId: t.Descriptor.EngineId,
                DisplayName: t.Descriptor.DisplayName,
                KindLabel: FormatKindLabel(t.Descriptor.Kind),
                Description: t.Descriptor.Description,
                OutcomeText: t.Outcome.Name,
                OutcomeTagCssClass: MapOutcomeTagCss(t.Outcome.Key),
                ItemsEvaluatedDisplay: t.ItemsEvaluated.ToString(CultureInfo.InvariantCulture),
                ViolationCountDisplay: t.ViolationCount.ToString(CultureInfo.InvariantCulture),
                DurationDisplay: $"{t.DurationMs} ms",
                SummaryDisplay: string.IsNullOrWhiteSpace(t.Summary) ? "—" : t.Summary,
                RuntimeAddress: t.RuntimeAddress))
            .ToList();
    }

    private static IReadOnlyList<RegisteredValidationEngineRowViewModel> MapRegisteredEngines(
        IReadOnlyList<WorkflowEngineDescriptor>? registeredEngines,
        IReadOnlyList<SchemaQualityRuleSummary>? qualityRules,
        SchemaIdentifierConfig? identifierConfig)
    {
        if (registeredEngines is not { Count: > 0 })
        {
            return [];
        }

        var rules = qualityRules ?? [];

        return registeredEngines
            .Select(d =>
            {
                string appText;
                string appCss;
                bool isApplicable;

                if (string.Equals(d.Kind, ValidationEngineKinds.StructuralSchema, StringComparison.OrdinalIgnoreCase))
                {
                    appText = AdminUiMessages.EngineApplicableLabel;
                    appCss = "govuk-tag govuk-tag--green";
                    isApplicable = true;
                }
                else if (string.Equals(d.Kind, ValidationEngineKinds.IdentifierExtraction, StringComparison.OrdinalIgnoreCase))
                {
                    if (identifierConfig?.IsDisabled == true)
                    {
                        appText = AdminUiMessages.EngineDisabledLabel;
                        appCss = "govuk-tag govuk-tag--grey";
                        isApplicable = false;
                    }
                    else
                    {
                        appText = AdminUiMessages.EngineApplicableLabel;
                        appCss = "govuk-tag govuk-tag--green";
                        isApplicable = true;
                    }
                }
                else
                {
                    var matchingCount = rules.Count(r =>
                        string.Equals(r.Engine, d.EngineId, StringComparison.OrdinalIgnoreCase));
                    if (matchingCount > 0)
                    {
                        appText = AdminUiMessages.EngineActiveRulesLabel(matchingCount);
                        appCss = "govuk-tag govuk-tag--green";
                        isApplicable = true;
                    }
                    else
                    {
                        appText = AdminUiMessages.EngineIdleZeroRulesLabel;
                        appCss = "govuk-tag govuk-tag--grey";
                        isApplicable = false;
                    }
                }

                return new RegisteredValidationEngineRowViewModel(
                    EngineId: d.EngineId,
                    DisplayName: d.DisplayName,
                    KindLabel: FormatKindLabel(d.Kind),
                    Description: d.Description,
                    ApplicabilityText: appText,
                    ApplicabilityTagCssClass: appCss,
                    IsApplicable: isApplicable);
            })
            .ToList();
    }

    public static string FormatKindLabel(string kind)
    {
        return kind switch
        {
            ValidationEngineKinds.StructuralSchema => AdminUiMessages.EngineKindStructuralSchema,
            ValidationEngineKinds.QualityRule => AdminUiMessages.EngineKindQualityRule,
            ValidationEngineKinds.IdentifierExtraction => AdminUiMessages.EngineKindIdentifierExtraction,
            ValidationEngineKinds.ContextEnrichment => AdminUiMessages.EngineKindContextEnrichment,
            ValidationEngineKinds.ContractConsistency => AdminUiMessages.EngineKindStaticAnalysis,
            _ => string.IsNullOrWhiteSpace(kind) ? AdminUiMessages.UnknownLabel : kind
        };
    }

    private static string MapOutcomeTagCss(SubmissionProcessOutcome outcome)
    {
        return outcome switch
        {
            SubmissionProcessOutcome.Succeeded => "govuk-tag govuk-tag--green",
            SubmissionProcessOutcome.AwaitingExternal => "govuk-tag govuk-tag--blue",
            SubmissionProcessOutcome.ValidationErrorsFound => "govuk-tag govuk-tag--yellow",
            SubmissionProcessOutcome.Failed => "govuk-tag govuk-tag--red",
            SubmissionProcessOutcome.Skipped
                or SubmissionProcessOutcome.Missing => "govuk-tag govuk-tag--grey",
            _ => "govuk-tag govuk-tag--grey"
        };
    }
}
