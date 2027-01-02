using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.RegularExpressions;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace Javbuddy.Tests.TestSupport;

/// <summary>Holds what a tool answers to the output schema it declares, as MCP clients do: one that finds a mismatch
/// refuses the whole answer.</summary>
internal static partial class McpOutputSchema
{
    /// <summary>The tools' schemas by client, so that a test with many calls lists the tools once.</summary>
    private static readonly ConditionalWeakTable<McpClient, Task<Dictionary<string, JsonElement>>> Schemas = new();

    /// <summary>Calls <paramref name="tool"/>, and fails when it succeeds with a <c>structuredContent</c> that doesn't
    /// match its own output schema. An error has none, and is returned as it is.</summary>
    public static async Task<CallToolResult> CallCheckedAsync(this McpClient client, string tool, IReadOnlyDictionary<string, object?> arguments)
    {
        var result = await client.CallToolAsync(tool, arguments, cancellationToken: CancellationToken.None);
        if (result.IsError is not true)
        {
            var schemas = await Schemas.GetValue(client, ListAsync);
            AssertMatches(schemas[tool], Assert.IsType<JsonElement>(result.StructuredContent), tool);
        }
        return result;
    }

    private static async Task<Dictionary<string, JsonElement>> ListAsync(McpClient client) =>
        (await client.ListToolsAsync(cancellationToken: CancellationToken.None)).ToDictionary(t => t.Name, t => t.ProtocolTool.OutputSchema!.Value);

    /// <summary>Fails unless <paramref name="value"/> matches <paramref name="schema"/>. It knows the parts of JSON Schema
    /// the SDK writes, and fails on any other, also where no value reaches it. Stricter than JSON Schema in one way: a
    /// property the schema doesn't name is a mismatch, unless it has additionalProperties (a dictionary).</summary>
    public static void AssertMatches(JsonElement schema, JsonElement value, string path)
    {
        AssertKeywordsKnown(schema, path);
        AssertMatches(schema, schema, value, path);
    }

    private static void AssertKeywordsKnown(JsonElement schema, string path)
    {
        if (schema.ValueKind is JsonValueKind.True or JsonValueKind.False) return;
        foreach (var keyword in schema.EnumerateObject())
        {
            switch (keyword.Name)
            {
                case "properties":
                    foreach (var property in keyword.Value.EnumerateObject())
                    {
                        AssertKeywordsKnown(property.Value, $"{path}.{property.Name}");
                    }
                    break;
                case "items" or "additionalProperties":
                    AssertKeywordsKnown(keyword.Value, $"{path}.{keyword.Name}");
                    break;
                case "format":
                    Assert.True(keyword.Value.GetString() is "date" or "date-time", $"{path} has the format {keyword.Value}, which {nameof(McpOutputSchema)} can't check; add it");
                    break;
                // The last three say nothing about the value.
                case "$ref" or "type" or "enum" or "required" or "description" or "default" or "$schema":
                    break;
                default:
                    Assert.Fail($"{path} has the keyword {keyword.Name}, which {nameof(McpOutputSchema)} can't check; add it");
                    break;
            }
        }
    }

    private static void AssertMatches(JsonElement root, JsonElement schema, JsonElement value, string path)
    {
        if (schema.ValueKind == JsonValueKind.True) return;
        Assert.True(schema.ValueKind == JsonValueKind.Object, $"{path} isn't allowed by the output schema");

        if (schema.TryGetProperty("$ref", out var reference))
        {
            var target = reference.GetString()!.Split('/').Skip(1).Aggregate(root, (node, segment) =>
                node.ValueKind == JsonValueKind.Array ? node[int.Parse(segment, CultureInfo.InvariantCulture)] : node.GetProperty(segment));
            AssertMatches(root, target, value, path);
        }

        if (schema.TryGetProperty("type", out var type))
        {
            var allowed = type.ValueKind == JsonValueKind.Array ? type.EnumerateArray().Select(t => t.GetString()) : [type.GetString()];
            Assert.True(allowed.Any(t => IsOfType(value, t)), $"{path} is {value.ValueKind}, the output schema says {type.GetRawText()}");
        }

        if (schema.TryGetProperty("enum", out var values))
        {
            Assert.True(values.EnumerateArray().Any(v => JsonElement.DeepEquals(v, value)), $"{path} is {value.GetRawText()}, the output schema says one of {values.GetRawText()}");
        }

        if (value.ValueKind == JsonValueKind.String && schema.TryGetProperty("format", out var format))
        {
            var text = value.GetString()!;
            Assert.True(
                (format.GetString() == "date" ? Date() : DateAndTime()).IsMatch(text) && DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, out _),
                $"{path} is {value.GetRawText()}, the output schema says a {format.GetString()}");
        }

        if (value.ValueKind == JsonValueKind.Object)
        {
            var named = schema.TryGetProperty("properties", out var properties);
            var others = schema.TryGetProperty("additionalProperties", out var additional);
            foreach (var property in value.EnumerateObject())
            {
                if (named && properties.TryGetProperty(property.Name, out var child))
                {
                    AssertMatches(root, child, property.Value, $"{path}.{property.Name}");
                }
                else if (others)
                {
                    AssertMatches(root, additional, property.Value, $"{path}.{property.Name}");
                }
                else
                {
                    // Without "properties" it's a $ref, whose target names them, or any object.
                    Assert.False(named, $"{path}.{property.Name} isn't in the output schema");
                }
            }
            if (schema.TryGetProperty("required", out var required))
            {
                foreach (var name in required.EnumerateArray())
                {
                    Assert.True(value.TryGetProperty(name.GetString()!, out _), $"{path}.{name.GetString()} is required but missing");
                }
            }
        }

        if (value.ValueKind == JsonValueKind.Array && schema.TryGetProperty("items", out var items))
        {
            var index = 0;
            foreach (var item in value.EnumerateArray())
            {
                AssertMatches(root, items, item, $"{path}[{index++}]");
            }
        }
    }

    private static bool IsOfType(JsonElement value, string? type) => type switch
    {
        "object" => value.ValueKind == JsonValueKind.Object,
        "array" => value.ValueKind == JsonValueKind.Array,
        "string" => value.ValueKind == JsonValueKind.String,
        "integer" => value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out _),
        "number" => value.ValueKind == JsonValueKind.Number,
        "boolean" => value.ValueKind is JsonValueKind.True or JsonValueKind.False,
        "null" => value.ValueKind == JsonValueKind.Null,
        _ => false,
    };

    [GeneratedRegex(@"^\d{4}-\d\d-\d\d\z")]
    private static partial Regex Date();

    /// <summary>With the offset RFC 3339 requires, without which validators refuse the value.</summary>
    [GeneratedRegex(@"^\d{4}-\d\d-\d\dT\d\d:\d\d:\d\d(\.\d+)?(Z|[+-]\d\d:\d\d)\z")]
    private static partial Regex DateAndTime();
}
