using System.Text.Json;
using System.Text.Json.Nodes;
using EstateDataCollection.Common.Messages;
using EstateDataCollection.Domain.Schema;

namespace EstateDataCollection.Admin.UI.Models.ViewModels;

public sealed record DialectOptionsPolicyFormValues(
    string Mode = "default",
    string DialectOptionsJson = "")
{
    private static readonly JsonSerializerOptions IndentedJsonOptions = new()
    {
        WriteIndented = true
    };

    public static DialectOptionsPolicyFormValues FromDomain(SchemaValidationPolicy? policy)
    {
        if (policy?.DialectOptions is not { Count: > 0 } options)
        {
            return new DialectOptionsPolicyFormValues(Mode: "default");
        }

        var obj = new JsonObject();
        foreach (var (key, value) in options)
        {
            obj[key] = value?.DeepClone();
        }

        return new DialectOptionsPolicyFormValues(
            Mode: "custom",
            DialectOptionsJson: obj.ToJsonString(IndentedJsonOptions));
    }
}

public sealed record DialectOptionsPolicyFieldsetViewModel(
    bool IsDefault,
    bool IsCustom,
    string ConditionalPanelClass,
    string DialectOptionsJsonInput,
    string SummaryText)
{
    public static DialectOptionsPolicyFieldsetViewModel Create(DialectOptionsPolicyFormValues? formValues)
    {
        var values = formValues ?? new DialectOptionsPolicyFormValues();
        var mode = values.Mode?.Trim() ?? "default";
        var isCustom = string.Equals(mode, "custom", StringComparison.OrdinalIgnoreCase);
        var isDefault = !isCustom;

        var conditionalPanelClass = isCustom
            ? "govuk-radios__conditional"
            : "govuk-radios__conditional govuk-radios__conditional--hidden";

        var summary = isDefault
            ? AdminUiMessages.PolicyDialectDefaultSummary
            : !string.IsNullOrWhiteSpace(values.DialectOptionsJson)
                ? "Custom — dialect options JSON configured"
                : "Custom";

        return new DialectOptionsPolicyFieldsetViewModel(
            IsDefault: isDefault,
            IsCustom: isCustom,
            ConditionalPanelClass: conditionalPanelClass,
            DialectOptionsJsonInput: values.DialectOptionsJson ?? string.Empty,
            SummaryText: summary);
    }
}
