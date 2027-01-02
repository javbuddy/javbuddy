using System.ComponentModel;
using System.Text.Json.Serialization;
using Javbuddy.Services.Movies;

namespace Javbuddy.Services.Api;

// The /api/v1 movie write contracts: request bodies and what the write routes answer (see ApiContracts.cs for the
// conventions). A request field the route needs is nullable here so that leaving it out is a 400 ValidationProblem
// rather than a silent default; [ApiNotNull] keeps the OpenAPI document from showing it as nullable.
// Enum fields take their exact camelCase names ("wanted", "got"); a number or another casing is refused. The PATCH
// bodies are read field by field and are as strict about values; an MCP tool that sends one spells them first.

/// <summary>POST /movies: the code to add, as typed (any case, with or without a hyphen).</summary>
public sealed record MovieAddRequest([ApiNotNull, ApiLimits(Max = ApiMovieWriteOperations.MaxCodeLength)] string? Code);

/// <summary>PUT /movies/{id}/status. Setting the status the movie already has changes nothing.</summary>
public sealed record MovieStatusRequest(
    [ApiNotNull] ApiMovieStatus? Status);

/// <summary>POST /movies/{id}/actors: a tracked actor to add to the cast.</summary>
public sealed record MovieActorRequest([ApiNotNull] int? ActorId);

/// <summary>POST /movies/{id}/tags: a tag (not an actor tag) to give the movie.</summary>
public sealed record MovieTagRequest([ApiNotNull] int? TagId);

/// <summary>POST /movies/bulk: one edit for up to 500 movies. Each part left out isn't changed; at least one is needed,
/// and a tag can't be both added and removed. Repeated ids count once.</summary>
public sealed record MovieBulkEditRequest(
    [ApiNotNull, ApiLimits(Min = 1, Max = ApiMovieWriteOperations.MaxBulkMovies)] IReadOnlyList<int>? MovieIds,
    ApiMovieStatus? Status = null,
    bool? IsFavorite = null,
    IReadOnlyList<int>? AddTagIds = null,
    IReadOnlyList<int>? RemoveTagIds = null);

/// <summary>POST /movies/bulk: one item per distinct movie id, in request order.</summary>
public sealed record MovieBulkEditResponse(IReadOnlyList<MovieBulkEditItem> Items);

/// <summary><c>success</c>: every part of the edit now holds for the movie (one it already had counts). When false,
/// <c>error</c> says what didn't apply; a movie's status and favorite flag are saved before its tags change, so those
/// may have applied anyway. <c>changed</c>: this edit changed something about the movie. <c>addedTagIds</c> and
/// <c>removedTagIds</c> are the tags it really gave the movie and took off it. Taking the added ones off again undoes the adding; a removed one
/// added again no longer passes down to the movie's clips, if it did. <c>warning</c> is only there when the edit has a
/// status, also one the movie already had, and a library rescan would set it back. A failed movie has none.</summary>
public sealed record MovieBulkEditItem(
    int MovieId,
    bool Success,
    string? Error,
    [property: Description("This edit changed something about the movie.")] bool Changed,
    IReadOnlyList<int> AddedTagIds,
    IReadOnlyList<int> RemovedTagIds,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull), Description("Why the status won't last.")] string? Warning = null);

/// <summary>PATCH /movies/{id}/metadata. Only the fields sent change. For a text field or <c>releaseDate</c>,
/// <c>null</c> (or "") clears it; <c>contentType</c> can't be cleared. <c>title</c> is the display title (shown
/// throughout the app, and what an .nfo sync writes); <c>manualTitle</c> is Javbuddy's own override, used only while
/// <c>title</c> is empty. Every text but <c>description</c> has to be on one line. An unknown field is a 400.</summary>
public sealed record MovieMetadataPatch(
    [ApiLimits(Max = MovieTexts.MaxManualTitleLength)] string? ManualTitle = null,
    [ApiLimits(Max = MovieTexts.MaxTitleLength)] string? Title = null,
    [ApiLimits(Max = MovieTexts.MaxTitleLength)] string? OriginalTitle = null,
    DateOnly? ReleaseDate = null,
    [ApiLimits(Max = MovieTexts.MaxNameLength)] string? Studio = null,
    [ApiLimits(Max = MovieTexts.MaxNameLength)] string? Label = null,
    [ApiLimits(Max = MovieTexts.MaxNameLength)] string? Series = null,
    [ApiLimits(Max = MovieTexts.MaxNameLength)] string? Director = null,
    [ApiLimits(Max = MovieTexts.MaxDescriptionLength)] string? Description = null,
    [ApiNotNull] ApiContentType? ContentType = null);

/// <summary>PATCH /movies/{id}/metadata. <c>warning</c> is set when the edits were saved but something around them
/// wasn't done (the movie's folder had no .nfo and one couldn't be created).</summary>
public sealed record MovieMetadataPatchResult(MovieDetail Movie, string? Warning);

/// <summary>PATCH /movies/{id}/files/{fileId}. Only the fields sent change. <c>isPrimary</c>: true makes this the main version (false isn't accepted: make another
/// version primary instead). <c>vrType</c>: one of the VR / 3D formats ("VR180 SBS", "3D SBS", …), or <c>null</c> for
/// flat video, pinned so a rescan keeps it. <c>detectVr</c>: true goes back to the detected format (not with
/// <c>vrType</c>). <c>contentType</c> can't be cleared. Only Javbuddy's data changes; no file is renamed.</summary>
public sealed record MovieFilePatch(
    [ApiNotNull] bool? IsPrimary = null,
    [ApiValues(typeof(VrFormat), nameof(VrFormat.All))] string? VrType = null,
    [ApiNotNull] bool? DetectVr = null,
    [ApiNotNull] ApiContentType? ContentType = null);

