using System.Globalization;
using System.Text;
using EstateDataCollection.Common.Extensions;
using EstateDataCollection.Domain.Schema;

namespace EstateDataCollection.Infrastructure.Persistence;

internal static class SubmissionBlobPathResolver
{
    public static string ResolveDraftPrefix(string draftBlobPrefixFormat, Guid submissionId)
    {
        var prefix = draftBlobPrefixFormat
            .FormatWith(new { submissionId })
            .TrimStart('/');

        return prefix.EndsWith('/') ? prefix : $"{prefix}/";
    }

    public static string ResolveAuditPrefix(string auditBlobPrefixFormat, Guid submissionId)
    {
        var prefix = auditBlobPrefixFormat
            .FormatWith(new { submissionId })
            .TrimStart('/');

        return prefix.EndsWith('/') ? prefix : $"{prefix}/";
    }

    public static string BuildTimestampedDraftBlobName(
        string draftBlobPrefixFormat,
        Guid submissionId,
        DateTimeOffset timestampUtc,
        Guid chunkId)
    {
        var prefix = ResolveDraftPrefix(draftBlobPrefixFormat, submissionId);
        var formattedTs = timestampUtc.ToUniversalTime().ToString("yyyyMMddTHHmmssfffffffZ", CultureInfo.InvariantCulture);
        return $"{prefix}{formattedTs}_{chunkId:N}.json";
    }

    public static string BuildAuditFileName(DateTimeOffset timestampUtc, Guid eventId)
    {
        var formattedTs = timestampUtc.ToUniversalTime().ToString("yyyyMMddTHHmmssfffffffZ", CultureInfo.InvariantCulture);
        return $"{formattedTs}_{eventId:N}.json";
    }

