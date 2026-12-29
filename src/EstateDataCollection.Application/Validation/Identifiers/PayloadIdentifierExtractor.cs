using EstateDataCollection.Application.Abstraction.Dialects;
using EstateDataCollection.Application.Abstraction.Dialects.Capabilities;
using EstateDataCollection.Application.Abstraction.Schemas;
using EstateDataCollection.Application.Models.Options;
using EstateDataCollection.Application.Models.Schemas;
using EstateDataCollection.Application.Models.Validation;
using EstateDataCollection.Application.Validation.Dialects;
using EstateDataCollection.Common.Messages;
using EstateDataCollection.Common.Results;
using EstateDataCollection.Domain.Schema;
using EstateDataCollection.Domain.Submission;

namespace EstateDataCollection.Application.Validation.Identifiers;

/// <summary>
/// Shared runtime helper for extracting and validating the configured establishment identifier
/// from submission payloads according to the schema's <see cref="SchemaIdentifierConfig"/>,
/// schema-derived requiredness, and <see cref="ValidationOptions"/>.
/// </summary>
public static class PayloadIdentifierExtractor
{
    public static readonly WorkflowEngineDescriptor Descriptor = new(
        EngineId: "identifier-extractor",
        DisplayName: SchemaValidationMessages.IdentifierExtractorDisplayName,
        Kind: ValidationEngineKinds.IdentifierExtraction,
        Description: SchemaValidationMessages.IdentifierExtractorDescription);

    public sealed record ExtractionEvaluation(
        bool IsEnabled,
        bool IsValid,
        SubmissionIdentifier? Identifier,
        string PointerPath,
        Error? FailureError,
        ValidationError? ValidationError,
        IdentifierExtractionStatus? Status = null);

