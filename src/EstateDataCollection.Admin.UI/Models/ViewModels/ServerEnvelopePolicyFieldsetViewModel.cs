using System.Text.Json;
using System.Text.Json.Serialization;
using EstateDataCollection.Common.Messages;
using EstateDataCollection.Domain.Schema;

namespace EstateDataCollection.Admin.UI.Models.ViewModels;

public sealed record ServerEnvelopePolicyFormValues(
    string Mode = "default",
    bool OnlyStampSchemaDeclaredProperties = true,
    string ForbiddenClientPaths = "",
    string StatusTargetPointer = "",
    string StatusDraftValue = "",
    string StatusFinaliseValue = "",
    string StatusForbiddenClientValues = "",
    string FieldBindingsJson = "")
{
    private static readonly JsonSerializerOptions BindingJsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() }
    };

    public static ServerEnvelopePolicyFormValues FromDomain(SchemaValidationPolicy? policy)
    {
        var envelope = policy?.ServerEnvelope;
        if (envelope is null)
        {
            return new ServerEnvelopePolicyFormValues(Mode: "default");
        }

        var isEmptyDisabled =
            (envelope.FieldBindings is null || envelope.FieldBindings.Count == 0) &&
            envelope.StatusBinding is null &&
            (envelope.ForbiddenClientPaths is null || envelope.ForbiddenClientPaths.Count == 0);

        if (isEmptyDisabled)
        {
            return new ServerEnvelopePolicyFormValues(Mode: "disabled");
        }

        return new ServerEnvelopePolicyFormValues(
            Mode: "custom",
            OnlyStampSchemaDeclaredProperties: envelope.OnlyStampSchemaDeclaredProperties,
            ForbiddenClientPaths: envelope.ForbiddenClientPaths is { Count: > 0 }
                ? string.Join(", ", envelope.ForbiddenClientPaths)
                : string.Empty,
            StatusTargetPointer: envelope.StatusBinding?.TargetPointer ?? string.Empty,
            StatusDraftValue: envelope.StatusBinding?.DraftValue ?? string.Empty,
            StatusFinaliseValue: envelope.StatusBinding?.FinaliseValue ?? string.Empty,
            StatusForbiddenClientValues: envelope.StatusBinding?.ForbiddenClientValues is { Count: > 0 }
                ? string.Join(", ", envelope.StatusBinding.ForbiddenClientValues)
                : string.Empty,
            FieldBindingsJson: envelope.FieldBindings is { Count: > 0 }
                ? JsonSerializer.Serialize(envelope.FieldBindings, BindingJsonOptions)
                : string.Empty);
    }
}

public sealed record ServerEnvelopePolicyFieldsetViewModel(
    bool IsDefault,
    bool IsCustom,
    bool IsDisabled,
    string ConditionalPanelClass,
    bool OnlyStampSchemaDeclaredProperties,
    string ForbiddenClientPathsInput,
    string StatusTargetPointerInput,
    string StatusDraftValueInput,
    string StatusFinaliseValueInput,
    string StatusForbiddenClientValuesInput,
    bool IsStatusBindingExpanded,
    string FieldBindingsJsonInput,
    bool AreFieldBindingsExpanded,
    string SummaryText)
{
    public static ServerEnvelopePolicyFieldsetViewModel Create(ServerEnvelopePolicyFormValues? formValues)
    {
        var values = formValues ?? new ServerEnvelopePolicyFormValues();
        var mode = values.Mode?.Trim() ?? "default";

        var isCustom = string.Equals(mode, "custom", StringComparison.OrdinalIgnoreCase);
        var isDisabled = string.Equals(mode, "disabled", StringComparison.OrdinalIgnoreCase);
        var isDefault = !isCustom && !isDisabled;

        var conditionalPanelClass = isCustom
            ? "govuk-radios__conditional"
            : "govuk-radios__conditional govuk-radios__conditional--hidden";

        var hasStatusInput =
            !string.IsNullOrWhiteSpace(values.StatusTargetPointer) ||
            !string.IsNullOrWhiteSpace(values.StatusDraftValue) ||
            !string.IsNullOrWhiteSpace(values.StatusFinaliseValue) ||
            !string.IsNullOrWhiteSpace(values.StatusForbiddenClientValues);

        var hasBindingsInput = !string.IsNullOrWhiteSpace(values.FieldBindingsJson);

        return new ServerEnvelopePolicyFieldsetViewModel(
            IsDefault: isDefault,
            IsCustom: isCustom,
            IsDisabled: isDisabled,
            ConditionalPanelClass: conditionalPanelClass,
            OnlyStampSchemaDeclaredProperties: values.OnlyStampSchemaDeclaredProperties,
            ForbiddenClientPathsInput: values.ForbiddenClientPaths ?? string.Empty,
            StatusTargetPointerInput: values.StatusTargetPointer ?? string.Empty,
            StatusDraftValueInput: values.StatusDraftValue ?? string.Empty,
            StatusFinaliseValueInput: values.StatusFinaliseValue ?? string.Empty,
            StatusForbiddenClientValuesInput: values.StatusForbiddenClientValues ?? string.Empty,
            IsStatusBindingExpanded: hasStatusInput,
            FieldBindingsJsonInput: values.FieldBindingsJson ?? string.Empty,
            AreFieldBindingsExpanded: hasBindingsInput,
            SummaryText: BuildSummaryText(isDefault, isDisabled, values, hasStatusInput, hasBindingsInput));
    }

    private static string BuildSummaryText(
        bool isDefault,
        bool isDisabled,
        ServerEnvelopePolicyFormValues values,
        bool hasStatusInput,
        bool hasBindingsInput)
    {
        if (isDefault)
        {
            return AdminUiMessages.PolicyDialectDefaultSummary;
        }

        if (isDisabled)
        {
            return AdminUiMessages.PolicyDisabledSummary;
        }

        var parts = new List<string>();
        if (hasBindingsInput)
        {
            parts.Add("field bindings");
        }

        if (hasStatusInput)
        {
            parts.Add($"status {values.StatusTargetPointer.Trim()}");
        }

        if (!string.IsNullOrWhiteSpace(values.ForbiddenClientPaths))
        {
            parts.Add("forbidden paths");
        }

        return parts.Count > 0
            ? $"Custom — {string.Join(", ", parts)}"
            : "Custom (no bindings configured)";
    }
}
