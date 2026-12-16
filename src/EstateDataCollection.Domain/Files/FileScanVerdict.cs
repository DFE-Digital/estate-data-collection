using System.Text.Json.Serialization;
using EstateDataCollection.Common.Converters;

namespace EstateDataCollection.Domain.Files;

/// <summary>
/// Internal security scanning verdict reported by Microsoft Defender for Storage.
/// Never exposed directly on Public API DTOs.
/// </summary>
[JsonConverter(typeof(FallbackStringEnumJsonConverter<FileScanVerdict>))]
public enum FileScanVerdict
{
    Pending = 0,
    Clean = 1,
    Malicious = 2,
    NotScanned = 3,
    Error = 4,
    Unknown = 5
}
