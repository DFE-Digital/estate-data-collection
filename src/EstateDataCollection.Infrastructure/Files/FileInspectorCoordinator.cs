using System.Collections.Frozen;
using System.Diagnostics;
using EstateDataCollection.Application.Abstraction.Files;
using EstateDataCollection.Application.Models.Files;
using EstateDataCollection.Application.Models.Validation;
using EstateDataCollection.Common;
using EstateDataCollection.Common.Results;
using EstateDataCollection.Domain.Files;
using EstateDataCollection.Domain.Submission;

namespace EstateDataCollection.Infrastructure.Files;

/// <summary>
/// Orchestrates Scrutor-discovered <see cref="IFileInspector"/> plugins, enforces the dual-gated
/// GPS extraction policy, merges typed structural metadata, and emits per-inspector traces (ADR 0033).
/// </summary>
public sealed class FileInspectorCoordinator : IFileInspectorCoordinator
{
    private readonly IReadOnlyList<IFileInspector> _allInspectors;
    private readonly FrozenDictionary<string, IReadOnlyList<IFileInspector>> _byExtension;
    private readonly FrozenDictionary<string, IReadOnlyList<IFileInspector>> _byContentType;

    public FileInspectorCoordinator(IEnumerable<IFileInspector> inspectors)
    {
        ArgumentNullException.ThrowIfNull(inspectors);

        _allInspectors = inspectors
            .OrderBy(i => i.InspectorId, StringComparer.OrdinalIgnoreCase)
            .ToArray();

        var extMap = new Dictionary<string, List<IFileInspector>>(StringComparer.OrdinalIgnoreCase);
        var mimeMap = new Dictionary<string, List<IFileInspector>>(StringComparer.OrdinalIgnoreCase);

        foreach (var inspector in _allInspectors)
        {
            foreach (var ext in inspector.SupportedExtensions)
            {
                var norm = NormaliseExtension(ext);
                if (norm.Length == 0)
                {
                    continue;
                }

                if (!extMap.TryGetValue(norm, out var list))
                {
                    list = [];
                    extMap[norm] = list;
                }

                list.Add(inspector);
            }

            foreach (var mime in inspector.SupportedContentTypes)
            {
                var norm = NormaliseContentType(mime);
                if (norm.Length == 0)
                {
                    continue;
                }

                if (!mimeMap.TryGetValue(norm, out var list))
                {
                    list = [];
                    mimeMap[norm] = list;
                }

                list.Add(inspector);
            }
        }

        _byExtension = extMap.ToFrozenDictionary(
            kv => kv.Key,
            kv => (IReadOnlyList<IFileInspector>)kv.Value.ToArray(),
            StringComparer.OrdinalIgnoreCase);
        _byContentType = mimeMap.ToFrozenDictionary(
            kv => kv.Key,
            kv => (IReadOnlyList<IFileInspector>)kv.Value.ToArray(),
            StringComparer.OrdinalIgnoreCase);
    }

    public IReadOnlyList<WorkflowEngineDescriptor> GetRegisteredDescriptors() =>
        _allInspectors.Select(i => i.Descriptor).ToArray();

    public bool RequiresSeekableStream(string extension, string? contentType) =>
        ResolveInspectors(extension, contentType).Any(i => i.RequiresSeekableStream);

