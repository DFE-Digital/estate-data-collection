using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using EstateDataCollection.Common.Messages;
using EstateDataCollection.Domain.Files;
using EstateDataCollection.Domain.Schema;

namespace EstateDataCollection.Admin.UI.Models.ViewModels;

public sealed record FilePolicyFormValues(
    string Mode = "default",
    string AllowedExtensions = "",
    string MaxFileSizeMb = "",
    string MaxSubmissionTotalSizeMb = "",
    string MaxFilesPerSubmission = "",
    string UnsafeFinalisationPolicy = "",
    string InvalidFinalisationPolicy = "",
    bool ExtractGpsCoordinates = false,
    string CategoriesJson = "",
    string ManifestArrayPointer = "",
    string ManifestFileIdProperty = "",
    string ManifestSha256Property = "",
    string ManifestCategoryProperty = "",
    bool ManifestRequireReadyOnFinalise = true)
{
    private static readonly JsonSerializerOptions CategoryJsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        WriteIndented = true
    };

    public static FilePolicyFormValues FromDomain(SchemaFilePolicy? policy)
    {
        if (policy is null)
        {
            return new FilePolicyFormValues(Mode: "default");
        }

        if (!policy.Enabled)
        {
            return new FilePolicyFormValues(Mode: "disabled");
        }

        return new FilePolicyFormValues(
            Mode: "enabled",
            AllowedExtensions: policy.AllowedExtensions is { Count: > 0 }
                ? string.Join(", ", policy.AllowedExtensions)
                : string.Empty,
            MaxFileSizeMb: policy.MaxFileSizeMb?.ToString(CultureInfo.InvariantCulture) ?? string.Empty,
            MaxSubmissionTotalSizeMb: policy.MaxSubmissionTotalSizeMb?.ToString(CultureInfo.InvariantCulture) ?? string.Empty,
            MaxFilesPerSubmission: policy.MaxFilesPerSubmission?.ToString(CultureInfo.InvariantCulture) ?? string.Empty,
            UnsafeFinalisationPolicy: policy.UnsafeFileFinalisationPolicy?.ToString() ?? string.Empty,
            InvalidFinalisationPolicy: policy.InvalidFileFinalisationPolicy?.ToString() ?? string.Empty,
            ExtractGpsCoordinates: policy.ExtractGpsCoordinates,
            CategoriesJson: policy.Categories is { Count: > 0 }
                ? JsonSerializer.Serialize(policy.Categories, CategoryJsonOptions)
                : string.Empty,
            ManifestArrayPointer: policy.ManifestBinding?.ArrayPointer ?? string.Empty,
            ManifestFileIdProperty: policy.ManifestBinding?.FileIdProperty ?? string.Empty,
            ManifestSha256Property: policy.ManifestBinding?.Sha256Property ?? string.Empty,
            ManifestCategoryProperty: policy.ManifestBinding?.CategoryProperty ?? string.Empty,
            ManifestRequireReadyOnFinalise: policy.ManifestBinding?.RequireReadyOnFinalise ?? true);
    }
}

public sealed record FilePolicySelectOptionViewModel(
    string Value,
    string Label,
    bool IsSelected);

