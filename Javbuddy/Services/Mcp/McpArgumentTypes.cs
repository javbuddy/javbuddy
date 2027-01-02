using System.Globalization;
using System.Reflection;
using System.Text.Json;
using ModelContextProtocol.Server;

namespace Javbuddy.Services.Mcp;

/// <summary>Finds the arguments whose value the SDK can't bind to the tool's parameter, for
/// <see cref="McpArgumentFilter"/>. Whether a value binds is asked of the SDK's own way of binding it (the parameter's
/// type, read with the same serializer options), not worked out from the schema: so what works, such as a number sent
/// as a string, is never refused, and an integer out of range is found. The input schema supplies the wording.</summary>
public static class McpArgumentTypes
{
    /// <summary>What is wrong with each of <paramref name="arguments"/> that <paramref name="tool"/> has but can't
    /// bind, by name. The texts hold only the schema's own names, never the value that was sent.</summary>
    public static Dictionary<string, string[]> Check(McpServerTool tool, IEnumerable<KeyValuePair<string, JsonElement>> arguments)
    {
        var errors = new Dictionary<string, string[]>();
        if (!tool.ProtocolTool.InputSchema.TryGetProperty("properties", out var properties)
            || tool.Metadata.OfType<MethodInfo>().FirstOrDefault() is not { } method)
        {
            return errors;
        }

        var types = method.GetParameters().ToDictionary(p => p.Name!, p => p.ParameterType);
        foreach (var (name, value) in arguments)
        {
            if (properties.TryGetProperty(name, out var schema) && types.TryGetValue(name, out var type) && !Binds(value, type))
            {
                errors[name] = [Describe(name, schema, value, type)];
            }
        }
        return errors;
    }

    /// <summary>Whether the SDK binds <paramref name="value"/> to a parameter of <paramref name="type"/>, as
    /// <c>AIFunctionFactory</c> does it: passed on as it is when it already is one, else deserialized.</summary>
    public static bool Binds(JsonElement value, Type type)
    {
        if (type.IsInstanceOfType(value))
        {
            return true;
        }
        try
        {
            value.Deserialize(McpToolResults.SerializerOptions.GetTypeInfo(type));
            return true;
        }
        // InvalidOperationException: a string with half of a surrogate pair.
        catch (Exception exception) when (exception is JsonException or InvalidOperationException)
        {
            return false;
        }
    }

    private static string Describe(string subject, JsonElement schema, JsonElement value, Type type)
    {
        switch (SchemaType(schema))
        {
            case "array":
                if (value.ValueKind != JsonValueKind.Array)
                {
                    return $"{subject} must be a list{ItemKind(schema)}.";
                }
                var index = 0;
                foreach (var item in value.EnumerateArray())
                {
                    index++;
                    if (type.GetElementType() is { } itemType && schema.TryGetProperty("items", out var items) && !Binds(item, itemType))
                    {
                        return Describe($"Item {index} of {subject}", items, item, itemType);
                    }
                }
                break;
            case "string":
                return value.ValueKind == JsonValueKind.String
                    ? $"{subject} must be text without broken Unicode characters."
                    : $"{subject} must be text.";
            case "boolean":
                return value.ValueKind == JsonValueKind.String
                    ? $"{subject} must be true or false, without quotes."
                    : $"{subject} must be true or false.";
            case "integer":
                return (Nullable.GetUnderlyingType(type) ?? type) == typeof(int) && IsOutOfRange(value)
                    ? $"{subject} must be a whole number from {int.MinValue} to {int.MaxValue}."
                    : $"{subject} must be a whole number, such as 12.";
            case "number":
                return $"{subject} must be a number.";
        }
        return $"{subject} must have the form the tool's input schema describes.";
    }

    private static string ItemKind(JsonElement schema) => schema.TryGetProperty("items", out var items)
        ? SchemaType(items) switch
        {
            "string" => " of text",
            "integer" => " of whole numbers",
            "number" => " of numbers",
            _ => "",
        }
        : "";

    /// <summary>The schema's "type", without the "null" an optional argument's lists beside it.</summary>
    public static string? SchemaType(JsonElement schema)
    {
        if (schema.ValueKind != JsonValueKind.Object || !schema.TryGetProperty("type", out var type))
        {
            return null;
        }
        return type.ValueKind == JsonValueKind.Array
            ? type.EnumerateArray().Select(t => t.GetString()).FirstOrDefault(t => t != "null")
            : type.GetString();
    }

    private static bool IsOutOfRange(JsonElement value) =>
        value.ValueKind is JsonValueKind.Number or JsonValueKind.String
        && double.TryParse(value.GetRawText().Trim('"'), CultureInfo.InvariantCulture, out var number)
        && number is < int.MinValue or > int.MaxValue;
}
