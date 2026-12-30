using System.Globalization;
using EstateDataCollection.Common.Messages;
using EstateDataCollection.Common.Results;
using EstateDataCollection.Domain.Schema;

namespace EstateDataCollection.Admin.UI.Models.ViewModels;

public sealed record ValidationPolicyFormValues(
    string Mode = "default",
    string FailOnMinimumSeverity = "",
    string CrossSubmissionDraftPolicy = "",
    string NumericToleranceOverride = "")
{
    public static ValidationPolicyFormValues FromDomain(SchemaValidationPolicy? policy)
    {
        if (policy is null)
        {
            return new ValidationPolicyFormValues(Mode: "default");
        }

        var isAllDefaults =
            policy.FailOnMinimumSeverity == RuleSeverity.Error &&
            policy.CrossSubmissionDraftPolicy == Domain.Schema.CrossSubmissionDraftPolicy.WarnOnDraftReferences &&
            policy.NumericToleranceOverride is null;

        if (isAllDefaults)
        {
            return new ValidationPolicyFormValues(Mode: "default");
        }

        return new ValidationPolicyFormValues(
            Mode: "custom",
            FailOnMinimumSeverity: policy.FailOnMinimumSeverity.ToString(),
            CrossSubmissionDraftPolicy: policy.CrossSubmissionDraftPolicy.ToString(),
            NumericToleranceOverride: policy.NumericToleranceOverride?.ToString(CultureInfo.InvariantCulture) ?? string.Empty);
    }
}

public sealed record ValidationPolicyFieldsetViewModel(
    bool IsDefault,
    bool IsCustom,
    string ConditionalPanelClass,
    IReadOnlyList<PolicySelectOptionViewModel> FailOnMinimumSeverityOptions,
    IReadOnlyList<PolicySelectOptionViewModel> CrossSubmissionDraftPolicyOptions,
    string NumericToleranceOverrideInput,
    string SummaryText)
{
    public static ValidationPolicyFieldsetViewModel Create(ValidationPolicyFormValues? formValues)
    {
        var values = formValues ?? new ValidationPolicyFormValues();
        var mode = values.Mode?.Trim() ?? "default";
        var isCustom = string.Equals(mode, "custom", StringComparison.OrdinalIgnoreCase);
        var isDefault = !isCustom;

        var conditionalPanelClass = isCustom
            ? "govuk-radios__conditional"
            : "govuk-radios__conditional govuk-radios__conditional--hidden";

        var selectedSeverity = string.IsNullOrWhiteSpace(values.FailOnMinimumSeverity)
            ? nameof(RuleSeverity.Error)
            : values.FailOnMinimumSeverity.Trim();
        var selectedDraftPolicy = string.IsNullOrWhiteSpace(values.CrossSubmissionDraftPolicy)
            ? nameof(CrossSubmissionDraftPolicy.WarnOnDraftReferences)
            : values.CrossSubmissionDraftPolicy.Trim();

        return new ValidationPolicyFieldsetViewModel(
            IsDefault: isDefault,
            IsCustom: isCustom,
            ConditionalPanelClass: conditionalPanelClass,
            FailOnMinimumSeverityOptions: BuildSeverityOptions(selectedSeverity),
            CrossSubmissionDraftPolicyOptions: BuildCrossSubmissionDraftOptions(selectedDraftPolicy),
            NumericToleranceOverrideInput: values.NumericToleranceOverride ?? string.Empty,
            SummaryText: BuildSummaryText(isDefault, selectedSeverity, selectedDraftPolicy, values.NumericToleranceOverride));
    }

    private static string BuildSummaryText(
        bool isDefault,
        string severity,
        string draftPolicy,
        string? tolerance)
    {
        if (isDefault)
        {
            return AdminUiMessages.PolicyDefaultSummary;
        }

        var parts = new List<string>
        {
            $"fail on {severity}",
            draftPolicy
        };

        if (!string.IsNullOrWhiteSpace(tolerance))
        {
            parts.Add($"tolerance {tolerance.Trim()}");
        }

        return $"Custom — {string.Join(", ", parts)}";
    }

    private static IReadOnlyList<PolicySelectOptionViewModel> BuildSeverityOptions(string selected)
    {
        return
        [
            new PolicySelectOptionViewModel(
                nameof(RuleSeverity.Critical),
                AdminUiMessages.SeverityCriticalLabel,
                string.Equals(selected, nameof(RuleSeverity.Critical), StringComparison.OrdinalIgnoreCase)),
            new PolicySelectOptionViewModel(
                nameof(RuleSeverity.Error),
                AdminUiMessages.SeverityErrorLabel,
                string.Equals(selected, nameof(RuleSeverity.Error), StringComparison.OrdinalIgnoreCase)),
            new PolicySelectOptionViewModel(
                nameof(RuleSeverity.Warning),
                AdminUiMessages.SeverityWarningLabel,
                string.Equals(selected, nameof(RuleSeverity.Warning), StringComparison.OrdinalIgnoreCase)),
            new PolicySelectOptionViewModel(
                nameof(RuleSeverity.Info),
                AdminUiMessages.SeverityInfoLabel,
                string.Equals(selected, nameof(RuleSeverity.Info), StringComparison.OrdinalIgnoreCase))
        ];
    }

    private static IReadOnlyList<PolicySelectOptionViewModel> BuildCrossSubmissionDraftOptions(string selected)
    {
        return
        [
            new PolicySelectOptionViewModel(
                nameof(CrossSubmissionDraftPolicy.AllowDraftReferences),
                AdminUiMessages.CrossSubmissionAllowDraftLabel,
                string.Equals(selected, nameof(CrossSubmissionDraftPolicy.AllowDraftReferences), StringComparison.OrdinalIgnoreCase)),
            new PolicySelectOptionViewModel(
                nameof(CrossSubmissionDraftPolicy.WarnOnDraftReferences),
                AdminUiMessages.CrossSubmissionWarnDraftLabel,
                string.Equals(selected, nameof(CrossSubmissionDraftPolicy.WarnOnDraftReferences), StringComparison.OrdinalIgnoreCase)),
            new PolicySelectOptionViewModel(
                nameof(CrossSubmissionDraftPolicy.BlockFinaliseOnDraftReferences),
                AdminUiMessages.CrossSubmissionBlockFinaliseDraftLabel,
                string.Equals(selected, nameof(CrossSubmissionDraftPolicy.BlockFinaliseOnDraftReferences), StringComparison.OrdinalIgnoreCase))
        ];
    }
}
