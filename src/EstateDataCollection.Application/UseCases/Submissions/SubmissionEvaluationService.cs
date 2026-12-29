using EstateDataCollection.Application.Abstraction.Schemas;
using EstateDataCollection.Application.Abstraction.Submissions;
using EstateDataCollection.Application.Abstraction.Validation;
using EstateDataCollection.Application.Execution;
using EstateDataCollection.Application.Models.Options;
using EstateDataCollection.Application.Models.Schemas;
using EstateDataCollection.Application.Models.Submissions;
using EstateDataCollection.Application.Models.Validation;
using EstateDataCollection.Application.Validation.Identifiers;
using EstateDataCollection.Application.Workflow.Pipelines.Models;
using EstateDataCollection.Common.Extensions;
using EstateDataCollection.Common.Messages;
using EstateDataCollection.Common.Results;
using EstateDataCollection.Domain.Schema;
using EstateDataCollection.Domain.Submission;
using Microsoft.Extensions.Options;

namespace EstateDataCollection.Application.UseCases.Submissions;

public sealed class SubmissionEvaluationService(
    ISubmissionInfrastructure infrastructure,
    ISchemaRegistry registry,
    IPayloadValidationService validationService,
    IOptions<ValidationOptions> validationOptions
) : ISubmissionEvaluationService
{
    public async Task<SubmissionDraftInventory> LoadDraftInventoryAsync(
        Guid submissionId,
        CancellationToken cancellationToken = default)
    {
        async Task<Result<IReadOnlyList<SubmissionDraftItem>>> FetchDraftItems()
        {
            var raw = await infrastructure.GetDraftItemsAsync(submissionId, cancellationToken);
            return raw ?? Result<IReadOnlyList<SubmissionDraftItem>>.Success([]);
        }

        var draftItemsResult = await ExecutionScope.StepAsync(
            SubmissionProcessCatalog.GetDraftItems,
            FetchDraftItems,
            items => new ProcessStepDetails(
                ItemCount: items.Count,
                Summary: items.Count == 0
                    ? SubmissionMessages.NoTimestampedDraftChunks
                    : SubmissionMessages.LoadedDraftChunks(items.Count)),
            err => new ProcessStepDetails(
                SubmissionProcessOutcome.Missing,
                ItemCount: 0,
                Summary: err.Description ?? err.Code));

        var items = draftItemsResult is { IsSuccess: true, Value: not null }
            ? draftItemsResult.Value
            : [];

        DateTimeOffset? lastDraftAtUtc = items.Count > 0
            ? items.Max(d => d.CreatedAtUtc)
            : null;

        return new SubmissionDraftInventory(items, items.Count, lastDraftAtUtc);
    }

    public Task<Result<string>> AssembleStoredDraftAsync(
        Guid submissionId,
        SubmissionDraftInventory inventory,
        CancellationToken cancellationToken = default)
    {
        return AssembleStoredDraftAsync(submissionId, inventory, keyedArrayRules: null, cancellationToken);
    }

    public Task<Result<string>> AssembleStoredDraftAsync(
        Guid submissionId,
        SubmissionDraftInventory inventory,
        DraftMergeStrategy mergeStrategy,
        CancellationToken cancellationToken = default)
    {
        return AssembleStoredDraftAsync(submissionId, inventory, keyedArrayRules: null, cancellationToken);
    }

    public Task<Result<string>> AssembleStoredDraftAsync(
        Guid submissionId,
        SubmissionDraftInventory inventory,
        IReadOnlyList<KeyedArrayMergeRule>? keyedArrayRules,
        CancellationToken cancellationToken = default)
    {
        if (inventory.Count == 1)
        {
            return Task.FromResult(Result<string>.Success(inventory.Items[0].PayloadJson));
        }

        if (inventory.Count > 1)
        {
            return Task.FromResult(ExecutionScope.StepResultSync(
                SubmissionProcessCatalog.DraftPayloadMerger,
                () => DraftPayloadMerger.Merge(inventory.Items, keyedArrayRules),
                _ => new ProcessStepDetails(
                    ItemCount: inventory.Count,
                    Summary: SubmissionMessages.MergedTimestampedDrafts(inventory.Count)),
                err => new ProcessStepDetails(
                    SubmissionProcessOutcome.Failed,
                    ItemCount: inventory.Count,
                    Summary: err.Description ?? err.Code)));
        }

        return ExecutionScope.StepAsync(
            SubmissionProcessCatalog.GetDraftPayload,
            () => infrastructure.GetDraftPayloadAsync(submissionId, cancellationToken),
            payload => new ProcessStepDetails(
                ItemCount: Math.Max(1, inventory.Count),
                Summary: SubmissionMessages.LoadedDraftJson(payload.Length)),
            err => IsMissingDraftError(err)
                ? new ProcessStepDetails(SubmissionProcessOutcome.Missing, Summary: SubmissionMessages.NoDraftPayloadUploadedShort)
                : new ProcessStepDetails(SubmissionProcessOutcome.Failed, Summary: err.Description ?? err.Code));
    }

    public async Task<string?> TryAssembleDraftForDetailAsync(
        SubmissionSession session,
        SubmissionDraftInventory inventory,
        CancellationToken cancellationToken = default)
    {
        if (inventory.Count > 0)
        {
            var merged = DraftPayloadMerger.Merge(inventory.Items);
            return merged.IsSuccess ? merged.Value : inventory.Items[^1].PayloadJson;
        }

        if (!session.IsFinalised)
        {
            var activeDraft = await infrastructure.GetDraftPayloadAsync(session.SubmissionId, cancellationToken);
            if (activeDraft.IsSuccess)
            {
                return activeDraft.Value;
            }
        }

        return null;
    }

    public Result<SubmissionCandidateDraft> AssembleCandidateDraft(
        SubmissionDraftInventory existingDrafts,
        string incomingPayload)
    {
        return AssembleCandidateDraft(existingDrafts, incomingPayload, keyedArrayRules: null);
    }

    public Result<SubmissionCandidateDraft> AssembleCandidateDraft(
        SubmissionDraftInventory existingDrafts,
        string incomingPayload,
        DraftMergeStrategy mergeStrategy)
    {
        return AssembleCandidateDraft(existingDrafts, incomingPayload, keyedArrayRules: null);
    }

    public Result<SubmissionCandidateDraft> AssembleCandidateDraft(
        SubmissionDraftInventory existingDrafts,
        string incomingPayload,
        IReadOnlyList<KeyedArrayMergeRule>? keyedArrayRules)
    {
        var draftCountAfterSave = existingDrafts.Count + 1;
        if (existingDrafts.Count == 0)
        {
            return new SubmissionCandidateDraft(incomingPayload, draftCountAfterSave);
        }

        var payloadsToMerge = existingDrafts.Items
            .Select(i => i.PayloadJson)
            .Append(incomingPayload)
            .ToList();

        var mergeResult = ExecutionScope.StepResultSync(
            SubmissionProcessCatalog.DraftPayloadMerger,
            () => DraftPayloadMerger.MergeJsonPayloads(payloadsToMerge, keyedArrayRules),
            _ => new ProcessStepDetails(
                ItemCount: payloadsToMerge.Count,
                Summary: SubmissionMessages.MergedIncomingPatch(existingDrafts.Count)),
            err => new ProcessStepDetails(
                SubmissionProcessOutcome.Failed,
                ItemCount: payloadsToMerge.Count,
                Summary: err.Description ?? err.Code));

        return mergeResult.IsFailure
            ? mergeResult.Error
            : new SubmissionCandidateDraft(mergeResult.Value, draftCountAfterSave);
    }

    public Task<Result<ResolvedSchema>> ResolveSchemaAsync(
        string schemaName,
        int schemaVersion,
        CancellationToken cancellationToken = default)
    {
        return ExecutionScope.StepAsync(
            SubmissionProcessCatalog.SchemaResolution,
            async () =>
            {
                var raw = await registry.GetExplicitSchemaAsync(schemaName, schemaVersion, cancellationToken);
                return raw ?? Result<ResolvedSchema>.Failure(
                    Error.NotFound(ErrorCodes.SchemaNotFound, new { SchemaName = schemaName, Version = schemaVersion }));
            },
            resolved => new ProcessStepDetails(Summary: $"{resolved.Metadata.Name} v{resolved.Metadata.Version}"));
    }

    public Task<Result<ResolvedSchema>> ResolveSchemaForSessionAsync(
        SubmissionSession session,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(session);

        var pattern = session.PinnedVersionPattern?.Trim();
        var isFloating = !string.IsNullOrWhiteSpace(pattern) &&
                         (pattern == "*" || pattern.EndsWith(".*", StringComparison.Ordinal));

        if (!isFloating)
        {
            return ResolveSchemaWithStampAsync(session, session.SchemaVersion, cancellationToken);
        }

        return ExecutionScope.StepAsync(
            SubmissionProcessCatalog.SchemaResolution,
            async () =>
            {
                var targetVersion = session.SchemaVersion;
                var listResult = await registry.ListSchemasAsync(session.SchemaName, cancellationToken);
                if (listResult is { IsSuccess: true, Value: { Count: > 0 } candidates })
                {
                    var now = DateTimeOffset.UtcNow;
                    var normalisedGroup = Domain.Schema.ContractGroupNames.Normalise(session.SchemaGroup);

                    var matching = candidates
                        .Where(v => string.Equals(
                                        Domain.Schema.ContractGroupNames.Normalise(v.Group),
                                        normalisedGroup,
                                        StringComparison.OrdinalIgnoreCase) &&
                                    v.IsActiveAt(now) &&
                                    MatchesFloatingPattern(v, pattern!))
                        .ToList();

                    if (matching.Count > 0)
                    {
                        // When mixing SemVer and legacy non-SemVer active versions under "*", fall back
                        // to monotonic Version ordering so a newer non-SemVer v2 is not ranked below an older SemVer v1.
                        var allHaveParseableSemVer = matching.All(v =>
                            Domain.Schema.SemanticVersionValue.TryParse(v.SemanticVersion, out _));

                        var best = allHaveParseableSemVer
                            ? matching
                                .OrderByDescending(v => Domain.Schema.SemanticVersionValue.Parse(v.SemanticVersion!))
                                .ThenByDescending(v => v.Version)
                                .First()
                            : matching
                                .OrderByDescending(v => v.Version)
                                .First();

                        targetVersion = best.Version;
                    }
                }

                var resolved = await registry.GetExplicitSchemaAsync(session.SchemaName, targetVersion, cancellationToken);
                if (resolved.IsSuccess)
                {
                    session.RecordResolvedSchemaVersion(
                        resolved.Value.Metadata.Version,
                        resolved.Value.Metadata.SemanticVersion);
                }

                return resolved;
            },
            resolved => new ProcessStepDetails(Summary: $"{resolved.Metadata.Name} v{resolved.Metadata.Version}"));
    }

    private async Task<Result<ResolvedSchema>> ResolveSchemaWithStampAsync(
        SubmissionSession session,
        int schemaVersion,
        CancellationToken cancellationToken)
    {
        var result = await ResolveSchemaAsync(session.SchemaName, schemaVersion, cancellationToken);
        if (result.IsSuccess)
        {
            session.RecordResolvedSchemaVersion(
                result.Value.Metadata.Version,
                result.Value.Metadata.SemanticVersion);
        }

        return result;
    }

    private static bool MatchesFloatingPattern(Domain.Schema.SchemaMetadata candidate, string pattern)
    {
        if (Domain.Schema.SemanticVersionValue.TryParse(candidate.SemanticVersion, out var semVer))
        {
            return semVer.MatchesPinPattern(pattern);
        }

        return pattern == "*";
    }

    public Task<Result<PayloadEvaluationResult>> EvaluatePayloadAsync(
        string rawPayloadJson,
        SubmissionSession session,
        bool isDraftUpdate,
        CancellationToken cancellationToken = default)
    {
        var operationKind = isDraftUpdate
            ? WorkflowOperationKind.SubmissionDraft
            : WorkflowOperationKind.SubmissionFinalise;

        return EvaluatePayloadAsync(rawPayloadJson, session, operationKind, cancellationToken);
    }

    public async Task<Result<PayloadEvaluationResult>> EvaluatePayloadAsync(
        string rawPayloadJson,
        SubmissionSession session,
        WorkflowOperationKind operationKind,
        CancellationToken cancellationToken = default)
    {
        var schemaResult = await ResolveSchemaForSessionAsync(session, cancellationToken);
        if (schemaResult.IsFailure)
        {
            return schemaResult.Error;
        }

        return await EvaluateResolvedPayloadAsync(
            rawPayloadJson,
            schemaResult.Value,
            session,
            operationKind,
            cancellationToken);
    }

    public Task<Result<PayloadEvaluationResult>> EvaluateResolvedPayloadAsync(
        string rawPayloadJson,
        ResolvedSchema schema,
        SubmissionSession session,
        bool isDraftUpdate,
        CancellationToken cancellationToken = default)
    {
        var operationKind = isDraftUpdate
            ? WorkflowOperationKind.SubmissionDraft
            : WorkflowOperationKind.SubmissionFinalise;

        return EvaluateResolvedPayloadAsync(rawPayloadJson, schema, session, operationKind, cancellationToken);
    }

    public async Task<Result<PayloadEvaluationResult>> EvaluateResolvedPayloadAsync(
        string rawPayloadJson,
        ResolvedSchema schema,
        SubmissionSession session,
        WorkflowOperationKind operationKind,
        CancellationToken cancellationToken = default)
    {
        var ambientScope = ExecutionScope.Current;
        var countBefore = ambientScope?.Processes.Count ?? 0;
        var isDraftUpdate = operationKind == WorkflowOperationKind.SubmissionDraft;

        var validationResult = operationKind is WorkflowOperationKind.SubmissionDraft or WorkflowOperationKind.SubmissionFinalise
            ? await validationService.ValidatePayloadWithTraceAsync(
                rawPayloadJson,
                schema,
                isDraftUpdate,
                cancellationToken)
            : await validationService.ValidatePayloadWithTraceAsync(
                rawPayloadJson,
                schema,
                operationKind,
                ambientFixtures: null,
                cancellationToken);

        if (validationResult.IsFailure)
        {
            return validationResult.Error;
        }

        // Support mocked IPayloadValidationService instances that return pre-built traces
        // rather than recording into the ambient ExecutionScope.Current.
        if (ambientScope is not null &&
            ambientScope.Processes.Count == countBefore &&
            validationResult.Value.ProcessesExecuted.Count > 0)
        {
            ambientScope.ImportProcesses(validationResult.Value.ProcessesExecuted);
        }

        var report = validationResult.Value;
        var shouldCheckIdentifier = !isDraftUpdate || validationOptions.Value.ValidateIdentifierOnDraftUpdate;
        var identifierEval = report.IdentifierEvaluation ?? EvaluateIdentifier(rawPayloadJson, schema, shouldCheckIdentifier);
        var auditIdentifier = BuildAuditIdentifier(session, identifierEval.Identifier);

        return new PayloadEvaluationResult(
            Schema: schema,
            ValidationErrors: report.Errors,
            IdentifierEvaluation: identifierEval,
            AuditIdentifier: auditIdentifier,
            Issues: report.EffectiveIssues,
            AllIssues: report.AllIssues ?? report.Errors,
            ErrorPolicy: report.ErrorPolicy);
    }

    public bool IsMissingDraftError(Error error)
    {
        return string.Equals(error.Code, ErrorCodes.SubmissionNotFound.GetName(), StringComparison.Ordinal) ||
               string.Equals(error.Code, ErrorCodes.PayloadNotFound.GetName(), StringComparison.Ordinal) ||
               string.Equals(error.Code, ErrorCodes.PayloadEmpty.GetName(), StringComparison.Ordinal);
    }

    public SubmissionAuditIdentifier? BuildAuditIdentifier(
        SubmissionSession session,
        SubmissionIdentifier? extractedIdentifier = null)
    {
        var type = extractedIdentifier?.Type ?? session.IdentifierType;
        var value = extractedIdentifier?.Value ?? session.IdentifierValue;

        return type is null && value is null
            ? null
            : new SubmissionAuditIdentifier(type, value);
    }

    private PayloadIdentifierExtractor.ExtractionEvaluation EvaluateIdentifier(
        string rawPayloadJson,
        ResolvedSchema schema,
        bool recordScopeStep)
    {
        if (ExecutionScope.Current is not null && recordScopeStep)
        {
            return ExecutionScope.StepSync(
                SubmissionProcessCatalog.IdentifierExtractor,
                () => PayloadIdentifierExtractor.Evaluate(rawPayloadJson, schema, validationOptions.Value),
                eval => !eval.IsValid && eval.ValidationError is not null
                    ? new ProcessStepDetails(
                        SubmissionProcessOutcome.ValidationErrorsFound,
                        Summary: eval.ValidationError.Message,
                        ErrorCode: eval.FailureError?.Code,
                        Errors:
                        [
                            new SubmissionAuditValidationIssue(
                                eval.ValidationError.PropertyPath,
                                eval.ValidationError.Message,
                                eval.ValidationError.RuleId ?? eval.FailureError?.Code,
                                eval.ValidationError.Severity)
                        ])
                    : new ProcessStepDetails(
                        Summary: eval.Identifier is { } id ? $"{id.Type}={id.Value}" : WorkflowMessages.IdentifierNotRequiredBySchema));
        }

        return PayloadIdentifierExtractor.Evaluate(rawPayloadJson, schema, validationOptions.Value);
    }
}
