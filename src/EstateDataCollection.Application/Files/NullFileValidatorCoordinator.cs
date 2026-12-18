using EstateDataCollection.Application.Abstraction.Files;
using EstateDataCollection.Application.Models.Files;
using EstateDataCollection.Application.Models.Validation;
using EstateDataCollection.Common.Results;

namespace EstateDataCollection.Application.Files;

/// <summary>
/// Pure Null Object implementation of <see cref="IFileValidatorCoordinator"/> (ADR 0030).
/// </summary>
public sealed class NullFileValidatorCoordinator : IFileValidatorCoordinator
{
    public static readonly NullFileValidatorCoordinator Instance = new();

    private NullFileValidatorCoordinator()
    {
    }

    public IReadOnlyList<WorkflowEngineDescriptor> GetRegisteredDescriptors() => [];

    public bool RequiresSeekableStream(string extension, string? contentType) => false;

    public Task<Result<FileValidatorCoordinatorResult>> ValidateAsync(
        FileInspectionInput input,
        Func<CancellationToken, Task<Result<Stream>>>? openSeekableStreamAsync = null,
        CancellationToken cancellationToken = default)
    {
        return Task.FromResult(Result<FileValidatorCoordinatorResult>.Success(
            new FileValidatorCoordinatorResult(
                IsValid: true,
                DetectedContentType: input.DetectedContentType ?? input.DeclaredContentType,
                FailureCode: null,
                PublicReason: null,
                InternalDetail: null,
                Traces: [])));
    }
}
