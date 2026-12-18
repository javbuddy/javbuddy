using Javbuddy.Services.Api;
using Javbuddy.Services.Infrastructure;

namespace Javbuddy.Services.Mcp;

/// <summary>Reads the MCP server's switches, environment only like the API key: <c>Mcp:Enabled</c> (env
/// <c>Mcp__Enabled</c>, default true) and <c>Mcp:AllowDestructive</c> (env <c>Mcp__AllowDestructive</c>, default
/// false). A value that isn't true or false counts as unset. The server needs the API key too: without
/// <c>Api__Key</c> it is off whatever <c>Mcp__Enabled</c> says.</summary>
public static class McpEnvConfig
{
    /// <summary>Whether <c>/mcp</c> is served: an API key is set and <c>Mcp:Enabled</c> isn't false.</summary>
    public static bool IsEnabled(IConfiguration configuration) =>
        ApiEnvConfig.GetKey(configuration) is not null && (EnvConfig.GetBool(configuration, "Mcp:Enabled") ?? true);

    /// <summary>Whether the tools that act on qBittorrent (grab_release, remove_download) are offered; the
    /// registration reads this so they can only ever be added behind it.</summary>
    public static bool AllowDestructive(IConfiguration configuration) =>
        EnvConfig.GetBool(configuration, "Mcp:AllowDestructive") ?? false;
}
