using System.Text.Json.Serialization;

namespace EstateDataCollection.Domain.Schema;

[JsonConverter(typeof(JsonStringEnumConverter<SchemaLifecycleAction>))]
public enum SchemaLifecycleAction
{
    Schedule = 0,
    Activate = 1,
    Deprecate = 2,
    Retire = 3
}
