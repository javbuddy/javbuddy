using Javbuddy.Services.Api;
using Javbuddy.Services.Infrastructure;

namespace Javbuddy.Services.Mcp;

/// <summary>Reads the MCP server's settings, environment only like the API key: <c>Mcp:Key</c> (env <c>Mcp__Key</c>),
/// <c>Mcp:Enabled</c> (env <c>Mcp__Enabled</c>, default true), <c>Mcp:AllowDestructive</c> (env
/// <c>Mcp__AllowDestructive</c>, default false) and <c>Mcp:AllowWatchHistory</c> (env <c>Mcp__AllowWatchHistory</c>,
/// default false). A switch value that isn't true or false counts as unset. The server
/// needs a key: <c>Mcp__Key</c> when set (then <c>/mcp</c> accepts only it, and <c>/api/v1</c> never does), otherwise
/// <c>Api__Key</c>; with neither it is off whatever <c>Mcp__Enabled</c> says.</summary>
public static class McpEnvConfig
{
    /// <summary>The MCP-only key from <c>Mcp:Key</c>, trimmed; null when unset or blank.</summary>
    public static string? GetKey(IConfiguration configuration)
    {
        var key = configuration["Mcp:Key"];
        return string.IsNullOrWhiteSpace(key) ? null : key.Trim();
    }

    /// <summary>The one key <c>/mcp</c> accepts: <c>Mcp:Key</c> when set, otherwise the REST API's <c>Api:Key</c>
    /// (which then also grants the whole JSON API); null when neither is set.</summary>
    public static string? GetEffectiveKey(IConfiguration configuration) =>
        GetKey(configuration) ?? ApiEnvConfig.GetKey(configuration);

    /// <summary>Whether <c>/mcp</c> is served: a key for it is set (<c>Mcp:Key</c> or <c>Api:Key</c>) and
    /// <c>Mcp:Enabled</c> isn't false.</summary>
    public static bool IsEnabled(IConfiguration configuration) =>
        GetEffectiveKey(configuration) is not null && !IsSwitchedOff(configuration);

    /// <summary>Whether <c>Mcp:Enabled</c> is false, which keeps <c>/mcp</c> off whatever keys are set.</summary>
    public static bool IsSwitchedOff(IConfiguration configuration) => EnvConfig.GetBool(configuration, "Mcp:Enabled") == false;

    /// <summary>Whether the key <c>/mcp</c> accepts also opens the whole JSON API: <c>Mcp:Key</c> is unset, or the same as
    /// <c>Api:Key</c>. <c>Mcp:AllowDestructive</c> then doesn't limit what its holder can do.</summary>
    public static bool OpensJsonApi(IConfiguration configuration) =>
        ApiEnvConfig.GetKey(configuration) is { } apiKey && GetEffectiveKey(configuration) is { } mcpKey && ApiKeyAuthentication.KeysMatch(mcpKey, apiKey);

    /// <summary>Whether the destructive tools (McpEndpoints.DestructiveToolTypes) are offered; the registration reads
    /// this so they can only ever be added behind it.</summary>
    public static bool AllowDestructive(IConfiguration configuration) =>
        EnvConfig.GetBool(configuration, "Mcp:AllowDestructive") ?? false;

    /// <summary>Whether the tools may say what was watched. The registration reads this for the tools that are about nothing
    /// else (McpEndpoints.WatchHistoryToolTypes), <see cref="McpWatchHistory.Refusal"/> for each call of them and of the
    /// arguments of other tools. Apart from <see cref="AllowDestructive"/>: neither brings the other.</summary>
    public static bool AllowWatchHistory(IConfiguration configuration) =>
        EnvConfig.GetBool(configuration, "Mcp:AllowWatchHistory") ?? false;

    /// <summary>Startup warnings about the API and MCP keys: one for each key shorter than
    /// <see cref="ApiEnvConfig.MinKeyLength"/>, and one when <c>Mcp:Key</c> is the same as <c>Api:Key</c>, since
    /// then the MCP client's key also opens the whole JSON API and the separate key protects nothing. Never contains
    /// either key.</summary>
    public static IReadOnlyList<string> FindKeyProblems(IConfiguration configuration)
    {
        var mcpKey = GetKey(configuration);
        var apiKey = ApiEnvConfig.GetKey(configuration);
        List<string> problems = [];
        foreach (var (name, key) in new[] { ("Api__Key", apiKey), ("Mcp__Key", mcpKey) })
        {
            if (key?.Length < ApiEnvConfig.MinKeyLength)
            {
                problems.Add($"{name} is shorter than {ApiEnvConfig.MinKeyLength} characters, so it could be guessed. It still works; better use a long random one, for example the output of: openssl rand -hex 32");
            }
        }
        if (mcpKey is not null && apiKey is not null && ApiKeyAuthentication.KeysMatch(mcpKey, apiKey))
        {
            problems.Add("Mcp__Key is the same as Api__Key, so the MCP client's key also opens the whole JSON API (including deleting a movie's folder), and Mcp__AllowDestructive=false doesn't stop it. Set Mcp__Key to a different value.");
        }
        return problems;
    }
}
