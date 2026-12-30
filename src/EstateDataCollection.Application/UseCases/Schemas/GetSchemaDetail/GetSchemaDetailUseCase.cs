using EstateDataCollection.Application.Abstraction;
using EstateDataCollection.Application.Abstraction.Schemas;
using EstateDataCollection.Application.Abstraction.Validation;
using EstateDataCollection.Application.Models.Schemas;
using EstateDataCollection.Application.Validation;
using EstateDataCollection.Application.Validation.Schemas;
using EstateDataCollection.Common;
using EstateDataCollection.Common.Results;

namespace EstateDataCollection.Application.UseCases.Schemas.GetSchemaDetail;

public sealed class GetSchemaDetailUseCase(
    ISchemaRegistry schemaRegistry,
    GetSchemaDetailUseCaseInstrumentation instrumentation,
    IPayloadValidationService validationService,
    IActorContext? actorContext = null
) : IUseCase<SchemaVersionDetail, GetSchemaDetailRequest>
{
    public async Task<Result<SchemaVersionDetail>> ExecuteAsync(
        GetSchemaDetailRequest request,
        CancellationToken cancellationToken = default)
    {
        instrumentation.FetchingSchemaDetail(
            request.SchemaName,
            request.Version,
            request.IncludeUnscheduled,
            request.IncludeUpcoming,
            request.IncludeRetired);

        var resolvedResult = await schemaRegistry.GetExplicitSchemaAsync(
            request.SchemaName,
            request.Version,
            cancellationToken);

        if (resolvedResult.IsFailure)
        {
            return resolvedResult.Error;
        }

        var now = DateTimeOffset.UtcNow;
        var metadata = resolvedResult.Value.Metadata;
        if (!metadata.IsVisibleForDiscovery(
                now,
                includeUnscheduled: request.IncludeUnscheduled,
                includeUpcoming: request.IncludeUpcoming,
                includeRetired: request.IncludeRetired))
        {
            return Error.NotFound(ErrorCodes.SchemaNotFound, new { request.SchemaName, request.Version });
        }

        if (actorContext?.ActorEnvelope is { } envelope)
        {
            if (!envelope.IsContractGroupAllowed(metadata.Group))
            {
                return Error.Forbidden(ErrorCodes.OrganisationContractGroupNotAllowed, new { ContractGroup = metadata.Group });
            }

            if (!envelope.IsSchemaAllowed(metadata.Name))
            {
                return Error.Forbidden(ErrorCodes.OrganisationSchemaNotAllowed, new { SchemaName = metadata.Name });
            }
        }

        var fields = !string.IsNullOrWhiteSpace(metadata.RawJsonSchema)
            ? JsonSchemaFieldExtractor.ExtractFields(metadata.RawJsonSchema)
            : [];
        
        var rules = (resolvedResult.Value.Rules ?? [])
            .Select(r => new SchemaQualityRuleSummary(
                Id: r.Id,
                Dimension: r.Type,
                Severity: r.Severity.ToNode(),
                TargetPath: r.Path,
                Engine: r.ResolveEngine(),
                ErrorMessage: r.EffectiveMessage,
                Description: r.Description))
            .ToList();

        return new SchemaVersionDetail(
            SchemaName: metadata.Name,
            Version: metadata.Version,
            State: metadata.GetEffectiveStateAt(now).ToNode(),
            EffectiveFromUtc: metadata.EffectiveFromUtc,
            EffectiveToUtc: metadata.EffectiveToUtc,
            IsActiveNow: metadata.IsActiveAt(now),
            CanAcceptTraffic: metadata.CanAcceptTrafficAt(now),
            Sha256Hash: metadata.Sha256Hash,
            CreatedAtUtc: metadata.CreatedAtUtc,
            Fields: fields,
            QualityRules: rules,
            RawJsonSchema: request.IncludeRawJsonSchema ? metadata.RawJsonSchema : null,
            IdentifierConfig: metadata.IdentifierConfig,
            ValidFixtures: resolvedResult.Value.ValidFixtures ?? [],
            InvalidFixtures: resolvedResult.Value.InvalidFixtures ?? [],
            LastTestRunAtUtc: metadata.LastTestRunAtUtc,
            LastTestRunAppVersion: metadata.LastTestRunAppVersion,
            LastTestRunPassed: metadata.LastTestRunPassed,
            LastTestRunErrors: metadata.LastTestRunErrors ?? [],
            LastTestRunInvalidFixtures: metadata.LastTestRunInvalidFixtures ?? [],
            LastTestRunWarnings: metadata.LastTestRunWarnings ?? [],
            LastTestRunEngineTraces: ValidationEngineTraceMapper.ToApplicationTraces(metadata.LastTestRunEngineTraces),
            RegisteredEngines: validationService.GetRegisteredEngines(),
            ValidationPolicy: metadata.ValidationPolicy,
            HasErrorReport: metadata.HasErrorReport,
            ErrorSummary: metadata.ErrorSummary,
            ErrorReport: resolvedResult.Value.ErrorReport,
            SignedOffBy: metadata.SignedOffBy,
            SignedOffAtUtc: metadata.SignedOffAtUtc,
            DeletedAtUtc: metadata.DeletedAtUtc,
            Group: metadata.Group,
            SemanticVersion: metadata.SemanticVersion,
            FilePolicy: metadata.FilePolicy);
    }
}
