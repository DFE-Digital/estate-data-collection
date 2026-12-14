using System.Diagnostics;
using System.Text.Json;
using EstateDataCollection.Application.Models.Validation;
using EstateDataCollection.Application.Validation.Identifiers;
using EstateDataCollection.Application.Validation.Rules;
using EstateDataCollection.Common.Messages;
using EstateDataCollection.Common.Results;
using EstateDataCollection.Domain.Submission;

namespace EstateDataCollection.Application.Validation.Schemas;

public sealed partial class SchemaVerificationService
{
    private void RecordRuleSyntaxErrors(
        string rawRulesJson,
        IReadOnlyList<ValidationMessage> syntaxErrors,
        long elapsedTicks,
        Func<string, EngineRunState> getOrCreateRuleTrace,
        IEnumerable<EngineRunState> registeredStates)
    {
        List<BusinessRule>? parsed = null;
        try
        {
            parsed = JsonSerializer.Deserialize<List<BusinessRule>>(rawRulesJson, RuleJsonOptions);
        }
        catch
        {
            // Malformed JSON array — handled below by applying syntax error to registered rule engines.
        }

        if (parsed is { Count: > 0 })
        {
            var rulesByEngine = parsed
                .GroupBy(r => r.ResolveEngine(_validationOptions.DefaultEngine), StringComparer.OrdinalIgnoreCase);

            foreach (var group in rulesByEngine)
            {
                var state = getOrCreateRuleTrace(group.Key);
                state.RuleCount = group.Count();
                state.ItemsEvaluated += group.Count();
                state.ElapsedTicks += elapsedTicks;

                var ruleIds = group.Select(r => r.Id)
                    .Where(id => !string.IsNullOrWhiteSpace(id))
                    .ToHashSet(StringComparer.OrdinalIgnoreCase);

                var matchingErrors = syntaxErrors
                    .Where(e => !string.IsNullOrWhiteSpace(e.RuleId) && ruleIds.Contains(e.RuleId))
                    .ToList();

                if (matchingErrors.Count > 0)
                {
                    state.ViolationCount += matchingErrors.Count;
                    state.FirstIssue ??= matchingErrors[0].Message;
                }
            }

            if (syntaxErrors.All(e => string.IsNullOrWhiteSpace(e.RuleId)))
            {
                foreach (var state in registeredStates.Where(s => s.RuleCount > 0))
                {
                    state.ViolationCount += syntaxErrors.Count;
                    state.FirstIssue ??= syntaxErrors[0].Message;
                }
            }

            return;
        }

        var firstMessage = syntaxErrors[0].Message;
        foreach (var state in registeredStates)
        {
            state.ItemsEvaluated++;
            state.ElapsedTicks += elapsedTicks;
            state.ViolationCount += syntaxErrors.Count;
            state.FirstIssue ??= firstMessage;
        }
    }

    private void MergeRuleEngineTracesForValidFixture(
        BusinessRuleValidationResult validationResult,
        IReadOnlyList<BusinessRule> candidateRules,
        long fallbackTicks,
        Func<string, EngineRunState> getOrCreateRuleTrace)
    {
        if (validationResult.EngineTraces is { Count: > 0 } traces)
        {
            foreach (var trace in traces)
            {
                var state = getOrCreateRuleTrace(trace.Descriptor.EngineId);
                state.ItemsEvaluated += trace.ItemsEvaluated;
                state.ViolationCount += trace.ViolationCount;
                state.ExplicitDurationMs += trace.DurationMs;

                if (trace.Outcome.Key == SubmissionProcessOutcome.Failed)
                {
                    state.HasFailure = true;
                    state.FirstIssue ??= trace.Summary;
                }
                else if (trace.ViolationCount > 0)
                {
                    state.FirstIssue ??= trace.Summary;
                }
            }

            return;
        }

        foreach (var group in candidateRules.GroupBy(
                     r => r.ResolveEngine(_validationOptions.DefaultEngine),
                     StringComparer.OrdinalIgnoreCase))
        {
            var state = getOrCreateRuleTrace(group.Key);
            state.ItemsEvaluated += group.Count();
            state.ElapsedTicks += fallbackTicks;
        }

        if (!validationResult.IsValid && validationResult.Errors is { Count: > 0 })
        {
            foreach (var state in candidateRules
                         .Select(r => r.ResolveEngine(_validationOptions.DefaultEngine))
                         .Distinct(StringComparer.OrdinalIgnoreCase)
                         .Select(getOrCreateRuleTrace))
            {
                state.ViolationCount += validationResult.Errors.Count;
                state.FirstIssue ??= validationResult.Errors[0].Message;
            }
        }
    }

