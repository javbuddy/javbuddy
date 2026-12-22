namespace Javbuddy.Services.Mcp;

internal static class McpHttpContextExtensions
{
    /// <summary>The path prefix the app is served under ("" at a host's root), which the links in tool results start
    /// with.</summary>
    internal static string PathBase(this IHttpContextAccessor http) => http.HttpContext?.Request.PathBase.Value ?? "";
}
