using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using EstateDataCollection.Application.Models;
using EstateDataCollection.Application.Models.Contracts;
using EstateDataCollection.Application.Validators.Logic;
using EstateDataCollection.Application.Validators.Workflow;
using EstateDataCollection.Common.Extensions;
using EstateDataCollection.Common.Helpers;
using EstateDataCollection.Common.Messages;
using EstateDataCollection.Common.Results;
using EstateDataCollection.Domain.Schema;
using EstateDataCollection.Domain.Submission;
using Json.Schema;

namespace EstateDataCollection.Application.Validators;

public sealed partial class SchemaVerificationService
{
    private async Task EvaluateValidFixtureAsync(
        string payload,
        string fixtureId,
        JsonSchema? candidateSchema,
        ResolvedSchema? candidateResolvedSchema,
        IReadOnlyList<BusinessRule>? candidateRules,
        IdentifierSchemaAlignmentResult identifierAlignment,
        string effectiveIdentifierType,
        SchemaValidationPolicy effectivePolicy,
        EvaluationOptions evalOptions,
        IReadOnlyDictionary<string, JsonNode?>? ambientFixtures,
        EngineRunState schemaTrace,
        EngineRunState identifierTrace,
        IEnumerable<EngineRunState> allRuleStates,
        Func<string, EngineRunState> getOrCreateRuleTrace,
        List<ValidationMessage> fixtureErrors,
        List<ValidationMessage> warnings,
        List<ValidationError> additionalIssues,
        CancellationToken cancellationToken)
    {
        if (candidateResolvedSchema is not null)
        {
            await EvaluateValidFixtureViaWorkflowAsync(
                payload,
                fixtureId,
                candidateResolvedSchema,
                candidateRules,
                identifierAlignment,
                effectiveIdentifierType,
                effectivePolicy,
                ambientFixtures,
                schemaTrace,
                identifierTrace,
                allRuleStates,
                getOrCreateRuleTrace,
                fixtureErrors,
                warnings,
                additionalIssues,
                cancellationToken);
            return;
        }

        var payloadParsed = true;

        if (candidateSchema is not null)
        {
            var schemaFixtureStart = Stopwatch.GetTimestamp();
            schemaTrace.ItemsEvaluated++;
            try
            {
                using var validDoc = JsonDocument.Parse(payload);
                var eval = candidateSchema.Evaluate(validDoc.RootElement, evalOptions);

                if (!eval.IsValid)
                {
                    schemaTrace.ViolationCount++;
                    schemaTrace.FirstIssue ??= SchemaValidationMessages.FixtureRejectedBySchema(fixtureId);

                    fixtureErrors.Add(ValidationMessage.For(
                        ValidationSources.Schema,
                        SchemaValidationMessages.FixtureExpectedToPassRejected(fixtureId),
                        identifier: fixtureId,
                        engineType: typeof(JsonSchema)));

                    CollectSchemaErrors(eval, fixtureId, fixtureErrors, addFallbackIfEmpty: false, prefixMessageWithIdentifier: true);
                }
            }
            catch (Exception ex)
            {
                payloadParsed = false;
                schemaTrace.ViolationCount++;
                schemaTrace.FirstIssue ??= SchemaValidationMessages.FixtureParseFailed(fixtureId, ex.Message);

                fixtureErrors.Add(ValidationMessage.For(
                    ValidationSources.Json,
                    SchemaValidationMessages.FixtureParseFailed(fixtureId, ex.Message),
                    identifier: fixtureId,
                    engineType: typeof(JsonSchema)));
            }
            finally
            {
                schemaTrace.ElapsedTicks += Stopwatch.GetTimestamp() - schemaFixtureStart;
            }
        }

        if (candidateRules is { Count: > 0 })
        {
            var rulesStart = Stopwatch.GetTimestamp();
            var logicResult = await logicValidator.ValidateAsync(
                payload,
                candidateRules,
                ambientFixtures,
                (double?)effectivePolicy.NumericToleranceOverride,
                cancellationToken);
            var rulesTicks = Stopwatch.GetTimestamp() - rulesStart;

            if (logicResult.IsFailure)
            {
                foreach (var state in allRuleStates.Where(s => s.RuleCount > 0))
                {
                    state.HasFailure = true;
                    state.ViolationCount++;
                    state.FirstIssue ??= logicResult.Error.Description ?? logicResult.Error.Code;
                    state.ElapsedTicks += rulesTicks;
                }

                fixtureErrors.Add(ValidationMessage.For(
                    ValidationSources.Rule,
                    SchemaValidationMessages.FixtureQualityRuleEvalFailed(fixtureId, logicResult.Error.Description),
                    identifier: fixtureId,
                    engineType: logicValidator.GetType(),
                    metadata: new Dictionary<string, object?> { ["errorCode"] = logicResult.Error.Code }));
            }
            else
            {
                MergeRuleEngineTracesForValidFixture(
                    logicResult.Value,
                    candidateRules,
                    rulesTicks,
                    getOrCreateRuleTrace);

                RecordValidFixtureRuleIssues(
                    fixtureId,
                    logicResult.Value.Errors ?? [],
                    effectivePolicy,
                    fixtureErrors,
                    warnings,
                    additionalIssues);
            }
        }

        if (payloadParsed && identifierAlignment.IsEnabled && candidateSchema is not null)
        {
            EvaluateValidFixtureIdentifier(
                payload,
                fixtureId,
                identifierAlignment,
                effectiveIdentifierType,
                identifierTrace,
                fixtureErrors);
        }
    }

