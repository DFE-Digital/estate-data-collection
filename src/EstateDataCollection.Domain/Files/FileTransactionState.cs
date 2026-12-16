using System.Text.Json.Serialization;
using EstateDataCollection.Common.Converters;

namespace EstateDataCollection.Domain.Files;

/// <summary>
/// High-level asynchronous ingestion transaction state exposed to Public API callers while polling file status.
/// </summary>
[JsonConverter(typeof(FallbackStringEnumJsonConverter<FileTransactionState>))]
public enum FileTransactionState
{
    Pending = 0,
    InProgress = 1,
    Succeeded = 2,
    Failed = 3,
    Cancelled = 4
}
