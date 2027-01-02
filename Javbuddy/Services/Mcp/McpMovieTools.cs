using System.ComponentModel;
using Javbuddy.Services.Actors;
using Javbuddy.Services.Api;
using Javbuddy.Services.Movies;
using Javbuddy.Services.Nfo;
using Javbuddy.Services.Playback;
using Javbuddy.Services.Scenes;
using Javbuddy.Services.Tags;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace Javbuddy.Services.Mcp;

/// <summary>MCP read tools for the library's movies and clips. Thin over the services and the shared
/// <see cref="ApiMovieOperations"/>/<see cref="ApiClipOperations"/> the REST routes use, returning the same
/// contracts.</summary>
[McpServerToolType]
public sealed class McpMovieTools(
    ISearchService search,
    ILibraryCodeStatusService statuses,
    ILibraryCodeMatcher matcher,
    IMovieLookupService lookup,
    IMovieDetailQueryService details,
    IMovieGridQueryService grid,
    IMovieClipService clips,
    ISceneWallQueryService wall,
    INfoSyncService nfo,
    IMovieCleanupService cleanup,
    ITagService tags,
    IActorService actors,
    IWatchHistorySettingsService watchHistory,
    IConfiguration configuration)
{
    [McpServerTool(Name = "search_library", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false,
        UseStructuredContent = true, OutputSchemaType = typeof(SearchResponse))]
    [Description("Search the library as the header search box does: movies by code or title, and actors by name, Japanese name or alias. Hyphens and spaces in a code are ignored. The movie whose code was given comes first, then codes and names starting with the text. movieTotal and actorTotal count all matches, also those take leaves out.")]
    public async Task<CallToolResult> SearchLibrary(
        [Description("The text to look for.")] string query,
        [Description("The most movies, and the most actors, to return (1-50, default 10).")] int? take = null,
        CancellationToken ct = default) =>
        McpToolResults.From(
            await ApiSystemOperations.SearchAsync(query, take, search, ct),
            r => $"{r.Movies.Count} of {McpSummary.Count(r.MovieTotal, "movie")} and {r.Actors.Count} of {McpSummary.Count(r.ActorTotal, "actor")} match \"{McpSummary.Name(query)}\".");

    [McpServerTool(Name = "check_codes", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false,
        UseStructuredContent = true, OutputSchemaType = typeof(CodeStatusResponse))]
    [Description("The library status of up to 500 release codes at once: got, wanted, downloading, deleted or untracked. One entry per code, in order. Codes match ignoring case, hyphens, zero-padding and distributor prefixes (matchedCode says what each matched); text that isn't a code comes back untracked.")]
    public async Task<CallToolResult> CheckCodes(
        [Description("The codes to check, e.g. [\"VLVO-135\", \"118vlvo00135\"].")] string[] codes,
        CancellationToken ct = default) =>
        McpToolResults.From(
            await ApiMovieOperations.GetStatusesAsync(codes, statuses, ct),
            r => string.Join(", ", r.Items.GroupBy(i => i.Status).Select(g => $"{g.Count()} {ApiEnum.Name(g.Key)}")) + ".");

    [McpServerTool(Name = "parse_release_title", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false,
        UseStructuredContent = true, OutputSchemaType = typeof(ParseResult))]
    [Description("Find the release code in a release or file name (e.g. \"[Group] VLVO-135 1080p.mp4\") and say whether the library has it, as check_codes would.")]
    public async Task<CallToolResult> ParseReleaseTitle(
        [Description("The release or file name.")] string title,
        CancellationToken ct = default) =>
        McpToolResults.From(
            await ApiSystemOperations.ParseAsync(title, statuses, ct),
            r => r.Code is null ? "No release code found." : $"{McpSummary.Name(r.Code)}: {ApiEnum.Name(r.Status)}{(r.MatchedCode is { } m && m != r.Code ? $" (as {McpSummary.Name(m)})" : "")}.");

    [McpServerTool(Name = "lookup_movie", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = true,
        UseStructuredContent = true, OutputSchemaType = typeof(MovieLookup))]
    [Description("A release's metadata by code (title, studio, release date, cast, cover) without adding it: from the r18.dev dump, else javinizer-go. Adding the movie doesn't take metadata from the dump, so it can find something else, or nothing. Also says whether the library already has it, and its status as check_codes gives it: deleted is a movie that was removed from the library. Writes nothing.")]
    public async Task<CallToolResult> LookupMovie(
        [Description("The release code, e.g. VLVO-135.")] string code,
        CancellationToken ct = default) =>
        McpToolResults.From(
            await ApiMovieOperations.LookupAsync(code, lookup, matcher, ct),
            r => $"{McpSummary.Name(r.Code)}: {McpSummary.Title(r.Title)}{(r.Tracked ? ", already in the library" : r.Status == CodeLibraryStatus.Deleted ? ", deleted from the library" : ", not in the library")}.");

    [McpServerTool(Name = "list_movies", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false,
        UseStructuredContent = true, OutputSchemaType = typeof(McpPage<MovieSummary>))]
    [Description("The library's movies matching the filters, one page at a time (as the Movies page lists them). Wanted movies (tracked, not owned yet, downloading ones included) are status=wanted; for the oldest release first add sort=release and desc=false (undated ones come last). For the wanted movies that are already out, add releasedTo with today's date. list_filter_options has the studios and genres to filter by.")]
    public async Task<CallToolResult> ListMovies(
        [Description("wanted or got.")] ApiMovieStatus? status = null,
        [Description("Text in the code (hyphens and spaces ignored) or title.")] string? query = null,
        [Description("A studio's whole name, ignoring case (a value of list_filter_options).")] string? studio = null,
        [Description("A genre (a value of list_filter_options): a tag name, or \"Parent##Name\" for a subtag; a parent also matches its subtags.")] string? genre = null,
        [Description("Only movies with this tracked actor in the cast, by id.")] int? actorId = null,
        [Description("Only movies with this tracked actor, by name (instead of actorId).")] string? actorName = null,
        [Description("Only movies with this tag, by id (id in list_tags or list_actor_tags; a parent tag also matches its subtags).")] int? tagId = null,
        [Description("Only movies with this tag, by exact name (instead of tagId; not for an actor tag).")] string? tagName = null,
        [Description("true for favorites only, false for the others; leave out for all movies.")] bool? favorite = null,
        [Description("Only movies released on this day or later, as 2024-05-01. Undated movies never match.")] string? releasedFrom = null,
        [Description("Only movies released on this day or earlier, as 2024-05-01. Undated movies never match.")] string? releasedTo = null,
        [Description("Only movies whose .nfo drift, as last recorded (by a rescan, for example), is this; any is every kind but none.")] McpNfoDrift? nfoDrift = null,
        [Description("Needs Mcp__AllowWatchHistory=true, else the call is refused. true for movies that were played, or a clip of them; false for the others.")] bool? watched = null,
        [Description("added (default), code, size, bitrate, status, release, runtime, favorites, scenes, highlights, apexes or cast.")] McpMovieSort? sort = null,
        [Description("Descending. Left out, code and status sort ascending (A-Z, wanted first) and every other sort descending (newest, largest or most first), whether sort is sent or left out.")] bool? desc = null,
        [Description("How many to skip (default 0).")] int? skip = null,
        [Description("How many to return (1-100, default 25).")] int? take = null,
        CancellationToken ct = default)
    {
        if (watched is not null && McpWatchHistory.Refusal(configuration) is { } refusal) return McpToolResults.Error(refusal);
        var filter = await McpResolvers.ResolveFilterAsync(actorId, actorName, tagId, tagName, actors, tags, ct);
        if (!filter.IsSuccess) return McpToolResults.Error(filter.Error);
        return await McpPaging.WatchPageAsync(
            take,
            async t =>
            {
                var page = McpResolvers.UnknownIdIsNotFound(await ApiMovieOperations.ListAsync(
                    new MovieListQuery(
                        McpResolvers.Name(status), query, studio, genre, filter.Value.ActorId, filter.Value.TagId, favorite, McpResolvers.Name(sort), desc, skip, t,
                        releasedFrom, releasedTo, McpMappers.ToApiNfoDrifts(nfoDrift), watched),
                    grid, actors, tags, ct));
                // A studio or genre no movie has finds none, so there is nothing to look up for a page with movies.
                return page is { IsSuccess: true, Value.Total: 0 } && await McpResolvers.CheckFilterNamesAsync(studio, genre, grid, ct) is { } unknown ? unknown : page;
            },
            "movie",
            watched is null ? null : await McpWatchHistory.RecordingNoteAsync(watchHistory, ct),
            filter.Value.ActorNote);
    }

    [McpServerTool(Name = "list_filter_options", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false,
        UseStructuredContent = true, OutputSchemaType = typeof(Page<FilterOption>))]
    [Description("The studios, genres or video codecs of the library's movies, with how many movies have each, most used first, one page at a time. list_movies takes a studio or genre value as it is and, without another filter, finds movieCount movies (a parent genre counts its subtags' movies too). The codecs, of each movie's primary version, are only for information: no tool filters by codec. Actor tags are in list_actor_tags.")]
    public async Task<CallToolResult> ListFilterOptions(
        [Description("studio, genre or codec.")] FilterOptionKind kind,
        [Description("Text in the value, ignoring case. A subtag's value is \"Parent##Name\", so its parent's name finds it too.")] string? query = null,
        [Description("How many to skip (default 0).")] int? skip = null,
        [Description("How many to return (1-100, default 25).")] int? take = null,
        CancellationToken ct = default) =>
        await McpPaging.PageAsync(take, t => ApiMovieOperations.ListFilterOptionsAsync(kind, query, skip, t, grid, ct), ApiEnum.Name(kind));

    [McpServerTool(Name = "list_cleanup_queue", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false,
        UseStructuredContent = true, OutputSchemaType = typeof(CleanupQueue))]
    [Description("The owned movies the Cleanup page would go through to decide what to delete, with their sizes, one page at a time. Snoozed and blacklisted movies are left out, and so are a favorite actor's unless you ask for an actor. Favorite movies are included and marked (isFavorite). cumulativeSizeBytes adds up the sizes from the start of the queue, so to free 200 GB, take the movies up to where it reaches that. This deletes nothing. review_movie can take movies out of the queue; then list again from the start, or lower skip by the number taken out. Files are deleted on the Cleanup page of the web UI; delete_movie (only with Mcp__AllowDestructive=true) keeps them.")]
    public async Task<CallToolResult> ListCleanupQueue(
        [Description("largest (default; unknown sizes last) or oldest (the earliest added first).")] McpCleanupOrder? order = null,
        [Description("Only movies with this tracked actor, also a favorite one, by id.")] int? actorId = null,
        [Description("Only movies with this tracked actor, by name (instead of actorId).")] string? actorName = null,
        [Description("Only movies never marked reviewed (default false).")] bool? unreviewedOnly = null,
        [Description("How many to skip (default 0).")] int? skip = null,
        [Description("How many to return (1-100, default 25).")] int? take = null,
        CancellationToken ct = default)
    {
        var resolvedTake = McpPaging.ResolveTake(take);
        if (!resolvedTake.IsSuccess) return McpToolResults.Error(resolvedTake.Error);
        var filter = await McpResolvers.ResolveFilterAsync(actorId, actorName, tagId: null, tagName: null, actors, tags, ct);
        if (!filter.IsSuccess) return McpToolResults.Error(filter.Error);
        return McpToolResults.From(
            McpResolvers.UnknownIdIsNotFound(
                await ApiMovieOperations.GetCleanupQueueAsync(McpResolvers.Name(order), filter.Value.ActorId, unreviewedOnly, skip, resolvedTake.Value, cleanup, actors, ct)),
            q => McpSummary.WithNote(
                $"{q.Items.Count} of {McpSummary.Count(q.Total, "movie")} in the Cleanup queue (from {q.Skip}). The whole queue is {McpSummary.Size(q.TotalSizeBytes)}"
                    + (q.Items.Count > 0 ? $", and {McpSummary.Size(q.Items[^1].CumulativeSizeBytes)} up to the last movie here." : ".")
                    + FavoritesNote(q.Items.Count(m => m.IsFavorite)),
                filter.Value.ActorNote));

        static string FavoritesNote(int count) => count == 0 ? "" : $" {count} of these {(count == 1 ? "is a favorite" : "are favorites")}.";
    }

    [McpServerTool(Name = "get_movie", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false,
        UseStructuredContent = true, OutputSchemaType = typeof(MovieDetail))]
    [Description("One movie with its metadata, tags, cast, versions (files) and flags, by movieId or by code. A code matches ignoring case, hyphens, zero-padding and distributor prefixes; matchedCode says what it matched.")]
    public async Task<CallToolResult> GetMovie(
        [Description("The movie's id (id in movie results).")] int? movieId = null,
        [Description("The movie's code, instead of movieId.")] string? code = null,
        CancellationToken ct = default)
    {
        var resolved = await McpResolvers.ResolveMovieAsync(movieId, code, matcher, details, ct);
        if (!resolved.IsSuccess) return McpToolResults.Error(resolved.Error);
        var movie = await ApiMovieOperations.ToDetailAsync(resolved.Value.Movie, resolved.Value.MatchedCode, details, ct);
        return McpToolResults.Ok(movie, MovieSummaryLine(movie));
    }

    [McpServerTool(Name = "get_movie_nfo_status", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false,
        UseStructuredContent = true, OutputSchemaType = typeof(NfoStatus))]
    [Description("The movie's .nfo file checked against Javbuddy's metadata (nfoDrift: which side changed; and conflicts), with the .nfo Javbuddy would write. Changes nothing: neither the .nfo nor the drift recorded on the movie.")]
    public async Task<CallToolResult> GetMovieNfoStatus(
        [Description("The movie's id (id in movie results).")] int? movieId = null,
        [Description("The movie's code, instead of movieId.")] string? code = null,
        CancellationToken ct = default)
    {
        var resolved = await McpResolvers.ResolveMovieAsync(movieId, code, matcher, details, ct);
        if (!resolved.IsSuccess) return McpToolResults.Error(resolved.Error);
        var movie = resolved.Value.Movie;
        return McpToolResults.From(
            await ApiMovieOperations.GetNfoStatusAsync(movie.Id, record: false, nfo, ct),
            s => $"{McpSummary.Name(movie.Code)}: {DriftText(s.NfoDrift)}{(s.HasConflict ? ", with a conflict" : "")}.");
    }

    [McpServerTool(Name = "get_movie_clips", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false,
        UseStructuredContent = true, OutputSchemaType = typeof(MovieClipList))]
    [Description("A movie's scenes, highlights and apexes, with their time ranges, tags (own, inherited, rolled up), actors and media URLs.")]
    public async Task<CallToolResult> GetMovieClips(
        [Description("The movie's id (id in movie results).")] int? movieId = null,
        [Description("The movie's code, instead of movieId.")] string? code = null,
        CancellationToken ct = default)
    {
        var resolved = await McpResolvers.ResolveMovieAsync(movieId, code, matcher, details, ct);
        if (!resolved.IsSuccess) return McpToolResults.Error(resolved.Error);
        var movie = resolved.Value.Movie;
        return McpToolResults.From(
            await ApiClipOperations.GetMovieClipsAsync(movie.Id, details, clips, ct),
            c => $"{McpSummary.Name(movie.Code)}: {McpSummary.Count(c.Scenes.Count, "scene")}, {McpSummary.Count(c.Highlights.Count, "highlight")}, {McpSummary.Count(c.Apexes.Count, "apex", "apexes")}.");
    }

    [McpServerTool(Name = "find_clips", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false,
        UseStructuredContent = true, OutputSchemaType = typeof(Page<ClipSummary>))]
    [Description("Clips of one kind (scene, highlight or apex) across the library, as the Scenes wall lists them, one page at a time.")]
    public async Task<CallToolResult> FindClips(
        [Description("scene, highlight or apex.")] ClipType kind,
        [Description("Only clips with this tracked actor (their own, else inherited), by id.")] int? actorId = null,
        [Description("Only clips with this tracked actor, by name (instead of actorId).")] string? actorName = null,
        [Description("Only clips with this tag, by id (id in list_tags or list_actor_tags; a parent tag also matches its subtags).")] int? tagId = null,
        [Description("Only clips with this tag, by exact name (instead of tagId; not for an actor tag).")] string? tagName = null,
        [Description("Only this movie's clips, by movie id.")] int? movieId = null,
        [Description("true for favorites only, false for the others; leave out for all clips.")] bool? favorite = null,
        [Description("release (the movie's release date, newest first; default) or added.")] McpClipSort? sort = null,
        [Description("How many to skip (default 0).")] int? skip = null,
        [Description("How many to return (1-100, default 25).")] int? take = null,
        CancellationToken ct = default)
    {
        var filter = await McpResolvers.ResolveFilterAsync(actorId, actorName, tagId, tagName, actors, tags, ct);
        if (!filter.IsSuccess) return McpToolResults.Error(filter.Error);
        return await McpPaging.PageAsync(
            take,
            async t => McpResolvers.UnknownIdIsNotFound(
                await ApiClipOperations.ListAsync(new ClipListQuery(ApiEnum.Name(kind), filter.Value.ActorId, filter.Value.TagId, movieId, favorite, McpResolvers.Name(sort), skip, t), wall, details, actors, tags, ct)),
            "clip",
            _ => Task.FromResult(filter.Value.ActorNote));
    }

    private static string MovieSummaryLine(MovieDetail movie) =>
        $"{McpSummary.Name(movie.Code)} (id {movie.Id}): {McpSummary.Title(movie.Title)}, {ApiEnum.Name(movie.Status)}{(movie.IsFavorite ? ", favorite" : "")}.";

    private static string DriftText(ApiNfoDrift drift) => drift switch
    {
        ApiNfoDrift.None => "no .nfo drift",
        ApiNfoDrift.JavbuddyChanged => "changed in Javbuddy since the .nfo was written",
        ApiNfoDrift.ExternalEdit => "the .nfo was edited outside Javbuddy",
        ApiNfoDrift.BothChanged => "the .nfo and Javbuddy's metadata both changed",
        ApiNfoDrift.Unreadable => "the .nfo can't be read",
        _ => throw new ArgumentOutOfRangeException(nameof(drift), drift, null),
    };
}
