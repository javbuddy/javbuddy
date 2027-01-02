using System.Text.Json;
using Javbuddy.Services.Api;
using ModelContextProtocol.Protocol;

namespace Javbuddy.Services.Mcp;

/// <summary>Finds the arguments a call leaves out (or sends as null) although its tool's input schema requires them.
/// <see cref="McpArgumentFilter"/> refuses such a call, naming them and listing the arguments the tool takes, where the
/// SDK's binding would answer only "An error occurred invoking …".</summary>
public static class McpRequiredArguments
{
    /// <summary>The error for the required arguments of <paramref name="tool"/> that <paramref name="arguments"/> lacks,
    /// or null when it has them all. One in <paramref name="meant"/> was sent under a wrong name, which its own error says, so it
    /// isn't named here. The text holds only the schema's own names, nothing the caller sent.</summary>
    public static ApiError? Check(Tool tool, IDictionary<string, JsonElement>? arguments, IReadOnlySet<string>? meant = null)
    {
        if (!tool.InputSchema.TryGetProperty("required", out var required) || required.ValueKind != JsonValueKind.Array)
        {
            return null;
        }
        var missing = required.EnumerateArray()
            .Select(name => name.GetString()!)
            .Where(name => arguments is null || !arguments.TryGetValue(name, out var value) || value.ValueKind == JsonValueKind.Null)
            .Where(name => meant?.Contains(name) != true)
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
