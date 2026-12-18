using EstateDataCollection.Application.Models.Validation;
using EstateDataCollection.Domain.Files;

namespace EstateDataCollection.Application.Models.Files;

public sealed record FileValidatorCoordinatorResult(
    bool IsValid,
    string DetectedContentType,
    FilePublicFailureCode? FailureCode,
    string? PublicReason,
    string? InternalDetail,
    IReadOnlyList<ValidationEngineTrace> Traces);