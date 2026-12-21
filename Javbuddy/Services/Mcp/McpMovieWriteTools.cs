using System.ComponentModel;
using System.Text.Json;
using System.Text.Json.Nodes;
using Javbuddy.Services.Actors;
using Javbuddy.Services.Api;
using Javbuddy.Services.Movies;
using Javbuddy.Services.Tags;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace Javbuddy.Services.Mcp;

/// <summary>MCP write tools for movies: reversible and non-destructive. Each acts through the same service and shared
/// operation (<see cref="ApiMovieWriteOperations"/>) as the REST write routes and answers the movie's compact state
/// afterwards (<see cref="McpMovieState"/>, not the full detail get_movie gives), plus the part it edits where it has
/// one. None deletes a file or writes an .nfo file: the metadata edit skips the .nfo the app would create for a folder
/// without one, and the .nfo sync and push stay REST-only.</summary>
[McpServerToolType]
public sealed class McpMovieWriteTools(
    IHttpContextAccessor http,
    IMovieAddService adds,
    IMovieService movies,
    IMovieDetailQueryService details,
    IMovieCleanupService cleanup,
    IMovieRescanService rescan,
    IMovieBulkEditService bulk,
    ITagService tags,
    IActorService actors,
    ApiHandoffCache handoffs)
{
    /// <summary>The most movies one bulk_update_movies call may edit.</summary>
    public const int MaxBulkMovies = 200;

    private string PathBase => http.HttpContext?.Request.PathBase.Value ?? "";

    /// <summary>The movie's compact state, or the outcome's error.</summary>
    private static CallToolResult Movie(ApiOutcome<MovieDetail> outcome) =>
        outcome.Error is { } error ? McpToolResults.Error(error) : MovieState(McpMappers.ToMovieState(outcome.Value!));

    private static CallToolResult MovieState(McpMovieState state) => McpToolResults.Ok(state, McpMovieTools.MovieSummaryLine(state));

    /// <summary>A metadata write's result: the movie's state, and <paramref name="fields"/>' values as the movie has them
    /// now.</summary>
    private async Task<CallToolResult> MetadataResultAsync(MovieDetail detail, IEnumerable<string> fields, string? warning, string summary, CancellationToken ct)
    {
        if (await details.GetByIdAsync(detail.Id, ct) is not { } movie)
        {
            return McpToolResults.Error(ApiError.MovieNotFound(detail.Id));
        }
        return McpToolResults.Ok(
            new McpMovieMetadataResult(McpMappers.ToMovieState(detail), McpMappers.MetadataFieldValues(movie, fields), warning),
            summary);
    }

    [McpServerTool(Name = "add_movie", ReadOnly = false, Destructive = false, Idempotent = true, OpenWorld = true,
        UseStructuredContent = true, OutputSchemaType = typeof(McpMovieAdd))]
    [Description("Add a movie to the library by release code, as wanted, looking up its metadata (local library, then javinizer-go). A code the library already tracks (matched ignoring case, hyphens, zero-padding and distributor prefixes) isn't added again: the existing movie comes back with added false.")]
    public async Task<CallToolResult> AddMovie(
        [Description("The release code, e.g. ABP-123.")] string code,
        CancellationToken ct = default)
    {
        var outcome = await ApiMovieWriteOperations.AddAsync(code, adds, ct);
        return outcome.Error is { } error ? McpToolResults.Error(error) : await AddedAsync(outcome.Value!, http, details, ct);
    }

    /// <summary>The add's result: the movie just added, or the one the library already had.</summary>
    internal static async Task<CallToolResult> AddedAsync(MovieAddOutcome outcome, IHttpContextAccessor http, IMovieDetailQueryService details, CancellationToken ct = default)
    {
        var added = outcome.Existing is null;
        var id = outcome.Existing?.Id ?? outcome.Added!.Movie.Id;
        var detail = await ApiMovieOperations.GetDetailAsync(id, details, http.HttpContext?.Request.PathBase.Value ?? "", ct);
        if (detail.Error is { } error)
        {
            return McpToolResults.Error(error);
        }
        var movie = McpMappers.ToMovieState(detail.Value!);
        return McpToolResults.Ok(
            new McpMovieAdd(added, added ? null : outcome.Existing!.Code, movie),
            added ? $"Added {movie.Code} (id {movie.Id}) as wanted." : $"Already in the library: {movie.Code} (id {movie.Id}), {ApiEnum.Name(movie.Status)}.");
    }

    [McpServerTool(Name = "set_movie_status", ReadOnly = false, Destructive = false, Idempotent = true, OpenWorld = false,
        UseStructuredContent = true, OutputSchemaType = typeof(McpMovieState))]
    [Description("Set a movie's status: got (owned) or wanted.")]
    public async Task<CallToolResult> SetMovieStatus(
        [Description("The movie's id.")] int id,
        [Description("wanted or got.")] string status,
        CancellationToken ct = default) =>
        Movie(await ApiMovieWriteOperations.SetStatusAsync(id, McpResolvers.ParseMovieStatus(status), movies, details, PathBase, ct));

    [McpServerTool(Name = "set_favorite", ReadOnly = false, Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Set whether a movie or an actor is a favorite. Returns the movie's compact state or the actor afterwards.")]
    public async Task<CallToolResult> SetFavorite(
        [Description("movie or actor.")] string kind,
        [Description("The movie's or actor's id.")] int id,
        [Description("true to favorite, false to unfavorite.")] bool isFavorite,
        CancellationToken ct = default)
    {
        switch (kind?.Trim().ToLowerInvariant())
        {
            case "movie":
                return Movie(await ApiMovieWriteOperations.SetFavoriteAsync(id, isFavorite, movies, details, PathBase, ct));
            case "actor":
                return McpToolResults.From(
                    await ApiActorOperations.SetFavoriteAsync(id, isFavorite, actors, PathBase, ct),
                    a => $"{a.Name} (id {a.Id}) is {(a.IsFavorite ? "" : "not ")}a favorite.");
            default:
                return McpToolResults.Error(ApiError.Invalid("kind", "kind must be movie or actor."));
        }
    }

    [McpServerTool(Name = "tag_movie", ReadOnly = false, Destructive = false, Idempotent = true, OpenWorld = false,
        UseStructuredContent = true, OutputSchemaType = typeof(McpMovieState))]
    [Description("Give a movie a tag, by tag id or by the exact name of an existing approved tag. Never creates a tag, and refuses one still awaiting review; a movie that already has the tag itself is left as it is (a tag it only has through a scene becomes the movie's own).")]
    public async Task<CallToolResult> TagMovie(
        [Description("The movie's id.")] int id,
        [Description("The tag's id.")] int? tagId = null,
        [Description("The tag's exact name (or \"Parent › Name\" for a subtag), instead of tagId. Must be an approved tag.")] string? tagName = null,
        CancellationToken ct = default)
    {
        if (await details.GetByIdAsync(id, ct) is not { } movie)
        {
            return McpToolResults.Error(ApiError.MovieNotFound(id));
        }
        var tag = await McpResolvers.ResolveTagAsync(tagId, tagName, approvedOnly: true, tags, ct);
        if (tag.Error is { } tagError)
        {
            return McpToolResults.Error(tagError);
        }
        var resolvedId = tag.Value!.Id;
        // Only the movie's own tag counts: one held through a scene or highlight alone is made the movie's too.
        return movie.MovieTags.Any(t => t.TagId == resolvedId && t.IsExplicit)
            ? Movie(await ApiMovieOperations.GetDetailAsync(id, details, PathBase, ct))
            : Movie(await ApiMovieWriteOperations.AddTagAsync(id, resolvedId, tags, details, PathBase, ct));
    }

    [McpServerTool(Name = "untag_movie", ReadOnly = false, Destructive = false, Idempotent = true, OpenWorld = false,
        UseStructuredContent = true, OutputSchemaType = typeof(McpMovieState))]
    [Description("Take a tag off a movie (its own tag; one it only has through its clips stays). A movie without the tag is left as it is.")]
    public async Task<CallToolResult> UntagMovie(
        [Description("The movie's id.")] int id,
        [Description("The tag's id.")] int tagId,
        CancellationToken ct = default)
    {
        if (await details.GetByIdAsync(id, ct) is not { } movie)
        {
            return McpToolResults.Error(ApiError.MovieNotFound(id));
        }
        if (await tags.GetByIdAsync(tagId, ct) is null)
        {
            return McpToolResults.Error(ApiError.TagNotFound(tagId));
        }
        return movie.MovieTags.Any(t => t.TagId == tagId)
            ? Movie(await ApiMovieWriteOperations.RemoveTagAsync(id, tagId, includeClips: false, tags, details, PathBase, ct))
            : Movie(await ApiMovieOperations.GetDetailAsync(id, details, PathBase, ct));
    }

    [McpServerTool(Name = "link_actor", ReadOnly = false, Destructive = false, Idempotent = false, OpenWorld = false,
        UseStructuredContent = true, OutputSchemaType = typeof(McpMovieState))]
    [Description("Add a tracked actor to a movie's cast.")]
    public async Task<CallToolResult> LinkActor(
        [Description("The movie's id.")] int movieId,
        [Description("The tracked actor's id.")] int actorId,
        CancellationToken ct = default) =>
        Movie(await ApiMovieWriteOperations.AddActorAsync(movieId, actorId, movies, actors, details, PathBase, ct));

    [McpServerTool(Name = "unlink_actor", ReadOnly = false, Destructive = false, Idempotent = false, OpenWorld = false,
        UseStructuredContent = true, OutputSchemaType = typeof(McpMovieState))]
    [Description("Take a tracked actor out of a movie's cast.")]
    public async Task<CallToolResult> UnlinkActor(
        [Description("The movie's id.")] int movieId,
        [Description("The tracked actor's id.")] int actorId,
        CancellationToken ct = default) =>
        Movie(await ApiMovieWriteOperations.RemoveActorAsync(movieId, actorId, movies, actors, details, PathBase, ct));

    [McpServerTool(Name = "update_movie_metadata", ReadOnly = false, Destructive = false, Idempotent = true, OpenWorld = false,
        UseStructuredContent = true, OutputSchemaType = typeof(McpMovieMetadataResult))]
    [Description("Change some of a movie's metadata in Javbuddy. Only the fields given change; an empty string clears a text field or the release date. The .nfo file is never written (its drift is re-checked). Returns the movie's state and each edited field's value now.")]
    public async Task<CallToolResult> UpdateMovieMetadata(
        [Description("The movie's id.")] int id,
        [Description("The display title (shown throughout the app).")] string? title = null,
        [Description("Javbuddy's own title override, used only while title is empty.")] string? manualTitle = null,
        [Description("The original (Japanese) title.")] string? originalTitle = null,
        [Description("The release date, as 2024-05-01.")] string? releaseDate = null,
        [Description("The studio.")] string? studio = null,
        [Description("The label.")] string? label = null,
        [Description("The series.")] string? series = null,
        [Description("The director.")] string? director = null,
        [Description("The description.")] string? description = null,
        [Description("The content type: censored, uncensored or decensored (can't be cleared).")] string? contentType = null,
        CancellationToken ct = default)
    {
        if (await details.GetByIdAsync(id, ct) is not { } current)
        {
            return McpToolResults.Error(ApiError.MovieNotFound(id));
        }
        var edits = new Dictionary<string, string?>
        {
            ["title"] = title,
            ["manualTitle"] = manualTitle,
            ["originalTitle"] = originalTitle,
            ["releaseDate"] = releaseDate,
            ["studio"] = studio,
            ["label"] = label,
            ["series"] = series,
            ["director"] = director,
            ["description"] = description,
            ["contentType"] = contentType,
        };
        var outcome = await ApiMovieWriteOperations.PatchMetadataAsync(current, ToBody(edits), createMissingNfo: false, movies, details, PathBase, ct);
        if (outcome.Error is { } error)
        {
            return McpToolResults.Error(error);
        }
        var result = outcome.Value!;
        return await MetadataResultAsync(
            result.Movie,
            edits.Where(e => e.Value is not null).Select(e => e.Key),
            result.Warning,
            $"Updated {result.Movie.Code}'s metadata{(result.Warning is { } w ? $" ({w})" : "")}.",
            ct);
    }

    [McpServerTool(Name = "fetch_movie_metadata", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = true,
        UseStructuredContent = true, OutputSchemaType = typeof(JavinizerFetch))]
    [Description("Scrape a movie with javinizer-go and compare it field by field with what Javbuddy has. Changes nothing: review the diff, then call apply_movie_metadata with the fetchId and the fields to take (kept for 30 minutes).")]
    public async Task<CallToolResult> FetchMovieMetadata(
        [Description("The movie's id.")] int id,
        CancellationToken ct = default) =>
        McpToolResults.From(
            await ApiMovieWriteOperations.FetchJavinizerAsync(id, movies, details, handoffs, ct),
            f => $"Fetched: {f.Diff.Count(d => d.Changed)} of {f.Diff.Count} fields differ. fetchId {f.FetchId}.");

    [McpServerTool(Name = "apply_movie_metadata", ReadOnly = false, Destructive = false, Idempotent = true, OpenWorld = false,
        UseStructuredContent = true, OutputSchemaType = typeof(McpMovieMetadataResult))]
    [Description("Apply chosen fields from a fetch_movie_metadata result to its movie. The fields must be named; there's no apply-all. cast also relinks tracked actors and genres also retags the movie. The .nfo file isn't written. Returns the movie's state and each applied field's value now.")]
    public async Task<CallToolResult> ApplyMovieMetadata(
        [Description("The fetchId fetch_movie_metadata returned.")] string fetchId,
        [Description("The fields to apply: title, originalTitle, releaseDate, studio, label, series, director, runtime, description, cast, genres, cover.")] string[] fields,
        CancellationToken ct = default)
    {
        var parsed = new List<JavinizerField>();
        foreach (var name in fields ?? [])
        {
            if (!ApiMappers.TryParseJavinizerField(name, out var field))
            {
                return McpToolResults.Error(ApiError.Invalid("fields", $"\"{name}\" isn't a field. The fields are {string.Join(", ", ApiMappers.JavinizerFieldNames)}."));
            }
            parsed.Add(field);
        }
        if (handoffs.FindOwner<MovieMetadataFetchResult>(fetchId) is not { } movieId)
        {
            return McpToolResults.Error(string.IsNullOrWhiteSpace(fetchId)
                ? ApiError.Invalid("fetchId", "fetchId is required: the one fetch_movie_metadata returned.")
                : ApiMovieWriteOperations.FetchGone());
        }
        var outcome = await ApiMovieWriteOperations.ApplyJavinizerAsync(movieId, fetchId, parsed, movies, details, handoffs, PathBase, ct);
        if (outcome.Error is { } error)
        {
            return McpToolResults.Error(error);
        }
        return await MetadataResultAsync(
            outcome.Value!,
            parsed.Distinct().Select(f => JsonNamingPolicy.CamelCase.ConvertName(f.ToString())),
            null,
            $"Applied {parsed.Distinct().Count()} fields to {outcome.Value!.Code}.",
            ct);
    }

    [McpServerTool(Name = "rescan_movie", ReadOnly = false, Destructive = true, Idempotent = true, OpenWorld = true,
        UseStructuredContent = true, OutputSchemaType = typeof(MovieRescan))]
    [Description("Rescan one movie now, as the web UI's Rescan does: its files and .nfo (read), javinizer-go metadata, actor links and Jellyfin link. Writes no .nfo and deletes nothing, but it may crop a landscape poster.jpg in the movie's library folder into portrait, in place.")]
    public async Task<CallToolResult> RescanMovie(
        [Description("The movie's id.")] int id,
        CancellationToken ct = default) =>
        McpToolResults.From(
            await ApiMovieWriteOperations.RescanAsync(id, rescan, details, ct),
            r => $"Rescanned movie {r.MovieId}: files {(r.LocalFound ? "found" : "not found")}, metadata {(r.ExternalMetadataApplied || r.NfoApplied ? "updated" : "unchanged")}.");

    [McpServerTool(Name = "bulk_update_movies", ReadOnly = false, Destructive = false, Idempotent = true, OpenWorld = false,
        UseStructuredContent = true, OutputSchemaType = typeof(MovieBulkEditResponse))]
    [Description("Apply one edit to up to 200 movies: status, favorite, tags to add (existing approved tags only) and tags to remove. Each part left out isn't changed. Returns a result per movie.")]
    public async Task<CallToolResult> BulkUpdateMovies(
        [Description("The movies' ids (1-200).")] int[] movieIds,
        [Description("wanted or got.")] string? status = null,
        [Description("true to favorite, false to unfavorite.")] bool? isFavorite = null,
        [Description("Tag ids to give each movie.")] int[]? addTagIds = null,
        [Description("Tag ids to take off each movie.")] int[]? removeTagIds = null,
        CancellationToken ct = default)
    {
        var parsedStatus = McpResolvers.ParseMovieStatus(status);
        if (status is not null && parsedStatus is null)
        {
            return McpToolResults.Error(ApiError.Invalid("status", "status must be wanted or got."));
        }
        // The same approved-only rule as tag_movie, for every tag it would add.
        foreach (var tagId in addTagIds?.Distinct() ?? [])
        {
            if ((await McpResolvers.ResolveTagAsync(tagId, null, approvedOnly: true, tags, ct)).Error is { } tagError)
            {
                return McpToolResults.Error(tagError);
            }
        }
        return McpToolResults.From(
            await ApiMovieWriteOperations.BulkEditAsync(new MovieBulkEditRequest(movieIds, parsedStatus, isFavorite, addTagIds, removeTagIds), MaxBulkMovies, bulk, tags, ct),
            r => $"{r.Items.Count(i => i.Success)} of {r.Items.Count} movies updated.");
    }

    [McpServerTool(Name = "set_movie_version", ReadOnly = false, Destructive = false, Idempotent = true, OpenWorld = false,
        UseStructuredContent = true, OutputSchemaType = typeof(McpList<MovieVersion>))]
    [Description("Edit one of a movie's versions (video files) in Javbuddy: make it the primary version, set its VR format, or its content type. No file is renamed. Returns the movie's versions.")]
    public async Task<CallToolResult> SetMovieVersion(
        [Description("The movie's id.")] int movieId,
        [Description("The version's id (fileId in get_movie's versions).")] int fileId,
        [Description("true makes this the primary version.")] bool? isPrimary = null,
        [Description("A VR / 3D format (e.g. \"VR180 SBS\", \"3D SBS\"), or \"flat\" for flat video. Pinned so a rescan keeps it.")] string? vrType = null,
        [Description("true goes back to the detected VR format (not with vrType).")] bool? detectVr = null,
        [Description("The content type: censored, uncensored or decensored.")] string? contentType = null,
        CancellationToken ct = default)
    {
        if (await details.GetByIdAsync(movieId, ct) is not { } movie)
        {
            return McpToolResults.Error(ApiError.MovieNotFound(movieId));
        }
        if (ApiMovieWriteOperations.VersionNotFound(movie, fileId) is { } versionNotFound)
        {
            return McpToolResults.Error(versionNotFound);
        }
        var body = new JsonObject();
        if (isPrimary is { } primary) body["isPrimary"] = primary;
        if (detectVr is { } detect) body["detectVr"] = detect;
        if (vrType is not null) body["vrType"] = string.Equals(vrType.Trim(), "flat", StringComparison.OrdinalIgnoreCase) ? null : vrType;
        if (contentType is not null) body["contentType"] = contentType;
        var outcome = await ApiMovieWriteOperations.PatchFileAsync(movieId, fileId, JsonSerializer.SerializeToElement(body), movies, details, ct);
        return outcome.Error is { } error
            ? McpToolResults.Error(error)
            : McpToolResults.Ok(new McpList<MovieVersion>(outcome.Value!), $"Updated version {fileId} of {movie.Code}.");
    }

    [McpServerTool(Name = "review_movie", ReadOnly = false, Destructive = false, Idempotent = false, OpenWorld = false,
        UseStructuredContent = true, OutputSchemaType = typeof(McpMovieState))]
    [Description("A Cleanup review action on one movie, all reversible: snooze (leave it out of the Cleanup queue for 90 days), blacklist (leave it out for good), unblacklist, or reviewed (stamp it reviewed now). Returns the movie's state, whose review shows the result.")]
    public async Task<CallToolResult> ReviewMovie(
        [Description("The movie's id.")] int id,
        [Description("snooze, blacklist, unblacklist or reviewed.")] string action,
        CancellationToken ct = default)
    {
        var outcome = await ApiMovieWriteOperations.ReviewAsync(id, action, cleanup, details, ct);
        return outcome.Error is { } error ? McpToolResults.Error(error) : Movie(await ApiMovieOperations.GetDetailAsync(id, details, PathBase, ct));
    }

    [McpServerTool(Name = "set_broken_bframes", ReadOnly = false, Destructive = false, Idempotent = true, OpenWorld = false,
        UseStructuredContent = true, OutputSchemaType = typeof(McpMovieState))]
    [Description("Flag or unflag a movie's video as having broken B-frames.")]
    public async Task<CallToolResult> SetBrokenBFrames(
        [Description("The movie's id.")] int id,
        [Description("true to flag, false to unflag.")] bool value,
        CancellationToken ct = default) =>
        Movie(await ApiMovieWriteOperations.SetBrokenBFramesAsync(id, value, cleanup, details, PathBase, ct));

    /// <summary>A PATCH body of the given fields: each null one is left out (unchanged), an empty one sent as null
    /// (cleared).</summary>
    public static JsonElement ToBody(IReadOnlyDictionary<string, string?> fields) => JsonSerializer.SerializeToElement(ToBodyObject(fields));

    /// <summary><see cref="ToBody"/> as an object a tool can add its non-text fields to.</summary>
    public static JsonObject ToBodyObject(IReadOnlyDictionary<string, string?> fields)
    {
        var body = new JsonObject();
        foreach (var (name, value) in fields)
        {
            if (value is null) continue;
            body[name] = value.Length == 0 ? null : value;
        }
        return body;
    }
}
