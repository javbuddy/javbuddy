using Javbuddy.Services.Api;
using Javbuddy.Services.Playback;

namespace Javbuddy.Services.Mcp;

/// <summary>What everything about the watch history has in common over MCP: get_watch_history, and the arguments of other
/// tools that tell what was watched (list_movies' <c>watched</c>, get_library_statistics' area <c>watched</c>).</summary>
public static class McpWatchHistory
{
    private const string NotAllowed = "What was watched is not available here. It needs Mcp__AllowWatchHistory=true in Javbuddy's environment and a restart.";

    private const string RecordingOff = "Javbuddy's watch history is switched off, so nothing is being recorded now; this goes by what was recorded before.";

    /// <summary>The error for all of them while <c>Mcp:AllowWatchHistory</c> is off; null when it is on. A tool asks this
    /// before it reads anything, and for each call: appsettings.json is read again when it changes, while get_watch_history
    /// stays registered until a restart. An argument stays in its tool's schema either way, so the contract is the same with
    /// each setting, and an assistant that uses it learns what it takes instead of having it ignored as unknown.</summary>
    public static ApiError? Refusal(IConfiguration configuration) =>
        McpEnvConfig.AllowWatchHistory(configuration) ? null : ApiError.Unavailable(NotAllowed);

    /// <summary>What a result says when plays aren't recorded any more; null while they are.</summary>
    public static async Task<string?> RecordingNoteAsync(IWatchHistorySettingsService settings, CancellationToken ct) =>
        await settings.IsEnabledAsync(ct) ? null : RecordingOff;
}
