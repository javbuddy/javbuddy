using System.Text.Json;
using Javbuddy.Services.Api;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace Javbuddy.Services.Mcp;

/// <summary>Checks a call's argument names against its tool's input schema before the tool runs: an argument the tool
/// doesn't have, or a required one left out (or null), is an invalid-arguments tool error naming it. Without this the
/// SDK ignores an unknown argument, so a misspelled optional one (a filter, move_actor_photo's albumId) would silently
/// act as if it had been left out, and answers a missing required one only with "An error occurred invoking …".</summary>
public static class McpArgumentNameFilter
{
    public static McpRequestHandler<CallToolRequestParams, CallToolResult> Apply(McpRequestHandler<CallToolRequestParams, CallToolResult> next) =>
        async (context, ct) =>
            context.MatchedPrimitive is McpServerTool tool && Check(tool.ProtocolTool, context.Params?.Arguments) is { } error
                ? McpToolResults.Error(error)
                : await next(context, ct);

    /// <summary>Why <paramref name="arguments"/> aren't <paramref name="tool"/>'s, or null when they are.</summary>
    public static ApiError? Check(Tool tool, IDictionary<string, JsonElement>? arguments)
    {
        var schema = tool.InputSchema;
        List<string> known = schema.TryGetProperty("properties", out var properties) && properties.ValueKind == JsonValueKind.Object
            ? [.. properties.EnumerateObject().Select(p => p.Name)]
            : [];

        var unknown = arguments?.Keys.Where(name => !known.Contains(name)).ToList() ?? [];
        if (unknown.Count > 0)
        {
            var takes = known.Count > 0 ? $"takes {string.Join(", ", known)}" : "takes no arguments";
            return Invalid(unknown, $"{tool.Name} has no argument named {string.Join(", ", unknown)}; it {takes}.");
        }

        if (!schema.TryGetProperty("required", out var required) || required.ValueKind != JsonValueKind.Array)
        {
            return null;
        }
        var missing = required.EnumerateArray()
            .Select(name => name.GetString()!)
            .Where(name => arguments is null || !arguments.TryGetValue(name, out var value) || value.ValueKind == JsonValueKind.Null)
            .ToList();
        return missing.Count == 0
            ? null
            : Invalid(missing, $"{tool.Name} requires {string.Join(", ", missing)}.");
    }

    // One message for all of them, and each name listed as an argument the error points at.
    private static ApiError Invalid(List<string> names, string message) => ApiError.Invalid(string.Join(", ", names), message);
}
