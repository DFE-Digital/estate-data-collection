using System.Collections.Frozen;
using System.Diagnostics;
using EstateDataCollection.Application.Abstraction.Files;
using EstateDataCollection.Application.Models.Files;
using EstateDataCollection.Application.Models.Validation;
using EstateDataCollection.Common;
using EstateDataCollection.Common.Results;
using EstateDataCollection.Domain.Submission;

namespace EstateDataCollection.Infrastructure.Files;

/// <summary>
/// Orchestrates Scrutor-discovered <see cref="IFileValidator"/> plugins in ascending <see cref="IFileValidator.Order"/>,
/// opening a seekable stream only when at least one matching validator requires one (ADR 0033).
/// </summary>
public sealed class FileValidatorCoordinator : IFileValidatorCoordinator
{
    private readonly IReadOnlyList<IFileValidator> _allValidators;
    private readonly IReadOnlyList<IFileValidator> _wildcardValidators;
    private readonly FrozenDictionary<string, IReadOnlyList<IFileValidator>> _byExtension;
    private readonly FrozenDictionary<string, IReadOnlyList<IFileValidator>> _byContentType;

    public FileValidatorCoordinator(IEnumerable<IFileValidator> validators)
    {
        ArgumentNullException.ThrowIfNull(validators);

        _allValidators = validators
            .OrderBy(v => v.Order)
            .ThenBy(v => v.ValidatorId, StringComparer.OrdinalIgnoreCase)
            .ToArray();

        var wildcards = new List<IFileValidator>();
        var extMap = new Dictionary<string, List<IFileValidator>>(StringComparer.OrdinalIgnoreCase);
        var mimeMap = new Dictionary<string, List<IFileValidator>>(StringComparer.OrdinalIgnoreCase);

        foreach (var validator in _allValidators)
        {
            var isWildcard = validator.SupportedExtensions.Any(e => e == "*") ||
                             validator.SupportedContentTypes.Any(c => c == "*");
            if (isWildcard)
            {
                wildcards.Add(validator);
                continue;
            }

            foreach (var ext in validator.SupportedExtensions)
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

                list.Add(validator);
            }

            foreach (var mime in validator.SupportedContentTypes)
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

                list.Add(validator);
            }
        }

        _wildcardValidators = wildcards.ToArray();
        _byExtension = extMap.ToFrozenDictionary(
            kv => kv.Key,
            kv => (IReadOnlyList<IFileValidator>)kv.Value.ToArray(),
            StringComparer.OrdinalIgnoreCase);
        _byContentType = mimeMap.ToFrozenDictionary(
            kv => kv.Key,
            kv => (IReadOnlyList<IFileValidator>)kv.Value.ToArray(),
            StringComparer.OrdinalIgnoreCase);
    }

    public IReadOnlyList<WorkflowEngineDescriptor> GetRegisteredDescriptors() =>
        _allValidators.Select(v => v.Descriptor).ToArray();

    public bool RequiresSeekableStream(string extension, string? contentType) =>
        ResolveValidators(extension, contentType).Any(v => v.RequiresSeekableStream);

    public async Task<Result<FileValidatorCoordinatorResult>> ValidateAsync(
        FileInspectionInput input,
        Func<CancellationToken, Task<Result<Stream>>>? openSeekableStreamAsync = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);

        var matching = ResolveValidators(input.Extension, input.DetectedContentType ?? input.DeclaredContentType);
        var traces = new List<ValidationEngineTrace>(matching.Count);
        var detectedContentType = input.DetectedContentType ?? input.DeclaredContentType;

        Stream? seekableStream = null;
        try
        {
            var needsSeekable = matching.Any(v => v.RequiresSeekableStream);
            if (needsSeekable && openSeekableStreamAsync is not null)
            {
                var streamResult = await openSeekableStreamAsync(cancellationToken);
                if (streamResult.IsFailure)
                {
                    return streamResult.Error;
                }

                seekableStream = streamResult.Value;
            }

            var currentInput = input;
            foreach (var validator in matching)
            {
                cancellationToken.ThrowIfCancellationRequested();

                if (validator.RequiresSeekableStream && seekableStream is { CanSeek: true })
                {
                    seekableStream.Position = 0;
                }

                var sw = Stopwatch.StartNew();
                var outcomeResult = await validator.ValidateAsync(
                    currentInput,
                    validator.RequiresSeekableStream ? seekableStream : null,
                    cancellationToken);
                sw.Stop();

                if (outcomeResult.IsFailure)
                {
                    traces.Add(new ValidationEngineTrace(
                        Descriptor: validator.Descriptor,
                        Outcome: (Node<SubmissionProcessOutcome>)SubmissionProcessOutcome.Failed,
                        ItemsEvaluated: 1,
                        ViolationCount: 1,
                        DurationMs: sw.ElapsedMilliseconds,
                        Summary: outcomeResult.Error.Description ?? outcomeResult.Error.Code));
                    return outcomeResult.Error;
                }

                var outcome = outcomeResult.Value;
                if (!string.IsNullOrWhiteSpace(outcome.DetectedContentType))
                {
                    detectedContentType = outcome.DetectedContentType;
                    currentInput = currentInput with { DetectedContentType = detectedContentType };
                }

                traces.Add(new ValidationEngineTrace(
                    Descriptor: validator.Descriptor,
                    Outcome: (Node<SubmissionProcessOutcome>)(outcome.IsValid
                        ? SubmissionProcessOutcome.Succeeded
                        : SubmissionProcessOutcome.Failed),
                    ItemsEvaluated: 1,
                    ViolationCount: outcome.IsValid ? 0 : 1,
                    DurationMs: sw.ElapsedMilliseconds,
                    Summary: outcome.IsValid
                        ? $"Validated '{input.SanitisedFileName}' ({detectedContentType})."
                        : outcome.InternalDetail ?? outcome.PublicReason));

                if (!outcome.IsValid)
                {
                    return new FileValidatorCoordinatorResult(
                        IsValid: false,
                        DetectedContentType: detectedContentType,
                        FailureCode: outcome.FailureCode,
                        PublicReason: outcome.PublicReason,
                        InternalDetail: outcome.InternalDetail,
                        Traces: traces);
                }
            }

            return new FileValidatorCoordinatorResult(
                IsValid: true,
                DetectedContentType: detectedContentType,
                FailureCode: null,
                PublicReason: null,
                InternalDetail: null,
                Traces: traces);
        }
        finally
        {
            if (seekableStream is not null)
            {
                await seekableStream.DisposeAsync();
            }
        }
    }

    private IReadOnlyList<IFileValidator> ResolveValidators(string extension, string? contentType)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var matched = new List<IFileValidator>();

        void AddRange(IReadOnlyList<IFileValidator> items)
        {
            foreach (var item in items)
            {
                if (seen.Add(item.ValidatorId))
                {
                    matched.Add(item);
                }
            }
        }

        AddRange(_wildcardValidators);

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

        matched.Sort(static (a, b) =>
        {
            var cmp = a.Order.CompareTo(b.Order);
            return cmp != 0 ? cmp : StringComparer.OrdinalIgnoreCase.Compare(a.ValidatorId, b.ValidatorId);
        });

        return matched;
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