    public static ExtractionEvaluation Evaluate(
        string rawPayloadJson,
        ResolvedSchema schema,
        ValidationOptions options,
        IContractDialectRegistry? dialectRegistry = null)
    {
        var identifierConfig = schema.Metadata.IdentifierConfig;
        if (identifierConfig?.IsDisabled == true)
        {
            return new ExtractionEvaluation(
                IsEnabled: false,
                IsValid: true,
                Identifier: null,
                PointerPath: string.Empty,
                FailureError: null,
                ValidationError: null,
                Status: IdentifierExtractionStatus.NotPresent);
        }

        var identifierType = !string.IsNullOrWhiteSpace(identifierConfig?.Type)
            ? identifierConfig.Type.Trim()
            : options.DefaultIdentifierType;

        // Generic indirect lookup mode: explicit IndirectLookup or dialect default when no flat JsonPointer overrides it.
        var indirectLookup = identifierConfig?.IndirectLookup;
        if (indirectLookup is null && string.IsNullOrWhiteSpace(identifierConfig?.JsonPointer))
        {
            var effectiveRegistry = dialectRegistry ?? ContractDialectRegistry.Default;
            indirectLookup = effectiveRegistry
                .ResolveResolvedSchema(schema)
                .AsCapability<IDialectPolicyProvider>()
                ?.GetDefaultIdentifierConfig(schema)
                ?.IndirectLookup;
        }

        if (indirectLookup is not null)
        {
            var indirectInspection = SubmissionIdentifier.InspectIndirectLookup(
                rawPayloadJson,
                indirectLookup,
                identifierType);

            var fallbackPointer = indirectLookup.MatchValuePointer ?? indirectLookup.ArrayPointer;
            if (indirectInspection.IsFailure)
            {
                var errMsg = indirectInspection.Error.Description ?? SchemaValidationMessages.IdentifierExtractionFailed(identifierType);
                return new ExtractionEvaluation(
                    IsEnabled: true,
                    IsValid: false,
                    Identifier: null,
                    PointerPath: fallbackPointer,
                    FailureError: indirectInspection.Error,
                    ValidationError: new ValidationError($"#{fallbackPointer}", errMsg),
                    Status: IdentifierExtractionStatus.Invalid);
            }

            var indirectOutcome = indirectInspection.Value;
            var indirectPointer = indirectOutcome.MatchedPath ?? fallbackPointer;
            if (indirectOutcome.Status == IdentifierExtractionStatus.Found)
            {
                return new ExtractionEvaluation(
                    IsEnabled: true,
                    IsValid: true,
                    Identifier: indirectOutcome.Identifier,
                    PointerPath: indirectPointer,
                    FailureError: null,
                    ValidationError: null,
                    Status: indirectOutcome.Status);
            }

            var indirectRequired = identifierConfig?.Required ?? options.RequireIdentifierOnFinalise;
            if (indirectOutcome.Status == IdentifierExtractionStatus.NotPresent && !indirectRequired)
            {
                return new ExtractionEvaluation(
                    IsEnabled: true,
                    IsValid: true,
                    Identifier: null,
                    PointerPath: indirectPointer,
                    FailureError: null,
                    ValidationError: null,
                    Status: indirectOutcome.Status);
            }

            var indirectMsg = indirectOutcome.ErrorMessage ?? SchemaValidationMessages.RequiredIdentifierMissingAtPath(identifierType, indirectPointer);
            return new ExtractionEvaluation(
                IsEnabled: true,
                IsValid: false,
                Identifier: null,
                PointerPath: indirectPointer,
                FailureError: Error.Validation(ErrorCodes.PayloadInvalidIdentifier, new { Message = indirectMsg }),
                ValidationError: new ValidationError($"#{indirectPointer}", indirectMsg),
                Status: indirectOutcome.Status);
        }

        var searchPaths = !string.IsNullOrWhiteSpace(identifierConfig?.JsonPointer)
            ? [identifierConfig.JsonPointer]
            : options.DefaultIdentifierJsonPaths;

        // Derive requiredness directly from the JSON Schema when present; fall back to metadata/options when stubbed
        var schemaDerivedRequired = IdentifierSchemaValidator.TryResolveRequiredFromSchema(
            schema.Metadata.RawJsonSchema,
            searchPaths);

        var isRequired = schemaDerivedRequired
                         ?? identifierConfig?.Required
                         ?? options.RequireIdentifierOnFinalise;

        var inspection = SubmissionIdentifier.InspectPayload(rawPayloadJson, searchPaths, identifierType);
        if (inspection.IsFailure)
        {
            var errMsg = inspection.Error.Description ?? SchemaValidationMessages.IdentifierExtractionFailed(identifierType);
            var fallbackPtr = FormatPointer(searchPaths.FirstOrDefault(), options.DefaultIdentifierPointerFallback);
            return new ExtractionEvaluation(
                IsEnabled: true,
                IsValid: false,
                Identifier: null,
                PointerPath: fallbackPtr,
                FailureError: inspection.Error,
                ValidationError: new ValidationError($"#{fallbackPtr}", errMsg),
                Status: IdentifierExtractionStatus.Invalid);
        }

        var outcome = inspection.Value;
        var pointer = outcome.MatchedPath ?? FormatPointer(searchPaths.FirstOrDefault(), options.DefaultIdentifierPointerFallback);

        if (outcome.Status == IdentifierExtractionStatus.Found)
        {
            return new ExtractionEvaluation(
                IsEnabled: true,
                IsValid: true,
                Identifier: outcome.Identifier,
                PointerPath: pointer,
                FailureError: null,
                ValidationError: null,
                Status: outcome.Status);
        }

        if (outcome.Status == IdentifierExtractionStatus.NotPresent && !isRequired)
        {
            return new ExtractionEvaluation(
                IsEnabled: true,
                IsValid: true,
                Identifier: null,
                PointerPath: pointer,
                FailureError: null,
                ValidationError: null,
                Status: outcome.Status);
        }

        var message = outcome.ErrorMessage
                      ?? SchemaValidationMessages.RequiredIdentifierMissingAtPath(identifierType, pointer);

        var error = Error.Validation(ErrorCodes.PayloadInvalidIdentifier, new { Message = message });

        return new ExtractionEvaluation(
            IsEnabled: true,
            IsValid: false,
            Identifier: null,
            PointerPath: pointer,
            FailureError: error,
            ValidationError: new ValidationError($"#{pointer}", message),
            Status: outcome.Status);
    }

    internal static string NormalisePathForComparison(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return string.Empty;
        }

        var trimmed = path.Trim();
        if (trimmed.StartsWith("$.", StringComparison.Ordinal))
        {
            return ("/" + trimmed[2..].Replace('.', '/')).TrimEnd('/');
        }

        if (trimmed.StartsWith('$'))
        {
            trimmed = trimmed.TrimStart('$');
        }
        else
        {
            trimmed = trimmed.TrimStart('#');
        }

        return trimmed.TrimEnd('/');
    }

    private static string FormatPointer(string? rawPath, string fallbackPointer)
    {
        return SchemaIdentifierConfig.TryParsePointerSegments(rawPath, out var segments)
            ? SchemaIdentifierConfig.ToJsonPointer(segments)
            : fallbackPointer;
    }
}
