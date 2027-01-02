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

/// <summary>MCP write tools for movies. The ones that overwrite or remove data without an undo (metadata, a bulk edit,
/// untagging, unlinking) are hinted destructive, and so is rescan_movie, because it may crop a landscape poster.jpg in
/// place, as the web UI's Rescan does (intended). Each acts through the same service and shared operation
/// (<see cref="ApiMovieWriteOperations"/>) as the REST write routes and answers the movie's compact state afterwards
/// (<see cref="McpMovieState"/>, not the full detail get_movie gives), plus the part it edits where it has one. None
/// deletes a file or writes an .nfo file itself (see <c>McpEndpoints</c>' instructions for when Javbuddy does): the
/// metadata edit skips the .nfo the app would create for a folder without one, and the .nfo sync and push stay
/// REST-only.</summary>
[McpServerToolType]
public sealed class McpMovieWriteTools(
    IMovieAddService adds,
    ILibraryCodeMatcher matcher,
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

    /// <summary>The movie's compact state, summarized as what <paramref name="done"/> says was done to it, or the outcome's
    /// error.</summary>
    private static CallToolResult Movie(ApiOutcome<MovieDetail> outcome, Func<McpMovieState, string> done) =>
        !outcome.IsSuccess ? McpToolResults.Error(outcome.Error) : MovieState(McpMappers.ToMovieState(outcome.Value), done);

    private static CallToolResult MovieState(McpMovieState state, Func<McpMovieState, string> done) => McpToolResults.Ok(state, done(state));

    private static string NameOf(McpMovieState movie) => $"{McpSummary.Name(movie.Code)} (id {movie.Id})";

    private static string TagName(int id, string name, string? parentName) => $"{McpSummary.Name(TagLabel.Format(parentName, name))} (id {id})";

    /// <summary>The actor as the movie's cast has them.</summary>
    private static string NameOf(McpMovieState movie, int actorId) =>
        movie.Cast.FirstOrDefault(c => c.ActorId == actorId) is { } member ? $"{McpSummary.Name(member.Name)} (id {actorId})" : $"actor {actorId}";

    /// <summary>A metadata write's result: the movie's state, and <paramref name="fields"/>' values as the movie has them
    /// now.</summary>
    private async Task<CallToolResult> MetadataResultAsync(MovieDetail detail, IEnumerable<string> fields, string? warning, string summary, CancellationToken ct, JavinizerApplied? applied = null)
    {
        if (await details.GetByIdAsync(detail.Id, ct) is not { } movie)
        {
            return McpToolResults.Error(ApiError.MovieNotFound(detail.Id));
        }
        return McpToolResults.Ok(
            new McpMovieMetadataResult(McpMappers.ToMovieState(detail), McpMappers.MetadataFieldValues(movie, fields), warning, applied?.Applied, applied?.Unchanged),
            summary);
    }

    [McpServerTool(Name = "add_movie", ReadOnly = false, Destructive = false, Idempotent = true, OpenWorld = true,
        UseStructuredContent = true, OutputSchemaType = typeof(McpMovieAdd))]
    [Description("Add a movie to the library by release code and look up its metadata. It is added as wanted, or as got when its library folder already has a video of it. The metadata lookup asks the local library, then javinizer-go, but not the r18.dev dump, which lookup_movie asks first, so the two can differ. metadataFound, metadataSource and metadataError say what it found. A code the library already tracks (matched ignoring case, hyphens, zero-padding and distributor prefixes) isn't added again: the existing movie comes back with added false, and metadataFound false because nothing was looked up. If another call is just adding it, this one waits for that lookup, and after 30 seconds answers with a warning. A movie that had been deleted from the library is added all the same, and deletedAt says when that was. A new movie gets the code in its standard form (hrbp511 becomes HRBP-511).")]
    public async Task<CallToolResult> AddMovie(
        [Description("The release code, e.g. VLVO-135.")] string code,
        CancellationToken ct = default)
    {
        var outcome = await ApiMovieWriteOperations.AddAsync(code, adds, matcher, ct);
        return !outcome.IsSuccess ? McpToolResults.Error(outcome.Error) : await AddedAsync(outcome.Value, details, null, ct);
    }

    /// <summary>The add's result: the movie just added, with the metadata it found, or the one the library already
    /// had.</summary>
    /// <param name="withoutMetadata">What the summary says about a movie for which the lookup gave nothing.</param>
    internal static async Task<CallToolResult> AddedAsync(MovieAddOutcome outcome, IMovieDetailQueryService details, string? withoutMetadata, CancellationToken ct = default)
    {
        var id = outcome.Movie.Id;
        var detail = await ApiMovieOperations.GetDetailAsync(id, details, ct);
        if (!detail.IsSuccess)
        {
            return McpToolResults.Error(detail.Error);
        }
        var movie = McpMappers.ToMovieState(detail.Value);
        if (outcome.Added is not { } added)
        {
            return McpToolResults.Ok(
                new McpMovieAdd(false, outcome.Existing!.Code, movie, MetadataFound: false, null, null, null, outcome.Warning),
                $"Already in the library: {NameOf(movie)}, {ApiEnum.Name(movie.Status)}.{McpSummary.Warning(outcome.Warning, movie.Code)}");
        }

        var metadata = ApiMappers.ToAddedMetadata(added);
        var deletedAt = ApiMappers.Utc(added.DeletedAt);
        var found = metadata.Source switch
        {
            AddedMetadataSource.Library => "Its metadata came from its library folder.",
            AddedMetadataSource.Javinizer => "Its metadata came from javinizer-go.",
            // The studio site's details are only for a lookup that failed, not for a folder without an .nfo.
            _ => $"No metadata was found (see metadataError).{(added.MetadataFound || withoutMetadata is null ? "" : $" {withoutMetadata}")}",
        };
        return McpToolResults.Ok(
            new McpMovieAdd(true, null, movie, metadata.Found, metadata.Source, metadata.Error, deletedAt),
            $"Added {NameOf(movie)} {AddedAs(movie.Status == ApiMovieStatus.Got)}{DeletedBefore(deletedAt)} {found}");
    }

    /// <summary>The end of a sentence about a movie just added.</summary>
    internal static string AddedAs(bool got) => got ? "as got: its files are in the library." : "as wanted.";

    /// <summary>The sentence after <see cref="AddedAs"/> about a movie that had been deleted from the library, or
    /// nothing.</summary>
    internal static string DeletedBefore(DateTime? deletedAt) => deletedAt is { } at ? $" It had been deleted on {McpSummary.Date(at)}." : "";

    [McpServerTool(Name = "set_movie_status", ReadOnly = false, Destructive = false, Idempotent = true, OpenWorld = false,
        UseStructuredContent = true, OutputSchemaType = typeof(McpMovieState))]
    [Description("Set a movie's status: got (owned) or wanted. A library rescan goes by the files: it sets a movie without files back to wanted, unless it finds the movie's folder or can't read the library, and one with files back to got. The result then has a warning. Returns the movie's compact state afterwards.")]
    public async Task<CallToolResult> SetMovieStatus(
        [Description("The movie's id (id in movie results).")] int movieId,
        [Description("wanted or got.")] ApiMovieStatus status,
        CancellationToken ct = default)
    {
        var outcome = await ApiMovieWriteOperations.SetStatusWithWarningAsync(movieId, status, movies, details, ct);
        if (!outcome.IsSuccess)
        {
            return McpToolResults.Error(outcome.Error);
        }
        var (movie, warning) = outcome.Value;
        return MovieState(
            McpMappers.ToMovieState(movie) with { Warning = warning },
            m => $"{NameOf(m)} is {ApiEnum.Name(m.Status)}.{(warning is null ? "" : $" {warning}")}");
    }

    [McpServerTool(Name = "set_movie_favorite", ReadOnly = false, Destructive = false, Idempotent = true, OpenWorld = false,
        UseStructuredContent = true, OutputSchemaType = typeof(McpMovieState))]
    [Description("Set whether a movie is a favorite. Returns the movie's compact state afterwards.")]
    public async Task<CallToolResult> SetMovieFavorite(
        [Description("The movie's id (id in movie results).")] int movieId,
        [Description("true to favorite, false to unfavorite.")] bool isFavorite,
        CancellationToken ct = default) =>
        Movie(await ApiMovieWriteOperations.SetFavoriteAsync(movieId, isFavorite, movies, details, ct),
            m => $"{NameOf(m)} {(m.IsFavorite ? "is" : "isn't")} marked as a favorite.");

    [McpServerTool(Name = "tag_movie", ReadOnly = false, Destructive = false, Idempotent = true, OpenWorld = false,
        UseStructuredContent = true, OutputSchemaType = typeof(McpMovieState))]
    [Description("Give a movie a tag, by tagId or by the exact name of an existing approved tag. Never creates a tag, and refuses one still awaiting review; a movie that already has the tag itself is left as it is (a tag it only has through a scene becomes the movie's own).")]
    public async Task<CallToolResult> TagMovie(
        [Description("The movie's id (id in movie results).")] int movieId,
        [Description("The tag's id (id in list_tags).")] int? tagId = null,
        [Description("The tag's exact name (or \"Parent › Name\" for a subtag), instead of tagId. Must be an approved tag.")] string? tagName = null,
        CancellationToken ct = default)
    {
        if (!await details.ExistsAsync(movieId, ct))
        {
            return McpToolResults.Error(ApiError.MovieNotFound(movieId));
        }
        var tag = await McpResolvers.ResolveTagAsync(tagId, tagName, approvedOnly: true, tags, ct);
        if (!tag.IsSuccess)
        {
            return McpToolResults.Error(tag.Error);
        }
        var resolvedId = tag.Value.Id;
        var tagged = TagName(resolvedId, tag.Value.Name, tag.Value.ParentTagName);
        // Only the movie's own tag counts: one held through a scene or highlight alone is made the movie's too.
        var outcome = await ApiMovieWriteOperations.GiveTagAsync(movieId, resolvedId, tags, details, ct);
        return !outcome.IsSuccess
            ? McpToolResults.Error(outcome.Error)
            : MovieState(
                McpMappers.ToMovieState(outcome.Value.Movie),
                m => outcome.Value.Changed ? $"Gave {NameOf(m)} the tag {tagged}." : $"Changed nothing: {NameOf(m)} already had the tag {tagged}.");
    }

    [McpServerTool(Name = "untag_movie", ReadOnly = false, Destructive = true, Idempotent = true, OpenWorld = false,
        UseStructuredContent = true, OutputSchemaType = typeof(McpMovieState))]
    [Description("Take a tag off a movie. Only its own tag goes: one that its scenes, highlights or apexes carry stays, and stillFromClips is then true. A movie without the tag is left as it is. Returns the movie's compact state afterwards.")]
    public async Task<CallToolResult> UntagMovie(
        [Description("The movie's id (id in movie results).")] int movieId,
        [Description("The tag's id (id in list_tags).")] int tagId,
        CancellationToken ct = default)
    {
        if (!await details.ExistsAsync(movieId, ct))
        {
            return McpToolResults.Error(ApiError.MovieNotFound(movieId));
        }
        if (await tags.GetByIdAsync(tagId, ct) is not { } tag)
        {
            return McpToolResults.Error(ApiError.TagNotFound(tagId));
        }
        if (tag.IsActorTag)
        {
            return McpToolResults.Error(McpResolvers.IsActorTag(tag));
        }
        var outcome = await ApiMovieWriteOperations.TakeTagOffAsync(movieId, tagId, tags, details, ct);
        if (!outcome.IsSuccess)
        {
            return McpToolResults.Error(outcome.Error);
        }
        var name = TagName(tag.Id, tag.Name, tag.ParentTag?.Name);
        var (movie, changed) = outcome.Value;
        var left = movie.Tags.FirstOrDefault(t => t.Id == tagId);
        return MovieState(
            McpMappers.ToMovieState(movie) with { StillFromClips = left is { FromClips: true } },
            m => (changed, left) switch
            {
                (true, { FromClips: true }) => $"Took the tag {name} off {NameOf(m)} itself, but its clips still carry it, so the movie still shows it.",
                (true, _) => $"Took the tag {name} off {NameOf(m)}.",
                (false, { FromClips: true, IsExplicit: false }) => $"Changed nothing: {NameOf(m)} has the tag {name} only from its clips, which still carry it.",
                _ => $"Changed nothing: {NameOf(m)} didn't have the tag {name}.",
            });
    }

    [McpServerTool(Name = "link_actor", ReadOnly = false, Destructive = false, Idempotent = false, OpenWorld = false,
        UseStructuredContent = true, OutputSchemaType = typeof(McpMovieState))]
    [Description("Add a tracked actor to a movie's cast. add_actor adds one who isn't tracked yet.")]
    public async Task<CallToolResult> LinkActor(
        [Description("The movie's id (id in movie results).")] int movieId,
        [Description("The tracked actor's id (id in actor results).")] int actorId,
        CancellationToken ct = default) =>
        Movie(await ApiMovieWriteOperations.AddActorAsync(movieId, actorId, movies, actors, details, ct),
            m => $"Added {NameOf(m, actorId)} to the cast of {NameOf(m)}.");

    [McpServerTool(Name = "unlink_actor", ReadOnly = false, Destructive = true, Idempotent = false, OpenWorld = false,
        UseStructuredContent = true, OutputSchemaType = typeof(McpMovieState))]
    [Description("Take a tracked actor out of a movie's cast.")]
    public async Task<CallToolResult> UnlinkActor(
        [Description("The movie's id (id in movie results).")] int movieId,
        [Description("The tracked actor's id (id in actor results).")] int actorId,
        CancellationToken ct = default) =>
        Movie(await ApiMovieWriteOperations.RemoveActorAsync(movieId, actorId, movies, actors, details, ct),
            m => $"Took actor {actorId} out of the cast of {NameOf(m)}.");

    [McpServerTool(Name = "update_movie_metadata", ReadOnly = false, Destructive = true, Idempotent = true, OpenWorld = false,
        UseStructuredContent = true, OutputSchemaType = typeof(McpMovieMetadataResult))]
    [Description("Change some of a movie's metadata in Javbuddy. Only the fields given change; an empty string clears a text field or the release date. The .nfo file (whose drift is re-checked) is only written if the setting Resolve .nfo drift automatically allows it. Returns the movie's state and each edited field's value now.")]
    public async Task<CallToolResult> UpdateMovieMetadata(
        [Description("The movie's id (id in movie results).")] int movieId,
        [Description("The display title (shown throughout the app), on one line, at most 1,000 characters.")] string? title = null,
        [Description("Javbuddy's own title override, used only while title is empty. On one line, at most 300 characters.")] string? manualTitle = null,
        [Description("The original (Japanese) title, on one line, at most 1,000 characters.")] string? originalTitle = null,
        [Description("The release date, as 2024-05-01.")] string? releaseDate = null,
        [Description("The studio, on one line, at most 200 characters.")] string? studio = null,
        [Description("The label, on one line, at most 200 characters.")] string? label = null,
        [Description("The series, on one line, at most 200 characters.")] string? series = null,
        [Description("The director, on one line, at most 200 characters.")] string? director = null,
        [Description("The description, at most 20,000 characters. It may have line breaks and tabs, but no other control characters.")] string? description = null,
        [Description("The content type: censored, uncensored or decensored (can't be cleared).")] ApiContentType? contentType = null,
        CancellationToken ct = default)
    {
        if (await details.GetByIdAsync(movieId, ct) is not { } current)
        {
            return McpToolResults.Error(ApiError.MovieNotFound(movieId));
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
            ["contentType"] = McpResolvers.Name(contentType),
        };
        var outcome = await ApiMovieWriteOperations.PatchMetadataAsync(current, McpMappers.ToBody(edits), createMissingNfo: false, movies, details, ct);
        if (!outcome.IsSuccess)
        {
            return McpToolResults.Error(outcome.Error);
        }
        var result = outcome.Value;
        return await MetadataResultAsync(
            result.Movie,
            edits.Where(e => e.Value is not null).Select(e => e.Key),
            result.Warning,
            $"Saved {McpSummary.Name(result.Movie.Code)}'s metadata; fields has the values now{(result.Warning is { } w ? $" ({w})" : "")}.",
            ct);
    }

    [McpServerTool(Name = "fetch_movie_metadata", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = true,
        UseStructuredContent = true, OutputSchemaType = typeof(JavinizerFetch))]
    [Description("Scrape a movie with javinizer-go and compare it field by field with what Javbuddy has. Changes nothing: review the diff, then call apply_movie_metadata with the fetchId and the fields to take (kept for 30 minutes).")]
    public async Task<CallToolResult> FetchMovieMetadata(
        [Description("The movie's id (id in movie results).")] int movieId,
        CancellationToken ct = default) =>
        McpToolResults.From(
            await ApiMovieWriteOperations.FetchJavinizerAsync(movieId, movies, details, handoffs, ct),
            f => $"Fetched: {f.Diff.Count(d => d.Changed)} of {McpSummary.Count(f.Diff.Count, "field")} {McpSummary.Noun(f.Diff.Count(d => d.Changed), "differs", "differ")}. fetchId {f.FetchId}.");

    [McpServerTool(Name = "apply_movie_metadata", ReadOnly = false, Destructive = true, Idempotent = true, OpenWorld = false,
        UseStructuredContent = true, OutputSchemaType = typeof(McpMovieMetadataResult))]
    [Description("Apply chosen fields from a fetch_movie_metadata result to its movie. The fields must be named; there's no apply-all. A field the fetch has nothing for keeps its value: applied lists the fields that changed, unchanged the others. cast also relinks tracked actors and genres also retags the movie. The .nfo file is only written if the setting Resolve .nfo drift automatically allows it. Returns the movie's state and each named field's value now.")]
    public async Task<CallToolResult> ApplyMovieMetadata(
        [Description("The fetchId fetch_movie_metadata returned.")] string fetchId,
        [Description("The fields to apply.")] JavinizerField[] fields,
        CancellationToken ct = default)
    {
        var parsed = fields ?? [];
        if (handoffs.FindOwner<MovieMetadataFetchResult>(fetchId) is not { } movieId)
        {
            return McpToolResults.Error(string.IsNullOrWhiteSpace(fetchId)
                ? ApiError.Invalid("fetchId", ApiMovieWriteOperations.FetchIdRequired)
                : ApiMovieWriteOperations.FetchGone());
        }
        var outcome = await ApiMovieWriteOperations.ApplyJavinizerAsync(movieId, fetchId, parsed, movies, details, handoffs, ct);
        if (!outcome.IsSuccess)
        {
            return McpToolResults.Error(outcome.Error);
        }
        var (movie, applied, unchanged) = outcome.Value;
        var code = McpSummary.Name(movie.Code);
        return await MetadataResultAsync(
            movie,
            parsed.Distinct().Select(ApiEnum.Name),
            null,
            applied.Count == 0
                ? $"Changed nothing: {code} already has the fetched values, or the fetch has none."
                : $"Changed {McpSummary.Count(applied.Count, "field")} of {code}{(unchanged.Count > 0 ? $", {unchanged.Count} unchanged" : "")}.",
            ct,
            outcome.Value);
    }

    [McpServerTool(Name = "rescan_movie", ReadOnly = false, Destructive = true, Idempotent = true, OpenWorld = true,
        UseStructuredContent = true, OutputSchemaType = typeof(MovieRescan))]
    [Description("Rescan one movie now, as the web UI's Rescan does: its files and .nfo (read), javinizer-go metadata, actor links and Jellyfin link. What javinizer-go finds only fills fields that are empty, and gives a movie without genres or cast those; to replace a value, use fetch_movie_metadata and apply_movie_metadata. It isn't asked when the movie's metadata came from its library folder, when its .nfo would count but can't be read, or when it isn't configured: metadataSkipped says which. A Wanted movie whose files are found takes its .nfo's metadata instead. Deletes no file, and writes the .nfo only if the setting Resolve .nfo drift automatically allows it, but it may crop a landscape poster.jpg in the movie's library folder into portrait, in place. It removes the movie's Jellyfin link when that opens another movie or an item Jellyfin no longer has.")]
    public async Task<CallToolResult> RescanMovie(
        [Description("The movie's id (id in movie results).")] int movieId,
        CancellationToken ct = default) =>
        Rescanned(await ApiMovieWriteOperations.RescanAsync(movieId, rescan, details, ct));

    private static CallToolResult Rescanned(ApiOutcome<MovieRescan> outcome)
    {
        if (!outcome.IsSuccess)
        {
            return McpToolResults.Error(outcome.Error);
        }
        var r = outcome.Value with { Message = McpErrorWording.ForRescan(outcome.Value.Message) };
        return McpToolResults.Ok(
            r,
            $"Rescanned movie {r.MovieId}: files {(r.LocalFound ? "found" : "not found")}, metadata {(r.ExternalMetadataApplied || r.NfoApplied ? "updated" : "unchanged")}{(r.MetadataSkipped is null ? "" : ", javinizer-go not asked (see metadataSkipped)")}{(r.NfoUnreadable ? ", .nfo unreadable (see message)" : "")}.");
    }

    [McpServerTool(Name = "bulk_update_movies", ReadOnly = false, Destructive = true, Idempotent = true, OpenWorld = false,
        UseStructuredContent = true, OutputSchemaType = typeof(MovieBulkEditResponse))]
    [Description("Apply one edit to up to 200 movies: status, favorite, tags to add (existing approved tags only) and tags to remove. Each part left out isn't changed. Returns a result per movie: changed, and addedTagIds and removedTagIds, the tags it really gave the movie and took off it. A warning says that a library rescan would set the status back. Sending addedTagIds as removeTagIds undoes the adding. Tags taken off can only be added again once approved, and then no longer pass down to the movie's clips.")]
    public async Task<CallToolResult> BulkUpdateMovies(
        [Description("The movies' ids (1-200).")] int[] movieIds,
        [Description("wanted or got.")] ApiMovieStatus? status = null,
        [Description("true to favorite, false to unfavorite.")] bool? isFavorite = null,
        [Description("Tag ids to give each movie.")] int[]? addTagIds = null,
        [Description("Tag ids to take off each movie.")] int[]? removeTagIds = null,
        CancellationToken ct = default)
    {
        if (await McpResolvers.CheckNoActorTagAsync([.. addTagIds ?? [], .. removeTagIds ?? []], tags, ct) is { } actorTag)
        {
            return McpToolResults.Error(actorTag);
        }
        // The same approved-only rule as tag_movie, for every tag it would add.
        foreach (var tagId in addTagIds?.Distinct() ?? [])
        {
            if (await McpResolvers.CheckApprovedTagAsync(tagId, tags, ct) is { } tagError)
            {
                return McpToolResults.Error(tagError);
            }
        }
        return McpToolResults.From(
            await ApiMovieWriteOperations.BulkEditAsync(new MovieBulkEditRequest(movieIds, status, isFavorite, addTagIds, removeTagIds), MaxBulkMovies, bulk, tags, ct),
            BulkSummary);
    }

    private static string BulkSummary(MovieBulkEditResponse response)
    {
        var asAsked = response.Items.Count(i => i is { Success: true, Changed: false });
        var failed = response.Items.Count(i => !i.Success);
        var warned = response.Items.Count(i => i.Warning is not null);
        return $"{response.Items.Count(i => i.Changed)} of {McpSummary.Count(response.Items.Count, "movie")} changed"
            + (asAsked > 0 ? $", {asAsked} already as asked" : "")
            + (failed > 0 ? $", {failed} with an error" : "")
            + (warned > 0 ? $", {warned} with a warning" : "")
            + ".";
    }

    [McpServerTool(Name = "set_movie_version", ReadOnly = false, Destructive = false, Idempotent = true, OpenWorld = false,
        UseStructuredContent = true, OutputSchemaType = typeof(ItemList<MovieVersion>))]
    [Description("Edit one of a movie's versions (video files) in Javbuddy: make it the primary version, set its VR format, or its content type. No file is renamed. Returns the movie's versions.")]
    public async Task<CallToolResult> SetMovieVersion(
        [Description("The movie's id (id in movie results).")] int movieId,
        [Description("The version's id (fileId in get_movie's versions).")] int fileId,
        [Description("true makes this the primary version.")] bool? isPrimary = null,
        [Description("The VR / 3D format: VR180 SBS, VR180 TB, VR180, VR360 SBS, VR360 TB, VR360, Fisheye SBS, Fisheye TB, Fisheye, VR, 3D HSBS, 3D FSBS, 3D SBS, 3D HTAB, 3D FTAB, 3D TAB, 3D MVC or 3D, or flat for flat video. Pinned so a rescan keeps it.")] string? vrType = null,
        [Description("true goes back to the detected VR format (not with vrType).")] bool? detectVr = null,
        [Description("The content type: censored, uncensored or decensored.")] ApiContentType? contentType = null,
        CancellationToken ct = default)
    {
        if (await details.GetByIdAsync(movieId, ct) is not { } movie)
        {
            return McpToolResults.Error(ApiError.MovieNotFound(movieId));
        }
        if (ApiMovieWriteOperations.VersionNotFound(movieId, movie.MovieFiles, fileId) is { } versionNotFound)
        {
            return McpToolResults.Error(versionNotFound);
        }
        var body = new JsonObject();
        if (isPrimary is { } primary) body["isPrimary"] = primary;
        if (detectVr is { } detect) body["detectVr"] = detect;
        // A blank vrType counts as not sent.
        if (vrType?.Trim() is { Length: > 0 } format)
        {
            // The PATCH body takes a format only as it's spelled; an assistant may use any casing.
            body["vrType"] = string.Equals(format, "flat", StringComparison.OrdinalIgnoreCase)
                ? null
                : VrFormat.All.FirstOrDefault(f => string.Equals(f, format, StringComparison.OrdinalIgnoreCase)) ?? format;
        }
        if (contentType is { } type) body["contentType"] = ApiEnum.Name(type);
        var outcome = await ApiMovieWriteOperations.PatchFileAsync(movieId, fileId, JsonSerializer.SerializeToElement(body), movies, details, ct);
        return !outcome.IsSuccess
            ? McpToolResults.Error(outcome.Error)
            : McpToolResults.Ok(outcome.Value, $"Saved version {fileId} of {McpSummary.Name(movie.Code)}; the result has its settings now.");
    }

    [McpServerTool(Name = "review_movie", ReadOnly = false, Destructive = false, Idempotent = false, OpenWorld = false,
        UseStructuredContent = true, OutputSchemaType = typeof(McpMovieState))]
    [Description("One Cleanup review action on a movie: snooze, unsnooze, blacklist, unblacklist or reviewed. list_cleanup_queue lists the queue. snooze leaves it out of the Cleanup queue for 90 days or until unsnooze, and blacklist until unblacklist. reviewed stamps it reviewed now, which can't be undone. Returns the movie's state, whose review shows the result.")]
    public async Task<CallToolResult> ReviewMovie(
        [Description("The movie's id (id in movie results).")] int movieId,
        [Description("snooze, unsnooze, blacklist, unblacklist or reviewed.")] McpReviewAction action,
        CancellationToken ct = default) =>
        Movie(await ApiMovieWriteOperations.ReviewAsync(movieId, ApiEnum.Name(action), cleanup, details, ct),
            m => action switch
            {
                McpReviewAction.Snooze => $"{NameOf(m)} is snoozed: it's left out of the Cleanup queue for {MovieFlags.SnoozeDays} days.",
                McpReviewAction.Unsnooze => $"{NameOf(m)} isn't snoozed.",
                McpReviewAction.Blacklist => $"{NameOf(m)} is on the Cleanup blacklist: it's left out of the Cleanup queue for good.",
                McpReviewAction.Unblacklist => $"{NameOf(m)} isn't on the Cleanup blacklist.",
                _ => $"Stamped {NameOf(m)} as reviewed.",
            });
}
