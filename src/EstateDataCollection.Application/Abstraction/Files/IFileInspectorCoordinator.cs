using EstateDataCollection.Application.Models.Files;
using EstateDataCollection.Application.Models.Validation;
using EstateDataCollection.Common.Markers;
using EstateDataCollection.Common.Results;

namespace EstateDataCollection.Application.Abstraction.Files;

/// <summary>
/// Coordinates matching <see cref="IFileInspector"/> plugins, enforces the dual-gated GPS policy,
/// merges extracted structural metadata, and emits per-inspector <see cref="ValidationEngineTrace"/> entries.
/// </summary>
public interface IFileInspectorCoordinator : IInfrastructure
{
    IReadOnlyList<WorkflowEngineDescriptor> GetRegisteredDescriptors();

    bool RequiresSeekableStream(string extension, string? contentType);

    Task<Result<FileInspectorCoordinatorResult>> InspectAsync(
        FileInspectionInput input,
        FileMetadataExtractionPolicy policy,
        Func<CancellationToken, Task<Result<Stream>>>? openSeekableStreamAsync = null,
        CancellationToken cancellationToken = default);
}
