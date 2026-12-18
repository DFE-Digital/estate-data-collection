using EstateDataCollection.Application.Abstraction.Files;
using EstateDataCollection.Application.Models.Files;
using EstateDataCollection.Application.Models.Validation;
using EstateDataCollection.Common.Results;

namespace EstateDataCollection.Application.Files;

/// <summary>
/// Pure Null Object implementation of <see cref="IFileInspectorCoordinator"/> (ADR 0030).
/// </summary>
public sealed class NullFileInspectorCoordinator : IFileInspectorCoordinator
{
    public static readonly NullFileInspectorCoordinator Instance = new();

    private NullFileInspectorCoordinator()
    {
    }

    public IReadOnlyList<WorkflowEngineDescriptor> GetRegisteredDescriptors() => [];

    public bool RequiresSeekableStream(string extension, string? contentType) => false;

    public Task<Result<FileInspectorCoordinatorResult>> InspectAsync(
        FileInspectionInput input,
        FileMetadataExtractionPolicy policy,
        Func<CancellationToken, Task<Result<Stream>>>? openSeekableStreamAsync = null,
        CancellationToken cancellationToken = default)
    {
        return Task.FromResult(Result<FileInspectorCoordinatorResult>.Success(
            new FileInspectorCoordinatorResult(Metadata: null, Traces: [])));
    }
}