/// <summary>POST /movies/{id}/rescan: what the single-movie rescan did. <c>nfoUnreadable</c>: the movie's .nfo couldn't be
/// read, so nothing was taken from it; <c>message</c> says why. <c>externalMetadataApplied</c>: javinizer-go filled in at
/// least one field that was empty. <c>metadataSkipped</c>: why javinizer-go wasn't asked, null when it was.</summary>
public sealed record MovieRescan(
    int MovieId,
    bool LocalFound,
    bool MediaInfoProbed,
    bool NfoApplied,
    bool NfoUnreadable,
    bool ExternalMetadataApplied,
    bool ActorsSynchronized,
    bool JellyfinLinked,
    bool TrickplayQueued,
    string? Message,
    [property: Description("Why javinizer-go was not asked.")] string? MetadataSkipped);

/// <summary>A field "Refresh with Javinizer" can apply. <c>cast</c> also relinks tracked actors and <c>genres</c> also
/// retags the movie.</summary>
[JsonConverter(typeof(ApiEnumConverter<JavinizerField>))]
public enum JavinizerField
{
    [JsonStringEnumMemberName("title")] Title,
    [JsonStringEnumMemberName("originalTitle")] OriginalTitle,
    [JsonStringEnumMemberName("releaseDate")] ReleaseDate,
    [JsonStringEnumMemberName("studio")] Studio,
    [JsonStringEnumMemberName("label")] Label,
    [JsonStringEnumMemberName("series")] Series,
    [JsonStringEnumMemberName("director")] Director,
    [JsonStringEnumMemberName("runtime")] Runtime,
    [JsonStringEnumMemberName("description")] Description,
    [JsonStringEnumMemberName("cast")] Cast,
    [JsonStringEnumMemberName("genres")] Genres,
    [JsonStringEnumMemberName("cover")] Cover,
}

/// <summary>POST /movies/{id}/metadata/javinizer/fetch: a javinizer-go scrape of the movie, held for 30 minutes under
/// <c>fetchId</c> for /apply (for this movie only). <c>diff</c> compares each field; nothing has been changed yet.</summary>
public sealed record JavinizerFetch(string FetchId, DateTime ExpiresAt, IReadOnlyList<JavinizerFieldDiff> Diff);

/// <summary>One field's current and scraped value as text (a date as "2024-05-01", the runtime in minutes).
/// <c>incoming</c> is null when the scrape has none, so applying the field changes nothing; <c>changed</c> says the
/// scrape has a different value (the fields the app's own picker pre-selects). It is false for the runtime of a movie with
/// removed scenes, because the scraped one is that of the whole release; it can still be applied.</summary>
public sealed record JavinizerFieldDiff(
    JavinizerField Field,
    string? Current,
    string? Incoming,
    [property: Description("The fetched value differs. Never true for the runtime once scenes were removed.")] bool Changed);

/// <summary>POST /movies/{id}/metadata/javinizer/apply: the <c>fetchId</c> a fetch returned and the fields to take
/// from it.</summary>
public sealed record JavinizerApplyRequest([ApiNotNull] string? FetchId, [ApiNotNull, ApiLimits(Min = 1)] IReadOnlyList<JavinizerField>? Fields);

/// <summary>POST /movies/{id}/nfo/sync. <c>written</c> is false when nothing was written: the movie has no .nfo, it's
/// read-only or can't be read, something else kept changing it, or it already held everything a sync writes (the rating
/// and the actors aren't written). <c>nfoDrift</c> is the .nfo drift recorded afterwards.</summary>
public sealed record NfoSyncResult(
    int MovieId,
    bool Written,
    [property: Description("Which side changed.")] ApiNfoDrift NfoDrift);

/// <summary>POST /nfo/push: either <c>movieIds</c> or <c>filter</c> (the same filter as /movies/query), not both. Only
/// movies whose .nfo drifts because Javbuddy changed are written, and with <c>includeExternal</c> also those edited
/// outside Javbuddy (overwriting those edits; the replaced .nfo is kept in its history). An id in <c>movieIds</c> no movie has is
/// skipped, though <c>movieCount</c> includes it; an unknown actor or actor tag id in <c>filter</c> is refused, and so
/// is a <c>releasedFrom</c> or <c>releasedTo</c> that isn't a date, a blank one included.</summary>
public sealed record NfoPushRequest([ApiLimits(Min = 1, Max = ApiMovieWriteOperations.MaxBulkMovies)] IReadOnlyList<int>? MovieIds = null, MovieQueryFilter? Filter = null, bool IncludeExternal = false);

/// <summary>POST /nfo/push and GET /nfo/push/{id}: one bulk .nfo push over <c>movieCount</c> movies (for a filter, those
/// drifting in an included direction when it started). <c>status</c> is <c>running</c>, then <c>succeeded</c> or
/// <c>failed</c>; <c>processed</c> is how many movies it's done with. The counts are null until it has succeeded:
/// <c>written</c>, <c>skippedExternal</c> (edited outside Javbuddy, without <c>includeExternal</c>),
/// <c>stillDrifting</c> and <c>failed</c> (movies whose .nfo couldn't be written). <c>error</c> says why the push as a
/// whole failed; the movies before that were written.</summary>
public sealed record NfoPushJob(
    string Id,
    TaskRunStatus Status,
    int MovieCount,
    bool IncludeExternal,
    DateTime StartedAt,
    DateTime? EndedAt,
    int Processed,
    int? Written,
    int? SkippedExternal,
    int? StillDrifting,
    int? Failed,
    string? Error);
