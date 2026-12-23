using System.Text.Json.Serialization;
using EstateDataCollection.Common.Converters;

namespace EstateDataCollection.Domain.Files;

/// <summary>
/// Controls whether rejected (unsafe or invalid) files block submission finalisation until explicitly
/// dismissed via DELETE, or allow finalisation once their unsafe binaries have been automatically deleted.
/// </summary>
[JsonConverter(typeof(FallbackStringEnumJsonConverter<RejectedFileFinalisationPolicy>))]
public enum RejectedFileFinalisationPolicy
{
    AllowAutoDeleted = 0,
    BlockUntilDismissed = 1
}