    private void MergeRuleEngineTracesForInvalidFixture(
        BusinessRuleValidationResult validationResult,
        IReadOnlyList<BusinessRule> candidateRules,
        long fallbackTicks,
        Func<string, EngineRunState> getOrCreateRuleTrace)
    {
        if (validationResult.EngineTraces is { Count: > 0 } traces)
        {
            foreach (var trace in traces)
            {
                var state = getOrCreateRuleTrace(trace.Descriptor.EngineId);
                state.ItemsEvaluated += trace.ItemsEvaluated;
                state.ExplicitDurationMs += trace.DurationMs;
                if (trace.ViolationCount > 0)
                {
                    state.InvalidTriggers++;
                }
            }

            return;
        }

        foreach (var group in candidateRules.GroupBy(
                     r => r.ResolveEngine(_validationOptions.DefaultEngine),
                     StringComparer.OrdinalIgnoreCase))
        {
            var state = getOrCreateRuleTrace(group.Key);
            state.ItemsEvaluated += group.Count();
            state.ElapsedTicks += fallbackTicks;
            if (!validationResult.IsValid)
            {
                state.InvalidTriggers++;
            }
        }
    }

    private static string? FormatIdentifierLabel(
        IdentifierSchemaAlignmentResult alignment,
        string effectiveType)
    {
        if (!alignment.IsEnabled)
        {
            return null;
        }

        var ptr = alignment.EffectiveConfig?.JsonPointer
                  ?? alignment.ResolvedPaths.FirstOrDefault()
                  ?? string.Empty;
        return SchemaValidationMessages.IdentifierSummaryLabel(effectiveType, ptr, alignment.IsRequiredInSchema);
    }

