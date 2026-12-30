using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using EstateDataCollection.Application.Abstraction.Dialects;
using EstateDataCollection.Application.Abstraction.Dialects.Capabilities;
using EstateDataCollection.Application.Abstraction.Schemas;
using EstateDataCollection.Application.Extensions;
using EstateDataCollection.Application.Models.Options;
using EstateDataCollection.Application.Models.Schemas;
using EstateDataCollection.Application.Validation.Dialects;
using EstateDataCollection.Common;
using EstateDataCollection.Common.Messages;
using EstateDataCollection.Common.Results;
using EstateDataCollection.Domain.Schema;
using Microsoft.Extensions.Options;

namespace EstateDataCollection.Application.UseCases.Schemas.IngestDraftSchema;

public sealed partial class IngestDraftSchemaUseCase(
    ISchemaRegistry schemaRegistry,
    ISchemaVerificationService schemaVerifier,
    IOdcsContractParser odcsParser,
    ISchemaUpdatePolicyEvaluator updatePolicyEvaluator,
    IOptions<ContractGroupOptions> contractGroupOptions,
    IngestDraftSchemaUseCaseInstrumentation instrumentation,
    IContractDialectRegistry? dialectRegistry = null
) : IUseCase<IngestDraftSchemaResult, IngestDraftSchemaRequest>
{
    private readonly IContractDialectRegistry _dialectRegistry = dialectRegistry ?? ContractDialectRegistry.Default;
    public async Task<Result<IngestDraftSchemaResult>> ExecuteAsync(
        IngestDraftSchemaRequest request,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(request.BlobPath))
        {
            return Error.Failure(ErrorCodes.PayloadEmpty, SchemaValidationMessages.DraftBlobPathEmpty);
        }

        instrumentation.IngestingDraftBlob(request.BlobPath);

        var artifactResult = await schemaRegistry.GetDraftArtefactAsync(request.BlobPath, cancellationToken);
        if (artifactResult.IsFailure)
        {
            return artifactResult.Error;
        }

        var artifact = artifactResult.Value;
        var contractGroup = ContractGroupNames.Normalise(artifact.Group);
        var groupProfile = contractGroupOptions.Value.ResolveProfile(contractGroup);

        if (artifact.IsIgnoredCompanionBlob)
        {
            instrumentation.SkippingCompanionBlob(request.BlobPath);
            return new IngestDraftSchemaResult(
                BlobPath: request.BlobPath,
                SchemaName: artifact.SchemaName ?? string.Empty,
                Version: artifact.Version ?? 0,
                Promoted: false,
                Status: DraftIngestionStatus.IgnoredCompanionBlob,
                Group: contractGroup);
        }

        string? prelimSchemaId = null;
        int? prelimVersion = null;
        string? prelimRawVersionText = null;
        if (!string.IsNullOrWhiteSpace(artifact.RawSchemaJson))
        {
            ExtractJsonSchemaMetadata(artifact.RawSchemaJson, out prelimSchemaId, out prelimVersion, out prelimRawVersionText);
        }

        var fallbackSchemaName = ResolveSchemaName(artifact.SchemaName, prelimSchemaId, request.BlobPath);

        if (artifact.IdentifierConfig is not null)
        {
            var idDefValidation = artifact.IdentifierConfig.ValidateDefinition();
            if (idDefValidation.IsFailure)
            {
                var fallbackResult = await ResolveFallbackVersionAndCheckGroupAsync(
                    request.BlobPath, fallbackSchemaName, artifact.Version, prelimVersion, contractGroup, cancellationToken);
                if (fallbackResult.IsFailure)
                {
                    return fallbackResult.Error;
                }

                return await PersistInvalidDraftWithConflictCheckAsync(
                    request.BlobPath, artifact, fallbackSchemaName, fallbackResult.Value,
                    idDefValidation.Error, "identifierConfig", contractGroup, prelimRawVersionText, cancellationToken);
            }
        }

        if (artifact.SidecarValidationPolicy is not null)
        {
            var policyValidation = artifact.SidecarValidationPolicy.ValidateDefinition();
            if (policyValidation.IsFailure)
            {
                var fallbackResult = await ResolveFallbackVersionAndCheckGroupAsync(
                    request.BlobPath, fallbackSchemaName, artifact.Version, prelimVersion, contractGroup, cancellationToken);
                if (fallbackResult.IsFailure)
                {
                    return fallbackResult.Error;
                }

                return await PersistInvalidDraftWithConflictCheckAsync(
                    request.BlobPath, artifact, fallbackSchemaName, fallbackResult.Value,
                    policyValidation.Error, "validationPolicy", contractGroup, prelimRawVersionText, cancellationToken);
            }
        }

        if (artifact.SidecarFilePolicy is not null)
        {
            var filePolicyValidation = artifact.SidecarFilePolicy.ValidateDefinition();
            if (filePolicyValidation.IsFailure)
            {
                var fallbackResult = await ResolveFallbackVersionAndCheckGroupAsync(
                    request.BlobPath, fallbackSchemaName, artifact.Version, prelimVersion, contractGroup, cancellationToken);
                if (fallbackResult.IsFailure)
                {
                    return fallbackResult.Error;
                }

                return await PersistInvalidDraftWithConflictCheckAsync(
                    request.BlobPath, artifact, fallbackSchemaName, fallbackResult.Value,
                    filePolicyValidation.Error, "filePolicy", contractGroup, prelimRawVersionText, cancellationToken);
            }
        }

        var resolvedInputs = odcsParser.ResolveInputs(
            artifact.RawSchemaJson,
            artifact.RawRulesJson,
            artifact.RawOdcsYaml,
            request.BlobPath);

        if (resolvedInputs.IsFailure)
        {
            var fallbackResult = await ResolveFallbackVersionAndCheckGroupAsync(
                request.BlobPath, fallbackSchemaName, artifact.Version, prelimVersion, contractGroup, cancellationToken);
            if (fallbackResult.IsFailure)
            {
                return fallbackResult.Error;
            }

            return await PersistInvalidDraftWithConflictCheckAsync(
                request.BlobPath, artifact, fallbackSchemaName, fallbackResult.Value,
                resolvedInputs.Error, "odcs", contractGroup, prelimRawVersionText, cancellationToken);
        }

        var (effectiveSchemaJson, effectiveRulesJson, rawOdcsYaml, metadataContractId, rawVersionText, parsedValidationPolicy, parsedFilePolicy) = resolvedInputs.Value;
        var dialectAttachments = resolvedInputs.Value.DialectAttachments;
        var matchedDialect = _dialectRegistry.FindById(resolvedInputs.Value.MatchedDialectId)
                             ?? _dialectRegistry.MatchAttachments(dialectAttachments);
        var effectiveValidationPolicy = artifact.SidecarValidationPolicy ?? parsedValidationPolicy;
        var effectiveFilePolicy = artifact.SidecarFilePolicy ?? parsedFilePolicy;
        var metadataVersion = TryParseMajorVersion(rawVersionText);
        string? embeddedVersionText = rawVersionText;

        // JSON schema metadata takes precedence over ODCS YAML metadata when both are present,
        // unless a matching contract dialect declares that ODCS metadata wins over a shared envelope schema.
        if (!string.IsNullOrWhiteSpace(effectiveSchemaJson) && !string.IsNullOrWhiteSpace(artifact.RawSchemaJson))
        {
            ExtractJsonSchemaMetadata(effectiveSchemaJson, out var jsonSchemaId, out var jsonVersion, out var jsonRawVersion);
            var preferOdcsMetadata = matchedDialect.AsCapability<IDialectSchemaParser>()?.PreferOdcsMetadataOverExternalSchema(jsonSchemaId, dialectAttachments) == true ||
                                     _dialectRegistry.GetAll().OfType<IDialectSchemaParser>().Any(d => d.PreferOdcsMetadataOverExternalSchema(jsonSchemaId, dialectAttachments));

            if (!preferOdcsMetadata)
            {
                metadataContractId = !string.IsNullOrWhiteSpace(jsonSchemaId) ? jsonSchemaId : metadataContractId;
                metadataVersion = jsonVersion ?? metadataVersion;
                if (!string.IsNullOrWhiteSpace(jsonRawVersion))
                {
                    embeddedVersionText = jsonRawVersion;
                }
            }
        }
        else if (rawOdcsYaml is null && !string.IsNullOrWhiteSpace(effectiveSchemaJson))
        {
            ExtractJsonSchemaMetadata(effectiveSchemaJson, out metadataContractId, out metadataVersion, out embeddedVersionText);
        }

        var incomingSemanticVersion = ResolveSemanticVersionCandidate(embeddedVersionText, artifact.PathSemanticVersion);
        var schemaName = ResolveSchemaName(artifact.SchemaName, metadataContractId, request.BlobPath);

        var existingVersionsResult = await LoadExistingVersionsSafeAsync(schemaName, cancellationToken);
        if (existingVersionsResult.IsFailure)
        {
            return existingVersionsResult.Error;
        }

        var existingVersions = existingVersionsResult.Value;
        var groupConflict = await CheckGroupOwnershipConflictAsync(
            request.BlobPath, schemaName, artifact.Version, contractGroup, existingVersions, cancellationToken);
        if (groupConflict is not null)
        {
            return groupConflict;
        }

        var requestedInternalVersion = artifact.Version ?? (incomingSemanticVersion is null ? metadataVersion : null);

        var ingestionDecision = updatePolicyEvaluator.EvaluateIngestion(
            groupProfile,
            schemaName,
            incomingSemanticVersion,
            existingVersions,
            requestedInternalVersion);

        if (ingestionDecision.Action == SchemaIngestionAction.Reject)
        {
            var rejectReason = ingestionDecision.RejectionReason
                ?? $"Schema '{schemaName}' ({incomingSemanticVersion}) was rejected by group '{contractGroup}' policy.";
            await schemaRegistry.RecordDraftIngestionFailureAsync(
                request.BlobPath,
                schemaName,
                ingestionDecision.AssignedInternalVersion,
                [rejectReason],
                cancellationToken);

            return Error.Conflict(
                ErrorCodes.SchemaVersionRejectedByPolicy,
                new
                {
                    SchemaName = schemaName,
                    SemanticVersion = incomingSemanticVersion ?? string.Empty,
                    Group = contractGroup,
                    BumpKind = ingestionDecision.BumpKind.ToString()
                });
        }

        var version = ingestionDecision.AssignedInternalVersion;
        var effectiveSemanticVersion = ingestionDecision.EffectiveSemanticVersion;

        // If a standalone .rules.json file arrived and no companion .schema.json was in draft-schemas,
        // check whether the active schemas container already has {schemaName}/v{version}.schema.json.
        if (string.IsNullOrWhiteSpace(effectiveSchemaJson) && !string.IsNullOrWhiteSpace(effectiveRulesJson))
        {
            var existingActive = await schemaRegistry.GetExplicitSchemaAsync(schemaName, version, cancellationToken);
            if (existingActive.IsSuccess)
            {
                if (existingActive.Value.Metadata.IsDeleted)
                {
                    return Error.Conflict(ErrorCodes.SchemaAlreadyExists, new { schemaName, version });
                }

                if (!string.IsNullOrWhiteSpace(existingActive.Value.Metadata.RawJsonSchema))
                {
                    effectiveSchemaJson = existingActive.Value.Metadata.RawJsonSchema;
                }
            }
            else
            {
                var rulesOnlyResult = await HandleStandaloneRulesDraftAsync(
                    request.BlobPath, schemaName, version, effectiveRulesJson, artifact, groupProfile, cancellationToken);
                return rulesOnlyResult;
            }
        }
        else
        {
            var conflict = await CheckConsumedConflictAsync(schemaName, version, cancellationToken);
            if (conflict is not null)
            {
                return conflict;
            }
        }

        var schemaParam = string.IsNullOrWhiteSpace(effectiveRulesJson)
            ? (effectiveSchemaJson ?? string.Empty)
            : effectiveSchemaJson;
        var rulesParam = string.IsNullOrWhiteSpace(effectiveRulesJson) ? null : effectiveRulesJson;

        var hasExtras = dialectAttachments is { Count: > 0 } || !string.IsNullOrWhiteSpace(artifact.RawReferenceDataYaml);
        var verification = hasExtras
            ? await schemaVerifier.VerifyCandidateSchemaAsync(
                schemaParam,
                rulesParam,
                artifact.SampleValidFixtures,
                artifact.SampleInvalidFixtures,
                artifact.IdentifierConfig,
                cancellationToken,
                effectiveValidationPolicy,
                ambientFixtures: null,
                groupProfile: groupProfile,
                filePolicy: effectiveFilePolicy,
                extras: new SchemaVerificationExtras(
                    DialectAttachments: dialectAttachments,
                    RawReferenceDataYaml: artifact.RawReferenceDataYaml,
                    ExternalSchemaJson: !string.IsNullOrWhiteSpace(artifact.RawOdcsYaml) ? artifact.RawSchemaJson : null))
            : effectiveFilePolicy is not null
                ? await schemaVerifier.VerifyCandidateSchemaAsync(
                    schemaParam,
                    rulesParam,
                    artifact.SampleValidFixtures,
                    artifact.SampleInvalidFixtures,
                    artifact.IdentifierConfig,
                    cancellationToken,
                    effectiveValidationPolicy,
                    ambientFixtures: null,
                    groupProfile: groupProfile,
                    filePolicy: effectiveFilePolicy)
                : await schemaVerifier.VerifyCandidateSchemaAsync(
                    schemaParam,
                    rulesParam,
                    artifact.SampleValidFixtures,
                    artifact.SampleInvalidFixtures,
                    artifact.IdentifierConfig,
                    cancellationToken,
                    effectiveValidationPolicy,
                    ambientFixtures: null,
                    groupProfile: groupProfile);

        if (verification.IsFailure)
        {
            return verification.Error;
        }

        var report = verification.Value;
        var effectiveIdentifierConfig = report.ResolvedIdentifierConfig ?? artifact.IdentifierConfig;

        if (!report.IsSuccessful)
        {
            instrumentation.DraftVerificationFailed(
                request.BlobPath,
                schemaName,
                version,
                report.Errors.Count,
                string.Join("; ", report.Errors));

            var persistFailed = await SchemaCandidatePersistence.PersistFailedVerificationAsync(
                schemaRegistry,
                schemaName,
                version,
                effectiveSchemaJson ?? artifact.RawSchemaJson,
                effectiveRulesJson,
                rawOdcsYaml,
                artifact.SampleValidFixtures,
                artifact.SampleInvalidFixtures,
                effectiveIdentifierConfig,
                effectiveValidationPolicy,
                report,
                cancellationToken,
                contractGroup,
                effectiveSemanticVersion,
                effectiveFilePolicy,
                artifact.RawReferenceDataYaml);

            if (persistFailed.IsFailure)
            {
                return persistFailed.Error;
            }

            var (invalidMeta, errorReport) = persistFailed.Value;
            _ = await schemaRegistry.CompleteDraftIngestionAsync(artifact, cancellationToken);
            return new IngestDraftSchemaResult(
                BlobPath: request.BlobPath,
                SchemaName: schemaName,
                Version: version,
                Promoted: false,
                Status: DraftIngestionStatus.Invalid,
                State: invalidMeta.State.ToNode(),
                Sha256Hash: invalidMeta.Sha256Hash,
                HasErrorReport: true,
                ErrorSummary: invalidMeta.ErrorSummary,
                Issues: errorReport.Issues,
                Group: contractGroup,
                SemanticVersion: effectiveSemanticVersion);
        }

        SchemaMetadata metadata;
        SchemaErrorReport? warningReport;
        try
        {
            metadata = SchemaCandidatePersistence.CreateVerifiedMetadata(
                schemaName,
                version,
                effectiveSchemaJson!,
                effectiveIdentifierConfig,
                effectiveValidationPolicy,
                report,
                out warningReport,
                contractGroup,
                effectiveSemanticVersion,
                effectiveFilePolicy);
        }
        catch (Exception ex)
        {
            await schemaRegistry.RecordDraftIngestionFailureAsync(
                request.BlobPath, schemaName, version, [ex.Message], cancellationToken);
            return Error.Validation(ErrorCodes.SchemaInvalidSchedule, ex.Message);
        }

        var autoActivated = false;
        DateTimeOffset? autoActivationTime = null;
        if (metadata.State == SchemaLifecycleState.Validated &&
            ingestionDecision.Action == SchemaIngestionAction.AutoActivate)
        {
            var now = DateTimeOffset.UtcNow;
            var conflictPolicy = groupProfile.UpdatePolicy?.ExistingActiveVersion ?? ActiveVersionConflictPolicy.WarnAndPrompt;
            var hasActiveConflict = existingVersions.Any(existing =>
                existing.Version != metadata.Version &&
                string.Equals(ContractGroupNames.Normalise(existing.Group), contractGroup, StringComparison.OrdinalIgnoreCase) &&
                existing.IsActiveAt(now));

            if (conflictPolicy == ActiveVersionConflictPolicy.Block && hasActiveConflict)
            {
                // Respect platform-owned Block policy: do not auto-activate in parallel; stage as Validated.
                instrumentation.AutoActivationBlockedStagedAsValidated(request.BlobPath, schemaName, version, contractGroup);
            }
            else
            {
                metadata.ScheduleActivation(now);
                autoActivated = true;
                autoActivationTime = now;
            }
        }

        var saveResult = await SchemaCandidatePersistence.SaveWithArtifactsAsync(
            schemaRegistry,
            metadata,
            effectiveRulesJson,
            rawOdcsYaml,
            artifact.SampleValidFixtures,
            artifact.SampleInvalidFixtures,
            cancellationToken,
            artifact.RawReferenceDataYaml);

        if (saveResult.IsFailure)
        {
            return saveResult.Error;
        }

        if (autoActivated && autoActivationTime.HasValue)
        {
            var conflictTransitionResult = await ApplyAutoActivationConflictTransitionsAsync(
                groupProfile,
                metadata,
                existingVersions,
                autoActivationTime.Value,
                cancellationToken);

            if (conflictTransitionResult.IsFailure)
            {
                var revertedMetadata = metadata.Clone();
                revertedMetadata.MarkValidated();
                try
                {
                    await schemaRegistry.UpdateSchemaMetadataAsync(revertedMetadata, CancellationToken.None);
                }
                catch
                {
                    // Best-effort compensation; surface the transition error
                }

                return conflictTransitionResult.Error;
            }
        }

        if (warningReport is not null)
        {
            var errSave = await schemaRegistry.SaveErrorReportAsync(warningReport, cancellationToken);
            if (errSave.IsFailure)
            {
                return errSave.Error;
            }
        }

        _ = await schemaRegistry.CompleteDraftIngestionAsync(artifact, cancellationToken);
        instrumentation.DraftSchemaPromoted(request.BlobPath, schemaName, version, metadata.Sha256Hash);

        var finalStatus = autoActivated
            ? DraftIngestionStatus.AutoActivated
            : metadata.State == SchemaLifecycleState.Unvalidated
                ? DraftIngestionStatus.PromotedUnvalidated
                : DraftIngestionStatus.Promoted;

        return new IngestDraftSchemaResult(
            BlobPath: request.BlobPath,
            SchemaName: schemaName,
            Version: version,
            Promoted: true,
            Status: finalStatus,
            State: metadata.State.ToNode(),
            Sha256Hash: metadata.Sha256Hash,
            HasErrorReport: metadata.HasErrorReport,
            ErrorSummary: metadata.ErrorSummary,
            Issues: warningReport?.Issues ?? report.Issues,
            Group: contractGroup,
            SemanticVersion: effectiveSemanticVersion);
    }

    private async Task<Result<IngestDraftSchemaResult>> HandleStandaloneRulesDraftAsync(
        string blobPath,
        string schemaName,
        int version,
        string effectiveRulesJson,
        DraftSchemaArtifact artifact,
        ContractGroupProfile groupProfile,
        CancellationToken cancellationToken)
    {
        var rulesOnlyVerification = await schemaVerifier.VerifyCandidateSchemaAsync(
            null,
            effectiveRulesJson,
            artifact.SampleValidFixtures,
            artifact.SampleInvalidFixtures,
            identifierConfig: null,
            cancellationToken,
            groupProfile: groupProfile);

        if (rulesOnlyVerification.IsFailure)
        {
            return rulesOnlyVerification.Error;
        }

        if (!rulesOnlyVerification.Value.IsSuccessful)
        {
            await schemaRegistry.RecordDraftIngestionFailureAsync(
                blobPath,
                schemaName,
                version,
                rulesOnlyVerification.Value.Errors,
                cancellationToken);

            var errors = rulesOnlyVerification.Value.ToValidationErrors("rules").ToList();
            instrumentation.DraftVerificationFailed(
                blobPath,
                schemaName,
                version,
                errors.Count,
                string.Join("; ", rulesOnlyVerification.Value.Errors));

            return Error.Validation(ErrorCodes.SchemaVerificationFailed, errors: errors);
        }

        instrumentation.DraftRulesStagedAwaitingSchema(blobPath, schemaName, version);
        return new IngestDraftSchemaResult(
            BlobPath: blobPath,
            SchemaName: schemaName,
            Version: version,
            Promoted: false,
            Status: DraftIngestionStatus.StagedAwaitingSchema,
            Group: ContractGroupNames.Normalise(artifact.Group));
    }

    private async Task<Result<IReadOnlyList<SchemaMetadata>>> LoadExistingVersionsSafeAsync(
        string schemaName,
        CancellationToken cancellationToken)
    {
        var listResult = await schemaRegistry.ListSchemasAsync(schemaName, cancellationToken);
        if (listResult is { IsFailure: true })
        {
            return listResult.Error;
        }

        IReadOnlyList<SchemaMetadata> versions = listResult is { IsSuccess: true, Value: not null }
            ? listResult.Value
            : [];
        return Result<IReadOnlyList<SchemaMetadata>>.Success(versions);
    }

    private async Task<Result<int>> ResolveFallbackVersionAndCheckGroupAsync(
        string blobPath,
        string schemaName,
        int? pathVersion,
        int? prelimVersion,
        string contractGroup,
        CancellationToken cancellationToken)
    {
        var existingVersionsResult = await LoadExistingVersionsSafeAsync(schemaName, cancellationToken);
        if (existingVersionsResult.IsFailure)
        {
            return existingVersionsResult.Error;
        }

        var existingVersions = existingVersionsResult.Value;
        var groupConflict = await CheckGroupOwnershipConflictAsync(
            blobPath, schemaName, pathVersion, contractGroup, existingVersions, cancellationToken);
        if (groupConflict is not null)
        {
            return groupConflict;
        }

        if (pathVersion.HasValue)
        {
            return pathVersion.Value;
        }

        if (existingVersions.Count > 0)
        {
            return existingVersions.Max(v => v.Version) + 1;
        }

        return prelimVersion ?? 1;
    }

    private async Task<Error?> CheckGroupOwnershipConflictAsync(
        string blobPath,
        string schemaName,
        int? version,
        string contractGroup,
        IReadOnlyList<SchemaMetadata> existingVersions,
        CancellationToken cancellationToken)
    {
        var conflictingOwner = existingVersions.FirstOrDefault(v =>
            !string.Equals(ContractGroupNames.Normalise(v.Group), contractGroup, StringComparison.OrdinalIgnoreCase));
        if (conflictingOwner is null)
        {
            return null;
        }

        var existingGroup = ContractGroupNames.Normalise(conflictingOwner.Group);
        var message = SchemaValidationMessages.SchemaGroupConflict(schemaName, contractGroup, existingGroup);
        await schemaRegistry.RecordDraftIngestionFailureAsync(
            blobPath,
            schemaName,
            version,
            [message],
            cancellationToken);

        return Error.Conflict(
            ErrorCodes.SchemaGroupConflict,
            new
            {
                Message = message,
                SchemaName = schemaName,
                RequestedGroup = contractGroup,
                ExistingGroup = existingGroup
            });
    }

    private async Task<Result> ApplyAutoActivationConflictTransitionsAsync(
        ContractGroupProfile groupProfile,
        SchemaMetadata newMetadata,
        IReadOnlyList<SchemaMetadata> existingVersions,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var conflictPolicy = groupProfile.UpdatePolicy?.ExistingActiveVersion ?? ActiveVersionConflictPolicy.WarnAndPrompt;
        if (conflictPolicy is not (ActiveVersionConflictPolicy.AutoRetirePrevious or ActiveVersionConflictPolicy.AutoDeprecatePrevious))
        {
            return Result.Success();
        }

        var normalisedGroup = ContractGroupNames.Normalise(groupProfile.Name);
        var transitionedSnapshots = new List<SchemaMetadata>();

        foreach (var existing in existingVersions)
        {
            if (existing.Version == newMetadata.Version ||
                !string.Equals(ContractGroupNames.Normalise(existing.Group), normalisedGroup, StringComparison.OrdinalIgnoreCase) ||
                !existing.IsActiveAt(now))
            {
                continue;
            }

            var previousSnapshot = existing.Clone();
            if (conflictPolicy == ActiveVersionConflictPolicy.AutoRetirePrevious)
            {
                existing.Retire();
            }
            else
            {
                existing.Deprecate();
            }

            var updateResult = await schemaRegistry.UpdateSchemaMetadataAsync(existing, cancellationToken);
            if (updateResult is { IsFailure: true })
            {
                for (var i = transitionedSnapshots.Count - 1; i >= 0; i--)
                {
                    try
                    {
                        await schemaRegistry.UpdateSchemaMetadataAsync(transitionedSnapshots[i], CancellationToken.None);
                    }
                    catch
                    {
                        // Best-effort rollback of already-transitioned versions
                    }
                }

                return updateResult.Error;
            }

            transitionedSnapshots.Add(previousSnapshot);
        }

        return Result.Success();
    }

    private static string? ResolveSemanticVersionCandidate(string? embeddedVersionText, string? pathSemanticVersion)
    {
        if (SemanticVersionValue.TryParse(embeddedVersionText, out var embeddedSemVer))
        {
            return embeddedSemVer.ToString();
        }

        if (SemanticVersionValue.TryParse(pathSemanticVersion, out var pathSemVer))
        {
            return pathSemVer.ToString();
        }

        return null;
    }

    private async Task<Error?> CheckConsumedConflictAsync(
        string schemaName,
        int version,
        CancellationToken cancellationToken)
    {
        var exists = await schemaRegistry.ExistsAsync(schemaName, version, cancellationToken);
        if (exists.IsFailure)
        {
            return exists.Error;
        }

        return exists.Value
            ? Error.Conflict(ErrorCodes.SchemaAlreadyExists, new { schemaName, version })
            : null;
    }

    private async Task<Result<IngestDraftSchemaResult>> PersistInvalidDraftWithConflictCheckAsync(
        string blobPath,
        DraftSchemaArtifact artifact,
        string schemaName,
        int version,
        Error error,
        string defaultPath,
        string contractGroup,
        string? rawSemanticVersion,
        CancellationToken cancellationToken)
    {
        var conflict = await CheckConsumedConflictAsync(schemaName, version, cancellationToken);
        if (conflict is not null)
        {
            return conflict;
        }

        var semanticVersion = ResolveSemanticVersionCandidate(rawSemanticVersion, artifact.PathSemanticVersion);
        var normalised = SchemaCandidatePersistence.NormaliseError(error, defaultPath);
        instrumentation.DraftVerificationFailed(blobPath, schemaName, version, normalised.Messages.Count, normalised.Summary);

        var persist = await SchemaCandidatePersistence.PersistInvalidCandidateAsync(
            schemaRegistry,
            schemaName,
            version,
            artifact.RawSchemaJson,
            artifact.RawRulesJson,
            artifact.RawOdcsYaml,
            artifact.SampleValidFixtures,
            artifact.SampleInvalidFixtures,
            artifact.IdentifierConfig,
            validationPolicy: null,
            error,
            defaultPath,
            cancellationToken,
            contractGroup,
            semanticVersion,
            filePolicy: artifact.SidecarFilePolicy,
            rawReferenceDataYaml: artifact.RawReferenceDataYaml);

        if (persist.IsFailure)
        {
            return persist.Error;
        }

        var (metadata, report) = persist.Value;
        _ = await schemaRegistry.CompleteDraftIngestionAsync(artifact, cancellationToken);
        return new IngestDraftSchemaResult(
            BlobPath: blobPath,
            SchemaName: schemaName,
            Version: version,
            Promoted: false,
            Status: DraftIngestionStatus.Invalid,
            State: metadata.State.ToNode(),
            Sha256Hash: metadata.Sha256Hash,
            HasErrorReport: true,
            ErrorSummary: metadata.ErrorSummary,
            Issues: report.Issues,
            Group: contractGroup,
            SemanticVersion: semanticVersion);
    }

    private static string ResolveSchemaName(string? pathSchemaName, string? metadataContractId, string blobPath)
    {
        if (!string.IsNullOrWhiteSpace(pathSchemaName))
        {
            return pathSchemaName;
        }

        if (!string.IsNullOrWhiteSpace(metadataContractId))
        {
            return metadataContractId;
        }

        var fileName = Path.GetFileName(blobPath);
        foreach (var suffix in new[] { ".odcs.yaml", ".odcs.yml", ".schema.json", ".rules.json", ".yaml", ".yml", ".json" })
        {
            if (fileName.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
            {
                fileName = fileName[..^suffix.Length];
                break;
            }
        }

        return string.IsNullOrWhiteSpace(fileName) ? "unknown-schema" : fileName;
    }

    private static void ExtractJsonSchemaMetadata(
        string rawSchemaJson,
        out string? schemaId,
        out int? version,
        out string? rawVersionText)
    {
        schemaId = null;
        version = null;
        rawVersionText = null;

        try
        {
            if (JsonNode.Parse(rawSchemaJson) is not JsonObject obj)
            {
                return;
            }

            if (obj.TryGetPropertyValue("$id", out var idNode) && idNode is JsonValue idVal && idVal.TryGetValue<string>(out var rawId) && !string.IsNullOrWhiteSpace(rawId))
            {
                schemaId = ExtractNameFromIdOrUri(rawId);
            }
            else if (obj.TryGetPropertyValue("id", out var legacyIdNode) && legacyIdNode is JsonValue legacyVal && legacyVal.TryGetValue<string>(out var legacyId) && !string.IsNullOrWhiteSpace(legacyId))
            {
                schemaId = ExtractNameFromIdOrUri(legacyId);
            }
            else if (obj.TryGetPropertyValue("title", out var titleNode) && titleNode is JsonValue titleVal && titleVal.TryGetValue<string>(out var title) && !string.IsNullOrWhiteSpace(title))
            {
                schemaId = Slugify(title);
            }

            JsonNode? verNode = null;
            if (!obj.TryGetPropertyValue("version", out verNode))
            {
                obj.TryGetPropertyValue("x-version", out verNode);
            }

            if (verNode is JsonValue verVal)
            {
                if (verVal.TryGetValue<int>(out var intVer) && intVer > 0)
                {
                    version = intVer;
                    rawVersionText = intVer.ToString();
                }
                else if (verVal.TryGetValue<string>(out var strVer) && !string.IsNullOrWhiteSpace(strVer))
                {
                    rawVersionText = strVer.Trim();
                    version = TryParseMajorVersion(strVer);
                }
            }
        }
        catch
        {
            // Ignore metadata extraction errors; syntax validation will report malformed JSON
        }
    }

    private static string ExtractNameFromIdOrUri(string rawId)
    {
        var trimmed = rawId.Trim().TrimEnd('#', '/');
        var lastSlash = trimmed.LastIndexOf('/');
        var segment = lastSlash >= 0 ? trimmed[(lastSlash + 1)..] : trimmed;

        foreach (var suffix in new[] { ".schema.json", ".odcs.yaml", ".json", ".yaml" })
        {
            if (segment.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
            {
                segment = segment[..^suffix.Length];
                break;
            }
        }

        return segment;
    }

    private static string Slugify(string value)
    {
        var slug = NonAlphanumericRegex().Replace(value.Trim().ToLowerInvariant(), "-").Trim('-');
        return string.IsNullOrWhiteSpace(slug) ? value.Trim() : slug;
    }

    private static int? TryParseMajorVersion(string? versionText)
    {
        if (string.IsNullOrWhiteSpace(versionText))
        {
            return null;
        }

        var trimmed = versionText.Trim().TrimStart('v', 'V');
        var dotIndex = trimmed.IndexOf('.');
        var majorPart = dotIndex > 0 ? trimmed[..dotIndex] : trimmed;

        return int.TryParse(majorPart, out var major) && major > 0 ? major : null;
    }

    [GeneratedRegex(@"[^a-z0-9]+")]
    private static partial Regex NonAlphanumericRegex();
}
