using System.Text.Json.Serialization;
using EstateDataCollection.Common.Converters;

namespace EstateDataCollection.Domain.Files;

/// <summary>
/// Safe, redacted failure reason code exposed to Public API callers without disclosing internal Defender
/// malware signatures or storage paths.
/// </summary>
[JsonConverter(typeof(FallbackStringEnumJsonConverter<FilePublicFailureCode>))]
public enum FilePublicFailureCode
{
    None = 0,
    UploadExpired = 1,
    SecurityScanFailed = 2,
    FileRejectedUnsafe = 3,
    FileRejectedInvalidType = 4,
    FileRejectedEmptyOrOversized = 5,
    FileRejectedMacroDetected = 6,
    FileRejectedCorruptContent = 7
}
