using System.Text.Json;
using EstateDataCollection.Application.Abstraction.Schemas;
using EstateDataCollection.Application.Models.Options;
using EstateDataCollection.Application.Validation;
using EstateDataCollection.Common;
using EstateDataCollection.Common.Messages;
using EstateDataCollection.Common.Results;
using EstateDataCollection.Domain.Schema;
using Microsoft.Extensions.Options;

namespace EstateDataCollection.Application.UseCases.Schemas.UpdateSchemaTests;

public sealed class UpdateSchemaTestsUseCase(
    ISchemaRegistry schemaRegistry,
    ISchemaVerificationService schemaVerifier,
    IOptions<ContractGroupOptions> contractGroupOptions,
    UpdateSchemaTestsUseCaseInstrumentation instrumentation
) : IUseCase<UpdateSchemaTestsResult, UpdateSchemaTestsRequest>
{
    public async Task<Result<UpdateSchemaTestsResult>> ExecuteAsync(
        UpdateSchemaTestsRequest request,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(request.SchemaName) || request.Version < 1)
        {
            var validationErrors = new List<ValidationError>();
            if (string.IsNullOrWhiteSpace(request.SchemaName))
            {
                validationErrors.Add(new ValidationError("schemaName", SchemaValidationMessages.SchemaNameRequired));
            }

            if (request.Version < 1)
            {
                validationErrors.Add(new ValidationError("version", SchemaValidationMessages.SchemaVersionMinimumOne));
            }

            return Error.Validation(
                ErrorCodes.SchemaVerificationFailed,
                SchemaValidationMessages.InvalidSchemaIdentifier,
                validationErrors);
        }

        var schemaNameCheck = SchemaNameValidator.Validate(request.SchemaName);
        if (schemaNameCheck.IsFailure)
        {
            return schemaNameCheck.Error;
        }

        var schemaName = schemaNameCheck.Value;
        var validFixtures = request.ValidFixtures ?? [];
        var invalidFixtures = request.InvalidFixtures ?? [];

        instrumentation.UpdatingSchemaFixtures(schemaName, request.Version, validFixtures.Count, invalidFixtures.Count);

        var existingResult = await schemaRegistry.GetExplicitSchemaAsync(schemaName, request.Version, cancellationToken);
        if (existingResult.IsFailure)
        {
            return existingResult.Error;
        }

        var existing = existingResult.Value;
        var meta = existing.Metadata;

        if (meta.IsDeleted)
        {
            return Error.Validation(ErrorCodes.SchemaDeleted, new { meta.Name, meta.Version });
        }

        var rulesJson = existing.RawRulesJson;
        if (string.IsNullOrWhiteSpace(rulesJson) && existing.Rules is { Count: > 0 })
        {
            rulesJson = JsonSerializer.Serialize(existing.Rules);
        }

        var groupProfile = contractGroupOptions.Value.ResolveProfile(meta.Group);
        var hasExtras = existing.DialectAttachments is { Count: > 0 };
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
                extras: new SchemaVerificationExtras(DialectAttachments: existing.DialectAttachments))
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
                    ambientFixtures: null,
                    groupProfile: groupProfile);

        if (verification.IsFailure)
        {
            return verification.Error;
        }

        if (!verification.Value.IsSuccessful)
        {
            var errors = verification.Value.ToValidationErrors("schema").ToList();
            instrumentation.SchemaFixtureUpdateVerificationFailed(
                meta.Name,
                meta.Version,
                errors.Count,
                string.Join("; ", verification.Value.Errors));

            return Error.Validation(ErrorCodes.SchemaVerificationFailed, errors: errors);
        }

        var updateFixturesResult = await schemaRegistry.UpdateSchemaFixturesAsync(
            meta.Name,
            meta.Version,
            validFixtures,
            invalidFixtures,
            cancellationToken);

        if (updateFixturesResult.IsFailure)
        {
            return updateFixturesResult.Error;
        }

        var now = DateTimeOffset.UtcNow;
        var appVersion = AppVersionProvider.InformativeVersion;
        var warnings = verification.Value.WarningMessages;
        var engineTraces = verification.Value.EngineTraces;
        meta.RecordTestRun(
            true,
            appVersion,
            errors: null,
            invalidFixtureOutcomes: verification.Value.InvalidFixtureOutcomes,
            warnings: warnings,
            engineTraces: ValidationEngineTraceMapper.ToDomainRecords(engineTraces));

        var metaUpdateResult = await schemaRegistry.UpdateSchemaMetadataAsync(meta, cancellationToken);
        if (metaUpdateResult.IsFailure)
        {
            return metaUpdateResult.Error;
        }

        instrumentation.SchemaFixturesUpdated(meta.Name, meta.Version, validFixtures.Count, invalidFixtures.Count);

        return new UpdateSchemaTestsResult(
            SchemaName: meta.Name,
            Version: meta.Version,
            ValidFixtureCount: validFixtures.Count,
            InvalidFixtureCount: invalidFixtures.Count,
            BusinessRuleCount: existing.Rules?.Count ?? 0,
            ExecutedAtUtc: now,
            AppVersion: appVersion,
            InvalidFixtureOutcomes: verification.Value.InvalidFixtureOutcomes,
            Warnings: warnings,
            EngineTraces: engineTraces);
    }
}
