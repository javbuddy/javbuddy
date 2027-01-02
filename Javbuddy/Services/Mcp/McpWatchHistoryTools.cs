using System.ComponentModel;
using Javbuddy.Services.Actors;
using Javbuddy.Services.Api;
using Javbuddy.Services.Common;
using Javbuddy.Services.Movies;
using Javbuddy.Services.Playback;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace Javbuddy.Services.Mcp;

/// <summary>The MCP tool for what was watched, offered only with <c>Mcp__AllowWatchHistory=true</c>. The JSON API has no route
/// for it, on purpose, so the arguments are checked here.</summary>
[McpServerToolType]
public sealed class McpWatchHistoryTools(
    IPlaybackHistoryService history,
    IWatchHistorySettingsService settings,
    IMovieDetailQueryService details,
    IActorService actors,
    IConfiguration configuration)
{
    [McpServerTool(Name = "get_watch_history", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false,
        UseStructuredContent = true, OutputSchemaType = typeof(McpPage<McpPlay>))]
    [Description("What was watched in Javbuddy's own players: each play of a movie or clip, newest first, one page at a time. A movie counts as played after 5 minutes or half its length, a clip after half its length; anything shorter isn't listed. Plays of deleted movies stay, by code, with a null movieId.")]
    public async Task<CallToolResult> GetWatchHistory(
        [Description("Only plays started on this day or later, as 2024-05-01, in the server's time zone (startedAt is in UTC).")] string? from = null,
        [Description("Only plays started on this day or earlier, as 2024-05-01, in the server's time zone.")] string? to = null,
        [Description("Only plays of this movie and its clips, by id.")] int? movieId = null,
        [Description("Only plays with this tracked actor, by id: movies with them in the cast, and clips they are in.")] int? actorId = null,
        [Description("How many to skip (default 0).")] int? skip = null,
        [Description("How many to return (1-100, default 25).")] int? take = null,
        CancellationToken ct = default)
    {
        if (McpWatchHistory.Refusal(configuration) is { } refusal) return McpToolResults.Error(refusal);

        return await McpPaging.WatchPageAsync(take, async t => McpResolvers.UnknownIdIsNotFound(await ListAsync(from, to, movieId, actorId, skip, t, ct)), "play", await McpWatchHistory.RecordingNoteAsync(settings, ct));
    }

    private async Task<ApiOutcome<Page<McpPlay>>> ListAsync(string? from, string? to, int? movieId, int? actorId, int? skip, int take, CancellationToken ct)
    {
        ApiPaging.TryResolve(skip, take, out var resolvedSkip, out var resolvedTake, out var errors);
        // Blank counts as left out, as for list_movies' dates.
        var (first, last) = (from.TrimToNull(), to.TrimToNull());
        ApiMovieOperations.CheckDates("from", first, "to", last, errors);
        if (movieId is { } movie && !await details.ExistsAsync(movie, ct))
        {
            errors["movieId"] = [ApiMovieOperations.UnknownIds("movie", [movie])];
        }
        if (actorId is { } actor && !await actors.ExistsAsync(actor, ct))
        {
            errors["actorId"] = [ApiMovieOperations.UnknownIds("actor", [actor])];
        }
        if (errors.Count > 0) return ApiError.Invalid(errors);

        var filter = new PlayFilter(ApiMovieOperations.ParseDate(first), ApiMovieOperations.ParseDate(last), movieId, actorId);
        var page = await history.ListPlaysAsync(filter, resolvedSkip, resolvedTake, ct);
        return ApiOutcome.Ok(new Page<McpPlay>([.. page.Plays.Select(McpMappers.ToPlay)], page.Total, resolvedSkip, resolvedTake));
    }
}
