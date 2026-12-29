using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using EstateDataCollection.Application.Abstraction;
using EstateDataCollection.Application.Models.Schemas;
using EstateDataCollection.Common.Results;
using EstateDataCollection.Domain.Schema;
using EstateDataCollection.Domain.Submission;

namespace EstateDataCollection.Application.Validation.Submissions;

/// <summary>
/// Generic, schema-agnostic server-authoritative payload normaliser driven purely by
/// <see cref="ServerEnvelopePolicy"/> (field bindings, conflict modes, status transitions, and forbidden paths).
/// Supports any flat or nested JSON Schema / ODCS contract without hard-coding field names.
/// </summary>
public static class ServerEnvelopeNormaliser
{
    public static Result<string> Normalise(
        string rawPayloadJson,
        ServerEnvelopePolicy? policy,
        SubmissionSession session,
        ResolvedSchema schema,
        IActorContext? actorContext,
        bool isFinalise,
        IReadOnlyDictionary<string, string?>? extraTokens = null,
        DateTimeOffset? utcNow = null)
    {
        if (policy is null || string.IsNullOrWhiteSpace(rawPayloadJson))
        {
            return rawPayloadJson;
        }

        JsonObject rootObj;
        try
        {
            if (JsonNode.Parse(rawPayloadJson) is not JsonObject parsed)
            {
                return rawPayloadJson;
            }

            rootObj = parsed;
        }
        catch (JsonException)
        {
            // Allow downstream JSON Schema validation to report malformed JSON cleanly.
            return rawPayloadJson;
        }

        var declaredTopLevel = policy.OnlyStampSchemaDeclaredProperties
            ? ExtractDeclaredTopLevelProperties(schema)
            : null;

        var now = (utcNow ?? DateTimeOffset.UtcNow).ToUniversalTime();
        var tokens = BuildTokenMap(session, schema, actorContext, now, extraTokens);
        var errors = new List<ValidationError>();

        // 1. Forbidden client-supplied paths (HTTP 422 if client provided non-null value)
        foreach (var forbiddenPath in policy.ForbiddenClientPaths)
        {
            if (!SchemaIdentifierConfig.TryParsePointerSegments(forbiddenPath, out var segments))
            {
                continue;
            }

            if (TryGetNodeAtPath(rootObj, segments, out var existing) && existing is not null)
            {
                errors.Add(new ValidationError(
                    forbiddenPath,
                    $"Client-supplied '{forbiddenPath}' is not permitted; this path is owned by the platform."));
            }
        }

        // 2. Declarative field bindings
        var pendingWrites = new List<(IReadOnlyList<string> Segments, string? Value, bool RemoveIfNull)>();

        foreach (var binding in policy.FieldBindings)
        {
            if (!SchemaIdentifierConfig.TryParsePointerSegments(binding.TargetPointer, out var segments))
            {
                continue;
            }

            if (declaredTopLevel is not null && !declaredTopLevel.Contains(segments[0]))
            {
                continue;
            }

            if (binding.RequireAuthenticatedActor && actorContext is not { IsAuthenticated: true })
            {
                continue;
            }

            if (binding.FinaliseOnly && !isFinalise)
            {
                pendingWrites.Add((segments, null, RemoveIfNull: true));
                continue;
            }

            if (!tokens.TryGetValue(binding.SourceToken, out var resolvedValue) ||
                string.IsNullOrWhiteSpace(resolvedValue))
            {
                continue;
            }

            if (binding.MaxLength.HasValue && resolvedValue.Length > binding.MaxLength.Value)
            {
                resolvedValue = resolvedValue[..binding.MaxLength.Value];
            }

            if (binding.ConflictMode == ServerFieldConflictMode.RejectMismatch &&
                TryReadStringAtPath(rootObj, segments, out var clientValue))
            {
                var comparison = binding.CaseInsensitiveComparison
                    ? StringComparison.OrdinalIgnoreCase
                    : StringComparison.Ordinal;
                if (!string.Equals(clientValue, resolvedValue, comparison))
                {
                    errors.Add(new ValidationError(
                        binding.TargetPointer,
                        $"Payload value '{clientValue}' at '{binding.TargetPointer}' does not match authoritative value '{resolvedValue}'."));
                    continue;
                }
            }

            pendingWrites.Add((segments, resolvedValue, RemoveIfNull: false));
        }

        // 3. Status transition & anti-spoofing binding
        if (policy.StatusBinding is { } statusBinding &&
            SchemaIdentifierConfig.TryParsePointerSegments(statusBinding.TargetPointer, out var statusSegments) &&
            (declaredTopLevel is null || declaredTopLevel.Contains(statusSegments[0])))
        {
            if (TryReadStringAtPath(rootObj, statusSegments, out var clientStatus) &&
                statusBinding.ForbiddenClientValues is { Count: > 0 } forbidden &&
                forbidden.Any(f => string.Equals(f, clientStatus, StringComparison.OrdinalIgnoreCase)))
            {
                errors.Add(new ValidationError(
                    statusBinding.TargetPointer,
                    $"Client cannot assert platform-controlled status '{clientStatus}' at '{statusBinding.TargetPointer}'."));
            }
            else
            {
                var targetStatus = isFinalise ? statusBinding.FinaliseValue : statusBinding.DraftValue;
                pendingWrites.Add((statusSegments, targetStatus, RemoveIfNull: false));
            }
        }

        if (errors.Count > 0)
        {
            return Error.Validation(ErrorCodes.SchemaContractViolation, errors: errors);
        }

        // Apply all authoritative stamps and strip forbidden paths
        foreach (var (segments, value, removeIfNull) in pendingWrites)
        {
            if (value is null)
            {
                if (removeIfNull)
                {
                    RemoveAtPath(rootObj, segments);
                }

                continue;
            }

            SetStringAtPath(rootObj, segments, value);
        }

        foreach (var forbiddenPath in policy.ForbiddenClientPaths)
        {
            if (SchemaIdentifierConfig.TryParsePointerSegments(forbiddenPath, out var segments))
            {
                RemoveAtPath(rootObj, segments);
            }
        }

        return rootObj.ToJsonString();
    }

