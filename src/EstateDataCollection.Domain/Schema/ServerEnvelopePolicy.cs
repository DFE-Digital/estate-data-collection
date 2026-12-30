using System.Text.Json.Serialization;
using EstateDataCollection.Common.Results;

namespace EstateDataCollection.Domain.Schema;

/// <summary>
/// Controls how a server-owned field binding behaves when the client already supplied a value.
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter<ServerFieldConflictMode>))]
public enum ServerFieldConflictMode
{
    /// <summary>
    /// Server unconditionally overwrites the target path with the authoritative value
    /// (e.g. timestamps and authenticated actor metadata).
    /// </summary>
    Overwrite = 0,

    /// <summary>
    /// Stamps the authoritative value when omitted; rejects with HTTP 422 if the client supplied a conflicting value
    /// (e.g. session ID, schema/contract ID, or version).
    /// </summary>
    RejectMismatch = 1
}

/// <summary>
/// Well-known server-authoritative source tokens available to <see cref="ServerFieldBinding"/>.
/// Dialects may also supply additional <c>contract.*</c> tokens dynamically.
/// </summary>
public static class ServerBindingTokens
{
    public const string SessionSubmissionId = "session.submissionId";
    public const string SessionCreatedAtUtc = "session.createdAtUtc";
    public const string ClockUtcNow = "clock.utcNow";
    public const string SchemaName = "schema.name";
    public const string SchemaVersion = "schema.version";
    public const string SchemaSemanticVersion = "schema.semanticVersion";
    public const string ActorId = "actor.actorId";
    public const string ActorDisplayName = "actor.displayName";
    public const string ActorPrimaryRole = "actor.primaryRole";
    public const string ActorOrganisation = "actor.organisation";
    public const string ContractId = "contract.contractId";
    public const string ContractVersion = "contract.contractVersion";
    public const string ContractCollectionId = "contract.collectionId";
    public const string ContractEnvelopeSchemaVersion = "contract.envelopeSchemaVersion";
}

/// <summary>
/// Maps a JSON Pointer target path inside a submission payload to a server-authoritative token.
/// </summary>
public sealed record ServerFieldBinding(
    string TargetPointer,
    string SourceToken,
    ServerFieldConflictMode ConflictMode = ServerFieldConflictMode.Overwrite,
    bool FinaliseOnly = false,
    bool RequireAuthenticatedActor = false,
    int? MaxLength = null,
    bool CaseInsensitiveComparison = false)
{
    public ServerFieldBinding Normalise()
    {
        var pointer = TargetPointer?.Trim() ?? string.Empty;
        if (!string.IsNullOrEmpty(pointer) && !pointer.StartsWith('/'))
        {
            pointer = "/" + pointer.Replace('.', '/').TrimStart('/');
        }

        return this with
        {
            TargetPointer = pointer,
            SourceToken = SourceToken?.Trim() ?? string.Empty
        };
    }

    public Result ValidateDefinition(string prefix)
    {
        if (string.IsNullOrWhiteSpace(TargetPointer) || !SchemaIdentifierConfig.TryParsePointerSegments(TargetPointer, out _))
        {
            return Error.Validation(
                ErrorCodes.SchemaVerificationFailed,
                errors: [new ValidationError($"{prefix}.targetPointer", $"ServerFieldBinding targetPointer '{TargetPointer}' is not a valid JSON Pointer.")]);
        }

        if (string.IsNullOrWhiteSpace(SourceToken))
        {
            return Error.Validation(
                ErrorCodes.SchemaVerificationFailed,
                errors: [new ValidationError($"{prefix}.sourceToken", $"ServerFieldBinding for '{TargetPointer}' must specify a sourceToken.")]);
        }

        if (!Enum.IsDefined(ConflictMode))
        {
            return Error.Validation(
                ErrorCodes.SchemaVerificationFailed,
                errors: [new ValidationError($"{prefix}.conflictMode", $"ServerFieldBinding conflictMode '{ConflictMode}' is not supported.")]);
        }

        if (MaxLength.HasValue && MaxLength.Value <= 0)
        {
            return Error.Validation(
                ErrorCodes.SchemaVerificationFailed,
                errors: [new ValidationError($"{prefix}.maxLength", $"ServerFieldBinding maxLength for '{TargetPointer}' must be positive.")]);
        }

        return Result.Success();
    }
}

