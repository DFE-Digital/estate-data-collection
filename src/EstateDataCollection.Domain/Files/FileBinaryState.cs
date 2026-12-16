using System.Text.Json.Serialization;
using EstateDataCollection.Common.Converters;

namespace EstateDataCollection.Domain.Files;

/// <summary>
/// Tracks the physical storage location or deletion disposition of a file's binary payload.
/// </summary>
[JsonConverter(typeof(FallbackStringEnumJsonConverter<FileBinaryState>))]
public enum FileBinaryState
{
    None = 0,
    Landing = 1,
    CoreDraft = 2,
    Promoted = 3,
    Deleted = 4,
    QuarantinedAndDeletedFromLanding = 5
}
