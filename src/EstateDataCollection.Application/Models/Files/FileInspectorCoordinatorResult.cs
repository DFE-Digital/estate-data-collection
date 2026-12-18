using EstateDataCollection.Application.Models.Validation;
using EstateDataCollection.Domain.Files;

namespace EstateDataCollection.Application.Models.Files;

public sealed record FileInspectorCoordinatorResult(
    FileExtractedMetadata? Metadata,
    IReadOnlyList<ValidationEngineTrace> Traces);