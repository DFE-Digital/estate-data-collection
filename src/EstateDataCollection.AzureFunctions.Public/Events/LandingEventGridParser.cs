using System.Text.Json;
using Azure.Messaging.EventGrid;
using EstateDataCollection.Domain.Files;

namespace EstateDataCollection.AzureFunctions.Public.Events;

public sealed record ParsedLandingBlobTarget(
    Guid SubmissionId,
    Guid FileId,
    string LandingBlobName);

public sealed record ParsedDefenderScanEvent(
    Guid SubmissionId,
    Guid FileId,
    string LandingBlobName,
    FileScanVerdict Verdict,
    string? ScannedETag,
    string? DefenderCorrelationId,
    IReadOnlyList<string>? MalwareNames,
    string? RawScanResultType,
    string? FailureDetail);

/// <summary>
/// Strict parser and fail-closed validator for Landing Storage Event Grid events
/// (<c>Microsoft.Storage.BlobCreated</c> and <c>Microsoft.Security.MalwareScanningResult</c>).
/// </summary>
public static class LandingEventGridParser
{
    public const string BlobCreatedEventType = "Microsoft.Storage.BlobCreated";
    public const string DefenderScanResultEventType = "Microsoft.Security.MalwareScanningResult";

    public static bool IsTopicAllowed(string? eventTopic, string? expectedTopic)
    {
        if (string.IsNullOrWhiteSpace(expectedTopic))
        {
            return true;
        }

        return string.Equals(eventTopic?.Trim(), expectedTopic.Trim(), StringComparison.OrdinalIgnoreCase);
    }

