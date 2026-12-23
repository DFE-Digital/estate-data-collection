using System.Text.Json.Serialization;
using EstateDataCollection.Common.Converters;

namespace EstateDataCollection.Domain.Files;

/// <summary>
/// Controls submission audit persistence verbosity for read-only file endpoints.
/// Mutations and Event Grid triage runs are always unconditionally audited.
/// </summary>
[JsonConverter(typeof(FallbackStringEnumJsonConverter<FileReadAuditMode>))]
public enum FileReadAuditMode
{
    None = 0,
    ResponsesOnly = 1,
    All = 2
}
