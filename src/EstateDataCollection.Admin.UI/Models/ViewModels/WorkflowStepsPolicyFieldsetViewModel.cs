using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using EstateDataCollection.Application.Workflow.Engine.Models;
using EstateDataCollection.Common.Messages;
using EstateDataCollection.Domain.Schema;

namespace EstateDataCollection.Admin.UI.Models.ViewModels;

public sealed record ConfigurableWorkflowStepDefinition(
    string StepId,
    string DisplayName,
    string Description);

public sealed record WorkflowStepOverrideFormValue(
    string StepId,
    string State = "",
    string Operations = "");

public sealed record WorkflowStepsPolicyFormValues(
    string Mode = "default",
    IReadOnlyDictionary<string, WorkflowStepOverrideFormValue>? KnownSteps = null,
    string CdeViewsJson = "",
    string AdditionalStepsJson = "")
{
    public static IReadOnlyList<ConfigurableWorkflowStepDefinition> KnownConfigurableSteps { get; } =
    [
        new(
            WorkflowStepIds.PayloadEntityEnrichment,
            "Payload Entity Enrichment",
            "Extracts valid_site_ids, valid_block_ids, and valid_evidence_ids from payload entities."),
        new(
            WorkflowStepIds.CrossSubmissionEnrichment,
            "Cross-Submission Enrichment",
            "Populates ambient.cross_submission.* from sibling submissions and gates identifier-index writes."),
        new(
            WorkflowStepIds.ReferenceDataEnrichment,
            "Reference Data Enrichment",
            "Loads versioned reference datasets into ambient.reference.* for rule evaluation."),
        new(
            WorkflowStepIds.CdeViewEnrichment,
            "CDE View Enrichment",
            "Queries configured CDE tabular views into ambient.cde.<alias> (configure views JSON below)."),
        new(
            WorkflowStepIds.SubmissionFilesEnrichment,
            "Submission Files Enrichment",
            "Projects uploaded file envelopes into ambient.files.* (auto-enables when file attachments are enabled)."),
        new(
            WorkflowStepIds.FileMetadataInspection,
            "File Metadata Inspection",
            "Extracts post-scan image/PDF metadata during clean FileTriage into ambient.files.*.extractedMetadata.")
    ];

    private static readonly HashSet<string> KnownStepIdSet = new(
        KnownConfigurableSteps.Select(s => s.StepId),
        StringComparer.OrdinalIgnoreCase);

    private static readonly JsonSerializerOptions IndentedJsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        WriteIndented = true
    };

    public static WorkflowStepsPolicyFormValues FromDomain(SchemaValidationPolicy? policy)
    {
        if (policy?.Steps is not { Count: > 0 } steps)
        {
            return new WorkflowStepsPolicyFormValues(Mode: "default");
        }

        var knownSteps = new Dictionary<string, WorkflowStepOverrideFormValue>(StringComparer.OrdinalIgnoreCase);
        var cdeViewsJson = string.Empty;
        var additionalSteps = new Dictionary<string, WorkflowStepPolicy>(StringComparer.OrdinalIgnoreCase);

        foreach (var (stepKey, stepPolicy) in steps)
        {
            if (string.IsNullOrWhiteSpace(stepKey) || stepPolicy is null)
            {
                continue;
            }

            var trimmedKey = stepKey.Trim();
            if (!KnownStepIdSet.Contains(trimmedKey))
            {
                additionalSteps[trimmedKey] = stepPolicy;
                continue;
            }

            var isCdeStep = string.Equals(trimmedKey, WorkflowStepIds.CdeViewEnrichment, StringComparison.OrdinalIgnoreCase);
            var hasUnsupportedSettings = false;

            if (stepPolicy.Settings is { Count: > 0 } settings)
            {
                if (isCdeStep)
                {
                    JsonNode? viewsNode = null;
                    foreach (var (sKey, sVal) in settings)
                    {
                        if (string.Equals(sKey, "views", StringComparison.OrdinalIgnoreCase))
                        {
                            viewsNode = sVal;
                        }
                        else
                        {
                            hasUnsupportedSettings = true;
                        }
                    }

                    if (viewsNode is not null && !hasUnsupportedSettings)
                    {
                        cdeViewsJson = viewsNode.ToJsonString(IndentedJsonOptions);
                    }
                }
                else
                {
                    hasUnsupportedSettings = true;
                }
            }

            if (hasUnsupportedSettings)
            {
                additionalSteps[trimmedKey] = stepPolicy;
                continue;
            }

            knownSteps[trimmedKey] = new WorkflowStepOverrideFormValue(
                StepId: trimmedKey,
                State: stepPolicy.Enabled ? "enabled" : "disabled",
                Operations: stepPolicy.Operations is { Count: > 0 }
                    ? string.Join(", ", stepPolicy.Operations)
                    : string.Empty);
        }

        var additionalJson = additionalSteps.Count > 0
            ? JsonSerializer.Serialize(additionalSteps, IndentedJsonOptions)
            : string.Empty;

        return new WorkflowStepsPolicyFormValues(
            Mode: "custom",
            KnownSteps: knownSteps,
            CdeViewsJson: cdeViewsJson,
            AdditionalStepsJson: additionalJson);
    }
}

