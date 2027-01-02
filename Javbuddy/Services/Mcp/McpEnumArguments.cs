using System.Text.Json;

namespace Javbuddy.Services.Mcp;

/// <summary>Checks every closed-set argument against the <c>enum</c> its tool's input schema lists, for
/// <see cref="McpArgumentFilter"/>. The schema's exact names are the contract; a name in another case or with spaces
/// around it is still taken, as the tools took these arguments when they were strings, and passed on as the schema
/// spells it. Anything else (a number, an unknown name) is refused naming the argument and its values, where the SDK's
/// binding would answer only "An error occurred invoking …" (and would read a number as a member).</summary>
public static class McpEnumArguments
{
    /// <summary>Spells each enum value in <paramref name="arguments"/> as <paramref name="inputSchema"/> lists it, and
    /// returns what is wrong with the arguments whose value isn't one of them, by name. A null is left to the schema's
    /// own <c>enum</c>, which lists it for an optional argument.</summary>
    public static Dictionary<string, string[]> Normalize(JsonElement inputSchema, IDictionary<string, JsonElement> arguments)
    {
        var errors = new Dictionary<string, string[]>();
        if (!inputSchema.TryGetProperty("properties", out var properties) || properties.ValueKind != JsonValueKind.Object)
        {
            return errors;
        }

        foreach (var (name, value) in arguments.ToList())
        {
            if (!properties.TryGetProperty(name, out var property))
            {
                continue;
            }
            if (Names(property) is { } names)
            {
                if (Normalize(value, names) is { } normalized)
                {
                    arguments[name] = normalized;
                }
                else
                {
                    errors[name] = [$"{name} must be one of {string.Join(", ", names.Values)}."];
                }
            }
            else if (property.TryGetProperty("items", out var items) && Names(items) is { } itemNames && value.ValueKind != JsonValueKind.Null)
            {
                if (value.ValueKind != JsonValueKind.Array)
                {
                    errors[name] = [$"{name} must be a list, each item one of {string.Join(", ", itemNames.Values)}."];
                    continue;
                }
                var normalizedItems = value.EnumerateArray().Select(item => Normalize(item, itemNames)).ToList();
                if (normalizedItems.Any(item => item is null))
                {
                    errors[name] = [$"Each of {name} must be one of {string.Join(", ", itemNames.Values)}."];
                }
                else
                {
                    arguments[name] = JsonSerializer.SerializeToElement(normalizedItems);
                }
            }
        }
        return errors;
    }

    // The string values a schema's "enum" lists (null when it has none), and whether it lists null.
    private static (IReadOnlyList<string> Values, bool AllowsNull)? Names(JsonElement schema)
    {
        if (!schema.TryGetProperty("enum", out var values) || values.ValueKind != JsonValueKind.Array)
        {
            return null;
        }
        var names = values.EnumerateArray().Where(v => v.ValueKind == JsonValueKind.String).Select(v => v.GetString()!).ToList();
        return (names, values.EnumerateArray().Any(v => v.ValueKind == JsonValueKind.Null));
    }

    private static JsonElement? Normalize(JsonElement value, (IReadOnlyList<string> Values, bool AllowsNull) names)
    {
        if (value.ValueKind == JsonValueKind.Null)
        {
            return names.AllowsNull ? value : null;
        }
        if (value.ValueKind != JsonValueKind.String || !McpArgumentTypes.Binds(value, typeof(string)))
        {
            return null;
        }
        var text = value.GetString()!.Trim();
        var match = names.Values.FirstOrDefault(n => string.Equals(n, text, StringComparison.Ordinal))
            ?? names.Values.FirstOrDefault(n => string.Equals(n, text, StringComparison.OrdinalIgnoreCase));
        return match is null ? null : JsonSerializer.SerializeToElement(match);
    }
}
