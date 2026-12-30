using System.Text.Json;
using System.Text.Json.Serialization;
using EstateDataCollection.Common.Messages;
using EstateDataCollection.Domain.Schema;

namespace EstateDataCollection.Admin.UI.Models.ViewModels;

public sealed record DraftMergePolicyFormValues(
    string Mode = "default",
    string KeyedArrayMergeRulesJson = "")
{
    private static readonly JsonSerializerOptions RulesJsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        WriteIndented = true
    };

    public static DraftMergePolicyFormValues FromDomain(SchemaValidationPolicy? policy)
    {
        if (policy is null)
        {
            return new DraftMergePolicyFormValues(Mode: "default");
        }

        if (policy.DraftMergeStrategy == DraftMergeStrategy.KeyedArray ||
            policy.KeyedArrayMergeRules is { Count: > 0 })
        {
            return new DraftMergePolicyFormValues(
                Mode: "keyed",
                KeyedArrayMergeRulesJson: policy.KeyedArrayMergeRules is { Count: > 0 }
                    ? JsonSerializer.Serialize(policy.KeyedArrayMergeRules, RulesJsonOptions)
                    : string.Empty);
        }

        return new DraftMergePolicyFormValues(Mode: "default");
    }
}

public sealed record DraftMergePolicyFieldsetViewModel(
    bool IsDefault,
    bool IsRfc7396,
    bool IsKeyedArray,
    string ConditionalPanelClass,
    string KeyedArrayMergeRulesJsonInput,
    string SummaryText)
{
    public static DraftMergePolicyFieldsetViewModel Create(DraftMergePolicyFormValues? formValues)
    {
        var values = formValues ?? new DraftMergePolicyFormValues();
        var mode = values.Mode?.Trim() ?? "default";

        var isKeyed = string.Equals(mode, "keyed", StringComparison.OrdinalIgnoreCase);
        var isRfc = string.Equals(mode, "rfc7396", StringComparison.OrdinalIgnoreCase);
        var isDefault = !isKeyed && !isRfc;

        var conditionalPanelClass = isKeyed
            ? "govuk-radios__conditional"
            : "govuk-radios__conditional govuk-radios__conditional--hidden";

        var summary = isDefault
            ? AdminUiMessages.PolicyDefaultSummary
            : isRfc
                ? "RFC 7396 JSON Merge Patch (arrays replaced wholesale)"
                : !string.IsNullOrWhiteSpace(values.KeyedArrayMergeRulesJson)
                    ? "KeyedArray (custom merge rules configured)"
                    : "KeyedArray (inferred / dialect defaults)";

        return new DraftMergePolicyFieldsetViewModel(
            IsDefault: isDefault,
            IsRfc7396: isRfc,
            IsKeyedArray: isKeyed,
            ConditionalPanelClass: conditionalPanelClass,
            KeyedArrayMergeRulesJsonInput: values.KeyedArrayMergeRulesJson ?? string.Empty,
            SummaryText: summary);
    }
}
