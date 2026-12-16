using System.Text.Json.Serialization;
using EstateDataCollection.Common.Converters;

namespace EstateDataCollection.Domain.Files;

/// <summary>
/// Selects the backing storage provider for submission file management (ADR 0030, ADR 0033).
/// </summary>
[JsonConverter(typeof(FallbackStringEnumJsonConverter<FileStorageProviderKind>))]
public enum FileStorageProviderKind
{
    Null = 0,
    AzureBlob = 1
}
