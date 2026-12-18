using EstateDataCollection.Application.Models.Files;
using EstateDataCollection.Application.Models.Validation;
using EstateDataCollection.Common.Markers;
using EstateDataCollection.Common.Results;
using EstateDataCollection.Domain.Files;

namespace EstateDataCollection.Application.Abstraction.Files;

/// <summary>
/// Pluggable non-destructive post-scan metadata inspector auto-discovered via Scrutor and orchestrated
/// by <see cref="IFileInspectorCoordinator"/> (mirrors <see cref="Validation.IQualityRuleEngine"/>; ADR 0033).
/// </summary>
public interface IFileInspector : IInfrastructure
{
    string InspectorId { get; }

    IReadOnlyCollection<string> SupportedExtensions { get; }

    IReadOnlyCollection<string> SupportedContentTypes { get; }

    bool RequiresSeekableStream { get; }

    WorkflowEngineDescriptor Descriptor { get; }

    Task<Result<FileExtractedMetadata?>> InspectAsync(
        FileInspectionInput input,
        Stream? seekableStream,
        FileMetadataExtractionPolicy policy,
        CancellationToken cancellationToken = default);
}
