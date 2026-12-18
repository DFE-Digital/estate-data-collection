using EstateDataCollection.Application.Models.Files;
using EstateDataCollection.Application.Models.Validation;
using EstateDataCollection.Common.Markers;
using EstateDataCollection.Common.Results;

namespace EstateDataCollection.Application.Abstraction.Files;

/// <summary>
/// Coordinates matching <see cref="IFileValidator"/> plugins in <see cref="IFileValidator.Order"/>,
/// opening a seekable stream only when a matching validator requires one and short-circuiting on failure.
/// </summary>
public interface IFileValidatorCoordinator : IInfrastructure
{
    IReadOnlyList<WorkflowEngineDescriptor> GetRegisteredDescriptors();

    bool RequiresSeekableStream(string extension, string? contentType);

    Task<Result<FileValidatorCoordinatorResult>> ValidateAsync(
        FileInspectionInput input,
        Func<CancellationToken, Task<Result<Stream>>>? openSeekableStreamAsync = null,
        CancellationToken cancellationToken = default);
}
