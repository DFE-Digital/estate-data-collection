using System.Text.Json.Serialization;
using EstateDataCollection.Common.Converters;

namespace EstateDataCollection.Domain.Files;

/// <summary>
/// Strict lifecycle status of a submission file attachment envelope (ADR 0023, ADR 0024).
/// </summary>
[JsonConverter(typeof(FallbackStringEnumJsonConverter<SubmissionFileStatus>))]
public enum SubmissionFileStatus
{
    AwaitingUpload = 0,
    Expired = 1,
    Scanning = 2,
    PostProcessing = 3,
    Ready = 4,
    Promoted = 5,
    Unsafe = 6,
    Invalid = 7,
    ScanFailed = 8,
    Deleted = 9
}
