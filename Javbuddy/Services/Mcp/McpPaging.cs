using Javbuddy.Services.Api;
using ModelContextProtocol.Protocol;

namespace Javbuddy.Services.Mcp;

/// <summary>The MCP list tools' <c>take</c>: smaller than the REST API's (<see cref="ApiPaging"/>, up to 500), so one
/// page fits in an assistant's context and under a client's tool-output limit. <c>skip</c> is checked by the shared
/// operation, as for REST.</summary>
public static class McpPaging
{
    public const int DefaultTake = 25;
    public const int MaxTake = 100;

    /// <summary>The take to pass on (<see cref="DefaultTake"/> when left out), or the error for one out of range.</summary>
    public static ApiOutcome<int> ResolveTake(int? take) => take switch
    {
        null => ApiOutcome.Ok(DefaultTake),
        < 1 or > MaxTake => ApiError.Invalid("take", $"take must be between 1 and {MaxTake}."),
        { } value => ApiOutcome.Ok(value),
    };

    /// <summary>A page listed with the resolved take, as <see cref="McpToolResults.FromPage{T}"/>, or the take's
    /// error.</summary>
    public static async Task<CallToolResult> PageAsync<T>(int? take, Func<int, Task<ApiOutcome<Page<T>>>> list, string what)
    {
        var resolved = ResolveTake(take);
        return !resolved.IsSuccess ? McpToolResults.Error(resolved.Error) : McpToolResults.FromPage(await list(resolved.Value), what);
    }
}