    public async Task<Result<FileInspectorCoordinatorResult>> InspectAsync(
        FileInspectionInput input,
        FileMetadataExtractionPolicy policy,
        Func<CancellationToken, Task<Result<Stream>>>? openSeekableStreamAsync = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(policy);

        var matching = ResolveInspectors(input.Extension, input.DetectedContentType ?? input.DeclaredContentType);
        if (matching.Count == 0)
        {
            return new FileInspectorCoordinatorResult(Metadata: null, Traces: []);
        }

        var traces = new List<ValidationEngineTrace>(matching.Count);
        FileExtractedMetadata? merged = null;

        Stream? seekableStream = null;
        try
        {
            if (matching.Any(i => i.RequiresSeekableStream) && openSeekableStreamAsync is not null)
            {
                var streamResult = await openSeekableStreamAsync(cancellationToken);
                if (streamResult.IsFailure)
                {
                    return streamResult.Error;
                }

                seekableStream = streamResult.Value;
            }

            foreach (var inspector in matching)
            {
                cancellationToken.ThrowIfCancellationRequested();

                if (inspector.RequiresSeekableStream && seekableStream is { CanSeek: true })
                {
                    seekableStream.Position = 0;
                }

                var sw = Stopwatch.StartNew();
                var inspectResult = await inspector.InspectAsync(
                    input,
                    inspector.RequiresSeekableStream ? seekableStream : null,
                    policy,
                    cancellationToken);
                sw.Stop();

                if (inspectResult.IsFailure)
                {
                    traces.Add(new ValidationEngineTrace(
                        Descriptor: inspector.Descriptor,
                        Outcome: (Node<SubmissionProcessOutcome>)SubmissionProcessOutcome.Failed,
                        ItemsEvaluated: 1,
                        ViolationCount: 0,
                        DurationMs: sw.ElapsedMilliseconds,
                        Summary: inspectResult.Error.Description ?? inspectResult.Error.Code));
                    continue;
                }

                var extracted = inspectResult.Value;
                if (extracted is not null)
                {
                    // Enforce dual-gated GPS stripping at coordinator level as defence-in-depth.
                    if (!policy.AllowGpsCoordinates && (extracted.Latitude.HasValue || extracted.Longitude.HasValue))
                    {
                        extracted = extracted with { Latitude = null, Longitude = null };
                    }

                    merged = MergeMetadata(merged, extracted);
                }

                traces.Add(new ValidationEngineTrace(
                    Descriptor: inspector.Descriptor,
                    Outcome: (Node<SubmissionProcessOutcome>)SubmissionProcessOutcome.Succeeded,
                    ItemsEvaluated: 1,
                    ViolationCount: 0,
                    DurationMs: sw.ElapsedMilliseconds,
                    Summary: extracted is not null
                        ? $"Extracted structural metadata for '{input.SanitisedFileName}'."
                        : $"No extractable metadata found for '{input.SanitisedFileName}'."));
            }

            return new FileInspectorCoordinatorResult(merged, traces);
        }
        finally
        {
            if (seekableStream is not null)
            {
                await seekableStream.DisposeAsync();
            }
        }
    }

    private IReadOnlyList<IFileInspector> ResolveInspectors(string extension, string? contentType)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var matched = new List<IFileInspector>();

        void AddRange(IReadOnlyList<IFileInspector> items)
        {
            foreach (var item in items)
            {
                if (seen.Add(item.InspectorId))
                {
                    matched.Add(item);
                }
            }
        }

        var normExt = NormaliseExtension(extension);
        if (normExt.Length > 0 && _byExtension.TryGetValue(normExt, out var extMatches))
        {
            AddRange(extMatches);
        }

        var normMime = NormaliseContentType(contentType);
        if (normMime.Length > 0 && _byContentType.TryGetValue(normMime, out var mimeMatches))
        {
            AddRange(mimeMatches);
        }

        matched.Sort(static (a, b) => StringComparer.OrdinalIgnoreCase.Compare(a.InspectorId, b.InspectorId));
        return matched;
    }

    private static FileExtractedMetadata MergeMetadata(
        FileExtractedMetadata? existing,
        FileExtractedMetadata incoming)
    {
        if (existing is null)
        {
            return incoming;
        }

        return new FileExtractedMetadata
        {
            Width = incoming.Width ?? existing.Width,
            Height = incoming.Height ?? existing.Height,
            Orientation = incoming.Orientation ?? existing.Orientation,
            PageCount = incoming.PageCount ?? existing.PageCount,
            IsEncrypted = incoming.IsEncrypted ?? existing.IsEncrypted,
            HasDigitalSignature = incoming.HasDigitalSignature ?? existing.HasDigitalSignature,
            CameraMake = incoming.CameraMake ?? existing.CameraMake,
            CameraModel = incoming.CameraModel ?? existing.CameraModel,
            CapturedAtUtc = incoming.CapturedAtUtc ?? existing.CapturedAtUtc,
            Latitude = incoming.Latitude ?? existing.Latitude,
            Longitude = incoming.Longitude ?? existing.Longitude
        };
    }

    private static string NormaliseExtension(string? ext)
    {
        if (string.IsNullOrWhiteSpace(ext))
        {
            return string.Empty;
        }

        var trimmed = ext.Trim().ToLowerInvariant();
        return trimmed.StartsWith('.') ? trimmed : $".{trimmed}";
    }

    private static string NormaliseContentType(string? contentType)
    {
        if (string.IsNullOrWhiteSpace(contentType))
        {
            return string.Empty;
        }

        var semicolon = contentType.IndexOf(';');
        var bare = semicolon >= 0 ? contentType[..semicolon] : contentType;
        return bare.Trim().ToLowerInvariant();
    }
}
