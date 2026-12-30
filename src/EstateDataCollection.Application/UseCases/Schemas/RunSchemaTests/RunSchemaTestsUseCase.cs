using System.Text.Json;
using EstateDataCollection.Application.Abstraction.Schemas;
using EstateDataCollection.Application.Models.Options;
using EstateDataCollection.Application.Models.Schemas;
using EstateDataCollection.Application.Validation;
using EstateDataCollection.Common;
using EstateDataCollection.Common.Results;
using EstateDataCollection.Domain.Schema;
using Microsoft.Extensions.Options;

namespace EstateDataCollection.Application.UseCases.Schemas.RunSchemaTests;

public sealed class RunSchemaTestsUseCase(
    ISchemaRegistry schemaRegistry,
    ISchemaVerificationService schemaVerifier,
    IOptions<ContractGroupOptions> contractGroupOptions,
    RunSchemaTestsUseCaseInstrumentation instrumentation
) : IUseCase<RunSchemaTestsResult, RunSchemaTestsRequest>
{
    public async Task<Result<RunSchemaTestsResult>> ExecuteAsync(
        RunSchemaTestsRequest request,
        CancellationToken cancellationToken = default)
    {
        var schemaFilter = string.IsNullOrWhiteSpace(request.SchemaName) ? null : request.SchemaName.Trim();
        instrumentation.RunningSchemaTests(schemaFilter ?? "*", request.Version, request.IncludeRetired);

        var targets = new List<ResolvedSchema>();

        if (schemaFilter is not null && request.Version is > 0)
        {
            var singleResult = await schemaRegistry.GetExplicitSchemaAsync(
                schemaFilter,
                request.Version.Value,
                cancellationToken);

            if (singleResult.IsFailure)
            {
                return singleResult.Error;
            }

            if (singleResult.Value.Metadata.IsDeleted)
            {
                return Error.Validation(ErrorCodes.SchemaDeleted, new { SchemaName = schemaFilter, Version = request.Version.Value });
            }

            targets.Add(singleResult.Value);
        }
        else
        {
            var listResult = await schemaRegistry.ListSchemasAsync(schemaFilter, cancellationToken);
            if (listResult.IsFailure)
            {
                return listResult.Error;
            }

            var matchingMetadata = listResult.Value
                .Where(m => !m.IsDeleted)
                .Where(m => request.IncludeRetired || m.State != SchemaLifecycleState.Retired)
                .Where(m => request.Version is null || m.Version == request.Version.Value)
                .OrderBy(m => m.Name, StringComparer.OrdinalIgnoreCase)
                .ThenBy(m => m.Version)
                .ToList();

            if ((schemaFilter is not null || request.Version is not null) && matchingMetadata.Count == 0)
            {
                return Error.NotFound(ErrorCodes.SchemaNotFound, new
                {
                    SchemaName = schemaFilter ?? "any",
                    Version = request.Version?.ToString() ?? "any"
                });
            }

            foreach (var meta in matchingMetadata)
            {
                var explicitResult = await schemaRegistry.GetExplicitSchemaAsync(meta.Name, meta.Version, cancellationToken);
                if (explicitResult.IsSuccess)
                {
                    targets.Add(explicitResult.Value);
                }
            }
        }

        var now = DateTimeOffset.UtcNow;
        var appVersion = AppVersionProvider.InformativeVersion;
        var itemResults = new List<SchemaTestSuiteItemResult>(targets.Count);

        foreach (var resolved in targets)
        {
            var meta = resolved.Metadata;
            var validFixtures = resolved.ValidFixtures ?? [];
            var invalidFixtures = resolved.InvalidFixtures ?? [];

            var rulesJson = resolved.RawRulesJson;
            if (string.IsNullOrWhiteSpace(rulesJson) && resolved.Rules is { Count: > 0 })
            {
                rulesJson = JsonSerializer.Serialize(resolved.Rules);
            }

            var groupProfile = contractGroupOptions.Value.ResolveProfile(meta.Group);
            var hasExtras = resolved.DialectAttachments is { Count: > 0 };
            var verification = hasExtras
                ? await schemaVerifier.VerifyCandidateSchemaAsync(
                    meta.RawJsonSchema,
                    rulesJson,
                    validFixtures,
                    invalidFixtures,
                    meta.IdentifierConfig,
                    cancellationToken,
                    meta.ValidationPolicy,
                    ambientFixtures: null,
                    groupProfile: groupProfile,
                    filePolicy: meta.FilePolicy,
                    extras: new SchemaVerificationExtras(DialectAttachments: resolved.DialectAttachments))
                : meta.FilePolicy is not null
                    ? await schemaVerifier.VerifyCandidateSchemaAsync(
                        meta.RawJsonSchema,
                        rulesJson,
                        validFixtures,
                        invalidFixtures,
                        meta.IdentifierConfig,
                        cancellationToken,
                        meta.ValidationPolicy,
                        ambientFixtures: null,
                        groupProfile: groupProfile,
                        filePolicy: meta.FilePolicy)
                    : await schemaVerifier.VerifyCandidateSchemaAsync(
                        meta.RawJsonSchema,
                        rulesJson,
                        validFixtures,
                        invalidFixtures,
                        meta.IdentifierConfig,
                        cancellationToken,
                        meta.ValidationPolicy,
                        groupProfile: groupProfile);

            bool passed;
            IReadOnlyList<string> errors;
            IReadOnlyList<string> warnings;

            if (verification.IsFailure)
            {
                passed = false;
                errors = [verification.Error.Description ?? verification.Error.Code];
                warnings = [];
            }
            else
            {
                passed = verification.Value.IsSuccessful;
                errors = verification.Value.Errors;
                warnings = verification.Value.WarningMessages;
            }

            if (!passed)
            {
                instrumentation.SchemaTestFailed(meta.Name, meta.Version, errors.Count, string.Join("; ", errors));
            }

            var invalidOutcomes = verification.IsSuccess
                ? verification.Value.InvalidFixtureOutcomes
                : null;
            var engineTraces = verification.IsSuccess
                ? verification.Value.EngineTraces
                : null;

            meta.RecordTestRun(
                passed,
                appVersion,
                errors,
                invalidOutcomes,
                warnings,
                ValidationEngineTraceMapper.ToDomainRecords(engineTraces));

            if (verification.IsSuccess && (!passed || verification.Value.HasWarnings))
            {
                var errorReport = verification.Value.ToErrorReport(meta.Name, meta.Version);
                meta.UpdateErrorReportStatus(true, errorReport.Summary);
                _ = await schemaRegistry.SaveErrorReportAsync(errorReport, cancellationToken);
            }
            else if (passed && meta.State != SchemaLifecycleState.Unvalidated && meta.State != SchemaLifecycleState.Invalid)
            {
                meta.UpdateErrorReportStatus(false, null);
            }

            var updateResult = await schemaRegistry.UpdateSchemaMetadataAsync(meta, cancellationToken);
            if (updateResult.IsFailure)
            {
                return updateResult.Error;
            }

            var effectiveId = verification.IsSuccess
                ? (verification.Value.ResolvedIdentifierConfig ?? meta.IdentifierConfig)
                : meta.IdentifierConfig;

            itemResults.Add(new SchemaTestSuiteItemResult(
                SchemaName: meta.Name,
                Version: meta.Version,
                State: meta.GetEffectiveStateAt(now).ToNode(),
                Passed: passed,
                HasFixtures: validFixtures.Count > 0 || invalidFixtures.Count > 0,
                ValidFixtureCount: validFixtures.Count,
                InvalidFixtureCount: invalidFixtures.Count,
                BusinessRuleCount: resolved.Rules?.Count ?? 0,
                Errors: errors,
                IdentifierType: effectiveId?.Type,
                IdentifierPointer: effectiveId?.JsonPointer,
                InvalidFixtureOutcomes: invalidOutcomes,
                Warnings: warnings,
                EngineTraces: engineTraces));
        }

        var passedCount = itemResults.Count(r => r.Passed);
        var failedCount = itemResults.Count - passedCount;

        instrumentation.SchemaTestsCompleted(appVersion, itemResults.Count, passedCount, failedCount);

        return new RunSchemaTestsResult(
            ExecutedAtUtc: now,
            AppVersion: appVersion,
            TotalSchemasChecked: itemResults.Count,
            PassedCount: passedCount,
            FailedCount: failedCount,
            Results: itemResults);
    }
}
