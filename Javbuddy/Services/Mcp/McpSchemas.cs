using System.Reflection;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization.Metadata;
using Microsoft.Extensions.AI;

namespace Javbuddy.Services.Mcp;

/// <summary>How the tools' schemas are made from their C# types.</summary>
public static class McpSchemas
{
    /// <summary>The SDK's defaults, except that a dictionary's values may be null where its property says so
    /// (<c>IReadOnlyDictionary&lt;string, string?&gt;</c>). By default the schema leaves that out, because the
    /// serializer only looks at whether the property itself may be null, and a client that checks results against the
    /// schema then refuses one with a null in it.</summary>
    public static readonly AIJsonSchemaCreateOptions Options = new() { TransformSchemaNode = AllowNullValues };

    private static JsonNode AllowNullValues(AIJsonSchemaCreateContext context, JsonNode schema)
    {
        // A nullable struct's type is a list that has "null" already.
        if (context.TypeInfo.Kind == JsonTypeInfoKind.Dictionary
            && context.PropertyInfo?.AttributeProvider is PropertyInfo property
            && schema is JsonObject dictionary
            && dictionary["additionalProperties"] is JsonObject values
            && values["type"] is JsonValue type
            && new NullabilityInfoContext().Create(property).GenericTypeArguments is [_, { ReadState: NullabilityState.Nullable }])
        {
            values["type"] = new JsonArray(type.DeepClone(), "null");
        }
        return schema;
    }
}
