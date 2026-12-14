using System.Globalization;
using System.Text.RegularExpressions;

namespace EstateDataCollection.Domain.Schema;

/// <summary>
/// Immutable Semantic Version 2.0 value object (Major.Minor.Patch with optional pre-release identifier).
/// </summary>
public readonly partial record struct SemanticVersionValue(
    int Major,
    int Minor,
    int Patch,
    string? PreRelease = null) : IComparable<SemanticVersionValue>
{
    [GeneratedRegex(
        @"^[vV]?(?<major>0|[1-9]\d*)\.(?<minor>0|[1-9]\d*)\.(?<patch>0|[1-9]\d*)(?:-(?<prerelease>[0-9A-Za-z-]+(?:\.[0-9A-Za-z-]+)*))?(?:\+[0-9A-Za-z-]+(?:\.[0-9A-Za-z-]+)*)?$",
        RegexOptions.CultureInvariant)]
    private static partial Regex SemVerRegex();

    public static bool TryParse(string? raw, out SemanticVersionValue result)
    {
        result = default;
        if (string.IsNullOrWhiteSpace(raw))
        {
            return false;
        }

        var match = SemVerRegex().Match(raw.Trim());
        if (!match.Success)
        {
            return false;
        }

        if (!int.TryParse(match.Groups["major"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var major) ||
            !int.TryParse(match.Groups["minor"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var minor) ||
            !int.TryParse(match.Groups["patch"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var patch))
        {
            return false;
        }

        var preReleaseGroup = match.Groups["prerelease"];
        var preRelease = preReleaseGroup.Success && !string.IsNullOrWhiteSpace(preReleaseGroup.Value)
            ? preReleaseGroup.Value
            : null;

        if (preRelease is not null)
        {
            foreach (var identifier in preRelease.Split('.'))
            {
                // SemVer 2.0 §9: numeric pre-release identifiers MUST NOT include leading zeroes.
                if (identifier.Length > 1 && identifier[0] == '0' && IsAllAsciiDigits(identifier))
                {
                    return false;
                }
            }
        }

        result = new SemanticVersionValue(major, minor, patch, preRelease);
        return true;
    }

    public static SemanticVersionValue Parse(string raw)
    {
        if (!TryParse(raw, out var value))
        {
            throw new FormatException($"'{raw}' is not a valid Semantic Version (expected Major.Minor.Patch).");
        }

        return value;
    }

    public int CompareTo(SemanticVersionValue other)
    {
        var cmp = Major.CompareTo(other.Major);
        if (cmp != 0)
        {
            return cmp;
        }

        cmp = Minor.CompareTo(other.Minor);
        if (cmp != 0)
        {
            return cmp;
        }

        cmp = Patch.CompareTo(other.Patch);
        if (cmp != 0)
        {
            return cmp;
        }

        // Per SemVer 2.0 §11: a normal version has higher precedence than a pre-release version.
        if (PreRelease is null && other.PreRelease is null)
        {
            return 0;
        }

        if (PreRelease is null)
        {
            return 1;
        }

        if (other.PreRelease is null)
        {
            return -1;
        }

        return ComparePreRelease(PreRelease, other.PreRelease);
    }

    /// <summary>
    /// Classifies this version's SemVer bump relative to an existing baseline version.
    /// </summary>
    public SemVerBumpKind ClassifyBumpFrom(SemanticVersionValue? baseline)
    {
        if (baseline is null)
        {
            return SemVerBumpKind.Initial;
        }

        if (CompareTo(baseline.Value) <= 0)
        {
            return SemVerBumpKind.SameOrLower;
        }

        if (Major > baseline.Value.Major)
        {
            return SemVerBumpKind.Major;
        }

        if (Minor > baseline.Value.Minor)
        {
            return SemVerBumpKind.Minor;
        }

        // Pre-release to stable release promotion on the same Major.Minor.Patch:
        // e.g. 2.0.0-rc.1 -> 2.0.0 is Major, 1.2.0-rc.1 -> 1.2.0 is Minor, 1.2.3-rc.1 -> 1.2.3 is Patch.
        if (Patch == baseline.Value.Patch &&
            !string.IsNullOrEmpty(baseline.Value.PreRelease) &&
            string.IsNullOrEmpty(PreRelease))
        {
            if (Minor == 0 && Patch == 0)
            {
                return SemVerBumpKind.Major;
            }

            if (Patch == 0)
            {
                return SemVerBumpKind.Minor;
            }
        }

        return SemVerBumpKind.Patch;
    }

    /// <summary>
    /// Returns a new version with the patch component incremented by 1 (clearing any pre-release suffix).
    /// </summary>
    public SemanticVersionValue IncrementPatch() => new(Major, Minor, Patch + 1);

    /// <summary>
    /// Builds the version-pinning pattern recorded on a submission session for the configured strategy.
    /// </summary>
    public string BuildPinPattern(InFlightPinningStrategy strategy) => strategy switch
    {
        InFlightPinningStrategy.FloatPatch => $"{Major}.{Minor}.*",
        InFlightPinningStrategy.FloatMinor => $"{Major}.*",
        InFlightPinningStrategy.FloatLatestActive => "*",
        _ => ToString()
    };

    /// <summary>
    /// Evaluates whether this semantic version satisfies a session pin pattern (exact, Major.Minor.*, Major.*, or *).
    /// </summary>
    public bool MatchesPinPattern(string? pattern)
    {
        if (string.IsNullOrWhiteSpace(pattern))
        {
            return false;
        }

        var trimmed = pattern.Trim();
        if (trimmed == "*")
        {
            return string.IsNullOrEmpty(PreRelease);
        }

        if (trimmed.EndsWith(".*", StringComparison.Ordinal))
        {
            if (!string.IsNullOrEmpty(PreRelease))
            {
                return false;
            }

            var prefix = trimmed[..^2];
            var parts = prefix.Split('.', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 1 &&
                int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var pinnedMajor))
            {
                return Major == pinnedMajor;
            }

            if (parts.Length == 2 &&
                int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var pinnedMaj) &&
                int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var pinnedMin))
            {
                return Major == pinnedMaj && Minor == pinnedMin;
            }

            return false;
        }

        return TryParse(trimmed, out var exact) && CompareTo(exact) == 0;
    }

    public override string ToString()
    {
        return PreRelease is null
            ? $"{Major}.{Minor}.{Patch}"
            : $"{Major}.{Minor}.{Patch}-{PreRelease}";
    }

    private static int ComparePreRelease(string left, string right)
    {
        var leftParts = left.Split('.');
        var rightParts = right.Split('.');
        var count = Math.Min(leftParts.Length, rightParts.Length);

        for (var i = 0; i < count; i++)
        {
            var l = leftParts[i];
            var r = rightParts[i];
            if (string.Equals(l, r, StringComparison.Ordinal))
            {
                continue;
            }

            var lIsNum = IsAllAsciiDigits(l);
            var rIsNum = IsAllAsciiDigits(r);

            if (lIsNum && rIsNum)
            {
                var lTrimmed = l.TrimStart('0');
                var rTrimmed = r.TrimStart('0');
                var lengthCmp = lTrimmed.Length.CompareTo(rTrimmed.Length);
                return lengthCmp != 0 ? lengthCmp : string.CompareOrdinal(lTrimmed, rTrimmed);
            }

            if (lIsNum != rIsNum)
            {
                // Numeric identifiers always have lower precedence than non-numeric identifiers.
                return lIsNum ? -1 : 1;
            }

            return string.CompareOrdinal(l, r);
        }

        return leftParts.Length.CompareTo(rightParts.Length);
    }

    private static bool IsAllAsciiDigits(string value)
    {
        if (value.Length == 0)
        {
            return false;
        }

        foreach (var ch in value)
        {
            if (ch is < '0' or > '9')
            {
                return false;
            }
        }

        return true;
    }
}