public sealed record FilePolicyFieldsetViewModel(
    bool IsDefault,
    bool IsEnabled,
    bool IsDisabled,
    string ConditionalPanelClass,
    string AllowedExtensionsInput,
    string MaxFileSizeMbInput,
    string MaxSubmissionTotalSizeMbInput,
    string MaxFilesPerSubmissionInput,
    IReadOnlyList<FilePolicySelectOptionViewModel> UnsafePolicyOptions,
    IReadOnlyList<FilePolicySelectOptionViewModel> InvalidPolicyOptions,
    bool ExtractGpsCoordinates,
    string CategoriesJsonInput,
    bool AreCategoriesExpanded,
    string ManifestArrayPointerInput = "",
    string ManifestFileIdPropertyInput = "",
    string ManifestSha256PropertyInput = "",
    string ManifestCategoryPropertyInput = "",
    bool ManifestRequireReadyOnFinalise = true,
    bool IsManifestBindingExpanded = false,
    string SummaryText = "")
{
    public static FilePolicyFieldsetViewModel Create(FilePolicyFormValues? formValues)
    {
        var values = formValues ?? new FilePolicyFormValues();
        var mode = values.Mode?.Trim() ?? "default";

        var isEnabled = string.Equals(mode, "enabled", StringComparison.OrdinalIgnoreCase);
        var isDisabled = string.Equals(mode, "disabled", StringComparison.OrdinalIgnoreCase);
        var isDefault = !isEnabled && !isDisabled;

        var conditionalPanelClass = isEnabled
            ? "govuk-radios__conditional"
            : "govuk-radios__conditional govuk-radios__conditional--hidden";

        var hasManifestInput =
            !string.IsNullOrWhiteSpace(values.ManifestArrayPointer) ||
            !string.IsNullOrWhiteSpace(values.ManifestFileIdProperty) ||
            !string.IsNullOrWhiteSpace(values.ManifestSha256Property) ||
            !string.IsNullOrWhiteSpace(values.ManifestCategoryProperty);

        return new FilePolicyFieldsetViewModel(
            IsDefault: isDefault,
            IsEnabled: isEnabled,
            IsDisabled: isDisabled,
            ConditionalPanelClass: conditionalPanelClass,
            AllowedExtensionsInput: values.AllowedExtensions ?? string.Empty,
            MaxFileSizeMbInput: values.MaxFileSizeMb ?? string.Empty,
            MaxSubmissionTotalSizeMbInput: values.MaxSubmissionTotalSizeMb ?? string.Empty,
            MaxFilesPerSubmissionInput: values.MaxFilesPerSubmission ?? string.Empty,
            UnsafePolicyOptions: BuildFinalisationPolicyOptions(values.UnsafeFinalisationPolicy),
            InvalidPolicyOptions: BuildFinalisationPolicyOptions(values.InvalidFinalisationPolicy),
            ExtractGpsCoordinates: values.ExtractGpsCoordinates,
            CategoriesJsonInput: values.CategoriesJson ?? string.Empty,
            AreCategoriesExpanded: !string.IsNullOrWhiteSpace(values.CategoriesJson),
            ManifestArrayPointerInput: values.ManifestArrayPointer ?? string.Empty,
            ManifestFileIdPropertyInput: values.ManifestFileIdProperty ?? string.Empty,
            ManifestSha256PropertyInput: values.ManifestSha256Property ?? string.Empty,
            ManifestCategoryPropertyInput: values.ManifestCategoryProperty ?? string.Empty,
            ManifestRequireReadyOnFinalise: values.ManifestRequireReadyOnFinalise,
            IsManifestBindingExpanded: hasManifestInput,
            SummaryText: BuildSummaryText(isDefault, isDisabled, values, hasManifestInput));
    }

    private static string BuildSummaryText(
        bool isDefault,
        bool isDisabled,
        FilePolicyFormValues values,
        bool hasManifestInput)
    {
        if (isDefault)
        {
            return AdminUiMessages.PolicyDefaultSummary;
        }

        if (isDisabled)
        {
            return AdminUiMessages.PolicyDisabledSummary;
        }

        var parts = new List<string>();
        if (!string.IsNullOrWhiteSpace(values.AllowedExtensions))
        {
            parts.Add($"extensions: {values.AllowedExtensions.Trim()}");
        }

        if (!string.IsNullOrWhiteSpace(values.MaxFileSizeMb))
        {
            parts.Add($"max {values.MaxFileSizeMb.Trim()} MB/file");
        }

        if (!string.IsNullOrWhiteSpace(values.MaxFilesPerSubmission))
        {
            parts.Add($"max {values.MaxFilesPerSubmission.Trim()} files");
        }

        if (hasManifestInput)
        {
            parts.Add($"manifest {values.ManifestArrayPointer.Trim()}");
        }

        return parts.Count > 0
            ? $"Enabled — {string.Join(", ", parts)}"
            : "Enabled (inheriting environment limits)";
    }

    private static IReadOnlyList<FilePolicySelectOptionViewModel> BuildFinalisationPolicyOptions(string? selected)
    {
        var trimmed = selected?.Trim() ?? string.Empty;
        return
        [
            new FilePolicySelectOptionViewModel(
                Value: string.Empty,
                Label: AdminUiMessages.FilePolicyInheritDefaultLabel,
                IsSelected: string.IsNullOrWhiteSpace(trimmed)),
            new FilePolicySelectOptionViewModel(
                Value: nameof(RejectedFileFinalisationPolicy.AllowAutoDeleted),
                Label: AdminUiMessages.FilePolicyAllowAutoDeletedLabel,
                IsSelected: string.Equals(trimmed, nameof(RejectedFileFinalisationPolicy.AllowAutoDeleted), StringComparison.OrdinalIgnoreCase)),
            new FilePolicySelectOptionViewModel(
                Value: nameof(RejectedFileFinalisationPolicy.BlockUntilDismissed),
                Label: AdminUiMessages.FilePolicyBlockUntilDismissedLabel,
                IsSelected: string.Equals(trimmed, nameof(RejectedFileFinalisationPolicy.BlockUntilDismissed), StringComparison.OrdinalIgnoreCase))
        ];
    }
}