public sealed record WorkflowStepEditorRowViewModel(
    string StepId,
    string DisplayName,
    string Description,
    string StateFieldName,
    string StateInputId,
    string OperationsFieldName,
    string OperationsInputId,
    IReadOnlyList<PolicySelectOptionViewModel> StateOptions,
    string OperationsInput);

public sealed record WorkflowStepsPolicyFieldsetViewModel(
    bool IsDefault,
    bool IsCustom,
    string ConditionalPanelClass,
    IReadOnlyList<WorkflowStepEditorRowViewModel> KnownStepRows,
    string CdeViewsJsonInput,
    bool AreCdeViewsExpanded,
    string AdditionalStepsJsonInput,
    bool AreAdditionalStepsExpanded,
    string SummaryText)
{
    public static WorkflowStepsPolicyFieldsetViewModel Create(WorkflowStepsPolicyFormValues? formValues)
    {
        var values = formValues ?? new WorkflowStepsPolicyFormValues();
        var mode = values.Mode?.Trim() ?? "default";
        var isCustom = string.Equals(mode, "custom", StringComparison.OrdinalIgnoreCase);
        var isDefault = !isCustom;

        var conditionalPanelClass = isCustom
            ? "govuk-radios__conditional"
            : "govuk-radios__conditional govuk-radios__conditional--hidden";

        var rows = new List<WorkflowStepEditorRowViewModel>(WorkflowStepsPolicyFormValues.KnownConfigurableSteps.Count);
        var activeCount = 0;

        foreach (var step in WorkflowStepsPolicyFormValues.KnownConfigurableSteps)
        {
            WorkflowStepOverrideFormValue? existing = null;
            values.KnownSteps?.TryGetValue(step.StepId, out existing);
            var state = existing?.State?.Trim() ?? string.Empty;
            var operations = existing?.Operations?.Trim() ?? string.Empty;

            if (!string.IsNullOrWhiteSpace(state))
            {
                activeCount++;
            }

            rows.Add(new WorkflowStepEditorRowViewModel(
                StepId: step.StepId,
                DisplayName: step.DisplayName,
                Description: step.Description,
                StateFieldName: $"workflowStepState_{step.StepId}",
                StateInputId: $"workflowStepState-{step.StepId}",
                OperationsFieldName: $"workflowStepOperations_{step.StepId}",
                OperationsInputId: $"workflowStepOperations-{step.StepId}",
                StateOptions:
                [
                    new PolicySelectOptionViewModel(
                        string.Empty,
                        AdminUiMessages.WorkflowStepStateInheritLabel,
                        string.IsNullOrWhiteSpace(state)),
                    new PolicySelectOptionViewModel(
                        "enabled",
                        AdminUiMessages.WorkflowStepStateEnabledLabel,
                        string.Equals(state, "enabled", StringComparison.OrdinalIgnoreCase)),
                    new PolicySelectOptionViewModel(
                        "disabled",
                        AdminUiMessages.WorkflowStepStateDisabledLabel,
                        string.Equals(state, "disabled", StringComparison.OrdinalIgnoreCase))
                ],
                OperationsInput: operations));
        }

        var hasCdeViews = !string.IsNullOrWhiteSpace(values.CdeViewsJson);
        var hasAdditional = !string.IsNullOrWhiteSpace(values.AdditionalStepsJson);

        var summary = BuildSummaryText(isDefault, activeCount, hasCdeViews, hasAdditional);

        return new WorkflowStepsPolicyFieldsetViewModel(
            IsDefault: isDefault,
            IsCustom: isCustom,
            ConditionalPanelClass: conditionalPanelClass,
            KnownStepRows: rows,
            CdeViewsJsonInput: values.CdeViewsJson ?? string.Empty,
            AreCdeViewsExpanded: hasCdeViews,
            AdditionalStepsJsonInput: values.AdditionalStepsJson ?? string.Empty,
            AreAdditionalStepsExpanded: hasAdditional,
            SummaryText: summary);
    }

    private static string BuildSummaryText(
        bool isDefault,
        int knownStepOverrideCount,
        bool hasCdeViews,
        bool hasAdditional)
    {
        if (isDefault)
        {
            return AdminUiMessages.PolicyDefaultSummary;
        }

        var parts = new List<string>();
        if (knownStepOverrideCount > 0)
        {
            parts.Add($"{knownStepOverrideCount} step override(s)");
        }

        if (hasCdeViews)
        {
            parts.Add("CDE views configured");
        }

        if (hasAdditional)
        {
            parts.Add("additional steps JSON");
        }

        return parts.Count > 0
            ? $"Custom — {string.Join(", ", parts)}"
            : "Custom (no step overrides specified)";
    }
}
