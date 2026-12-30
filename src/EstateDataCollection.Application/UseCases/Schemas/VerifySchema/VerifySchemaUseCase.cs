using EstateDataCollection.Application.Abstraction.Schemas;
using EstateDataCollection.Application.Extensions;
using EstateDataCollection.Application.Models.Options;
using EstateDataCollection.Common.Messages;
using EstateDataCollection.Common.Results;
using Microsoft.Extensions.Options;

namespace EstateDataCollection.Application.UseCases.Schemas.VerifySchema;

public class VerifySchemaUseCase(
    ISchemaVerificationService schemaVerifier,
    IOdcsContractParser odcsParser,
    IOptions<ContractGroupOptions> contractGroupOptions,
    VerifySchemaUseCaseInstrumentation instrumentation
) : IUseCase<VerifySchemaResult, VerifySchemaRequest>
{
    public async Task<Result<VerifySchemaResult>> ExecuteAsync(VerifySchemaRequest request, CancellationToken cancellationToken = default)
    {
        instrumentation.VerifyingCandidateSchema(
            request.SampleValidFixtures?.Count ?? 0,
            request.SampleInvalidFixtures?.Count ?? 0);

        if (request.IdentifierConfig is not null)
        {
            var idDefValidation = request.IdentifierConfig.ValidateDefinition();
            if (idDefValidation.IsFailure)
            {
                return BuildErrorReportResult(idDefValidation.Error, nameof(request.IdentifierConfig));
            }
        }

        if (request.ValidationPolicy is not null)
        {
            var policyValidation = request.ValidationPolicy.ValidateDefinition();
            if (policyValidation.IsFailure)
            {
                return BuildErrorReportResult(policyValidation.Error, nameof(request.ValidationPolicy));
            }
        }

        if (request.ValidationPolicyPatch is { HasAnyOverride: true })
        {
            var patchValidation = request.ValidationPolicyPatch.ValidateDefinition();
            if (patchValidation.IsFailure)
            {
                return BuildErrorReportResult(patchValidation.Error, nameof(request.ValidationPolicy));
            }
        }

        if (request.FilePolicy is not null)
        {
            var filePolicyValidation = request.FilePolicy.ValidateDefinition();
            if (filePolicyValidation.IsFailure)
            {
                return BuildErrorReportResult(filePolicyValidation.Error, nameof(request.FilePolicy));
            }
        }

        var resolvedInputs = odcsParser.ResolveInputs(
            request.SchemaJson,
            request.RulesJson,
            request.OdcsYaml,
            request.FileName);

        if (resolvedInputs.IsFailure)
        {
            return BuildErrorReportResult(resolvedInputs.Error, "odcs");
        }

        var (schemaInput, rulesInput, _, _, _, parsedValidationPolicy, parsedFilePolicy) = resolvedInputs.Value;
        var dialectAttachments = resolvedInputs.Value.DialectAttachments;
        var effectivePolicy = request.ValidationPolicy
            ?? (request.ValidationPolicyPatch is { HasAnyOverride: true }
                ? request.ValidationPolicyPatch.ApplyTo(parsedValidationPolicy)
                : parsedValidationPolicy);
        var effectiveFilePolicy = request.FilePolicy ?? parsedFilePolicy;
        var effectiveRulesInput = string.IsNullOrWhiteSpace(rulesInput) && !string.IsNullOrWhiteSpace(schemaInput)
            ? null
            : rulesInput;
        var groupProfile = contractGroupOptions.Value.ResolveProfile(request.Group);

        var hasExtras = dialectAttachments is { Count: > 0 } || !string.IsNullOrWhiteSpace(request.ReferenceDataYaml);
        var verification = hasExtras
            ? await schemaVerifier.VerifyCandidateSchemaAsync(
                schemaInput,
                effectiveRulesInput,
                request.SampleValidFixtures ?? [],
                request.SampleInvalidFixtures ?? [],
                request.IdentifierConfig,
                cancellationToken,
                effectivePolicy,
                request.AmbientFixtures,
                groupProfile,
                effectiveFilePolicy,
                new SchemaVerificationExtras(
                    DialectAttachments: dialectAttachments,
                    RawReferenceDataYaml: request.ReferenceDataYaml,
                    ExternalSchemaJson: !string.IsNullOrWhiteSpace(request.OdcsYaml) ? request.SchemaJson : null))
            : effectiveFilePolicy is not null
                ? await schemaVerifier.VerifyCandidateSchemaAsync(
                    schemaInput,
                    effectiveRulesInput,
                    request.SampleValidFixtures ?? [],
                    request.SampleInvalidFixtures ?? [],
                    request.IdentifierConfig,
                    cancellationToken,
                    effectivePolicy,
                    request.AmbientFixtures,
                    groupProfile,
                    effectiveFilePolicy)
                : await schemaVerifier.VerifyCandidateSchemaAsync(
                    schemaInput,
                    effectiveRulesInput,
                    request.SampleValidFixtures ?? [],
                    request.SampleInvalidFixtures ?? [],
                    request.IdentifierConfig,
                    cancellationToken,
                    effectivePolicy,
                    request.AmbientFixtures,
                    groupProfile);

        if (verification.IsFailure)
        {
            instrumentation.SchemaVerificationRegistryError(
                verification.Error.Code,
                verification.Error.Description ?? string.Empty);
            return verification.Error;
        }

        var report = verification.Value;
        if (!report.IsSuccessful)
        {
            var errors = report.ToValidationErrors("schema").ToList();
            instrumentation.SchemaVerificationFailed(
                errors.Count,
                string.Join("; ", report.Errors));

            return new VerifySchemaResult(
                Message: SchemaValidationMessages.SchemaVerificationFoundErrors(errors.Count),
                ResolvedIdentifierConfig: report.ResolvedIdentifierConfig,
                InvalidFixtureOutcomes: report.InvalidFixtureOutcomes,
                Warnings: report.WarningMessages,
                EngineTraces: report.EngineTraces,
                IsSuccessful: false,
                Issues: report.Issues,
                SyntaxErrors: report.SyntaxErrors.Select(e => e.Message).ToArray(),
                FixtureErrors: report.FixtureErrors.Select(e => e.Message).ToArray(),
                AnalyserFindings: report.AnalyserFindings);
        }

        instrumentation.SchemaVerificationSucceeded();
        return new VerifySchemaResult(
            Message: SchemaValidationMessages.SchemaVerifiedSuccessfully,
            ResolvedIdentifierConfig: report.ResolvedIdentifierConfig,
            InvalidFixtureOutcomes: report.InvalidFixtureOutcomes,
            Warnings: report.WarningMessages,
            EngineTraces: report.EngineTraces,
            IsSuccessful: true,
            Issues: report.Issues,
            SyntaxErrors: [],
            FixtureErrors: [],
            AnalyserFindings: report.AnalyserFindings);
    }

    private static VerifySchemaResult BuildErrorReportResult(Error error, string defaultPath)
    {
        var normalised = SchemaCandidatePersistence.NormaliseError(error, defaultPath);

        return new VerifySchemaResult(
            Message: SchemaValidationMessages.SchemaVerificationFoundErrors(normalised.Messages.Count),
            Warnings: [],
            IsSuccessful: false,
            Issues: normalised.Issues,
            SyntaxErrors: normalised.Messages,
            FixtureErrors: []);
    }
}
