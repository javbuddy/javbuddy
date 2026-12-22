using System.Text.Json;
using Javbuddy.Services.Api;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace Javbuddy.Services.Mcp;

/// <summary>Refuses a call that leaves out an argument its tool's input schema requires (or sends null for it), with an
/// invalid-arguments tool error naming it and listing the arguments the tool takes, where the SDK's binding would answer
/// only "An error occurred invoking …". An argument the tool doesn't have is ignored, as the SDK does: some clients
/// (n8n's AI Agent: toolCallId, sessionId, ...) add their own to every call.</summary>
public static class McpRequiredArgumentFilter
{
    public static McpRequestHandler<CallToolRequestParams, CallToolResult> Apply(McpRequestHandler<CallToolRequestParams, CallToolResult> next) =>
        async (context, ct) =>
            context.MatchedPrimitive is McpServerTool tool && Check(tool.ProtocolTool, context.Params?.Arguments) is { } error
                ? McpToolResults.Error(error)
                : await next(context, ct);

    /// <summary>The error for the required arguments of <paramref name="tool"/> that <paramref name="arguments"/> lacks,
    /// or null when it has them all. The text holds only the schema's own names, nothing the caller sent.</summary>
    public static ApiError? Check(Tool tool, IDictionary<string, JsonElement>? arguments)
    {
        if (!tool.InputSchema.TryGetProperty("required", out var required) || required.ValueKind != JsonValueKind.Array)
        {
            return null;
        }
        var missing = required.EnumerateArray()
            .Select(name => name.GetString()!)
            .Where(name => arguments is null || !arguments.TryGetValue(name, out var value) || value.ValueKind == JsonValueKind.Null)
            .ToList();
        if (missing.Count == 0)
        {
            return null;
        }
        var takes = string.Join(", ", tool.InputSchema.GetProperty("properties").EnumerateObject().Select(p => p.Name));
        return new ApiError(
            ApiErrorKind.Invalid,
            $"{tool.Name} requires {string.Join(", ", missing)}; it takes {takes}.",
            missing.ToDictionary(name => name, name => new[] { $"{name} is required." }));
    }
}