    private static Dictionary<string, string?> BuildTokenMap(
        SubmissionSession session,
        ResolvedSchema schema,
        IActorContext? actorContext,
        DateTimeOffset utcNow,
        IReadOnlyDictionary<string, string?>? extraTokens)
    {
        var map = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase)
        {
            [ServerBindingTokens.SessionSubmissionId] = session.SubmissionId.ToString("D"),
            [ServerBindingTokens.SessionCreatedAtUtc] = session.CreatedAtUtc.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture),
            [ServerBindingTokens.ClockUtcNow] = utcNow.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture),
            [ServerBindingTokens.SchemaName] = schema.Metadata.Name,
            [ServerBindingTokens.SchemaVersion] = schema.Metadata.Version.ToString(CultureInfo.InvariantCulture),
            [ServerBindingTokens.SchemaSemanticVersion] = schema.Metadata.SemanticVersion
        };

        if (actorContext is { IsAuthenticated: true })
        {
            map[ServerBindingTokens.ActorId] = actorContext.ActorId ?? actorContext.AuditActorDisplay ?? "authenticated";
            map[ServerBindingTokens.ActorDisplayName] = actorContext.ActorName ?? actorContext.AuditActorDisplay;
            map[ServerBindingTokens.ActorPrimaryRole] = actorContext.Roles is { Count: > 0 } ? actorContext.Roles[0] : null;
            map[ServerBindingTokens.ActorOrganisation] = actorContext.OrganisationKey ?? actorContext.ActorName;
        }

        if (extraTokens is not null)
        {
            foreach (var (k, v) in extraTokens)
            {
                if (!string.IsNullOrWhiteSpace(k))
                {
                    map[k] = v;
                }
            }
        }

        return map;
    }

    private static IReadOnlySet<string>? ExtractDeclaredTopLevelProperties(ResolvedSchema schema)
    {
        if (string.IsNullOrWhiteSpace(schema.Metadata.RawJsonSchema))
        {
            return null;
        }

        try
        {
            if (JsonNode.Parse(schema.Metadata.RawJsonSchema) is not JsonObject rootSchema)
            {
                return null;
            }

            var props = new HashSet<string>(StringComparer.Ordinal);
            CollectDeclaredProperties(rootSchema, props);
            return props.Count > 0 ? props : null;
        }
        catch
        {
            return null;
        }
    }

    private static void CollectDeclaredProperties(JsonObject schemaObj, HashSet<string> target)
    {
        if (schemaObj["properties"] is JsonObject propsObj)
        {
            foreach (var (key, _) in propsObj)
            {
                target.Add(key);
            }
        }

        if (schemaObj["allOf"] is JsonArray allOf)
        {
            foreach (var branch in allOf.OfType<JsonObject>())
            {
                CollectDeclaredProperties(branch, target);
            }
        }
    }

    private static bool TryGetNodeAtPath(JsonObject root, IReadOnlyList<string> segments, out JsonNode? node)
    {
        JsonNode? current = root;
        foreach (var seg in segments)
        {
            if (current is JsonObject obj && obj.TryGetPropertyValue(seg, out var next))
            {
                current = next;
            }
            else
            {
                node = null;
                return false;
            }
        }

        node = current;
        return true;
    }

    private static bool TryReadStringAtPath(JsonObject root, IReadOnlyList<string> segments, out string value)
    {
        value = string.Empty;
        if (!TryGetNodeAtPath(root, segments, out var node) ||
            node is not JsonValue jv ||
            !jv.TryGetValue<string>(out var s) ||
            string.IsNullOrWhiteSpace(s))
        {
            return false;
        }

        value = s.Trim();
        return true;
    }

    private static void SetStringAtPath(JsonObject root, IReadOnlyList<string> segments, string value)
    {
        var current = root;
        for (var i = 0; i < segments.Count - 1; i++)
        {
            var seg = segments[i];
            if (!current.TryGetPropertyValue(seg, out var existing) || existing is not JsonObject childObj)
            {
                childObj = new JsonObject();
                current[seg] = childObj;
            }

            current = childObj;
        }

        current[segments[^1]] = value;
    }

    private static void RemoveAtPath(JsonObject root, IReadOnlyList<string> segments)
    {
        var current = root;
        for (var i = 0; i < segments.Count - 1; i++)
        {
            if (!current.TryGetPropertyValue(segments[i], out var next) || next is not JsonObject childObj)
            {
                return;
            }

            current = childObj;
        }

        current.Remove(segments[^1]);
    }
}
