using System.ComponentModel;
using Javbuddy.Services.Actors;
using Javbuddy.Services.Api;
using Javbuddy.Services.Movies;
using Javbuddy.Services.Nfo;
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
    IHttpContextAccessor http,
    ISearchService search,
    ILibraryCodeStatusService statuses,
    ILibraryCodeMatcher matcher,
    IMovieLookupService lookup,
    IMovieDetailQueryService details,
    IMovieGridQueryService grid,
    IMovieClipService clips,
    ISceneWallQueryService wall,
    INfoSyncService nfo,
    ITagService tags,
    IActorService actors)
{
    private string PathBase => http.PathBase();

    [McpServerTool(Name = "search_library", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false,
        UseStructuredContent = true, OutputSchemaType = typeof(SearchResponse))]
    [Description("Search the library as the header search box does: movies by code or title and actors by name, prefix matches first.")]
    public async Task<CallToolResult> SearchLibrary(
        [Description("The text to look for.")] string query,
        [Description("The most movies, and the most actors, to return (1-50, default 10).")] int? take = null,
        CancellationToken ct = default) =>
        McpToolResults.From(
            await ApiSystemOperations.SearchAsync(query, take, search, PathBase, ct),
            r => $"{r.Movies.Count} movies and {r.Actors.Count} actors match \"{query.Trim()}\".");

    [McpServerTool(Name = "check_codes", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false,
        UseStructuredContent = true, OutputSchemaType = typeof(CodeStatusResponse))]
    [Description("The library status of up to 500 release codes at once: got, wanted, downloading, deleted or untracked, one entry per code in order. Codes match ignoring case, hyphens, zero-padding and distributor prefixes (matchedCode says what each matched); text that isn't a code comes back untracked.")]
    public async Task<CallToolResult> CheckCodes(
        [Description("The codes to check, e.g. [\"ABP-123\", \"118abp00123\"].")] string[] codes,
        CancellationToken ct = default) =>
        McpToolResults.From(
            await ApiMovieOperations.GetStatusesAsync(codes, statuses, PathBase, ct),
            r => string.Join(", ", r.Items.GroupBy(i => i.Status).Select(g => $"{g.Count()} {ApiEnum.Name(g.Key)}")) + ".");

    [McpServerTool(Name = "parse_release_title", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false,
        UseStructuredContent = true, OutputSchemaType = typeof(ParseResult))]
    [Description("Find the release code in a release or file name (e.g. \"[Group] ABP-123 1080p.mp4\") and say whether the library has it, as check_codes would.")]
    public async Task<CallToolResult> ParseReleaseTitle(
        [Description("The release or file name.")] string title,
        CancellationToken ct = default) =>
        McpToolResults.From(
            await ApiSystemOperations.ParseAsync(title, statuses, ct),
            r => r.Code is null ? "No release code found." : $"{r.Code}: {ApiEnum.Name(r.Status)}{(r.MatchedCode is { } m && m != r.Code ? $" (as {m})" : "")}.");

    [McpServerTool(Name = "lookup_movie", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = true,
        UseStructuredContent = true, OutputSchemaType = typeof(MovieLookup))]
    [Description("A release's metadata by code (title, studio, release date, cast, cover) without adding it: from the r18.dev dump, else javinizer-go. Also says whether the library already has it. Writes nothing.")]
    public async Task<CallToolResult> LookupMovie(
        [Description("The release code.")] string code,
        CancellationToken ct = default) =>
        McpToolResults.From(
            await ApiMovieOperations.LookupAsync(code, lookup, PathBase, ct),
            r => $"{r.Code}: {r.Title ?? "(no title)"}{(r.Tracked ? ", already in the library" : ", not in the library")}.");

    [McpServerTool(Name = "list_movies", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false,
        UseStructuredContent = true, OutputSchemaType = typeof(Page<MovieSummary>))]
    [Description("The library's movies matching the filters, one page at a time (as the Movies page lists them).")]
    public async Task<CallToolResult> ListMovies(
        [Description("wanted or got.")] ApiMovieStatus? status = null,
        [Description("Text in the code or title.")] string? text = null,
        [Description("An exact studio name.")] string? studio = null,
        [Description("A genre: a tag name, or \"Parent##Name\" for a subtag; a parent also matches its subtags.")] string? genre = null,
        [Description("Only movies with this tracked actor in the cast, by id.")] int? actorId = null,
        [Description("Only movies with this tracked actor, by name (instead of actorId).")] string? actorName = null,
        [Description("Only movies with this tag, by id (a parent tag also matches its subtags).")] int? tagId = null,
        [Description("Only movies with this tag, by exact name (instead of tagId).")] string? tagName = null,
        [Description("true for favorites only, false for the others; leave out for all movies.")] bool? favorite = null,
        [Description("added (default), title, code, size, bitrate, status, release, runtime, favorites, scenes, highlights, apexes or cast.")] McpMovieSort? sort = null,
        [Description("Descending. Left out, title, code and status sort ascending (A-Z, wanted first) and every other sort descending (newest, largest or most first), whether sort is sent or left out.")] bool? desc = null,
        [Description("How many to skip (default 0).")] int? skip = null,
        [Description("How many to return (1-100, default 25).")] int? take = null,
        CancellationToken ct = default)
    {
        if (actorName is not null)
        {
            var actor = await McpResolvers.ResolveActorAsync(actorId, actorName, actors, ct);
            if (!actor.IsSuccess) return McpToolResults.Error(actor.Error);
            actorId = actor.Value.Id;
        }
        if (tagName is not null)
        {
            var tag = await McpResolvers.ResolveTagAsync(tagId, tagName, approvedOnly: false, tags, ct);
            if (!tag.IsSuccess) return McpToolResults.Error(tag.Error);
            tagId = tag.Value.Id;
        }
        return await McpPaging.PageAsync(
            take,
            t => ApiMovieOperations.ListAsync(
                new MovieListQuery(McpResolvers.Name(status), text, studio, genre, actorId, tagId, favorite, McpResolvers.Name(sort), desc, skip, t), grid, tags, PathBase, ct),
            "movies");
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
        var movie = await ApiMovieOperations.ToDetailAsync(resolved.Value.Movie, resolved.Value.MatchedCode, details, PathBase, ct);
        return McpToolResults.Ok(movie, MovieSummaryLine(movie));
    }

    [McpServerTool(Name = "get_movie_nfo_status", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false,
        UseStructuredContent = true, OutputSchemaType = typeof(NfoStatus))]
    [Description("The movie's .nfo file checked against Javbuddy's metadata (drift direction and conflicts), with the .nfo Javbuddy would write. Changes nothing: neither the .nfo nor the drift recorded on the movie.")]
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
            s => $"{movie.Code}: .nfo drift {s.Direction}{(s.HasConflict ? ", with a conflict" : "")}.");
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
            await ApiClipOperations.GetMovieClipsAsync(movie.Id, details, clips, PathBase, ct),
            c => $"{movie.Code}: {c.Scenes.Count} scenes, {c.Highlights.Count} highlights, {c.Apexes.Count} apexes.");
    }

    [McpServerTool(Name = "find_clips", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false,
        UseStructuredContent = true, OutputSchemaType = typeof(Page<ClipSummary>))]
    [Description("Clips of one kind (scene, highlight or apex) across the library, as the Scenes wall lists them, one page at a time.")]
    public async Task<CallToolResult> FindClips(
        [Description("scene, highlight or apex.")] ClipType kind,
        [Description("Only clips with this tracked actor (their own, else inherited), by id.")] int? actorId = null,
        [Description("Only clips with this tracked actor, by name (instead of actorId).")] string? actorName = null,
        [Description("Only clips with this tag, by id (a parent tag also matches its subtags).")] int? tagId = null,
        [Description("Only clips with this tag, by exact name (instead of tagId).")] string? tagName = null,
        [Description("Only this movie's clips, by movie id.")] int? movieId = null,
        [Description("true for favorites only, false for the others; leave out for all clips.")] bool? favorite = null,
        [Description("release (the movie's release date, newest first; default) or added.")] McpClipSort? sort = null,
        [Description("How many to skip (default 0).")] int? skip = null,
        [Description("How many to return (1-100, default 25).")] int? take = null,
        CancellationToken ct = default)
    {
        if (actorName is not null)
        {
            var actor = await McpResolvers.ResolveActorAsync(actorId, actorName, actors, ct);
            if (!actor.IsSuccess) return McpToolResults.Error(actor.Error);
            actorId = actor.Value.Id;
        }
        if (tagName is not null)
        {
            var tag = await McpResolvers.ResolveTagAsync(tagId, tagName, approvedOnly: false, tags, ct);
            if (!tag.IsSuccess) return McpToolResults.Error(tag.Error);
            tagId = tag.Value.Id;
        }
        return await McpPaging.PageAsync(
            take,
            t => ApiClipOperations.ListAsync(new ClipListQuery(ApiEnum.Name(kind), actorId, tagId, movieId, favorite, McpResolvers.Name(sort), skip, t), wall, tags, PathBase, ct),
            "clips");
    }

    [McpServerTool(Name = "list_missing_movies", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false,
        UseStructuredContent = true, OutputSchemaType = typeof(Page<MissingMovie>))]
    [Description("The wanted (missing) movies by release date, one page at a time.")]
    public async Task<CallToolResult> ListMissingMovies(
        [Description("Newest release first (default false: oldest first).")] bool? desc = null,
        [Description("How many to skip (default 0).")] int? skip = null,
        [Description("How many to return (1-100, default 25).")] int? take = null,
        CancellationToken ct = default) =>
        await McpPaging.PageAsync(take, t => ApiMovieOperations.GetMissingAsync(desc, skip, t, grid, PathBase, ct), "wanted movies");

    internal static string MovieSummaryLine(MovieDetail movie) => MovieSummaryLine(movie.Code, movie.Id, movie.Title, movie.Status, movie.IsFavorite);

    internal static string MovieSummaryLine(McpMovieState movie) => MovieSummaryLine(movie.Code, movie.Id, movie.Title, movie.Status, movie.IsFavorite);

    private static string MovieSummaryLine(string code, int id, string? title, ApiMovieStatus status, bool isFavorite) =>
        $"{code} (id {id}): {title ?? "(no title)"}, {ApiEnum.Name(status)}{(isFavorite ? ", favorite" : "")}.";
}