    private static IReadOnlyList<ValidationEngineTrace> BuildEngineTraces(
        EngineRunState schemaState,
        IEnumerable<EngineRunState> ruleStates,
        EngineRunState identifierState,
        EngineRunState consistencyState,
        bool hasSchema,
        bool hasRules,
        bool identifierEnabled,
        int validFixtureCount,
        int invalidFixtureCount,
        string? identifierLabel,
        IEnumerable<EngineRunState>? enrichmentStates = null)
    {
        var traces = new List<ValidationEngineTrace>();

        if (!hasSchema && !schemaState.HasFailure && schemaState.ViolationCount == 0)
        {
            traces.Add(new ValidationEngineTrace(
                schemaState.Descriptor,
                SubmissionProcessOutcome.Skipped,
                ItemsEvaluated: 0,
                ViolationCount: 0,
                DurationMs: 0,
                Summary: SchemaValidationMessages.NoJsonSchemaProvided,
                RuntimeAddress: schemaState.RuntimeAddress));
        }
        else
        {
            var schemaOutcome = schemaState.HasFailure
                ? SubmissionProcessOutcome.Failed
                : schemaState.ViolationCount > 0
                    ? SubmissionProcessOutcome.ValidationErrorsFound
                    : SubmissionProcessOutcome.Succeeded;

            var schemaSummary = schemaState.HasFailure
                ? schemaState.FirstIssue ?? SchemaValidationMessages.MalformedJsonSchema
                : schemaState.ViolationCount > 0
                    ? schemaState.FirstIssue ?? SchemaValidationMessages.SchemaErrorsCount(schemaState.ViolationCount)
                    : BuildFixtureSummary(SchemaValidationMessages.SchemaValidPrefix, validFixtureCount, invalidFixtureCount, schemaState.InvalidTriggers);

            traces.Add(new ValidationEngineTrace(
                schemaState.Descriptor,
                schemaOutcome,
                ItemsEvaluated: schemaState.ItemsEvaluated,
                ViolationCount: schemaState.ViolationCount,
                DurationMs: schemaState.TotalDurationMs,
                Summary: schemaSummary,
                RuntimeAddress: schemaState.RuntimeAddress));
        }

        if (enrichmentStates is not null)
        {
            foreach (var enrichmentState in enrichmentStates)
            {
                if (!enrichmentState.WasExecuted &&
                    !enrichmentState.HasFailure &&
                    !enrichmentState.HasValidationErrors &&
                    enrichmentState.ViolationCount == 0)
                {
                    traces.Add(new ValidationEngineTrace(
                        enrichmentState.Descriptor,
                        SubmissionProcessOutcome.Skipped,
                        ItemsEvaluated: 0,
                        ViolationCount: 0,
                        DurationMs: enrichmentState.TotalDurationMs,
                        Summary: enrichmentState.LastSummary,
                        RuntimeAddress: enrichmentState.RuntimeAddress));
                    continue;
                }

                var enrichmentOutcome = enrichmentState.HasFailure
                    ? SubmissionProcessOutcome.Failed
                    : enrichmentState.HasValidationErrors
                        ? SubmissionProcessOutcome.ValidationErrorsFound
                        : SubmissionProcessOutcome.Succeeded;

                var enrichmentSummary = enrichmentState.HasFailure || enrichmentState.HasValidationErrors
                    ? enrichmentState.FirstIssue ?? enrichmentState.LastSummary
                    : enrichmentState.LastSummary ?? BuildFixtureSummary(
                        enrichmentState.Descriptor.DisplayName,
                        validFixtureCount,
                        invalidFixtureCount,
                        enrichmentState.InvalidTriggers);

                traces.Add(new ValidationEngineTrace(
                    enrichmentState.Descriptor,
                    enrichmentOutcome,
                    ItemsEvaluated: enrichmentState.ItemsEvaluated,
                    ViolationCount: enrichmentState.ViolationCount,
                    DurationMs: enrichmentState.TotalDurationMs,
                    Summary: enrichmentSummary,
                    RuntimeAddress: enrichmentState.RuntimeAddress));
            }
        }

        foreach (var ruleState in ruleStates)
        {
            if (ruleState.RuleCount == 0 && !ruleState.HasFailure && ruleState.ViolationCount == 0)
            {
                traces.Add(new ValidationEngineTrace(
                    ruleState.Descriptor,
                    SubmissionProcessOutcome.Skipped,
                    ItemsEvaluated: 0,
                    ViolationCount: 0,
                    DurationMs: ruleState.TotalDurationMs,
                    Summary: hasRules
                        ? SchemaValidationMessages.NoQualityRulesTargetingEngine(ruleState.Descriptor.EngineId)
                        : SchemaValidationMessages.NoQualityRulesConfigured,
                    RuntimeAddress: ruleState.RuntimeAddress));
                continue;
            }

            var ruleOutcome = ruleState.HasFailure
                ? SubmissionProcessOutcome.Failed
                : ruleState.ViolationCount > 0
                    ? SubmissionProcessOutcome.ValidationErrorsFound
                    : SubmissionProcessOutcome.Succeeded;

            var ruleSummary = ruleState.HasFailure
                ? ruleState.FirstIssue ?? SchemaValidationMessages.QualityRuleEngineEvalFailed
                : ruleState.ViolationCount > 0
                    ? ruleState.FirstIssue ?? SchemaValidationMessages.RuleCountViolations(ruleState.RuleCount, ruleState.ViolationCount)
                    : BuildFixtureSummary(
                        SchemaValidationMessages.RuleCountVerified(ruleState.RuleCount),
                        validFixtureCount,
                        invalidFixtureCount,
                        ruleState.InvalidTriggers);

            traces.Add(new ValidationEngineTrace(
                ruleState.Descriptor,
                ruleOutcome,
                ItemsEvaluated: ruleState.ItemsEvaluated,
                ViolationCount: ruleState.ViolationCount,
                DurationMs: ruleState.TotalDurationMs,
                Summary: ruleSummary,
                RuntimeAddress: ruleState.RuntimeAddress));
        }

        if (!identifierEnabled && identifierState.ViolationCount == 0 && identifierState.WarningCount == 0)
        {
            traces.Add(new ValidationEngineTrace(
                identifierState.Descriptor,
                SubmissionProcessOutcome.Skipped,
                ItemsEvaluated: 0,
                ViolationCount: 0,
                DurationMs: identifierState.TotalDurationMs,
                Summary: hasSchema
                    ? SchemaValidationMessages.IdentifierExtractionDisabled
                    : SchemaValidationMessages.NoJsonSchemaForIdentifierAlignment,
                RuntimeAddress: identifierState.RuntimeAddress));
        }
        else
        {
            var idOutcome = identifierState.ViolationCount > 0
                ? SubmissionProcessOutcome.ValidationErrorsFound
                : SubmissionProcessOutcome.Succeeded;

            var idPrefix = identifierLabel ?? SchemaValidationMessages.IdentifierConfigAlignedFallback;
            var idSummary = identifierState.ViolationCount > 0
                ? identifierState.FirstIssue ?? SchemaValidationMessages.IdentifierErrorsCount(identifierState.ViolationCount)
                : identifierState.WarningCount > 0
                    ? $"{BuildFixtureSummary(idPrefix, validFixtureCount, invalidFixtureCount, identifierState.InvalidTriggers)}; {identifierState.WarningCount} warning(s){(string.IsNullOrWhiteSpace(identifierState.FirstIssue) ? string.Empty : $" ({identifierState.FirstIssue})")}"
                    : BuildFixtureSummary(
                        idPrefix,
                        validFixtureCount,
                        invalidFixtureCount,
                        identifierState.InvalidTriggers);

            traces.Add(new ValidationEngineTrace(
                identifierState.Descriptor,
                idOutcome,
                ItemsEvaluated: identifierState.ItemsEvaluated,
                ViolationCount: identifierState.ViolationCount,
                DurationMs: identifierState.TotalDurationMs,
                Summary: idSummary,
                RuntimeAddress: identifierState.RuntimeAddress));
        }

        if (consistencyState.ItemsEvaluated == 0 && consistencyState.ViolationCount == 0 && consistencyState.WarningCount == 0)
        {
            traces.Add(new ValidationEngineTrace(
                consistencyState.Descriptor,
                SubmissionProcessOutcome.Skipped,
                ItemsEvaluated: 0,
                ViolationCount: 0,
                DurationMs: consistencyState.TotalDurationMs,
                Summary: hasRules
                    ? SchemaValidationMessages.RulesDidNotParseForConsistency
                    : SchemaValidationMessages.NoQualityRulesConfigured));
        }
        else
        {
            var consistencyOutcome = consistencyState.ViolationCount > 0
                ? SubmissionProcessOutcome.ValidationErrorsFound
                : SubmissionProcessOutcome.Succeeded;

            var consistencySummary = consistencyState.ViolationCount > 0
                ? consistencyState.FirstIssue ?? SchemaValidationMessages.ConsistencyErrorsCount(consistencyState.ViolationCount)
                : consistencyState.WarningCount > 0
                    ? SchemaValidationMessages.ConsistencyCheckedWithWarnings(consistencyState.ItemsEvaluated, consistencyState.WarningCount)
                    : SchemaValidationMessages.ConsistencyCheckedClean(consistencyState.ItemsEvaluated);

            traces.Add(new ValidationEngineTrace(
                consistencyState.Descriptor,
                consistencyOutcome,
                ItemsEvaluated: consistencyState.ItemsEvaluated,
                ViolationCount: consistencyState.ViolationCount,
                DurationMs: consistencyState.TotalDurationMs,
                Summary: consistencySummary));
        }

        return traces;
    }

    private static string BuildFixtureSummary(
        string prefix,
        int validFixtureCount,
        int invalidFixtureCount,
        int invalidTriggers)
    {
        return SchemaValidationMessages.FixtureCheckSummary(prefix, validFixtureCount, invalidFixtureCount,
            invalidTriggers);
    }

    private sealed class EngineRunState(WorkflowEngineDescriptor descriptor)
    {
        public WorkflowEngineDescriptor Descriptor { get; } = descriptor;
        public int RuleCount { get; set; }
        public int ItemsEvaluated { get; set; }
        public int ViolationCount { get; set; }
        public int WarningCount { get; set; }
        public int InvalidTriggers { get; set; }
        public long ElapsedTicks { get; set; }
        public long ExplicitDurationMs { get; set; }
        public bool HasFailure { get; set; }
        public bool HasValidationErrors { get; set; }
        public string? FirstIssue { get; set; }
        public string? RuntimeAddress { get; set; }
        public bool WasExecuted { get; set; }
        public int SkippedCount { get; set; }
        public string? LastSummary { get; set; }

        public long TotalDurationMs => (long)Stopwatch.GetElapsedTime(0, ElapsedTicks).TotalMilliseconds + ExplicitDurationMs;
    }
}
