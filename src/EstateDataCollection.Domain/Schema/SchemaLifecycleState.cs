using System.Text.Json.Serialization;

namespace EstateDataCollection.Domain.Schema;

[JsonConverter(typeof(JsonStringEnumConverter<SchemaLifecycleState>))]
public enum SchemaLifecycleState
{
    Unassigned = 0,
    
    Draft = 1,
    Validated = 2,
    Scheduled = 3,
    Active = 4,
    Deprecated = 5,
    Retired = 6,
    Invalid = 7,
    Unvalidated = 8,
    Deleted = 9
}
