using EstateDataCollection.Domain.Files;

namespace EstateDataCollection.Application.Models.Files;

public sealed record FileValidationOutcome(
    bool IsValid,
    string? DetectedContentType = null,
    FilePublicFailureCode? FailureCode = null,
    string? PublicReason = null,
    string? InternalDetail = null)
{
    public static FileValidationOutcome Valid(string? detectedContentType = null) =>
        new(IsValid: true, DetectedContentType: detectedContentType);

    public static FileValidationOutcome Invalid(
        FilePublicFailureCode failureCode,
        string publicReason,
        string internalDetail) =>
        new(
            IsValid: false,
            DetectedContentType: null,
            FailureCode: failureCode,
            PublicReason: publicReason,
            InternalDetail: internalDetail);
}