    public static bool TryParseBlobCreatedTarget(
        EventGridEvent gridEvent,
        string expectedLandingContainer,
        out ParsedLandingBlobTarget? target,
        string? expectedBlobHost = null)
    {
        target = null;
        if (gridEvent is null)
        {
            return false;
        }

        if (!string.IsNullOrWhiteSpace(gridEvent.EventType) &&
            !string.Equals(gridEvent.EventType.Trim(), BlobCreatedEventType, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (TryExtractFromSubject(gridEvent.Subject, expectedLandingContainer, out target))
        {
            return true;
        }

        if (gridEvent.Data is not null)
        {
            try
            {
                using var doc = JsonDocument.Parse(gridEvent.Data.ToMemory());
                if (doc.RootElement.TryGetProperty("url", out var urlEl) &&
                    urlEl.ValueKind == JsonValueKind.String &&
                    TryExtractFromBlobUri(urlEl.GetString(), expectedLandingContainer, out target, expectedBlobHost))
                {
                    return true;
                }
            }
            catch
            {
                return false;
            }
        }

        return false;
    }

    public static bool TryParseDefenderVerdict(
        EventGridEvent gridEvent,
        string expectedLandingContainer,
        out ParsedDefenderScanEvent? parsed,
        string? expectedBlobHost = null)
    {
        parsed = null;
        if (gridEvent?.Data is null)
        {
            return false;
        }

        if (!string.IsNullOrWhiteSpace(gridEvent.EventType) &&
            !string.Equals(gridEvent.EventType.Trim(), DefenderScanResultEventType, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        try
        {
            using var doc = JsonDocument.Parse(gridEvent.Data.ToMemory());
            var root = doc.RootElement;

            var blobUri = GetStringProperty(root, "blobUri") ?? GetStringProperty(root, "url");
            ParsedLandingBlobTarget? target = null;
            if (!TryExtractFromBlobUri(blobUri, expectedLandingContainer, out target, expectedBlobHost) &&
                !TryExtractFromSubject(gridEvent.Subject, expectedLandingContainer, out target))
            {
                return false;
            }

            if (target is null)
            {
                return false;
            }

            var rawResultType = GetStringProperty(root, "scanResultType");
            var verdict = MapDefenderVerdict(rawResultType);
            var scannedETag = GetStringProperty(root, "eTag");
            var correlationId = GetStringProperty(root, "correlationId") ?? gridEvent.Id;

            List<string>? malwareNames = null;
            string? failureDetail = null;

            if (root.TryGetProperty("scanResultDetails", out var details) &&
                details.ValueKind == JsonValueKind.Object)
            {
                if (details.TryGetProperty("malwareNamesFound", out var namesEl) &&
                    namesEl.ValueKind == JsonValueKind.Array)
                {
                    malwareNames = [];
                    foreach (var item in namesEl.EnumerateArray())
                    {
                        if (item.ValueKind == JsonValueKind.String)
                        {
                            var name = item.GetString();
                            if (!string.IsNullOrWhiteSpace(name))
                            {
                                malwareNames.Add(name.Trim());
                            }
                        }
                    }
                }

                failureDetail = GetStringProperty(details, "error")
                                ?? GetStringProperty(details, "reason")
                                ?? GetStringProperty(details, "message");
            }

            parsed = new ParsedDefenderScanEvent(
                SubmissionId: target.SubmissionId,
                FileId: target.FileId,
                LandingBlobName: target.LandingBlobName,
                Verdict: verdict,
                ScannedETag: scannedETag,
                DefenderCorrelationId: correlationId,
                MalwareNames: malwareNames,
                RawScanResultType: rawResultType,
                FailureDetail: failureDetail);
            return true;
        }
        catch
        {
            return false;
        }
    }

    public static FileScanVerdict MapDefenderVerdict(string? scanResultType)
    {
        if (string.IsNullOrWhiteSpace(scanResultType))
        {
            return FileScanVerdict.Unknown;
        }

        // Fail-closed exact matching against Microsoft Defender for Storage documented scanResultType values.
        return scanResultType.Trim() switch
        {
            "No threats found" => FileScanVerdict.Clean,
            "Malicious" => FileScanVerdict.Malicious,
            "Not scanned" => FileScanVerdict.NotScanned,
            "Error" or "SAM error" => FileScanVerdict.Error,
            _ => FileScanVerdict.Unknown
        };
    }

    private static bool TryExtractFromSubject(
        string? subject,
        string expectedLandingContainer,
        out ParsedLandingBlobTarget? target)
    {
        target = null;
        if (string.IsNullOrWhiteSpace(subject))
        {
            return false;
        }

        // Standard Azure Storage Event Grid subject:
        // /blobServices/default/containers/{container}/blobs/{submissionId}/{fileId}
        var marker = $"/containers/{expectedLandingContainer.Trim()}/blobs/";
        var idx = subject.IndexOf(marker, StringComparison.OrdinalIgnoreCase);
        if (idx >= 0)
        {
            var blobPath = subject[(idx + marker.Length)..].Trim('/');
            return TryParseGuidPair(blobPath, out target);
        }

        // Shorthand subject: "{container}/{submissionId}/{fileId}"
        var prefix = $"{expectedLandingContainer.Trim()}/";
        var trimmed = subject.Trim('/');
        if (trimmed.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
        {
            return TryParseGuidPair(trimmed[prefix.Length..], out target);
        }

        return false;
    }

    private static bool TryExtractFromBlobUri(
        string? blobUri,
        string expectedLandingContainer,
        out ParsedLandingBlobTarget? target,
        string? expectedBlobHost = null)
    {
        target = null;
        if (string.IsNullOrWhiteSpace(blobUri) || !Uri.TryCreate(blobUri.Trim(), UriKind.Absolute, out var uri))
        {
            return false;
        }

        if (!string.IsNullOrWhiteSpace(expectedBlobHost) &&
            !string.Equals(uri.Host, expectedBlobHost.Trim(), StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var segments = uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        for (var i = 0; i < segments.Length - 2; i++)
        {
            if (string.Equals(segments[i], expectedLandingContainer.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                var blobPath = string.Join('/', segments[(i + 1)..]);
                return TryParseGuidPair(blobPath, out target);
            }
        }

        return false;
    }

    public static string? ResolveExpectedBlobHost(string? blobEndpoint, string? accountName)
    {
        if (!string.IsNullOrWhiteSpace(blobEndpoint) &&
            Uri.TryCreate(blobEndpoint.Trim(), UriKind.Absolute, out var uri))
        {
            return uri.Host;
        }

        if (!string.IsNullOrWhiteSpace(accountName))
        {
            return $"{accountName.Trim()}.blob.core.windows.net";
        }

        return null;
    }

    private static bool TryParseGuidPair(string blobPath, out ParsedLandingBlobTarget? target)
    {
        target = null;
        var parts = blobPath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length != 2)
        {
            return false;
        }

        if (!Guid.TryParse(parts[0], out var submissionId) || submissionId == Guid.Empty ||
            !Guid.TryParse(parts[1], out var fileId) || fileId == Guid.Empty)
        {
            return false;
        }

        target = new ParsedLandingBlobTarget(submissionId, fileId, $"{submissionId}/{fileId}");
        return true;
    }

    private static string? GetStringProperty(JsonElement obj, string name)
    {
        if (obj.TryGetProperty(name, out var prop) && prop.ValueKind == JsonValueKind.String)
        {
            var val = prop.GetString();
            return string.IsNullOrWhiteSpace(val) ? null : val.Trim();
        }

        return null;
    }
}
