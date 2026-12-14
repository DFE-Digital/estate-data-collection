using Json.Schema;

namespace EstateDataCollection.Application.Validation.Schemas;

/// <summary>
/// Compiles JSON Schema documents using an isolated per-compilation <see cref="SchemaRegistry"/>
/// so schemas declaring an identical <c>$id</c> across versions, cache reloads, or repeated
/// verification runs never collide in <see cref="SchemaRegistry.Global"/>.
/// </summary>
public static class JsonSchemaCompiler
{
    public static JsonSchema Compile(string schemaJson)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(schemaJson);

        var buildOptions = new BuildOptions
        {
            SchemaRegistry = new SchemaRegistry()
        };

        return JsonSchema.FromText(schemaJson, buildOptions);
    }
}