    private async Task EvaluateValidFixtureViaWorkflowAsync(
        string payload,
        string fixtureId,
        ResolvedSchema candidateResolvedSchema,
        IReadOnlyList<BusinessRule>? candidateRules,
        IdentifierSchemaAlignmentResult identifierAlignment,
        string effectiveIdentifierType,
        SchemaValidationPolicy effectivePolicy,
        IReadOnlyDictionary<string, JsonNode?>? ambientFixtures,
        EngineRunState schemaTrace,
        EngineRunState identifierTrace,
        IEnumerable<EngineRunState> allRuleStates,
        Func<string, EngineRunState> getOrCreateRuleTrace,
        List<ValidationMessage> fixtureErrors,
        List<ValidationMessage> warnings,
        List<ValidationError> additionalIssues,
        CancellationToken cancellationToken)
    {
        var runStart = Stopwatch.GetTimestamp();
        var runResult = await _workflowRunnerFactory.RunAsync(
            new WorkflowRunRequest(
                OperationKind: WorkflowOperationKind.SchemaVerify,
                Schema: candidateResolvedSchema,
                RawPayloadJson: payload,
                Options: _validationOptions,
                AmbientFixtures: ambientFixtures),
            cancellationToken);
        var runTicks = Stopwatch.GetTimestamp() - runStart;

        if (runResult.IsFailure)
        {
            var errMsg = runResult.Error.Description ?? runResult.Error.Code;
            if (IsMalformedJsonError(runResult.Error))
            {
                schemaTrace.ItemsEvaluated++;
                schemaTrace.ViolationCount++;
                schemaTrace.ElapsedTicks += runTicks;
                schemaTrace.FirstIssue ??= SchemaValidationMessages.FixtureParseFailed(fixtureId, errMsg);

                fixtureErrors.Add(ValidationMessage.For(
                    ValidationSources.Json,
                    SchemaValidationMessages.FixtureParseFailed(fixtureId, errMsg),
                    identifier: fixtureId,
                    engineType: typeof(JsonSchema)));
            }
            else
            {
                foreach (var state in allRuleStates.Where(s => s.RuleCount > 0))
                {
                    state.HasFailure = true;
                    state.ViolationCount++;
                    state.FirstIssue ??= errMsg;
                    state.ElapsedTicks += runTicks;
                }

                fixtureErrors.Add(ValidationMessage.For(
                    ValidationSources.Rule,
                    SchemaValidationMessages.FixtureQualityRuleEvalFailed(fixtureId, errMsg),
                    identifier: fixtureId,
                    engineType: logicValidator.GetType(),
                    metadata: new Dictionary<string, object?> { ["errorCode"] = runResult.Error.Code }));
            }

            return;
        }

        var report = runResult.Value;
        var allIssues = report.AllIssues ?? report.Errors ?? [];
        var traces = report.EngineTraces ?? [];

        // 1. Structural JSON Schema step
        var wfSchemaTrace = traces.FirstOrDefault(t =>
            string.Equals(t.Descriptor.EngineId, WorkflowStepIds.JsonSchema, StringComparison.OrdinalIgnoreCase));
        schemaTrace.ItemsEvaluated += wfSchemaTrace?.ItemsEvaluated ?? 1;
        schemaTrace.ExplicitDurationMs += wfSchemaTrace?.DurationMs ?? 0;

        var schemaIssues = allIssues
            .Where(e => string.Equals(e.EngineId, WorkflowStepIds.JsonSchema, StringComparison.OrdinalIgnoreCase))
            .ToList();
        if (schemaIssues.Count > 0)
        {
            schemaTrace.ViolationCount++;
            schemaTrace.FirstIssue ??= SchemaValidationMessages.FixtureRejectedBySchema(fixtureId);

            fixtureErrors.Add(ValidationMessage.For(
                ValidationSources.Schema,
                SchemaValidationMessages.FixtureExpectedToPassRejected(fixtureId),
                identifier: fixtureId,
                engineType: typeof(JsonSchema)));

            foreach (var issue in schemaIssues)
            {
                var path = string.IsNullOrWhiteSpace(issue.PropertyPath) ? "/" : issue.PropertyPath;
                var metadata = !string.IsNullOrWhiteSpace(issue.RuleId)
                    ? new Dictionary<string, object?> { ["keyword"] = issue.RuleId }
                    : null;
                fixtureErrors.Add(ValidationMessage.For(
                    ValidationSources.Schema,
                    $"{fixtureId} {issue.Message}",
                    identifier: fixtureId,
                    path: path,
                    engineType: typeof(JsonSchema),
                    metadata: metadata));
            }
        }

        // 2. Quality rule & enrichment traces / issues
        var ruleEngineTraces = traces
            .Where(t => string.Equals(t.Descriptor.Kind, ValidationEngineKinds.QualityRule, StringComparison.OrdinalIgnoreCase))
            .ToList();
        if (ruleEngineTraces.Count > 0)
        {
            foreach (var trace in ruleEngineTraces)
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
        }

        var ruleAndEnrichmentIssues = allIssues
            .Where(e =>
                !string.Equals(e.EngineId, WorkflowStepIds.JsonSchema, StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(e.EngineId, WorkflowStepIds.IdentifierExtraction, StringComparison.OrdinalIgnoreCase))
            .ToList();
        if (ruleAndEnrichmentIssues.Count > 0)
        {
            RecordValidFixtureRuleIssues(
                fixtureId,
                ruleAndEnrichmentIssues,
                effectivePolicy,
                fixtureErrors,
                warnings,
                additionalIssues);
        }

        // 3. Identifier extraction step
        var idEval = report.IdentifierEvaluation;
        if (identifierAlignment.IsEnabled && identifierAlignment.IsValid && idEval is { IsEnabled: true })
        {
            var wfIdTrace = traces.FirstOrDefault(t =>
                string.Equals(t.Descriptor.EngineId, WorkflowStepIds.IdentifierExtraction, StringComparison.OrdinalIgnoreCase));
            identifierTrace.ItemsEvaluated += wfIdTrace?.ItemsEvaluated ?? 1;
            identifierTrace.ExplicitDurationMs += wfIdTrace?.DurationMs ?? 0;

            if (!idEval.IsValid && idEval.ValidationError is not null)
            {
                var idError = idEval.ValidationError;
                var normalizedPath = NormaliseJsonPointerPath(idError.PropertyPath);
                var msg = idEval.Status == IdentifierExtractionStatus.Invalid
                    ? SchemaValidationMessages.FixtureFailedIdentifierExtraction(fixtureId, idError.Message)
                    : SchemaValidationMessages.FixtureMissingRequiredIdentifier(
                        fixtureId,
                        effectiveIdentifierType,
                        normalizedPath);
                identifierTrace.ViolationCount++;
                identifierTrace.FirstIssue ??= msg;

                var meta = new Dictionary<string, object?> { ["identifierType"] = effectiveIdentifierType };
                if (idEval.Status == IdentifierExtractionStatus.NotPresent)
                {
                    meta["required"] = true;
                }

                fixtureErrors.Add(ValidationMessage.For(
                    ValidationSources.Identifier,
                    msg,
                    identifier: fixtureId,
                    path: normalizedPath,
                    engineType: typeof(SubmissionIdentifier),
                    metadata: meta));
            }
        }
    }

    private void RecordValidFixtureRuleIssues(
        string fixtureId,
        IReadOnlyList<ValidationError> allRuleIssues,
        SchemaValidationPolicy effectivePolicy,
        List<ValidationMessage> fixtureErrors,
        List<ValidationMessage> warnings,
        List<ValidationError> additionalIssues)
    {
        var blockingRuleIssues = ValidationIssuesHelper.GetBlockingIssues(allRuleIssues, effectivePolicy.FailOnMinimumSeverity);
        if (blockingRuleIssues.Count > 0)
        {
            additionalIssues.AddRange(blockingRuleIssues);
            var ruleErrors = string.Join("; ", blockingRuleIssues.Select(e => $"{e.PropertyPath}: {e.Message}"));
            var ruleIds = blockingRuleIssues.Select(e => e.RuleId).Where(id => !string.IsNullOrWhiteSpace(id)).Distinct(StringComparer.Ordinal).ToArray();
            var metaDict = new Dictionary<string, object?> { ["capturedInIssues"] = true };
            if (ruleIds.Length > 0) metaDict["ruleIds"] = ruleIds;
            fixtureErrors.Add(ValidationMessage.For(
                ValidationSources.Rule,
                SchemaValidationMessages.FixtureViolatedQualityRules(fixtureId, ruleErrors),
                identifier: fixtureId,
                ruleId: ruleIds.Length == 1 ? ruleIds[0] : null,
                engineType: logicValidator.GetType(),
                metadata: metaDict));
        }

        foreach (var nonBlocking in allRuleIssues.Where(e => !e.Severity.IsAtOrAbove(effectivePolicy.FailOnMinimumSeverity)))
        {
            additionalIssues.Add(nonBlocking);
            if (nonBlocking.Severity == RuleSeverity.Warning)
            {
                warnings.Add(ValidationMessage.For(
                    ValidationSources.Rule,
                    SchemaValidationMessages.FixtureRuleWarning(fixtureId, nonBlocking.RuleId, nonBlocking.Message),
                    identifier: fixtureId,
                    path: nonBlocking.PropertyPath,
                    ruleId: nonBlocking.RuleId,
                    engineType: logicValidator.GetType(),
                    metadata: new Dictionary<string, object?> { ["capturedInIssues"] = true }));
            }
        }
    }

    private void EvaluateValidFixtureIdentifier(
        string payload,
        string fixtureId,
        IdentifierSchemaAlignmentResult identifierAlignment,
        string effectiveIdentifierType,
        EngineRunState identifierTrace,
        List<ValidationMessage> fixtureErrors)
    {
        var idStart = Stopwatch.GetTimestamp();
        identifierTrace.ItemsEvaluated++;
        var idInspect = SubmissionIdentifier.InspectPayload(
            payload,
            identifierAlignment.ResolvedPaths,
            effectiveIdentifierType);
        identifierTrace.ElapsedTicks += Stopwatch.GetTimestamp() - idStart;

        if (!idInspect.IsSuccess)
        {
            return;
        }

        if (idInspect.Value.Status == IdentifierExtractionStatus.Invalid)
        {
            identifierTrace.ViolationCount++;
            identifierTrace.FirstIssue ??= SchemaValidationMessages.FixtureFailedIdentifierExtraction(fixtureId, idInspect.Value.ErrorMessage);

            fixtureErrors.Add(ValidationMessage.For(
                ValidationSources.Identifier,
                SchemaValidationMessages.FixtureFailedIdentifierExtraction(fixtureId, idInspect.Value.ErrorMessage),
                identifier: fixtureId,
                path: idInspect.Value.MatchedPath,
                engineType: typeof(SubmissionIdentifier),
                metadata: new Dictionary<string, object?> { ["identifierType"] = effectiveIdentifierType }));
        }
        else if (idInspect.Value.Status == IdentifierExtractionStatus.NotPresent && identifierAlignment.IsRequiredInSchema)
        {
            var expectedPath = idInspect.Value.MatchedPath
                ?? identifierAlignment.ResolvedPaths.FirstOrDefault()
                ?? _validationOptions.DefaultIdentifierPointerFallback;
            var msg = SchemaValidationMessages.FixtureMissingRequiredIdentifier(fixtureId, effectiveIdentifierType, expectedPath);
            identifierTrace.ViolationCount++;
            identifierTrace.FirstIssue ??= msg;

            fixtureErrors.Add(ValidationMessage.For(
                ValidationSources.Identifier,
                msg,
                identifier: fixtureId,
                path: expectedPath,
                engineType: typeof(SubmissionIdentifier),
                metadata: new Dictionary<string, object?>
                {
                    ["identifierType"] = effectiveIdentifierType,
                    ["required"] = true
                }));
        }
    }

    private async Task<InvalidFixtureOutcome> EvaluateInvalidFixtureAsync(
        int index,
        string rawFixture,
        JsonSchema? candidateSchema,
        ResolvedSchema? candidateResolvedSchema,
        IReadOnlyList<BusinessRule>? candidateRules,
        IdentifierSchemaAlignmentResult identifierAlignment,
        string effectiveIdentifierType,
        SchemaValidationPolicy effectivePolicy,
        EvaluationOptions evalOptions,
        IReadOnlyDictionary<string, JsonNode?>? ambientFixtures,
        EngineRunState schemaTrace,
        EngineRunState identifierTrace,
        IEnumerable<EngineRunState> allRuleStates,
        Func<string, EngineRunState> getOrCreateRuleTrace,
        List<ValidationMessage> fixtureErrors,
        List<ValidationMessage> warnings,
        CancellationToken cancellationToken)
    {
        var spec = InvalidFixtureParser.Parse(rawFixture);
        var payload = spec.PayloadJson;
        var fixtureId = $"SampleInvalidFixtures:{index}";
        var schemaFailed = false;
        var rulesFailed = false;
        var identifierFailed = false;
        var triggeredErrors = new List<ValidationMessage>();

        if (candidateResolvedSchema is not null)
        {
            var runStart = Stopwatch.GetTimestamp();
            var runResult = await _workflowRunnerFactory.RunAsync(
                new WorkflowRunRequest(
                    OperationKind: WorkflowOperationKind.SchemaVerify,
                    Schema: candidateResolvedSchema,
                    RawPayloadJson: payload,
                    Options: _validationOptions,
                    AmbientFixtures: ambientFixtures),
                cancellationToken);
            var runTicks = Stopwatch.GetTimestamp() - runStart;

            if (runResult.IsFailure)
            {
                var errMsg = runResult.Error.Description ?? runResult.Error.Code;
                if (IsMalformedJsonError(runResult.Error))
                {
                    schemaTrace.ItemsEvaluated++;
                    schemaTrace.ElapsedTicks += runTicks;
                    if (candidateRules is null)
                    {
                        fixtureErrors.Add(ValidationMessage.For(
                            ValidationSources.Json,
                            SchemaValidationMessages.FixtureParseFailed(fixtureId, errMsg),
                            identifier: fixtureId,
                            engineType: typeof(JsonSchema)));
                    }

                    schemaFailed = true;
                    schemaTrace.InvalidTriggers++;
                    triggeredErrors.Add(ValidationMessage.For(
                        ValidationSources.Json,
                        SchemaValidationMessages.PayloadParseFailed(errMsg),
                        identifier: fixtureId,
                        engineType: typeof(JsonNode)));
                }
                else
                {
                    rulesFailed = true;
                    foreach (var state in allRuleStates.Where(s => s.RuleCount > 0))
                    {
                        state.InvalidTriggers++;
                        state.ElapsedTicks += runTicks;
                    }

                    triggeredErrors.Add(ValidationMessage.For(
                        ValidationSources.Rule,
                        errMsg,
                        identifier: fixtureId,
                        engineType: logicValidator.GetType(),
                        metadata: new Dictionary<string, object?> { ["errorCode"] = runResult.Error.Code }));
                }
            }
            else
            {
                var report = runResult.Value;
                var allIssues = report.AllIssues ?? report.Errors ?? [];
                var traces = report.EngineTraces ?? [];

                var wfSchemaTrace = traces.FirstOrDefault(t =>
                    string.Equals(t.Descriptor.EngineId, WorkflowStepIds.JsonSchema, StringComparison.OrdinalIgnoreCase));
                schemaTrace.ItemsEvaluated += wfSchemaTrace?.ItemsEvaluated ?? 1;
                schemaTrace.ExplicitDurationMs += wfSchemaTrace?.DurationMs ?? 0;

                var schemaIssues = allIssues
                    .Where(e => string.Equals(e.EngineId, WorkflowStepIds.JsonSchema, StringComparison.OrdinalIgnoreCase))
                    .ToList();
                if (schemaIssues.Count > 0)
                {
                    schemaFailed = true;
                    schemaTrace.InvalidTriggers++;
                    foreach (var issue in schemaIssues)
                    {
                        var path = string.IsNullOrWhiteSpace(issue.PropertyPath) ? "/" : issue.PropertyPath;
                        var metadata = !string.IsNullOrWhiteSpace(issue.RuleId)
                            ? new Dictionary<string, object?> { ["keyword"] = issue.RuleId }
                            : null;
                        triggeredErrors.Add(ValidationMessage.For(
                            ValidationSources.Schema,
                            issue.Message,
                            identifier: fixtureId,
                            path: path,
                            engineType: typeof(JsonSchema),
                            metadata: metadata));
                    }
                }

                var ruleEngineTraces = traces
                    .Where(t => string.Equals(t.Descriptor.Kind, ValidationEngineKinds.QualityRule, StringComparison.OrdinalIgnoreCase))
                    .ToList();
                foreach (var trace in ruleEngineTraces)
                {
                    var state = getOrCreateRuleTrace(trace.Descriptor.EngineId);
                    state.ItemsEvaluated += trace.ItemsEvaluated;
                    state.ExplicitDurationMs += trace.DurationMs;
                    if (trace.ViolationCount > 0)
                    {
                        state.InvalidTriggers++;
                    }
                }

                var nonSchemaIssues = allIssues
                    .Where(e =>
                        !string.Equals(e.EngineId, WorkflowStepIds.JsonSchema, StringComparison.OrdinalIgnoreCase) &&
                        !string.Equals(e.EngineId, WorkflowStepIds.IdentifierExtraction, StringComparison.OrdinalIgnoreCase))
                    .Where(e =>
                    {
                        if (e.Severity != RuleSeverity.Info) return true;
                        var matchedRule = candidateRules?.FirstOrDefault(r => string.Equals(r.Id, e.RuleId, StringComparison.OrdinalIgnoreCase));
                        return matchedRule?.EffectiveAssertion is not null;
                    })
                    .ToList();

                if (nonSchemaIssues.Count > 0)
                {
                    rulesFailed = true;
                    foreach (var err in nonSchemaIssues)
                    {
                        var path = string.IsNullOrWhiteSpace(err.PropertyPath) ? "/" : err.PropertyPath;
                        var ruleId = string.IsNullOrWhiteSpace(err.RuleId) ? null : err.RuleId;
                        triggeredErrors.Add(ValidationMessage.For(
                            ValidationSources.Rule,
                            err.Message,
                            identifier: fixtureId,
                            path: path,
                            ruleId: ruleId,
                            engineType: logicValidator.GetType()));
                    }
                }

                var idEval = report.IdentifierEvaluation;
                if (identifierAlignment.IsEnabled && identifierAlignment.IsValid && idEval is { IsEnabled: true })
                {
                    var wfIdTrace = traces.FirstOrDefault(t =>
                        string.Equals(t.Descriptor.EngineId, WorkflowStepIds.IdentifierExtraction, StringComparison.OrdinalIgnoreCase));
                    identifierTrace.ItemsEvaluated += wfIdTrace?.ItemsEvaluated ?? 1;
                    identifierTrace.ExplicitDurationMs += wfIdTrace?.DurationMs ?? 0;

                    if (!idEval.IsValid && idEval.ValidationError is not null)
                    {
                        identifierFailed = true;
                        identifierTrace.InvalidTriggers++;
                        var idError = idEval.ValidationError;
                        var normalizedPath = NormaliseJsonPointerPath(idError.PropertyPath);
                        var meta = new Dictionary<string, object?> { ["identifierType"] = effectiveIdentifierType };
                        if (idEval.Status == IdentifierExtractionStatus.NotPresent)
                        {
                            meta["required"] = true;
                        }

                        triggeredErrors.Add(ValidationMessage.For(
                            ValidationSources.Identifier,
                            idError.Message,
                            identifier: fixtureId,
                            path: normalizedPath,
                            engineType: typeof(SubmissionIdentifier),
                            metadata: meta));
                    }
                }
            }
        }
        else
        {
            if (candidateSchema is not null)
            {
                var schemaFixtureStart = Stopwatch.GetTimestamp();
                schemaTrace.ItemsEvaluated++;
                try
                {
                    using var invalidDoc = JsonDocument.Parse(payload);
                    var eval = candidateSchema.Evaluate(invalidDoc.RootElement, evalOptions);
                    if (!eval.IsValid)
                    {
                        schemaFailed = true;
                        schemaTrace.InvalidTriggers++;
                        CollectSchemaErrors(eval, fixtureId, triggeredErrors);
                    }
                }
                catch (Exception ex)
                {
                    if (candidateRules is null)
                    {
                        fixtureErrors.Add(ValidationMessage.For(
                            ValidationSources.Json,
                            SchemaValidationMessages.FixtureParseFailed(fixtureId, ex.Message),
                            identifier: fixtureId,
                            engineType: typeof(JsonSchema)));
                    }
                    schemaFailed = true;
                    schemaTrace.InvalidTriggers++;
                    triggeredErrors.Add(ValidationMessage.For(
                        ValidationSources.Json,
                        SchemaValidationMessages.PayloadParseFailed(ex.Message),
                        identifier: fixtureId,
                        engineType: typeof(JsonNode)));
                }
                finally
                {
                    schemaTrace.ElapsedTicks += Stopwatch.GetTimestamp() - schemaFixtureStart;
                }
            }

            if (candidateRules is { Count: > 0 })
            {
                var rulesStart = Stopwatch.GetTimestamp();
                var logicResult = await logicValidator.ValidateAsync(
                    payload,
                    candidateRules,
                    ambientFixtures,
                    (double?)effectivePolicy.NumericToleranceOverride,
                    cancellationToken);
                var rulesTicks = Stopwatch.GetTimestamp() - rulesStart;

                if (logicResult.IsFailure)
                {
                    rulesFailed = true;
                    foreach (var state in allRuleStates.Where(s => s.RuleCount > 0))
                    {
                        state.InvalidTriggers++;
                        state.ElapsedTicks += rulesTicks;
                    }

                    triggeredErrors.Add(ValidationMessage.For(
                        ValidationSources.Rule,
                        logicResult.Error.Description ?? logicResult.Error.Code,
                        identifier: fixtureId,
                        engineType: logicValidator.GetType(),
                        metadata: new Dictionary<string, object?> { ["errorCode"] = logicResult.Error.Code }));
                }
                else
                {
                    MergeRuleEngineTracesForInvalidFixture(
                        logicResult.Value,
                        candidateRules,
                        rulesTicks,
                        getOrCreateRuleTrace);

                    var actionableIssues = (logicResult.Value.Errors ?? [])
                        .Where(e =>
                        {
                            if (e.Severity != RuleSeverity.Info) return true;
                            var matchedRule = candidateRules.FirstOrDefault(r => string.Equals(r.Id, e.RuleId, StringComparison.OrdinalIgnoreCase));
                            return matchedRule?.EffectiveAssertion is not null;
                        })
                        .ToList();

                    if (actionableIssues.Count > 0)
                    {
                        rulesFailed = true;
                        foreach (var err in actionableIssues)
                        {
                            var path = string.IsNullOrWhiteSpace(err.PropertyPath) ? "/" : err.PropertyPath;
                            var ruleId = string.IsNullOrWhiteSpace(err.RuleId) ? null : err.RuleId;
                            triggeredErrors.Add(ValidationMessage.For(
                                ValidationSources.Rule,
                                err.Message,
                                identifier: fixtureId,
                                path: path,
                                ruleId: ruleId,
                                engineType: logicValidator.GetType()));
                        }
                    }
                }
            }

            if (identifierAlignment.IsEnabled && identifierAlignment.IsValid && candidateSchema is not null)
            {
                var idStart = Stopwatch.GetTimestamp();
                identifierTrace.ItemsEvaluated++;
                var idInspect = SubmissionIdentifier.InspectPayload(
                    payload,
                    identifierAlignment.ResolvedPaths,
                    effectiveIdentifierType);
                identifierTrace.ElapsedTicks += Stopwatch.GetTimestamp() - idStart;

                if (idInspect.IsSuccess)
                {
                    if (idInspect.Value.Status == IdentifierExtractionStatus.Invalid)
                    {
                        identifierFailed = true;
                        identifierTrace.InvalidTriggers++;
                        triggeredErrors.Add(ValidationMessage.For(
                            ValidationSources.Identifier,
                            idInspect.Value.ErrorMessage ?? SchemaValidationMessages.InvalidIdentifierFallback,
                            identifier: fixtureId,
                            path: idInspect.Value.MatchedPath,
                            engineType: typeof(SubmissionIdentifier),
                            metadata: new Dictionary<string, object?> { ["identifierType"] = effectiveIdentifierType }));
                    }
                    else if (idInspect.Value.Status == IdentifierExtractionStatus.NotPresent && identifierAlignment.IsRequiredInSchema)
                    {
                        identifierFailed = true;
                        identifierTrace.InvalidTriggers++;
                        var expectedPath = idInspect.Value.MatchedPath
                            ?? identifierAlignment.ResolvedPaths.FirstOrDefault()
                            ?? _validationOptions.DefaultIdentifierPointerFallback;
                        triggeredErrors.Add(ValidationMessage.For(
                            ValidationSources.Identifier,
                            SchemaValidationMessages.MissingRequiredIdentifierAtPath(effectiveIdentifierType, expectedPath),
                            identifier: fixtureId,
                            path: expectedPath,
                            engineType: typeof(SubmissionIdentifier),
                            metadata: new Dictionary<string, object?>
                            {
                                ["identifierType"] = effectiveIdentifierType,
                                ["required"] = true
                            }));
                    }
                }
            }
        }

        var distinctTriggered = triggeredErrors.Distinct().ToList();
        var anyValidatorConfigured = candidateSchema is not null || candidateRules is not null;
        var failedValidation = schemaFailed || rulesFailed || identifierFailed;
        var failedAsExpected = !anyValidatorConfigured || failedValidation;
        var unmatchedExpected = new List<string>();
        string? fixtureWarning = null;

        if (anyValidatorConfigured && !failedValidation)
        {
            fixtureErrors.Add(ValidationMessage.For(
                ValidationSources.Verification,
                SchemaValidationMessages.FixtureExpectedToFailPassed(fixtureId),
                identifier: fixtureId,
                engineType: typeof(SchemaVerificationService)));
        }
        else if (spec.ExpectedErrors.Count > 0)
        {
            foreach (var expectedPattern in spec.ExpectedErrors)
            {
                if (!distinctTriggered.Any(actual => actual.MatchesPattern(expectedPattern)))
                {
                    unmatchedExpected.Add(expectedPattern);
                }
            }

            if (unmatchedExpected.Count > 0)
            {
                failedAsExpected = false;
                var actualSummary = distinctTriggered.Count > 0
                    ? string.Join("; ", distinctTriggered.Select(e => e.FormatDisplay()))
                    : SchemaValidationMessages.NoErrorsFallback;
                fixtureErrors.Add(ValidationMessage.For(
                    ValidationSources.Verification,
                    SchemaValidationMessages.FixtureUnmatchedExpectedErrors(fixtureId, string.Join(", ", unmatchedExpected), actualSummary),
                    identifier: fixtureId,
                    engineType: typeof(SchemaVerificationService),
                    metadata: new Dictionary<string, object?> { ["unmatchedExpectedErrors"] = unmatchedExpected.ToArray() }));
            }
        }
        else if (anyValidatorConfigured && failedValidation)
        {
            var actualSummary = distinctTriggered.Count > 0
                ? string.Join("; ", distinctTriggered.Select(e => e.FormatDisplay()))
                : SchemaValidationMessages.ValidationRejectedPayloadFallback;
            fixtureWarning =
                SchemaValidationMessages.FixtureWarningNoExpectedErrorsDetail(actualSummary);
            warnings.Add(ValidationMessage.For(
                ValidationSources.Verification,
                SchemaValidationMessages.FixtureWarningNoExpectedErrors(fixtureId, actualSummary),
                identifier: fixtureId,
                engineType: typeof(SchemaVerificationService),
                metadata: new Dictionary<string, object?> { ["triggeredCount"] = distinctTriggered.Count }));
        }

        return new InvalidFixtureOutcome(
            Index: index,
            FailedAsExpected: failedAsExpected,
            TriggeredErrors: distinctTriggered,
            ExpectedErrors: spec.ExpectedErrors,
            UnmatchedExpectedErrors: unmatchedExpected,
            Description: spec.Description,
            Warning: fixtureWarning);
    }

    private static string NormaliseJsonPointerPath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return "/";
        }

