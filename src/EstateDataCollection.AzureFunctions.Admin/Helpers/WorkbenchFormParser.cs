using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using EstateDataCollection.Admin.UI.Models;
using EstateDataCollection.Admin.UI.Models.ViewModels;
using EstateDataCollection.Application.Workflow.Engine.Models;
using EstateDataCollection.Application.Workflow.Pipelines.Models;
using EstateDataCollection.Common.Messages;
using EstateDataCollection.Common.Results;
using EstateDataCollection.Domain.Cde;
using EstateDataCollection.Domain.Files;
using EstateDataCollection.Domain.Schema;
using Microsoft.AspNetCore.Http;

namespace EstateDataCollection.AzureFunctions.Admin.Helpers;

public static class WorkbenchFormParser
{
    private static readonly char[] ExtensionSeparators = [',', ';', ' ', '\t', '\r', '\n'];
    private static readonly char[] ListSeparators = [',', ';', '\r', '\n'];

    private static readonly JsonSerializerOptions PolicyJsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter() }
    };

    private static bool ParseCheckboxBool(IFormCollection form, string fieldName, bool defaultWhenMissing = false)
    {
        if (!form.TryGetValue(fieldName, out var values) || values.Count == 0)
        {
            return defaultWhenMissing;
        }

        foreach (var raw in values)
        {
            var trimmed = raw?.Trim();
            if (string.Equals(trimmed, "true", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(trimmed, "on", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    public static bool HasValidationPolicyFormFields(IFormCollection form)
    {
        return form.ContainsKey("validationPolicyMode") ||
               form.ContainsKey("draftMergePolicyMode") ||
               form.ContainsKey("workflowStepsPolicyMode") ||
               form.ContainsKey("serverEnvelopePolicyMode") ||
               form.ContainsKey("dialectOptionsPolicyMode");
    }

    public static bool HasAllValidationPolicyFormFields(IFormCollection form)
    {
        return form.ContainsKey("validationPolicyMode") &&
               form.ContainsKey("draftMergePolicyMode") &&
               form.ContainsKey("workflowStepsPolicyMode") &&
               form.ContainsKey("serverEnvelopePolicyMode") &&
               form.ContainsKey("dialectOptionsPolicyMode");
    }

    public static ContractPoliciesFormValues ParseContractPoliciesFormValues(IFormCollection form)
    {
        return new ContractPoliciesFormValues(
            ValidationPolicy: ParseValidationPolicyFormValues(form),
            WorkflowStepsPolicy: ParseWorkflowStepsPolicyFormValues(form),
            DraftMergePolicy: ParseDraftMergePolicyFormValues(form),
            ServerEnvelopePolicy: ParseServerEnvelopePolicyFormValues(form),
            FilePolicy: ParseFilePolicyFormValues(form),
            DialectOptionsPolicy: ParseDialectOptionsPolicyFormValues(form));
    }

    public static ValidationPolicyFormValues ParseValidationPolicyFormValues(IFormCollection form)
    {
        var rawMode = form["validationPolicyMode"].ToString().Trim();
        var mode = string.Equals(rawMode, "custom", StringComparison.OrdinalIgnoreCase)
            ? "custom"
            : "default";

        return new ValidationPolicyFormValues(
            Mode: mode,
            FailOnMinimumSeverity: form["validationPolicyFailOnMinimumSeverity"].ToString().Trim(),
            CrossSubmissionDraftPolicy: form["validationPolicyCrossSubmissionDraftPolicy"].ToString().Trim(),
            NumericToleranceOverride: form["validationPolicyNumericToleranceOverride"].ToString().Trim());
    }

    public static DraftMergePolicyFormValues ParseDraftMergePolicyFormValues(IFormCollection form)
    {
        var rawMode = form["draftMergePolicyMode"].ToString().Trim();
        var mode = rawMode.ToLowerInvariant() switch
        {
            "rfc7396" => "rfc7396",
            "keyed" => "keyed",
            _ => "default"
        };

        return new DraftMergePolicyFormValues(
            Mode: mode,
            KeyedArrayMergeRulesJson: form["draftMergeKeyedArrayRulesJson"].ToString());
    }

    public static WorkflowStepsPolicyFormValues ParseWorkflowStepsPolicyFormValues(IFormCollection form)
    {
        var rawMode = form["workflowStepsPolicyMode"].ToString().Trim();
        var mode = string.Equals(rawMode, "custom", StringComparison.OrdinalIgnoreCase)
            ? "custom"
            : "default";

        var knownSteps = new Dictionary<string, WorkflowStepOverrideFormValue>(StringComparer.OrdinalIgnoreCase);
        foreach (var step in WorkflowStepsPolicyFormValues.KnownConfigurableSteps)
        {
            var rawState = form[$"workflowStepState_{step.StepId}"].ToString().Trim();
            var normalisedState = rawState.ToLowerInvariant() switch
            {
                "enabled" => "enabled",
                "disabled" => "disabled",
                _ => string.Empty
            };
            var operations = form[$"workflowStepOperations_{step.StepId}"].ToString().Trim();
            if (!string.IsNullOrEmpty(normalisedState) || !string.IsNullOrEmpty(operations))
            {
                knownSteps[step.StepId] = new WorkflowStepOverrideFormValue(step.StepId, normalisedState, operations);
            }
        }

        return new WorkflowStepsPolicyFormValues(
            Mode: mode,
            KnownSteps: knownSteps,
            CdeViewsJson: form["workflowStepsCdeViewsJson"].ToString(),
            AdditionalStepsJson: form["workflowStepsAdditionalJson"].ToString());
    }

    public static ServerEnvelopePolicyFormValues ParseServerEnvelopePolicyFormValues(IFormCollection form)
    {
        var rawMode = form["serverEnvelopePolicyMode"].ToString().Trim();
        var mode = rawMode.ToLowerInvariant() switch
        {
            "custom" => "custom",
            "disabled" => "disabled",
            _ => "default"
        };

        var onlyStampDeclared = ParseCheckboxBool(form, "serverEnvelopeOnlyStampDeclared", defaultWhenMissing: true);

        return new ServerEnvelopePolicyFormValues(
            Mode: mode,
            OnlyStampSchemaDeclaredProperties: onlyStampDeclared,
            ForbiddenClientPaths: form["serverEnvelopeForbiddenClientPaths"].ToString().Trim(),
            StatusTargetPointer: form["serverEnvelopeStatusTargetPointer"].ToString().Trim(),
            StatusDraftValue: form["serverEnvelopeStatusDraftValue"].ToString().Trim(),
            StatusFinaliseValue: form["serverEnvelopeStatusFinaliseValue"].ToString().Trim(),
            StatusForbiddenClientValues: form["serverEnvelopeStatusForbiddenClientValues"].ToString().Trim(),
            FieldBindingsJson: form["serverEnvelopeFieldBindingsJson"].ToString());
    }

    public static DialectOptionsPolicyFormValues ParseDialectOptionsPolicyFormValues(IFormCollection form)
    {
        var rawMode = form["dialectOptionsPolicyMode"].ToString().Trim();
        var mode = string.Equals(rawMode, "custom", StringComparison.OrdinalIgnoreCase)
            ? "custom"
            : "default";

        return new DialectOptionsPolicyFormValues(
            Mode: mode,
            DialectOptionsJson: form["dialectOptionsJson"].ToString());
    }

    public static SchemaValidationPolicyPatch? ParseValidationPolicyPatch(
        IFormCollection form,
        List<ValidationError>? validationErrors = null)
    {
        var validationValues = ParseValidationPolicyFormValues(form);
        var draftMergeValues = ParseDraftMergePolicyFormValues(form);
        var workflowStepsValues = ParseWorkflowStepsPolicyFormValues(form);
        var serverEnvelopeValues = ParseServerEnvelopePolicyFormValues(form);
        var dialectOptionsValues = ParseDialectOptionsPolicyFormValues(form);

        var hasCoreOverride = false;
        RuleSeverity? failOnMinimumSeverity = null;
        CrossSubmissionDraftPolicy? crossSubmissionDraftPolicy = null;
        decimal? numericToleranceOverride = null;

        if (string.Equals(validationValues.Mode, "custom", StringComparison.OrdinalIgnoreCase))
        {
            hasCoreOverride = true;

            if (string.IsNullOrWhiteSpace(validationValues.FailOnMinimumSeverity))
            {
                failOnMinimumSeverity = RuleSeverity.Error;
            }
            else if (Enum.TryParse<RuleSeverity>(validationValues.FailOnMinimumSeverity, ignoreCase: true, out var parsedSeverity) &&
                     Enum.IsDefined(parsedSeverity))
            {
                failOnMinimumSeverity = parsedSeverity;
            }
            else
            {
                validationErrors?.Add(new ValidationError(
                    "validationPolicyFailOnMinimumSeverity",
                    AdminUiMessages.ValidationPolicyUnsupportedSeverity(validationValues.FailOnMinimumSeverity)));
            }

            if (string.IsNullOrWhiteSpace(validationValues.CrossSubmissionDraftPolicy))
            {
                crossSubmissionDraftPolicy = CrossSubmissionDraftPolicy.WarnOnDraftReferences;
            }
            else if (Enum.TryParse<CrossSubmissionDraftPolicy>(validationValues.CrossSubmissionDraftPolicy, ignoreCase: true, out var parsedDraftPolicy) &&
                     Enum.IsDefined(parsedDraftPolicy))
            {
                crossSubmissionDraftPolicy = parsedDraftPolicy;
            }
            else
            {
                validationErrors?.Add(new ValidationError(
                    "validationPolicyCrossSubmissionDraftPolicy",
                    AdminUiMessages.ValidationPolicyUnsupportedCrossSubmissionDraftPolicy(validationValues.CrossSubmissionDraftPolicy)));
            }

            if (!string.IsNullOrWhiteSpace(validationValues.NumericToleranceOverride))
            {
                if (decimal.TryParse(
                        validationValues.NumericToleranceOverride,
                        NumberStyles.Number,
                        CultureInfo.InvariantCulture,
                        out var parsedTolerance) &&
                    parsedTolerance >= 0m)
                {
                    numericToleranceOverride = parsedTolerance;
                }
                else
                {
                    validationErrors?.Add(new ValidationError(
                        "validationPolicyNumericToleranceOverride",
                        AdminUiMessages.ValidationPolicyNumericToleranceInvalid));
                }
            }
        }

        var hasDraftMergeOverride = false;
        DraftMergeStrategy? draftMergeStrategy = null;
        IReadOnlyList<KeyedArrayMergeRule>? keyedArrayMergeRules = null;

        if (string.Equals(draftMergeValues.Mode, "rfc7396", StringComparison.OrdinalIgnoreCase))
        {
            hasDraftMergeOverride = true;
            draftMergeStrategy = DraftMergeStrategy.Rfc7396;
            keyedArrayMergeRules = null;
        }
        else if (string.Equals(draftMergeValues.Mode, "keyed", StringComparison.OrdinalIgnoreCase))
        {
            hasDraftMergeOverride = true;
            draftMergeStrategy = DraftMergeStrategy.KeyedArray;

            if (!string.IsNullOrWhiteSpace(draftMergeValues.KeyedArrayMergeRulesJson))
            {
                var trimmedRules = draftMergeValues.KeyedArrayMergeRulesJson.Trim();
                try
                {
                    using var doc = JsonDocument.Parse(trimmedRules);
                    if (doc.RootElement.ValueKind != JsonValueKind.Array)
                    {
                        validationErrors?.Add(new ValidationError(
                            "draftMergeKeyedArrayRulesJson",
                            AdminUiMessages.DraftMergeKeyedRulesMustBeJsonArray));
                    }
                    else
                    {
                        var deserialisedRules = JsonSerializer.Deserialize<List<KeyedArrayMergeRule>>(
                            trimmedRules,
                            PolicyJsonOptions);
                        if (deserialisedRules is { Count: > 0 })
                        {
                            for (var i = 0; i < deserialisedRules.Count; i++)
                            {
                                var rule = deserialisedRules[i];
                                if (rule is null)
                                {
                                    continue;
                                }

                                var ruleCheck = rule.ValidateDefinition($"draftMergeKeyedArrayRulesJson[{i}]");
                                if (ruleCheck.IsFailure && validationErrors is not null)
                                {
                                    validationErrors.AddRange(ruleCheck.Error.ValidationErrors);
                                }
                            }

                            keyedArrayMergeRules = deserialisedRules
                                .Where(r => r is not null)
                                .Select(r => r.Normalise())
                                .ToArray();
                        }
                    }
                }
                catch (JsonException ex)
                {
                    validationErrors?.Add(new ValidationError(
                        "draftMergeKeyedArrayRulesJson",
                        AdminUiMessages.InvalidJsonDetail(ex.Message)));
                }
            }
        }

        var hasWorkflowStepsOverride = false;
        Dictionary<string, WorkflowStepPolicy>? steps = null;

        if (string.Equals(workflowStepsValues.Mode, "custom", StringComparison.OrdinalIgnoreCase))
        {
            hasWorkflowStepsOverride = true;
            steps = ParseWorkflowSteps(workflowStepsValues, validationErrors);
        }

        var hasServerEnvelopeOverride = false;
        ServerEnvelopePolicy? serverEnvelope = null;

        if (string.Equals(serverEnvelopeValues.Mode, "disabled", StringComparison.OrdinalIgnoreCase))
        {
            hasServerEnvelopeOverride = true;
            serverEnvelope = new ServerEnvelopePolicy
            {
                OnlyStampSchemaDeclaredProperties = true,
                FieldBindings = [],
                StatusBinding = null,
                ForbiddenClientPaths = []
            };
        }
        else if (string.Equals(serverEnvelopeValues.Mode, "custom", StringComparison.OrdinalIgnoreCase))
        {
            hasServerEnvelopeOverride = true;
            serverEnvelope = ParseServerEnvelope(serverEnvelopeValues, validationErrors);
        }

        var hasDialectOptionsOverride = false;
        Dictionary<string, JsonNode?>? dialectOptions = null;

        if (string.Equals(dialectOptionsValues.Mode, "custom", StringComparison.OrdinalIgnoreCase))
        {
            hasDialectOptionsOverride = true;
            dialectOptions = ParseDialectOptions(dialectOptionsValues.DialectOptionsJson, validationErrors);
        }

        var patch = new SchemaValidationPolicyPatch
        {
            HasCoreOverride = hasCoreOverride,
            FailOnMinimumSeverity = failOnMinimumSeverity,
            CrossSubmissionDraftPolicy = crossSubmissionDraftPolicy,
            NumericToleranceOverride = numericToleranceOverride,
            HasDraftMergeOverride = hasDraftMergeOverride,
            DraftMergeStrategy = draftMergeStrategy,
            KeyedArrayMergeRules = keyedArrayMergeRules,
            HasWorkflowStepsOverride = hasWorkflowStepsOverride,
            Steps = steps,
            HasServerEnvelopeOverride = hasServerEnvelopeOverride,
            ServerEnvelope = serverEnvelope,
            HasDialectOptionsOverride = hasDialectOptionsOverride,
            DialectOptions = dialectOptions
        };

        return patch.HasAnyOverride ? patch : null;
    }

    private static Dictionary<string, WorkflowStepPolicy> ParseWorkflowSteps(
        WorkflowStepsPolicyFormValues values,
        List<ValidationError>? validationErrors)
    {
        var steps = new Dictionary<string, WorkflowStepPolicy>(StringComparer.OrdinalIgnoreCase);

        if (values.KnownSteps is { Count: > 0 })
        {
            foreach (var (stepId, stepForm) in values.KnownSteps)
            {
                var hasState = !string.IsNullOrWhiteSpace(stepForm.State);
                var operations = ParseWorkflowOperations(stepId, stepForm.Operations, $"workflowStepOperations_{stepId}", validationErrors);

                if (!hasState && operations is null)
                {
                    continue;
                }

                var enabled = string.Equals(stepForm.State, "enabled", StringComparison.OrdinalIgnoreCase) ||
                              (!hasState && operations is { Count: > 0 });

                steps[stepId] = new WorkflowStepPolicy(enabled, operations).Normalise();
            }
        }

        if (!string.IsNullOrWhiteSpace(values.CdeViewsJson))
        {
            var trimmedViews = values.CdeViewsJson.Trim();
            try
            {
                var parsedViewsNode = JsonNode.Parse(trimmedViews);
                if (parsedViewsNode is not JsonArray viewsArray)
                {
                    validationErrors?.Add(new ValidationError(
                        "workflowStepsCdeViewsJson",
                        AdminUiMessages.WorkflowStepsCdeViewsMustBeJsonArray));
                }
                else
                {
                    var viewsValid = true;
                    for (var i = 0; i < viewsArray.Count; i++)
                    {
                        if (viewsArray[i] is not JsonObject viewObj)
                        {
                            validationErrors?.Add(new ValidationError(
                                "workflowStepsCdeViewsJson",
                                AdminUiMessages.WorkflowStepsCdeViewInvalidItem(i, "entry must be a JSON object.")));
                            viewsValid = false;
                            continue;
                        }

                        var alias = ReadJsonStringPropertyIgnoreCase(viewObj, "alias");
                        var viewAddress = ReadJsonStringPropertyIgnoreCase(viewObj, "viewAddress");
                        if (string.IsNullOrWhiteSpace(alias) || string.IsNullOrWhiteSpace(viewAddress))
                        {
                            validationErrors?.Add(new ValidationError(
                                "workflowStepsCdeViewsJson",
                                AdminUiMessages.WorkflowStepsCdeViewInvalidItem(i, "requires non-empty 'alias' and 'viewAddress'.")));
                            viewsValid = false;
                        }

                        var rawOnUnavailable = ReadJsonStringPropertyIgnoreCase(viewObj, "onUnavailable");
                        if (!string.IsNullOrWhiteSpace(rawOnUnavailable) &&
                            (!Enum.TryParse<CdeViewUnavailablePolicy>(rawOnUnavailable, ignoreCase: true, out var parsedOnUnavailable) ||
                             !Enum.IsDefined(parsedOnUnavailable)))
                        {
                            validationErrors?.Add(new ValidationError(
                                "workflowStepsCdeViewsJson",
                                AdminUiMessages.WorkflowStepsCdeViewInvalidItem(i, $"invalid onUnavailable '{rawOnUnavailable}' (expected Skip, Warn, or Fail).")));
                            viewsValid = false;
                        }
                    }

                    if (viewsValid)
                    {
                        var existingCde = steps.TryGetValue(WorkflowStepIds.CdeViewEnrichment, out var currentCde)
                            ? currentCde
                            : null;

                        var cdeSettings = new Dictionary<string, JsonNode?>(StringComparer.OrdinalIgnoreCase)
                        {
                            ["views"] = viewsArray.DeepClone()
                        };

                        steps[WorkflowStepIds.CdeViewEnrichment] = new WorkflowStepPolicy(
                            enabled: existingCde?.Enabled ?? true,
                            operations: existingCde?.Operations,
                            settings: cdeSettings).Normalise();
                    }
                }
            }
            catch (JsonException ex)
            {
                validationErrors?.Add(new ValidationError(
                    "workflowStepsCdeViewsJson",
                    AdminUiMessages.InvalidJsonDetail(ex.Message)));
            }
        }

        if (!string.IsNullOrWhiteSpace(values.AdditionalStepsJson))
        {
            var trimmedAdditional = values.AdditionalStepsJson.Trim();
            try
            {
                var parsedNode = JsonNode.Parse(trimmedAdditional);
                if (parsedNode is not JsonObject stepsObj)
                {
                    validationErrors?.Add(new ValidationError(
                        "workflowStepsAdditionalJson",
                        AdminUiMessages.WorkflowStepsAdditionalMustBeJsonObject));
                }
                else
                {
                    foreach (var (rawKey, rawVal) in stepsObj)
                    {
                        if (string.IsNullOrWhiteSpace(rawKey))
                        {
                            validationErrors?.Add(new ValidationError(
                                "workflowStepsAdditionalJson",
                                DomainMessages.WorkflowStepKeyCannotBeEmpty));
                            continue;
                        }

                        var stepKey = rawKey.Trim();
                        if (rawVal is JsonValue boolVal && TryReadJsonBool(boolVal, out var boolEnabled))
                        {
                            steps[stepKey] = new WorkflowStepPolicy(boolEnabled).Normalise();
                            continue;
                        }

                        if (rawVal is not JsonObject stepObj)
                        {
                            validationErrors?.Add(new ValidationError(
                                "workflowStepsAdditionalJson",
                                AdminUiMessages.WorkflowStepsInvalidStepEntry(stepKey, "must be a boolean or object.")));
                            continue;
                        }

                        var enabled = TryReadJsonPropertyBoolIgnoreCase(stepObj, "enabled") ?? false;
                        List<string>? ops = null;
                        if (TryGetJsonPropertyIgnoreCase(stepObj, "operations", out var opsNode) && opsNode is not null)
                        {
                            if (opsNode is not JsonArray opsArr)
                            {
                                validationErrors?.Add(new ValidationError(
                                    "workflowStepsAdditionalJson",
                                    AdminUiMessages.WorkflowStepsInvalidStepEntry(stepKey, "'operations' must be a JSON array.")));
                            }
                            else
                            {
                                ops = [];
                                foreach (var opItem in opsArr)
                                {
                                    if (opItem is JsonValue opVal &&
                                        opVal.TryGetValue<string>(out var opStr) &&
                                        !string.IsNullOrWhiteSpace(opStr))
                                    {
                                        var trimmedOp = opStr.Trim();
                                        if (!Enum.TryParse<WorkflowOperationKind>(trimmedOp, ignoreCase: true, out var parsedOp) ||
                                            !Enum.IsDefined(parsedOp))
                                        {
                                            validationErrors?.Add(new ValidationError(
                                                "workflowStepsAdditionalJson",
                                                AdminUiMessages.WorkflowStepUnsupportedOperation(stepKey, trimmedOp)));
                                        }
                                        else
                                        {
                                            ops.Add(parsedOp.ToString());
                                        }
                                    }
                                    else
                                    {
                                        validationErrors?.Add(new ValidationError(
                                            "workflowStepsAdditionalJson",
                                            DomainMessages.WorkflowStepOperationCannotBeEmpty(stepKey)));
                                    }
                                }
                            }
                        }

                        Dictionary<string, JsonNode?>? settings = null;
                        var settingsSource =
                            (TryGetJsonPropertyIgnoreCase(stepObj, "settings", out var sNode) ? sNode as JsonObject : null) ??
                            (TryGetJsonPropertyIgnoreCase(stepObj, "with", out var wNode) ? wNode as JsonObject : null);

                        if (settingsSource is { Count: > 0 })
                        {
                            settings = new Dictionary<string, JsonNode?>(StringComparer.OrdinalIgnoreCase);
                            foreach (var (sKey, sVal) in settingsSource)
                            {
                                if (!string.IsNullOrWhiteSpace(sKey))
                                {
                                    settings[sKey.Trim()] = sVal?.DeepClone();
                                }
                            }
                        }

                        var policy = new WorkflowStepPolicy(enabled, ops, settings);
                        var defCheck = policy.ValidateDefinition(stepKey);
                        if (defCheck.IsFailure && validationErrors is not null)
                        {
                            validationErrors.AddRange(defCheck.Error.ValidationErrors);
                        }
                        else
                        {
                            steps[stepKey] = policy.Normalise();
                        }
                    }
                }
            }
            catch (JsonException ex)
            {
                validationErrors?.Add(new ValidationError(
                    "workflowStepsAdditionalJson",
                    AdminUiMessages.InvalidJsonDetail(ex.Message)));
            }
        }

        return steps;
    }

    private static IReadOnlyList<string>? ParseWorkflowOperations(
        string stepId,
        string rawOperations,
        string fieldName,
        List<ValidationError>? validationErrors)
    {
        if (string.IsNullOrWhiteSpace(rawOperations))
        {
            return null;
        }

        var parts = rawOperations.Split(ListSeparators, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length == 0)
        {
            return null;
        }

        var resolved = new List<string>(parts.Length);
        foreach (var part in parts)
        {
            if (Enum.TryParse<WorkflowOperationKind>(part, ignoreCase: true, out var parsed) &&
                Enum.IsDefined(parsed))
            {
                resolved.Add(parsed.ToString());
            }
            else
            {
                validationErrors?.Add(new ValidationError(
                    fieldName,
                    AdminUiMessages.WorkflowStepUnsupportedOperation(stepId, part)));
            }
        }

        return resolved.Count > 0 ? resolved : null;
    }

    private static ServerEnvelopePolicy ParseServerEnvelope(
        ServerEnvelopePolicyFormValues values,
        List<ValidationError>? validationErrors)
    {
        var forbiddenPaths = string.IsNullOrWhiteSpace(values.ForbiddenClientPaths)
            ? []
            : values.ForbiddenClientPaths
                .Split(ListSeparators, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .ToArray();

        ServerStatusBinding? statusBinding = null;
        var hasAnyStatusField =
            !string.IsNullOrWhiteSpace(values.StatusTargetPointer) ||
            !string.IsNullOrWhiteSpace(values.StatusDraftValue) ||
            !string.IsNullOrWhiteSpace(values.StatusFinaliseValue) ||
            !string.IsNullOrWhiteSpace(values.StatusForbiddenClientValues);

        if (hasAnyStatusField)
        {
            if (string.IsNullOrWhiteSpace(values.StatusTargetPointer) ||
                string.IsNullOrWhiteSpace(values.StatusDraftValue) ||
                string.IsNullOrWhiteSpace(values.StatusFinaliseValue))
            {
                validationErrors?.Add(new ValidationError(
                    "serverEnvelopeStatusTargetPointer",
                    AdminUiMessages.ServerEnvelopeStatusBindingIncomplete));
            }
            else
            {
                var forbiddenStatusValues = string.IsNullOrWhiteSpace(values.StatusForbiddenClientValues)
                    ? []
                    : values.StatusForbiddenClientValues
                        .Split(ListSeparators, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                        .ToArray();

                statusBinding = new ServerStatusBinding(
                    TargetPointer: values.StatusTargetPointer,
                    DraftValue: values.StatusDraftValue,
                    FinaliseValue: values.StatusFinaliseValue,
                    ForbiddenClientValues: forbiddenStatusValues);
            }
        }

        IReadOnlyList<ServerFieldBinding> fieldBindings = [];
        if (!string.IsNullOrWhiteSpace(values.FieldBindingsJson))
        {
            var trimmedBindings = values.FieldBindingsJson.Trim();
            try
            {
                using var doc = JsonDocument.Parse(trimmedBindings);
                if (doc.RootElement.ValueKind != JsonValueKind.Array)
                {
                    validationErrors?.Add(new ValidationError(
                        "serverEnvelopeFieldBindingsJson",
                        AdminUiMessages.ServerEnvelopeFieldBindingsMustBeJsonArray));
                }
                else
                {
                    fieldBindings = JsonSerializer.Deserialize<List<ServerFieldBinding>>(
                        trimmedBindings,
                        PolicyJsonOptions) ?? [];
                }
            }
            catch (JsonException ex)
            {
                validationErrors?.Add(new ValidationError(
                    "serverEnvelopeFieldBindingsJson",
                    AdminUiMessages.InvalidJsonDetail(ex.Message)));
            }
        }

        var envelope = new ServerEnvelopePolicy
        {
            OnlyStampSchemaDeclaredProperties = values.OnlyStampSchemaDeclaredProperties,
            ForbiddenClientPaths = forbiddenPaths,
            StatusBinding = statusBinding,
            FieldBindings = fieldBindings
        };

        var normalised = envelope.Normalise();
        if (validationErrors is not null)
        {
            var defCheck = normalised.ValidateDefinition("serverEnvelope");
            if (defCheck.IsFailure)
            {
                validationErrors.AddRange(defCheck.Error.ValidationErrors);
            }
        }

        return normalised;
    }

    private static Dictionary<string, JsonNode?>? ParseDialectOptions(
        string rawJson,
        List<ValidationError>? validationErrors)
    {
        if (string.IsNullOrWhiteSpace(rawJson))
        {
            validationErrors?.Add(new ValidationError(
                "dialectOptionsJson",
                AdminUiMessages.DialectOptionsMustBeJsonObject));
            return null;
        }

        try
        {
            var node = JsonNode.Parse(rawJson.Trim());
            if (node is not JsonObject obj)
            {
                validationErrors?.Add(new ValidationError(
                    "dialectOptionsJson",
                    AdminUiMessages.DialectOptionsMustBeJsonObject));
                return null;
            }

            if (obj.Count == 0)
            {
                return null;
            }

            var dict = new Dictionary<string, JsonNode?>(StringComparer.OrdinalIgnoreCase);
            foreach (var (key, value) in obj)
            {
                if (!string.IsNullOrWhiteSpace(key))
                {
                    dict[key.Trim()] = value?.DeepClone();
                }
            }

            return dict.Count > 0 ? dict : null;
        }
        catch (JsonException ex)
        {
            validationErrors?.Add(new ValidationError(
                "dialectOptionsJson",
                AdminUiMessages.InvalidJsonDetail(ex.Message)));
            return null;
        }
    }

    private static bool TryGetJsonPropertyIgnoreCase(JsonObject obj, string propertyName, out JsonNode? value)
    {
        if (obj.TryGetPropertyValue(propertyName, out value))
        {
            return true;
        }

        foreach (var (k, v) in obj)
        {
            if (string.Equals(k, propertyName, StringComparison.OrdinalIgnoreCase))
            {
                value = v;
                return true;
            }
        }

        value = null;
        return false;
    }

    private static string? ReadJsonStringPropertyIgnoreCase(JsonObject obj, string propertyName)
    {
        return TryGetJsonPropertyIgnoreCase(obj, propertyName, out var node) &&
               node is JsonValue val &&
               val.TryGetValue<string>(out var str)
            ? str
            : null;
    }

    private static bool? TryReadJsonPropertyBoolIgnoreCase(JsonObject obj, string propertyName)
    {
        return TryGetJsonPropertyIgnoreCase(obj, propertyName, out var node) &&
               node is JsonValue val &&
               TryReadJsonBool(val, out var parsed)
            ? parsed
            : null;
    }

    private static bool TryReadJsonBool(JsonValue valNode, out bool result)
    {
        if (valNode.TryGetValue<bool>(out result))
        {
            return true;
        }

        if (valNode.TryGetValue<string>(out var str) && bool.TryParse(str?.Trim(), out result))
        {
            return true;
        }

        result = false;
        return false;
    }

    public static FilePolicyFormValues ParseFilePolicyFormValues(IFormCollection form)
    {
        var rawMode = form["filePolicyMode"].ToString().Trim();
        var mode = rawMode.ToLowerInvariant() switch
        {
            "enabled" => "enabled",
            "disabled" => "disabled",
            _ => "default"
        };

        var extractGps = ParseCheckboxBool(form, "filePolicyExtractGpsCoordinates", defaultWhenMissing: false);
        var manifestRequireReady = ParseCheckboxBool(form, "filePolicyManifestRequireReadyOnFinalise", defaultWhenMissing: true);

        return new FilePolicyFormValues(
            Mode: mode,
            AllowedExtensions: form["filePolicyAllowedExtensions"].ToString().Trim(),
            MaxFileSizeMb: form["filePolicyMaxFileSizeMb"].ToString().Trim(),
            MaxSubmissionTotalSizeMb: form["filePolicyMaxSubmissionTotalSizeMb"].ToString().Trim(),
            MaxFilesPerSubmission: form["filePolicyMaxFilesPerSubmission"].ToString().Trim(),
            UnsafeFinalisationPolicy: form["filePolicyUnsafeFinalisationPolicy"].ToString().Trim(),
            InvalidFinalisationPolicy: form["filePolicyInvalidFinalisationPolicy"].ToString().Trim(),
            ExtractGpsCoordinates: extractGps,
            CategoriesJson: form["filePolicyCategoriesJson"].ToString(),
            ManifestArrayPointer: form["filePolicyManifestArrayPointer"].ToString().Trim(),
            ManifestFileIdProperty: form["filePolicyManifestFileIdProperty"].ToString().Trim(),
            ManifestSha256Property: form["filePolicyManifestSha256Property"].ToString().Trim(),
            ManifestCategoryProperty: form["filePolicyManifestCategoryProperty"].ToString().Trim(),
            ManifestRequireReadyOnFinalise: manifestRequireReady);
    }

    public static SchemaFilePolicy? ParseFilePolicy(
        IFormCollection form,
        List<ValidationError>? validationErrors = null)
    {
        var values = ParseFilePolicyFormValues(form);
        if (string.Equals(values.Mode, "default", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        if (string.Equals(values.Mode, "disabled", StringComparison.OrdinalIgnoreCase))
        {
            return new SchemaFilePolicy { Enabled = false };
        }

        string[]? allowedExtensions = null;
        if (!string.IsNullOrWhiteSpace(values.AllowedExtensions))
        {
            allowedExtensions = values.AllowedExtensions
                .Split(ExtensionSeparators, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (allowedExtensions.Length == 0)
            {
                allowedExtensions = null;
            }
        }

        var maxFileSizeMb = ParseOptionalPositiveInt(
            values.MaxFileSizeMb,
            "filePolicyMaxFileSizeMb",
            validationErrors);

        var maxSubmissionTotalSizeMb = ParseOptionalPositiveInt(
            values.MaxSubmissionTotalSizeMb,
            "filePolicyMaxSubmissionTotalSizeMb",
            validationErrors);

        var maxFilesPerSubmission = ParseOptionalPositiveInt(
            values.MaxFilesPerSubmission,
            "filePolicyMaxFilesPerSubmission",
            validationErrors);

        var unsafePolicy = ParseOptionalFinalisationPolicy(
            values.UnsafeFinalisationPolicy,
            "filePolicyUnsafeFinalisationPolicy",
            validationErrors);

        var invalidPolicy = ParseOptionalFinalisationPolicy(
            values.InvalidFinalisationPolicy,
            "filePolicyInvalidFinalisationPolicy",
            validationErrors);

        IReadOnlyList<SchemaFileCategoryPolicy>? categories = null;
        if (!string.IsNullOrWhiteSpace(values.CategoriesJson))
        {
            var trimmedCategories = values.CategoriesJson.Trim();
            try
            {
                using var doc = JsonDocument.Parse(trimmedCategories);
                if (doc.RootElement.ValueKind != JsonValueKind.Array)
                {
                    validationErrors?.Add(new ValidationError(
                        "filePolicyCategoriesJson",
                        AdminUiMessages.FilePolicyCategoriesMustBeJsonArray));
                }
                else
                {
                    categories = JsonSerializer.Deserialize<List<SchemaFileCategoryPolicy>>(
                        trimmedCategories,
                        PolicyJsonOptions);
                }
            }
            catch (JsonException ex)
            {
                validationErrors?.Add(new ValidationError(
                    "filePolicyCategoriesJson",
                    AdminUiMessages.InvalidJsonDetail(ex.Message)));
            }
        }

        FileManifestBinding? manifestBinding = null;
        var hasManifestInput =
            !string.IsNullOrWhiteSpace(values.ManifestArrayPointer) ||
            !string.IsNullOrWhiteSpace(values.ManifestFileIdProperty) ||
            !string.IsNullOrWhiteSpace(values.ManifestSha256Property) ||
            !string.IsNullOrWhiteSpace(values.ManifestCategoryProperty);

        if (hasManifestInput)
        {
            manifestBinding = new FileManifestBinding
            {
                ArrayPointer = values.ManifestArrayPointer,
                FileIdProperty = values.ManifestFileIdProperty,
                Sha256Property = string.IsNullOrWhiteSpace(values.ManifestSha256Property) ? null : values.ManifestSha256Property,
                CategoryProperty = string.IsNullOrWhiteSpace(values.ManifestCategoryProperty) ? null : values.ManifestCategoryProperty,
                RequireReadyOnFinalise = values.ManifestRequireReadyOnFinalise
            };
        }

        var policy = new SchemaFilePolicy
        {
            Enabled = true,
            AllowedExtensions = allowedExtensions,
            MaxFileSizeMb = maxFileSizeMb,
            MaxSubmissionTotalSizeMb = maxSubmissionTotalSizeMb,
            MaxFilesPerSubmission = maxFilesPerSubmission,
            UnsafeFileFinalisationPolicy = unsafePolicy,
            InvalidFileFinalisationPolicy = invalidPolicy,
            ExtractGpsCoordinates = values.ExtractGpsCoordinates,
            Categories = categories,
            ManifestBinding = manifestBinding
        };

        var normalised = policy.Normalise();
        if (validationErrors is not null)
        {
            var defCheck = normalised.ValidateDefinition();
            if (defCheck.IsFailure)
            {
                validationErrors.AddRange(defCheck.Error.ValidationErrors);
            }
        }

        return normalised;
    }

    private static int? ParseOptionalPositiveInt(
        string raw,
        string fieldName,
        List<ValidationError>? validationErrors)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        if (int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed) && parsed > 0)
        {
            return parsed;
        }

        validationErrors?.Add(new ValidationError(fieldName, AdminUiMessages.FilePolicyPositiveIntegerRequired));
        return null;
    }

    private static RejectedFileFinalisationPolicy? ParseOptionalFinalisationPolicy(
        string raw,
        string fieldName,
        List<ValidationError>? validationErrors)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        if (Enum.TryParse<RejectedFileFinalisationPolicy>(raw, ignoreCase: true, out var parsed) &&
            Enum.IsDefined(parsed))
        {
            return parsed;
        }

        validationErrors?.Add(new ValidationError(
            fieldName,
            AdminUiMessages.FilePolicyUnsupportedFinalisationPolicy(raw)));
        return null;
    }

    public static SchemaIdentifierConfig ParseIdentifierConfig(
        IFormCollection form,
        List<ValidationError>? validationErrors = null)
    {
        var identifierMode = form["identifierMode"].ToString().Trim();
        var identifierProperty = form["identifierProperty"].ToString().Trim();
        var identifierLabel = form["identifierLabel"].ToString().Trim();
        var identifierTypeRaw = form["identifierType"].ToString().Trim();
        var identifierCustomType = form["identifierCustomType"].ToString().Trim();
        var identifierPointerRaw = form["identifierPointer"].ToString().Trim();

        var isNone =
            string.Equals(identifierMode, SchemaIdentifierConfig.NoneType, StringComparison.OrdinalIgnoreCase) ||
            (string.IsNullOrWhiteSpace(identifierMode) &&
             string.Equals(identifierTypeRaw, SchemaIdentifierConfig.NoneType, StringComparison.OrdinalIgnoreCase));

        if (isNone)
        {
            return new SchemaIdentifierConfig
            {
                Type = SchemaIdentifierConfig.NoneType,
                JsonPointer = null,
                Required = false
            };
        }

        string? effectivePointer;
        if (!string.IsNullOrWhiteSpace(identifierProperty))
        {
            if (string.Equals(identifierProperty, IdentifierPropertyDiscovery.CustomOptionValue, StringComparison.OrdinalIgnoreCase))
            {
                if (string.IsNullOrWhiteSpace(identifierPointerRaw))
                {
                    validationErrors?.Add(new ValidationError(
                        "identifierPointer",
                        AdminUiMessages.EnterIdentifierPointerOrNone));
                    effectivePointer = null;
                }
                else
                {
                    effectivePointer = identifierPointerRaw;
                }
            }
            else
            {
                effectivePointer = identifierProperty;
            }
        }
        else if (!string.IsNullOrWhiteSpace(identifierMode))
        {
            if (string.IsNullOrWhiteSpace(identifierPointerRaw))
            {
                validationErrors?.Add(new ValidationError(
                    "identifierPointer",
                    AdminUiMessages.EnterIdentifierPointerOrNone));
                effectivePointer = null;
            }
            else
            {
                effectivePointer = identifierPointerRaw;
            }
        }
        else
        {
            effectivePointer = string.IsNullOrWhiteSpace(identifierPointerRaw) ? null : identifierPointerRaw;
        }

        string effectiveType;
        if (!string.IsNullOrWhiteSpace(identifierLabel))
        {
            effectiveType = identifierLabel;
        }
        else if (string.Equals(identifierTypeRaw, "Custom", StringComparison.OrdinalIgnoreCase))
        {
            if (string.IsNullOrWhiteSpace(identifierCustomType))
            {
                if (string.IsNullOrWhiteSpace(effectivePointer))
                {
                    validationErrors?.Add(new ValidationError(
                        "identifierCustomType",
                        AdminUiMessages.ProvideCustomIdentifierTypeOrPointer));
                }

                effectiveType = IdentifierPropertyDiscovery.DeriveTypeFromPointer(effectivePointer);
            }
            else
            {
                effectiveType = identifierCustomType;
            }
        }
        else if (!string.IsNullOrWhiteSpace(identifierTypeRaw))
        {
            effectiveType = identifierTypeRaw;
        }
        else
        {
            effectiveType = IdentifierPropertyDiscovery.DeriveTypeFromPointer(effectivePointer);
        }

        var config = new SchemaIdentifierConfig
        {
            Type = effectiveType,
            JsonPointer = effectivePointer,
            Required = null
        };

        if (validationErrors is not null)
        {
            var defCheck = config.ValidateDefinition();
            if (defCheck.IsFailure)
            {
                validationErrors.AddRange(defCheck.Error.ValidationErrors);
            }
        }

        return config;
    }

    public static Result<ParsedWorkbenchInput> Parse(IFormCollection form, bool requireSchemaIdentity)
    {
        var inputMode = form["inputMode"].ToString().Trim();
        inputMode = string.Equals(inputMode, "json", StringComparison.OrdinalIgnoreCase)
            ? "json"
            : "odcs";

        var schemaName = form["schemaName"].ToString().Trim();
        var versionRaw = form["version"].ToString().Trim();
        var fileName = form["fileName"].ToString().Trim();
        var odcsYaml = form["odcsYaml"].ToString();
        var referenceDataYaml = form["referenceDataYaml"].ToString();
        var schemaJson = form["schemaJson"].ToString();
        var rulesJson = form["rulesJson"].ToString();
        var validFixtureJson = form["validFixtureJson"].ToString();
        var invalidFixtureJson = form["invalidFixtureJson"].ToString();
        var requestedProp = form["identifierProperty"].ToString().Trim();
        var requestedLabel = form["identifierLabel"].ToString().Trim();

        var validationErrors = new List<ValidationError>();

        if (!string.IsNullOrWhiteSpace(schemaName) && !SchemaNameValidator.IsValid(schemaName))
        {
            validationErrors.Add(new ValidationError(
                "schemaName",
                $"Schema name '{schemaName}' contains invalid characters (path separators and '..' are forbidden)."));
        }

        var version = 1;
        if (!string.IsNullOrWhiteSpace(versionRaw) && (!int.TryParse(versionRaw, out version) || version < 1))
        {
            validationErrors.Add(new ValidationError("version", AdminUiMessages.VersionMustBeAtLeastOne));
            version = 1;
        }

        if (requireSchemaIdentity && string.IsNullOrWhiteSpace(schemaName))
        {
            validationErrors.Add(new ValidationError("schemaName", AdminUiMessages.SchemaNameRequiredWhenSaving));
        }

        var validFixturesResult = ParseFixtures(validFixtureJson, "validFixtureJson");
        if (validFixturesResult.IsFailure)
        {
            validationErrors.AddRange(validFixturesResult.Error.ValidationErrors);
        }

        var invalidFixturesResult = ParseFixtures(invalidFixtureJson, "invalidFixtureJson");
        if (invalidFixturesResult.IsFailure)
        {
            validationErrors.AddRange(invalidFixturesResult.Error.ValidationErrors);
        }

        if (string.Equals(inputMode, "odcs", StringComparison.OrdinalIgnoreCase) && string.IsNullOrWhiteSpace(odcsYaml))
        {
            validationErrors.Add(new ValidationError("odcsYaml", AdminUiMessages.ProvideOdcsYamlContent));
        }
        else if (string.Equals(inputMode, "json", StringComparison.OrdinalIgnoreCase) && string.IsNullOrWhiteSpace(schemaJson))
        {
            validationErrors.Add(new ValidationError("schemaJson", AdminUiMessages.ProvideJsonSchemaContent));
        }

        var identifierConfig = ParseIdentifierConfig(form, validationErrors);
        var contractPoliciesForm = ParseContractPoliciesFormValues(form);
        var filePolicy = ParseFilePolicy(form, validationErrors);
        var validationPolicyPatch = ParseValidationPolicyPatch(form, validationErrors);

        var parsed = new ParsedWorkbenchInput(
            InputMode: inputMode,
            SchemaName: schemaName,
            Version: version,
            FileName: fileName,
            OdcsYaml: odcsYaml,
            SchemaJson: schemaJson,
            RulesJson: rulesJson,
            ValidFixtureJson: validFixtureJson,
            InvalidFixtureJson: invalidFixtureJson,
            ValidFixtures: validFixturesResult.IsSuccess ? validFixturesResult.Value : [],
            InvalidFixtures: invalidFixturesResult.IsSuccess ? invalidFixturesResult.Value : [],
            IdentifierConfig: identifierConfig,
            RequestedPropertySelection: string.IsNullOrWhiteSpace(requestedProp) ? null : requestedProp,
            RequestedIdentifierLabel: string.IsNullOrWhiteSpace(requestedLabel) ? null : requestedLabel,
            FilePolicy: filePolicy,
            FilePolicyForm: contractPoliciesForm.FilePolicy,
            ReferenceDataYaml: referenceDataYaml,
            ValidationPolicyPatch: validationPolicyPatch,
            ContractPoliciesForm: contractPoliciesForm);

        if (validationErrors.Count > 0)
        {
            return Error.Validation(
                "Workbench.InvalidForm",
                AdminUiMessages.WorkbenchFormInvalid,
                validationErrors);
        }

        return parsed;
    }

    public static ParsedWorkbenchInput ParseLenientForRedisplay(IFormCollection form)
    {
        var inputMode = string.Equals(form["inputMode"].ToString().Trim(), "json", StringComparison.OrdinalIgnoreCase)
            ? "json"
            : "odcs";
        var schemaName = form["schemaName"].ToString().Trim();
        var version = int.TryParse(form["version"].ToString().Trim(), out var v) && v >= 1 ? v : 1;
        var identifierConfig = ParseIdentifierConfig(form);
        var contractPoliciesForm = ParseContractPoliciesFormValues(form);
        var requestedProp = form["identifierProperty"].ToString().Trim();
        var requestedLabel = form["identifierLabel"].ToString().Trim();

        return new ParsedWorkbenchInput(
            InputMode: inputMode,
            SchemaName: schemaName,
            Version: version,
            FileName: form["fileName"].ToString().Trim(),
            OdcsYaml: form["odcsYaml"].ToString(),
            SchemaJson: form["schemaJson"].ToString(),
            RulesJson: form["rulesJson"].ToString(),
            ValidFixtureJson: form["validFixtureJson"].ToString(),
            InvalidFixtureJson: form["invalidFixtureJson"].ToString(),
            ValidFixtures: [],
            InvalidFixtures: [],
            IdentifierConfig: identifierConfig,
            RequestedPropertySelection: string.IsNullOrWhiteSpace(requestedProp) ? null : requestedProp,
            RequestedIdentifierLabel: string.IsNullOrWhiteSpace(requestedLabel) ? null : requestedLabel,
            FilePolicy: null,
            FilePolicyForm: contractPoliciesForm.FilePolicy,
            ReferenceDataYaml: form["referenceDataYaml"].ToString(),
            ValidationPolicyPatch: null,
            ContractPoliciesForm: contractPoliciesForm);
    }

    public static Result<IReadOnlyList<string>> ParseFixtures(string rawJson, string fieldName)
    {
        if (string.IsNullOrWhiteSpace(rawJson))
        {
            return Result<IReadOnlyList<string>>.Success([]);
        }

        var trimmed = rawJson.Trim();
        try
        {
            using var doc = JsonDocument.Parse(trimmed);
            if (doc.RootElement.ValueKind == JsonValueKind.Array)
            {
                var items = doc.RootElement
                    .EnumerateArray()
                    .Select(el => el.GetRawText())
                    .ToList();
                return Result<IReadOnlyList<string>>.Success(items);
            }

            if (doc.RootElement.ValueKind == JsonValueKind.Object)
            {
                return Result<IReadOnlyList<string>>.Success([trimmed]);
            }

            return Error.Validation(
                "Workbench.InvalidFixtureJson",
                AdminUiMessages.FixturePayloadMustBeObjectOrArray,
                [new ValidationError(fieldName, AdminUiMessages.FixtureMustBeObjectOrArrayShort)]);
        }
        catch (JsonException ex)
        {
            return Error.Validation(
                "Workbench.MalformedFixtureJson",
                ex.Message,
                [new ValidationError(fieldName, AdminUiMessages.InvalidJsonDetail(ex.Message))]);
        }
    }
}
