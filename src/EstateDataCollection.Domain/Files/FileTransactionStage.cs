using System.Text.Json.Serialization;
using EstateDataCollection.Common.Converters;

namespace EstateDataCollection.Domain.Files;

/// <summary>
/// Granular asynchronous ingestion transaction stage exposed to Public API callers.
/// </summary>
[JsonConverter(typeof(FallbackStringEnumJsonConverter<FileTransactionStage>))]
public enum FileTransactionStage
{
    AwaitingUpload = 0,
    Scanning = 1,
    PostProcessing = 2,
    Completed = 3,
    Rejected = 4,
    Expired = 5,
    Deleted = 6
}