        return path.StartsWith('#') ? path[1..] : path;
    }

    private static bool IsMalformedJsonError(Error error)
    {
        return string.Equals(error.Code, ErrorCodes.JsonMalformed.GetName(), StringComparison.OrdinalIgnoreCase) ||
               string.Equals(error.Code, ErrorCodes.JsonEmptyPayload.GetName(), StringComparison.OrdinalIgnoreCase);
    }

    private static void CollectSchemaErrors(
        EvaluationResults eval,
        string fixtureId,
        List<ValidationMessage> target,
        bool addFallbackIfEmpty = true,
        bool prefixMessageWithIdentifier = false)
    {
        var added = 0;

        if (eval.Errors is { Count: > 0 })
        {
            var loc = string.IsNullOrWhiteSpace(eval.InstanceLocation.ToString()) ? "/" : eval.InstanceLocation.ToString();
            foreach (var (keyword, msg) in eval.Errors)
            {
                target.Add(ValidationMessage.For(
                    ValidationSources.Schema,
                    prefixMessageWithIdentifier ? $"{fixtureId} {msg}" : msg,
                    identifier: fixtureId,
                    path: loc,
                    engineType: typeof(JsonSchema),
                    metadata: new Dictionary<string, object?> { ["keyword"] = keyword }));
                added++;
            }
        }

        if (eval.Details is { Count: > 0 })
        {
            foreach (var detail in eval.Details.Where(d => d.Errors is { Count: > 0 }))
            {
                var loc = string.IsNullOrWhiteSpace(detail.InstanceLocation.ToString()) ? "/" : detail.InstanceLocation.ToString();
                foreach (var (keyword, msg) in detail.Errors!)
                {
                    target.Add(ValidationMessage.For(
                        ValidationSources.Schema,
                        prefixMessageWithIdentifier ? $"{fixtureId} {msg}" : msg,
                        identifier: fixtureId,
                        path: loc,
                        engineType: typeof(JsonSchema),
                        metadata: new Dictionary<string, object?> { ["keyword"] = keyword }));
                    added++;
                }
            }
        }

        if (addFallbackIfEmpty && added == 0)
        {
            target.Add(ValidationMessage.For(
                ValidationSources.Schema,
                SchemaValidationMessages.PayloadRejectedByJsonSchemaFallback,
                identifier: fixtureId,
                engineType: typeof(JsonSchema)));
        }
    }
}