    public static DateTimeOffset? TryReadTimestampFromMetadata(
        IDictionary<string, string>? metadata,
        string key)
    {
        if (metadata is null || !metadata.TryGetValue(key, out var raw) || string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        return DateTimeOffset.TryParse(raw, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var parsed)
            ? parsed
            : null;
    }

    public static string ResolveProcessedBlobName(
        string processedBlobNameFormat,
        string? identifierType,
        string? identifierValue,
        string schemaName,
        int schemaVersion,
        Guid submissionId,
        string defaultIdentifierType = SchemaIdentifierConfig.NoneType)
    {
        var safeSchemaName = SanitiseBlobPathSegment(schemaName);
        var format = processedBlobNameFormat;
        var effectiveValue = string.IsNullOrWhiteSpace(identifierValue) ? null : identifierValue.Trim();

        if (effectiveValue is null)
        {
            format = format
                .Replace("{identifierType}={establishmentIdentifier}/", string.Empty, StringComparison.OrdinalIgnoreCase)
                .Replace("/{identifierType}={establishmentIdentifier}", string.Empty, StringComparison.OrdinalIgnoreCase)
                .Replace("{identifierType}={identifierValue}/", string.Empty, StringComparison.OrdinalIgnoreCase)
                .Replace("/{identifierType}={identifierValue}", string.Empty, StringComparison.OrdinalIgnoreCase)
                .Replace("urn={establishmentIdentifier}/", string.Empty, StringComparison.OrdinalIgnoreCase)
                .Replace("/urn={establishmentIdentifier}", string.Empty, StringComparison.OrdinalIgnoreCase)
                .Replace("urn={identifierValue}/", string.Empty, StringComparison.OrdinalIgnoreCase)
                .Replace("/urn={identifierValue}", string.Empty, StringComparison.OrdinalIgnoreCase)
                .Replace("urn={urn}/", string.Empty, StringComparison.OrdinalIgnoreCase)
                .Replace("/urn={urn}", string.Empty, StringComparison.OrdinalIgnoreCase)
                .TrimStart('/');

            return format.FormatWith(new
            {
                identifierType = string.Empty,
                establishmentIdentifier = string.Empty,
                identifierValue = string.Empty,
                urn = string.Empty,
                identifier = string.Empty,
                schemaName = safeSchemaName,
                schemaVersion,
                submissionId
            });
        }

        var safeValue = SanitiseBlobPathSegment(effectiveValue);
        var fallbackType = !string.IsNullOrWhiteSpace(defaultIdentifierType)
            ? defaultIdentifierType.Trim()
            : SchemaIdentifierConfig.NoneType;
        var effectiveType = string.IsNullOrWhiteSpace(identifierType)
            ? fallbackType
            : identifierType.Trim();

        var safeType = SanitiseBlobPathSegment(effectiveType.ToLowerInvariant());

        if (!format.Contains("{identifierType}", StringComparison.OrdinalIgnoreCase))
        {
            format = format
                .Replace("urn={establishmentIdentifier}", $"{safeType}={safeValue}", StringComparison.OrdinalIgnoreCase)
                .Replace("urn={identifierValue}", $"{safeType}={safeValue}", StringComparison.OrdinalIgnoreCase)
                .Replace("urn={urn}", $"{safeType}={safeValue}", StringComparison.OrdinalIgnoreCase);
        }

        return format.FormatWith(new
        {
            identifierType = safeType,
            establishmentIdentifier = safeValue,
            identifierValue = safeValue,
            urn = safeValue,
            identifier = safeValue,
            schemaName = safeSchemaName,
            schemaVersion,
            submissionId
        });
    }

    public static string ResolveProcessedBundlePrefix(
        string processedBlobNameFormat,
        string? identifierType,
        string? identifierValue,
        string schemaName,
        int schemaVersion,
        Guid submissionId,
        string defaultIdentifierType = SchemaIdentifierConfig.NoneType)
    {
        var resolvedBlobName = ResolveProcessedBlobName(
            processedBlobNameFormat,
            identifierType,
            identifierValue,
            schemaName,
            schemaVersion,
            submissionId,
            defaultIdentifierType);

        return ResolveProcessedBundlePrefixFromBlobName(resolvedBlobName, submissionId);
    }

    public static string ResolveProcessedBundlePayloadBlobName(
        string processedBlobNameFormat,
        string? identifierType,
        string? identifierValue,
        string schemaName,
        int schemaVersion,
        Guid submissionId,
        string defaultIdentifierType = SchemaIdentifierConfig.NoneType)
    {
        var resolvedBlobName = ResolveProcessedBlobName(
            processedBlobNameFormat,
            identifierType,
            identifierValue,
            schemaName,
            schemaVersion,
            submissionId,
            defaultIdentifierType);

        var bundlePrefix = ResolveProcessedBundlePrefixFromBlobName(resolvedBlobName, submissionId);

        // Keep the canonical payload inside the self-contained {submissionId}/ bundle folder even when
        // a legacy flat format (e.g. ".../{submissionId}.json") is still configured in an environment.
        return resolvedBlobName.StartsWith(bundlePrefix, StringComparison.OrdinalIgnoreCase)
            ? resolvedBlobName
            : BuildProcessedPayloadBlobName(bundlePrefix);
    }

    private static string ResolveProcessedBundlePrefixFromBlobName(string resolvedBlobName, Guid submissionId)
    {
        var lastSlash = resolvedBlobName.LastIndexOf('/');
        var directory = lastSlash >= 0 ? resolvedBlobName[..(lastSlash + 1)] : string.Empty;

        var submissionSegment = $"{submissionId}/";
        if (directory.EndsWith(submissionSegment, StringComparison.OrdinalIgnoreCase) ||
            directory.Contains($"/{submissionSegment}", StringComparison.OrdinalIgnoreCase))
        {
            return directory;
        }

        return $"{directory}{submissionSegment}";
    }

    public static string BuildProcessedPayloadBlobName(string bundlePrefix)
    {
        var normalised = NormalisePrefix(bundlePrefix);
        return $"{normalised}payload.json";
    }

    public static string BuildProcessedSessionBlobName(string bundlePrefix)
    {
        var normalised = NormalisePrefix(bundlePrefix);
        return $"{normalised}session.json";
    }

    public static string BuildProcessedAuditBlobName(string bundlePrefix, string auditFileName)
    {
        var normalised = NormalisePrefix(bundlePrefix);
        return $"{normalised}audit/{auditFileName.TrimStart('/')}";
    }

    public static string ResolveSubmissionFileMetaPrefix(Guid submissionId)
    {
        return $"{submissionId}/files/meta/";
    }

    public static string BuildSubmissionFileMetaBlobName(Guid submissionId, Guid fileId)
    {
        return $"{submissionId}/files/meta/{fileId}.json";
    }

    public static string BuildSubmissionFileContentBlobName(Guid submissionId, Guid fileId)
    {
        return $"{submissionId}/files/content/{fileId}";
    }

    public static string BuildLandingBlobName(Guid submissionId, Guid fileId)
    {
        return $"{submissionId}/{fileId}";
    }

    public static string BuildQuarantineBlobName(string orgKey, Guid submissionId, Guid fileId)
    {
        var safeOrgKey = SanitiseOrganisationKeySegment(orgKey);
        return $"{safeOrgKey}/{submissionId}/{fileId}";
    }

    public static string BuildProcessedFileBlobName(string bundlePrefix, Guid fileId, string sanitisedFileName)
    {
        var normalised = NormalisePrefix(bundlePrefix);
        var safeName = SanitiseBlobPathSegment(sanitisedFileName);
        return $"{normalised}files/{fileId}_{safeName}";
    }

    public static string BuildProcessedManifestBlobName(string bundlePrefix)
    {
        var normalised = NormalisePrefix(bundlePrefix);
        return $"{normalised}manifest.json";
    }

    public static string ResolveOrganisationEnvelopesPrefix()
    {
        return "envelopes/";
    }

    public static string BuildOrganisationEnvelopeBlobName(string orgKey)
    {
        var safeOrgKey = SanitiseOrganisationKeySegment(orgKey);
        return $"envelopes/{safeOrgKey}.json";
    }

    public static string ResolveAllOrganisationSecurityFlagsPrefix()
    {
        return "security-flags/";
    }

    public static string ResolveOrganisationSecurityFlagsPrefix(string orgKey)
    {
        var safeOrgKey = SanitiseOrganisationKeySegment(orgKey);
        return $"security-flags/{safeOrgKey}/";
    }

    public static string BuildOrganisationSecurityFlagBlobName(string orgKey, DateTimeOffset timestampUtc, Guid eventId)
    {
        var prefix = ResolveOrganisationSecurityFlagsPrefix(orgKey);
        var fileName = BuildAuditFileName(timestampUtc, eventId);
        return $"{prefix}{fileName}";
    }

    public static string BuildOrganisationSecurityFlagSummaryBlobName(string orgKey)
    {
        var prefix = ResolveOrganisationSecurityFlagsPrefix(orgKey);
        return $"{prefix}summary.json";
    }

    public static string ResolveWorkflowBookmarkPrefix(string? pipelineName)
    {
        if (string.IsNullOrWhiteSpace(pipelineName))
        {
            return string.Empty;
        }

        return $"{SanitiseBlobPathSegment(pipelineName)}/";
    }

    public static string BuildWorkflowBookmarkBlobName(string pipelineName, string correlationKey)
    {
        var safePipeline = SanitiseBlobPathSegment(pipelineName);
        var safeCorrelation = SanitiseBlobPathSegment(correlationKey);
        return $"{safePipeline}/{safeCorrelation}.json";
    }

    public static string SanitiseOrganisationKeySegment(string? orgKey)
    {
        if (string.IsNullOrWhiteSpace(orgKey))
        {
            return "anonymous";
        }

        var sb = new StringBuilder(orgKey.Length);
        foreach (var ch in orgKey.Trim())
        {
            if (char.IsAsciiLetterOrDigit(ch) || ch is '-' or '_')
            {
                sb.Append(char.ToLowerInvariant(ch));
            }
            else if (ch is ':' or '.' or ' ' or '/' or '\\')
            {
                sb.Append('-');
            }
        }

        var cleaned = sb.ToString().Trim('-');
        return string.IsNullOrWhiteSpace(cleaned)
            ? "anonymous"
            : cleaned[..Math.Min(cleaned.Length, 128)];
    }

    public static string SanitiseBlobPathSegment(string value)
    {
        var sanitised = value.Trim()
            .Replace('/', '-')
            .Replace('\\', '-')
            .Replace('%', '_')
            .Replace("..", "_", StringComparison.Ordinal);

        return sanitised is "." or "" ? "_" : sanitised;
    }

    private static string NormalisePrefix(string prefix)
    {
        var trimmed = prefix.Trim().TrimStart('/');
        return trimmed.EndsWith('/') ? trimmed : $"{trimmed}/";
    }
}