/// <summary>
/// Declarative server-controlled status field policy (draft vs finalise values and forbidden client-spoofed values).
/// </summary>
public sealed record ServerStatusBinding(
    string TargetPointer,
    string DraftValue,
    string FinaliseValue,
    IReadOnlyList<string>? ForbiddenClientValues = null)
{
    public ServerStatusBinding Normalise()
    {
        var pointer = TargetPointer?.Trim() ?? string.Empty;
        if (!string.IsNullOrEmpty(pointer) && !pointer.StartsWith('/'))
        {
            pointer = "/" + pointer.Replace('.', '/').TrimStart('/');
        }

        var forbidden = ForbiddenClientValues is { Count: > 0 }
            ? ForbiddenClientValues
                .Where(v => !string.IsNullOrWhiteSpace(v))
                .Select(v => v.Trim())
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray()
            : [];

        return new ServerStatusBinding(
            TargetPointer: pointer,
            DraftValue: DraftValue?.Trim() ?? string.Empty,
            FinaliseValue: FinaliseValue?.Trim() ?? string.Empty,
            ForbiddenClientValues: forbidden);
    }

    public Result ValidateDefinition(string prefix)
    {
        if (string.IsNullOrWhiteSpace(TargetPointer) || !SchemaIdentifierConfig.TryParsePointerSegments(TargetPointer, out _))
        {
            return Error.Validation(
                ErrorCodes.SchemaVerificationFailed,
                errors: [new ValidationError($"{prefix}.targetPointer", $"ServerStatusBinding targetPointer '{TargetPointer}' is not a valid JSON Pointer.")]);
        }

        if (string.IsNullOrWhiteSpace(DraftValue) || string.IsNullOrWhiteSpace(FinaliseValue))
        {
            return Error.Validation(
                ErrorCodes.SchemaVerificationFailed,
                errors: [new ValidationError(prefix, "ServerStatusBinding must specify both draftValue and finaliseValue.")]);
        }

        return Result.Success();
    }
}

/// <summary>
/// Declarative, schema-agnostic policy controlling server-authoritative field stamping,
/// anti-spoofing checks, and forbidden client paths on live submissions.
/// </summary>
public sealed record ServerEnvelopePolicy
{
    /// <summary>
    /// When true (default), only top-level properties explicitly declared in the schema's JSON Schema
    /// <c>properties</c> are stamped, preserving compatibility with <c>additionalProperties: false</c>
    /// when future contracts omit server-owned headers.
    /// </summary>
    public bool OnlyStampSchemaDeclaredProperties { get; init; } = true;

    public IReadOnlyList<ServerFieldBinding> FieldBindings { get; init; } = [];

    public ServerStatusBinding? StatusBinding { get; init; }

    /// <summary>
    /// JSON Pointers that clients must never submit (HTTP 422 if non-null) and that are always stripped
    /// before persisting promoted payloads (e.g. <c>/validationResults</c>).
    /// </summary>
    public IReadOnlyList<string> ForbiddenClientPaths { get; init; } = [];

    public ServerEnvelopePolicy Normalise()
    {
        var bindings = (FieldBindings ?? [])
            .Where(b => b is not null)
            .Select(b => b.Normalise())
            .ToArray();

        var forbidden = (ForbiddenClientPaths ?? [])
            .Where(p => !string.IsNullOrWhiteSpace(p))
            .Select(p =>
            {
                var trimmed = p.Trim();
                return trimmed.StartsWith('/') ? trimmed : "/" + trimmed.Replace('.', '/').TrimStart('/');
            })
            .Distinct(StringComparer.Ordinal)
            .ToArray();

        return this with
        {
            FieldBindings = bindings,
            StatusBinding = StatusBinding?.Normalise(),
            ForbiddenClientPaths = forbidden
        };
    }

    public Result ValidateDefinition(string prefix = "validationPolicy.serverEnvelope")
    {
        for (var i = 0; i < (FieldBindings?.Count ?? 0); i++)
        {
            var binding = FieldBindings![i];
            if (binding is null)
            {
                continue;
            }

            var res = binding.ValidateDefinition($"{prefix}.fieldBindings[{i}]");
            if (res.IsFailure)
            {
                return res;
            }
        }

        if (StatusBinding is not null)
        {
            var statusRes = StatusBinding.ValidateDefinition($"{prefix}.statusBinding");
            if (statusRes.IsFailure)
            {
                return statusRes;
            }
        }

        for (var i = 0; i < (ForbiddenClientPaths?.Count ?? 0); i++)
        {
            var path = ForbiddenClientPaths![i];
            if (string.IsNullOrWhiteSpace(path) || !SchemaIdentifierConfig.TryParsePointerSegments(path, out _))
            {
                return Error.Validation(
                    ErrorCodes.SchemaVerificationFailed,
                    errors: [new ValidationError($"{prefix}.forbiddenClientPaths[{i}]", $"ForbiddenClientPath '{path}' is not a valid JSON Pointer.")]);
            }
        }

        return Result.Success();
    }
}
