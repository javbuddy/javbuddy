using System.Text.Json;
using Javbuddy.Services.Api;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace Javbuddy.Services.Mcp;

/// <summary>Checks every closed-set argument against the <c>enum</c> its tool's input schema lists, before the tool
/// runs. The schema's exact names are the contract; a name in another case or with spaces around it is still taken,
/// as the tools took these arguments when they were strings, and passed on as the schema spells it. Anything else (a
/// number, an unknown name) is an invalid-arguments tool error naming the argument and its values, where the SDK's
/// binding would answer only "An error occurred invoking …" (and would read a number as a member).</summary>
public static class McpEnumArgumentFilter
{
    public static McpRequestHandler<CallToolRequestParams, CallToolResult> Apply(McpRequestHandler<CallToolRequestParams, CallToolResult> next) =>
        async (context, ct) =>
        {
            if (context.MatchedPrimitive is McpServerTool tool && context.Params?.Arguments is { Count: > 0 } arguments)
            {
                var checkedArguments = Check(tool.ProtocolTool.InputSchema, arguments);
                if (!checkedArguments.IsSuccess)
                {
                    return McpToolResults.Error(checkedArguments.Error);
                }
                context.Params.Arguments = checkedArguments.Value;
            }
            return await next(context, ct);
        };

    /// <summary>The arguments with each enum value spelled as <paramref name="inputSchema"/> lists it, or the first
    /// argument whose value isn't one of them. A null is left to the schema's own <c>enum</c>, which lists it for an
    /// optional argument.</summary>
    public static ApiOutcome<IDictionary<string, JsonElement>> Check(JsonElement inputSchema, IDictionary<string, JsonElement> arguments)
    {
        if (!inputSchema.TryGetProperty("properties", out var properties) || properties.ValueKind != JsonValueKind.Object)
        {
            return ApiOutcome.Ok(arguments);
        }

        var result = new Dictionary<string, JsonElement>(arguments);
        foreach (var (name, value) in arguments)
        {
            if (!properties.TryGetProperty(name, out var property))
            {
                continue;
            }
            if (Names(property) is { } names)
            {
                if (Normalize(value, names) is not { } normalized)
                {
                    return Invalid(name, names, list: false);
                }
                result[name] = normalized;
            }
            else if (property.TryGetProperty("items", out var items) && Names(items) is { } itemNames && value.ValueKind == JsonValueKind.Array)
            {
                var normalizedItems = new List<JsonElement>();
                foreach (var item in value.EnumerateArray())
                {
                    if (Normalize(item, itemNames) is not { } normalized)
                    {
                        return Invalid(name, itemNames, list: true);
                    }
                    normalizedItems.Add(normalized);
                }
                result[name] = JsonSerializer.SerializeToElement(normalizedItems);
            }
        }
        return ApiOutcome.Ok<IDictionary<string, JsonElement>>(result);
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
        if (value.ValueKind != JsonValueKind.String)
        {
            return null;
        }
        var text = value.GetString()!.Trim();
        var match = names.Values.FirstOrDefault(n => string.Equals(n, text, StringComparison.Ordinal))
            ?? names.Values.FirstOrDefault(n => string.Equals(n, text, StringComparison.OrdinalIgnoreCase));
        return match is null ? null : JsonSerializer.SerializeToElement(match);
    }

    private static ApiError Invalid(string name, (IReadOnlyList<string> Values, bool AllowsNull) names, bool list) =>
        ApiError.Invalid(name, list
            ? $"Each of {name} must be one of {string.Join(", ", names.Values)}."
            : $"{name} must be one of {string.Join(", ", names.Values)}.");
}
