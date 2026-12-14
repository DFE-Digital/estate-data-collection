using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using EstateDataCollection.Domain.Schema;

namespace EstateDataCollection.Infrastructure.Registry;

public static partial class DraftSchemaBlobPathParser
{
    public const string RegexName = "name";
    public const string RegexVersion = "ver";

    private static readonly string[] IgnoredCompanionSuffixes =
    [
        ".error.json",
        ".valid.json",
        ".invalid.json",
        ".meta.json"
    ];

    private static readonly string[] KnownContractSuffixes =
    [
        ".odcs.yaml",
        ".odcs.yml",
        ".schema.json",
        ".rules.json",
        ".yaml",
        ".yml",
        ".json"
    ];

    public static bool IsIgnoredCompanionBlob(string normalizedPath, string draftErrorBlobSuffix)
    {
        return IgnoredCompanionSuffixes.Any(s => normalizedPath.EndsWith(s, StringComparison.OrdinalIgnoreCase)) ||
               normalizedPath.EndsWith(draftErrorBlobSuffix, StringComparison.OrdinalIgnoreCase);
    }

    public static bool IsRulesBlob(string blobPath, string content)
    {
        if (blobPath.EndsWith(".rules.json", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return content.TrimStart().StartsWith('[');
    }

    public static string NormaliseDraftBlobPath(string blobPath, string draftContainerName)
    {
        var normalized = blobPath.Trim().TrimStart('/');
        var containerPrefix = $"{draftContainerName}/";
        if (normalized.StartsWith(containerPrefix, StringComparison.OrdinalIgnoreCase))
        {
            normalized = normalized[containerPrefix.Length..];
        }

        return normalized;
    }

    public static void TryParseDraftBlobPathConvention(
        string normalizedPath,
        out string? schemaName,
        out int? version,
        out string basePrefix)
    {
        TryParseDraftBlobPathConvention(normalizedPath, out _, out schemaName, out version, out _, out basePrefix);
    }

    public static void TryParseDraftBlobPathConvention(
        string normalizedPath,
        out string group,
        out string? schemaName,
        out int? version,
        out string? pathSemanticVersion,
        out string basePrefix)
    {
        group = ContractGroupNames.Default;
        schemaName = null;
        version = null;
        pathSemanticVersion = null;
        basePrefix = normalizedPath;

        foreach (var suffix in KnownContractSuffixes)
        {
            if (normalizedPath.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
            {
                basePrefix = normalizedPath[..^suffix.Length];
                break;
            }
        }

        var segments = basePrefix.Split('/', StringSplitOptions.RemoveEmptyEntries);

        if (segments.Length >= 3)
        {
            // Group-namespaced 3-segment paths:
            //   {group}/{schemaName}/v{ver}.{ext}
            //   {group}/v{ver}/{schemaName}.{ext}
            //   {group}/{semver}/{schemaName}.{ext}
            //   {group}/{schemaName}/{semver}.{ext}
            group = ContractGroupNames.Normalise(segments[0]);
            var second = segments[1];
            var third = segments[2];

            if (TryParseIntVersionSegment(third, out var trailingVer))
            {
                schemaName = second;
                version = trailingVer;
                return;
            }

            if (TryParseIntVersionSegment(second, out var middleVer))
            {
                version = middleVer;
                schemaName = third;
                return;
            }

            if (SemanticVersionValue.TryParse(second, out var middleSemVer))
            {
                pathSemanticVersion = middleSemVer.ToString();
                schemaName = third;
                return;
            }

            if (SemanticVersionValue.TryParse(third, out var trailingSemVer))
            {
                schemaName = second;
                pathSemanticVersion = trailingSemVer.ToString();
                return;
            }

            schemaName = third;
            return;
        }

        if (segments.Length == 2)
        {
            var first = segments[0];
            var second = segments[1];

            // Legacy Pattern 1: {schemaName}/v{version}.{ext} or {schemaName}/{version}.{ext}
            if (TryParseIntVersionSegment(second, out var legacyVer))
            {
                group = ContractGroupNames.Default;
                schemaName = first;
                version = legacyVer;
                return;
            }

            // Group-namespaced flat versioned: {group}/{schemaName}-v{version}.{ext}
            group = ContractGroupNames.Normalise(first);
            var flatInGroup = FlatVersionRegex().Match(second);
            if (flatInGroup.Success)
            {
                schemaName = flatInGroup.Groups[RegexName].Value;
                if (int.TryParse(flatInGroup.Groups[RegexVersion].Value, out var v) && v > 0)
                {
                    version = v;
                }
                return;
            }

            // Group-namespaced unversioned: {group}/{schemaName}.{ext}
            schemaName = second;
            return;
        }

        if (segments.Length == 1)
        {
            // Legacy Pattern 2: {schemaName}-v{version}.{ext} or {schemaName}_v{version}.{ext}
            var flatVersionMatch = FlatVersionRegex().Match(segments[0]);
            if (flatVersionMatch.Success)
            {
                schemaName = flatVersionMatch.Groups[RegexName].Value;
                if (int.TryParse(flatVersionMatch.Groups[RegexVersion].Value, out var v) && v > 0)
                {
                    version = v;
                }
                return;
            }

            // Legacy unversioned single segment: {schemaName}.{ext}
            schemaName = segments[0];
        }
    }

    public static string SerialiseFixturesArray(IReadOnlyList<string> fixtures)
    {
        var array = new JsonArray();
        foreach (var fixture in fixtures.Where(f => !string.IsNullOrWhiteSpace(f)))
        {
            try
            {
                var parsed = JsonNode.Parse(fixture);
                if (parsed is not null)
                {
                    array.Add(parsed);
                    continue;
                }
            }
            catch
            {
                // Preserve raw string if not valid JSON
            }

            array.Add(JsonValue.Create(fixture));
        }

        return array.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
    }

    private static bool TryParseIntVersionSegment(string segment, out int version)
    {
        version = 0;
        var match = VersionSegmentRegex().Match(segment);
        return match.Success &&
               int.TryParse(match.Groups[RegexVersion].Value, out version) &&
               version > 0;
    }

    [GeneratedRegex($@"^v?(?<{RegexVersion}>\d+)$", RegexOptions.IgnoreCase)]
    private static partial Regex VersionSegmentRegex();

    [GeneratedRegex($@"^(?<{RegexName}>.+?)[-_]v(?<{RegexVersion}>\d+)$", RegexOptions.IgnoreCase)]
    private static partial Regex FlatVersionRegex();
}
