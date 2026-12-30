using System.Text.Json.Nodes;
using EstateDataCollection.Application.Abstraction.Schemas;
using EstateDataCollection.Application.Extensions;
using EstateDataCollection.Application.Models.Options;
using EstateDataCollection.Common;
using EstateDataCollection.Common.Messages;
using EstateDataCollection.Common.Results;
using EstateDataCollection.Domain.Schema;
using Microsoft.Extensions.Options;

namespace EstateDataCollection.Application.UseCases.Schemas.SubmitSchema;

public class SubmitSchemaUseCase(
    ISchemaRegistry schemaRegistry,
    ISchemaVerificationService schemaVerifier,
    IOdcsContractParser odcsParser,
    ISchemaUpdatePolicyEvaluator updatePolicyEvaluator,
    IOptions<ContractGroupOptions> contractGroupOptions,
    SubmitSchemaUseCaseInstrumentation instrumentation
) : IUseCase<SubmitSchemaResult, SubmitSchemaRequest>
{
    public async Task<Result<SubmitSchemaResult>> ExecuteAsync(SubmitSchemaRequest request, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(request.SchemaName) || request.Version <= 0)
        {
            return Error.Validation(
                ErrorCodes.SchemaInvalidSchedule,
                SchemaValidationMessages.SchemaNameAndPositiveVersionRequired);
        }

        var schemaNameCheck = SchemaNameValidator.Validate(request.SchemaName);
        if (schemaNameCheck.IsFailure)
        {
            return schemaNameCheck.Error;
        }

        instrumentation.SubmittingSchema(request.SchemaName, request.Version);

        var exists = await schemaRegistry.ExistsAsync(request.SchemaName, request.Version, cancellationToken);
        if (exists.IsFailure)
        {
            return exists.Error;
        }

        if (exists.Value)
        {
            instrumentation.SchemaAlreadyExists(request.SchemaName, request.Version);
            return Error.Conflict(ErrorCodes.SchemaAlreadyExists, new { request.SchemaName, request.Version });
        }

        var validFixtures = request.SampleValidFixtures ?? [];
        var invalidFixtures = request.SampleInvalidFixtures ?? [];
        var normalisedGroup = ContractGroupNames.Normalise(request.Group);
        var groupProfile = contractGroupOptions.Value.ResolveProfile(normalisedGroup);

        string? validatedRequestSemVer = null;
        if (!string.IsNullOrWhiteSpace(request.SemanticVersion))
        {
            if (!SemanticVersionValue.TryParse(request.SemanticVersion, out var parsedReqSemVer))
            {
                var semVerMessage = SchemaValidationMessages.InvalidSemanticVersion(request.SemanticVersion);
                return Error.Validation(
                    ErrorCodes.SchemaInvalidSchedule,
                    semVerMessage,
                    [new ValidationError("semanticVersion", semVerMessage)]);
            }

            validatedRequestSemVer = parsedReqSemVer.ToString();
        }

        var existingListResult = await schemaRegistry.ListSchemasAsync(request.SchemaName, cancellationToken);
        if (existingListResult is { IsFailure: true })
        {
            return existingListResult.Error;
        }

        var existingVersions = existingListResult is { IsSuccess: true, Value: not null }
            ? existingListResult.Value
            : [];
        var conflictingGroupOwner = existingVersions.FirstOrDefault(v =>
            !string.Equals(ContractGroupNames.Normalise(v.Group), normalisedGroup, StringComparison.OrdinalIgnoreCase));
        if (conflictingGroupOwner is not null)
        {
            var existingGroup = ContractGroupNames.Normalise(conflictingGroupOwner.Group);
            var conflictMessage = SchemaValidationMessages.SchemaGroupConflict(request.SchemaName, normalisedGroup, existingGroup);
            return Error.Conflict(
                ErrorCodes.SchemaGroupConflict,
                new
                {
                    Message = conflictMessage,
                    request.SchemaName,
                    RequestedGroup = normalisedGroup,
                    ExistingGroup = existingGroup
                });
        }

        if (request.IdentifierConfig is not null)
        {
            var idDefValidation = request.IdentifierConfig.ValidateDefinition();
            if (idDefValidation.IsFailure)
            {
                return await PersistInvalidRequestAsync(
                    request, validFixtures, invalidFixtures, idDefValidation.Error, "identifierConfig",
                    normalisedGroup, validatedRequestSemVer, cancellationToken);
            }
        }

        if (request.ValidationPolicy is not null)
        {
            var policyValidation = request.ValidationPolicy.ValidateDefinition();
            if (policyValidation.IsFailure)
            {
                return await PersistInvalidRequestAsync(
                    request, validFixtures, invalidFixtures, policyValidation.Error, "validationPolicy",
                    normalisedGroup, validatedRequestSemVer, cancellationToken);
            }
        }

        if (request.ValidationPolicyPatch is { HasAnyOverride: true })
        {
            var patchValidation = request.ValidationPolicyPatch.ValidateDefinition();
            if (patchValidation.IsFailure)
            {
                return await PersistInvalidRequestAsync(
                    request, validFixtures, invalidFixtures, patchValidation.Error, "validationPolicy",
                    normalisedGroup, validatedRequestSemVer, cancellationToken);
            }
        }

        if (request.FilePolicy is not null)
        {
            var filePolicyValidation = request.FilePolicy.ValidateDefinition();
            if (filePolicyValidation.IsFailure)
            {
                return await PersistInvalidRequestAsync(
                    request, validFixtures, invalidFixtures, filePolicyValidation.Error, "filePolicy",
                    normalisedGroup, validatedRequestSemVer, cancellationToken);
            }
        }

        var resolvedInputs = odcsParser.ResolveInputs(
            request.SchemaJson,
            request.RulesJson,
            request.OdcsYaml,
            request.FileName);

        if (resolvedInputs.IsFailure)
        {
            return await PersistInvalidRequestAsync(
                request, validFixtures, invalidFixtures, resolvedInputs.Error, "odcs",
                normalisedGroup, validatedRequestSemVer, cancellationToken);
        }

        var (effectiveSchemaJson, effectiveRulesJson, rawOdcsYaml, _, embeddedVersion, parsedValidationPolicy, parsedFilePolicy) = resolvedInputs.Value;
        var dialectAttachments = resolvedInputs.Value.DialectAttachments;
        var effectiveSemanticVersion = validatedRequestSemVer;
        if (effectiveSemanticVersion is null &&
            SemanticVersionValue.TryParse(embeddedVersion, out var parsedEmbeddedSemVer))
        {
            effectiveSemanticVersion = parsedEmbeddedSemVer.ToString();
        }

        if (effectiveSemanticVersion is null)
        {
            effectiveSemanticVersion = TryExtractJsonSchemaSemanticVersion(effectiveSchemaJson);
        }

        var evaluation = updatePolicyEvaluator.EvaluateIngestion(
            groupProfile,
            request.SchemaName,
            effectiveSemanticVersion,
            existingVersions,
            requestedInternalVersion: request.Version);

        if (evaluation.Action == SchemaIngestionAction.Reject)
        {
            return Error.Conflict(
                ErrorCodes.SchemaVersionRejectedByPolicy,
                new
                {
                    Message = evaluation.RejectionReason,
                    request.SchemaName,
                    request.Version,
                    Group = normalisedGroup,
                    SemanticVersion = effectiveSemanticVersion ?? string.Empty,
                    BumpKind = evaluation.BumpKind.ToString()
                });
        }

        if (!string.IsNullOrWhiteSpace(evaluation.EffectiveSemanticVersion))
        {
            effectiveSemanticVersion = evaluation.EffectiveSemanticVersion;
        }

        var effectiveValidationPolicy = request.ValidationPolicy
            ?? (request.ValidationPolicyPatch is { HasAnyOverride: true }
                ? request.ValidationPolicyPatch.ApplyTo(parsedValidationPolicy)
                : parsedValidationPolicy);
        var effectiveFilePolicy = request.FilePolicy ?? parsedFilePolicy;
        var rulesParam = string.IsNullOrWhiteSpace(effectiveRulesJson) ? null : effectiveRulesJson;
        var hasExtras = dialectAttachments is { Count: > 0 } || !string.IsNullOrWhiteSpace(request.ReferenceDataYaml);

        var verification = hasExtras
            ? await schemaVerifier.VerifyCandidateSchemaAsync(
                effectiveSchemaJson,
                rulesParam,
                validFixtures,
                invalidFixtures,
                request.IdentifierConfig,
                cancellationToken,
                effectiveValidationPolicy,
                ambientFixtures: null,
                groupProfile: groupProfile,
                filePolicy: effectiveFilePolicy,
                extras: new SchemaVerificationExtras(
                    DialectAttachments: dialectAttachments,
                    RawReferenceDataYaml: request.ReferenceDataYaml,
                    ExternalSchemaJson: !string.IsNullOrWhiteSpace(request.OdcsYaml) ? request.SchemaJson : null))
            : effectiveFilePolicy is not null
                ? await schemaVerifier.VerifyCandidateSchemaAsync(
                    effectiveSchemaJson,
                    rulesParam,
                    validFixtures,
                    invalidFixtures,
                    request.IdentifierConfig,
                    cancellationToken,
                    effectiveValidationPolicy,
                    ambientFixtures: null,
                    groupProfile: groupProfile,
                    filePolicy: effectiveFilePolicy)
                : await schemaVerifier.VerifyCandidateSchemaAsync(
                    effectiveSchemaJson,
                    rulesParam,
                    validFixtures,
                    invalidFixtures,
                    request.IdentifierConfig,
                    cancellationToken,
                    effectiveValidationPolicy,
                    ambientFixtures: null,
                    groupProfile: groupProfile);

        if (verification.IsFailure)
        {
            return verification.Error;
        }

        var report = verification.Value;
        var effectiveIdentifierConfig = report.ResolvedIdentifierConfig ?? request.IdentifierConfig;

        if (!report.IsSuccessful)
        {
            instrumentation.SchemaCandidateVerificationFailed(
                request.SchemaName,
                request.Version,
                report.Errors.Count,
                string.Join("; ", report.Errors));

            var invalidPersist = await SchemaCandidatePersistence.PersistFailedVerificationAsync(
                schemaRegistry,
                request.SchemaName,
                request.Version,
                effectiveSchemaJson ?? request.SchemaJson,
                effectiveRulesJson,
                rawOdcsYaml,
                validFixtures,
                invalidFixtures,
                effectiveIdentifierConfig,
                effectiveValidationPolicy,
                report,
                cancellationToken,
                group: normalisedGroup,
                semanticVersion: effectiveSemanticVersion,
                filePolicy: effectiveFilePolicy,
                rawReferenceDataYaml: request.ReferenceDataYaml);

            if (invalidPersist.IsFailure)
            {
                return invalidPersist.Error;
            }

            var (invalidMeta, errorReport) = invalidPersist.Value;
            instrumentation.SchemaSaved(invalidMeta.Name, invalidMeta.Version, invalidMeta.Sha256Hash);
            return ToResult(invalidMeta, hasErrorReport: true, errorReport.Issues);
        }

        SchemaMetadata metadata;
        SchemaErrorReport? warningReport;
        try
        {
            metadata = SchemaCandidatePersistence.CreateVerifiedMetadata(
                request.SchemaName,
                request.Version,
                effectiveSchemaJson ?? string.Empty,
                effectiveIdentifierConfig,
                effectiveValidationPolicy,
                report,
                out warningReport,
                group: normalisedGroup,
                semanticVersion: effectiveSemanticVersion,
                filePolicy: effectiveFilePolicy);
        }
        catch (Exception ex)
        {
            instrumentation.SchemaInvalidSchedule(request.SchemaName, request.Version, ex.Message);
            return Error.Validation(ErrorCodes.SchemaInvalidSchedule, ex.Message);
        }

        var result = await SchemaCandidatePersistence.SaveWithArtifactsAsync(
            schemaRegistry,
            metadata,
            effectiveRulesJson,
            rawOdcsYaml,
            validFixtures,
            invalidFixtures,
            cancellationToken,
            rawReferenceDataYaml: request.ReferenceDataYaml);

        if (result.IsFailure)
        {
            instrumentation.SchemaSaveFailed(
                request.SchemaName,
                request.Version,
                result.Error.Description ?? string.Empty);
            return result.Error;
        }

        if (warningReport is not null)
        {
            var errSave = await schemaRegistry.SaveErrorReportAsync(warningReport, cancellationToken);
            if (errSave.IsFailure)
            {
                return errSave.Error;
            }
        }

        instrumentation.SchemaSaved(metadata.Name, metadata.Version, metadata.Sha256Hash);
        return ToResult(metadata, metadata.HasErrorReport, warningReport?.Issues ?? report.Issues);
    }

    private async Task<Result<SubmitSchemaResult>> PersistInvalidRequestAsync(
        SubmitSchemaRequest request,
        IReadOnlyList<string> validFixtures,
        IReadOnlyList<string> invalidFixtures,
        Error error,
        string defaultPath,
        string group,
        string? semanticVersion,
        CancellationToken cancellationToken)
    {
        var normalised = SchemaCandidatePersistence.NormaliseError(error, defaultPath);
        instrumentation.SchemaCandidateVerificationFailed(
            request.SchemaName,
            request.Version,
            normalised.Messages.Count,
            normalised.Summary);

        var persist = await SchemaCandidatePersistence.PersistInvalidCandidateAsync(
            schemaRegistry,
            request.SchemaName,
            request.Version,
            request.SchemaJson,
            request.RulesJson,
            request.OdcsYaml,
            validFixtures,
            invalidFixtures,
            request.IdentifierConfig,
            request.ValidationPolicy ?? (request.ValidationPolicyPatch is { HasAnyOverride: true }
                ? request.ValidationPolicyPatch.ApplyTo(null)
                : null),
            error,
            defaultPath,
            cancellationToken,
            group: group,
            semanticVersion: semanticVersion,
            filePolicy: request.FilePolicy,
            rawReferenceDataYaml: request.ReferenceDataYaml);

        if (persist.IsFailure)
        {
            return persist.Error;
        }

        var (metadata, report) = persist.Value;
        instrumentation.SchemaSaved(metadata.Name, metadata.Version, metadata.Sha256Hash);
        return ToResult(metadata, hasErrorReport: true, report.Issues);
    }

    private static SubmitSchemaResult ToResult(
        SchemaMetadata metadata,
        bool hasErrorReport,
        IReadOnlyDictionary<RuleSeverity, IReadOnlyList<ValidationError>>? issues)
    {
        return new SubmitSchemaResult(
            SchemaName: metadata.Name,
            Version: metadata.Version,
            State: metadata.State.ToNode(),
            Sha256Hash: metadata.Sha256Hash,
            EffectiveFromUtc: metadata.EffectiveFromUtc,
            EffectiveToUtc: metadata.EffectiveToUtc,
            IdentifierConfig: metadata.IdentifierConfig,
            ValidationPolicy: metadata.ValidationPolicy,
            HasErrorReport: hasErrorReport,
            ErrorSummary: metadata.ErrorSummary,
            Issues: issues,
            FilePolicy: metadata.FilePolicy);
    }

    private static string? TryExtractJsonSchemaSemanticVersion(string? rawSchemaJson)
    {
        if (string.IsNullOrWhiteSpace(rawSchemaJson))
        {
            return null;
        }

        try
        {
            if (JsonNode.Parse(rawSchemaJson) is not JsonObject obj)
            {
                return null;
            }

            if (TryGetSemVerProperty(obj, "version", out var versionSemVer))
            {
                return versionSemVer;
            }

            if (TryGetSemVerProperty(obj, "x-version", out var xVersionSemVer))
            {
                return xVersionSemVer;
            }
        }
        catch
        {
            // Ignore malformed JSON; candidate verification reports syntax errors.
        }

        return null;
    }

    private static bool TryGetSemVerProperty(JsonObject obj, string propertyName, out string? semanticVersion)
    {
        semanticVersion = null;
        if (obj.TryGetPropertyValue(propertyName, out var node) &&
            node is JsonValue val &&
            val.TryGetValue<string>(out var raw) &&
            SemanticVersionValue.TryParse(raw, out var parsed))
        {
            semanticVersion = parsed.ToString();
            return true;
        }

        return false;
    }
}
