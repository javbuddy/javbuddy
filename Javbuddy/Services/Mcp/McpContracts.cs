using System.ComponentModel;
using System.Text.Json.Serialization;
using Javbuddy.Services.Api;

namespace Javbuddy.Services.Mcp;

// The few results only the MCP tools have. Most wrap the REST contracts (Services/Api); the movie write tools answer a
// compact movie state instead of the full MovieDetail, so a one-field change doesn't send the whole movie back into the
// assistant's context. A tool's structured content is always a JSON object, so a list comes in ItemList or Page.
// A flag or a list that says what a write did is always in that tool's answer, also when it's false or empty. A text that
// explains something (a warning, an error, why a step was skipped) is null, or left out, when there is nothing to explain.

/// <summary>add_movie and add_discovery_candidate: the movie's state, and whether this call added it (false: the
/// library already tracked it, under <c>matchedCode</c>). <c>metadataFound</c> is whether the add found metadata, from
/// <c>metadataSource</c>; when it looked and found none, <c>metadataError</c> says why. For a movie the library already tracked
/// nothing is looked up, and <c>warning</c> is only there when another add is still looking it up. <c>deletedAt</c> is when the
/// movie just added had been deleted from the library before, null when it never was.</summary>
public sealed record McpMovieAdd(
    bool Added,
    string? MatchedCode,
    McpMovieState Movie,
    [property: Description("Always false when added is false: nothing was looked up.")] bool MetadataFound,
    AddedMetadataSource? MetadataSource,
    string? MetadataError,
    [property: Description("When the movie just added had been deleted from the library before; null if it wasn't.")] DateTime? DeletedAt,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull), Description("Another add is still looking the movie up.")] string? Warning = null);

/// <summary>get_catalog_release: GET /catalog/releases/{code}'s answer, and the newest other releases of its series (at most
/// <see cref="McpLibraryTools.MaxRelated"/>) from GET /catalog/releases/{code}/related. <c>relatedTotal</c> is how many there
/// are; without a series, 0.</summary>
public sealed record McpCatalogRelease(
    string Code,
    string? Title,
    string? OriginalTitle,
    string? Description,
    DateOnly? ReleaseDate,
    int? RuntimeMinutes,
    string? Studio,
    string? Label,
    string? Series,
    string? Director,
    IReadOnlyList<string> Actresses,
    IReadOnlyList<string> Genres,
    string? PosterUrl,
    string? TrailerUrl,
    IReadOnlyList<string> GalleryUrls,
    CodeLibraryStatus Status,
    int? MovieId,
    string? MatchedCode,
    string WebUrl,
    IReadOnlyList<McpRelatedRelease> Related,
    int RelatedTotal);

/// <summary>Another release of the same series: what tells it apart and whether the library has it. get_catalog_release with
/// its code has the rest.</summary>
public sealed record McpRelatedRelease(string Code, string? Title, DateOnly? ReleaseDate, CodeLibraryStatus Status);

/// <summary>dismiss_discovery_candidate: the candidate is dismissed (it already was, or is now).</summary>
public sealed record McpDiscoveryDismiss(int CandidateId, bool Dismissed);

/// <summary>delete_tag: what <see cref="McpDeleted"/> has, and what the tag was on, as in
/// <see cref="TagTakenOffItem"/>.</summary>
public sealed record McpTagDeleted(
    string Kind,
    int Id,
    [property: Description("With its parent, if it had one: Parent › Name.")] string Name,
    [property: Description("Movies that had it, themselves or through a clip, as the tag lists count them.")] int MovieCount,
    [property: Description("Scenes that had it themselves, as the tag lists count them.")] int SceneCount,
    [property: Description("Movies that had it themselves, not only through a clip (at most 200).")] IReadOnlyList<int> MovieIds);

/// <summary>delete_movie, delete_actor, delete_actor_photo and delete_actor_album: what was deleted.
/// <c>kind</c> is movie, actor, photo or album; <c>name</c> the movie's code, the actor's name, the name of the actor whose
/// photo it was, or the album's name, as they were.</summary>
public sealed record McpDeleted(string Kind, int Id, string Name);

/// <summary>A movie as the movie write tools answer it: what those tools change, and no more (get_movie has the full
/// detail). <c>tags</c> are all its tags, each with the id untag_movie takes and its label ("Parent › Name" for a
/// subtag); <c>cast</c> each name with the tracked actor it matched (null when none); <c>review</c> its Cleanup review
/// state; <c>nfoDrift</c> the .nfo drift last recorded. Only untag_movie answers <c>stillFromClips</c>, whether the movie's
/// clips still give it the tag, and only set_movie_status a <c>warning</c>, when the status won't last.</summary>
public sealed record McpMovieState(
    int Id,
    string Code,
    string? Title,
    ApiMovieStatus Status,
    bool IsFavorite,
    IReadOnlyList<McpMovieTag> Tags,
    IReadOnlyList<McpCastName> Cast,
    MovieReviewState Review,
    [property: Description("Which side changed.")] ApiNfoDrift NfoDrift,
    string WebUrl,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull), Description("untag_movie only: a clip has the tag.")] bool? StillFromClips = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull), Description("Only from set_movie_status.")] string? Warning = null);

/// <summary>One of a movie's tags: its id and label.</summary>
public sealed record McpMovieTag(int Id, string Label);

/// <summary>One name in a movie's cast, with the tracked actor it matched (null when none).</summary>
public sealed record McpCastName(string Name, int? ActorId);

/// <summary>update_movie_metadata and apply_movie_metadata: the movie's state, and each edited or applied field's value
/// now, as text (a date as "2024-05-01", the runtime in minutes, cast and genres as the movie stores them); null is an
/// empty field. <c>warning</c> is set when the edits were saved but something around them wasn't done. Only
/// apply_movie_metadata answers the last two: of the fields it was asked to apply, those that changed (<c>applied</c>) and
/// those that didn't (<c>unchanged</c>).</summary>
public sealed record McpMovieMetadataResult(
    McpMovieState Movie,
    IReadOnlyDictionary<string, string?> Fields,
    [property: Description("Saved, but this part was not done.")] string? Warning,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull), Description("Only from apply_movie_metadata.")] IReadOnlyList<JavinizerField>? Applied = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull), Description("Only from apply_movie_metadata.")] IReadOnlyList<JavinizerField>? Unchanged = null);

/// <summary>search_releases: the movie's releases with the most seeders, most first (at most
/// <see cref="McpDownloadTools.MaxReleases"/>), and <c>total</c>, how many Prowlarr found. <c>movieStatus</c> and
/// <c>activeDownloadIds</c> (the ids in get_download_queue) say whether the movie is owned or downloading already. Each <c>releaseId</c> grabs
/// its release until <c>expiresAt</c>; <c>disabledIndexers</c> are the indexers Prowlarr skipped.</summary>
public sealed record McpReleaseSearch(
    int MovieId,
    string Code,
    ApiMovieStatus MovieStatus,
    [property: Description("Its downloads in the queue without an error, newest first.")] IReadOnlyList<int> ActiveDownloadIds,
    int Total,
    DateTime? ExpiresAt,
    IReadOnlyList<ReleaseItem> Releases,
    IReadOnlyList<DisabledIndexer> DisabledIndexers);

/// <summary>get_actor_photos: an actor's albums, all of them, and one page of their photos, newest first.</summary>
public sealed record McpActorGallery(int ActorId, IReadOnlyList<ActorAlbumItem> Albums, Page<ActorPhotoItem> Photos);

/// <summary>A <see cref="Page{T}"/> that can be about what was watched.</summary>
public sealed record McpPage<T>(
    IReadOnlyList<T> Items,
    int Total,
    int Skip,
    int Take,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull), Description("Only about what was watched: says that it isn't being recorded now.")] string? WatchHistoryNote = null);

/// <summary>What a play was of.</summary>
[JsonConverter(typeof(ApiEnumConverter<McpPlayKind>))]
public enum McpPlayKind
{
    [JsonStringEnumMemberName("movie")] Movie,
    [JsonStringEnumMemberName("scene")] Scene,
    [JsonStringEnumMemberName("highlight")] Highlight,
    [JsonStringEnumMemberName("apex")] Apex,
}

/// <summary>One play of get_watch_history. <c>title</c> is the movie's, also when a clip was played, and <c>movieId</c> is null
/// when the movie was deleted.</summary>
public sealed record McpPlay(
    string Code,
    [property: Description("The movie's, also for a clip.")] string? Title,
    [property: Description("null: the movie was deleted.")] int? MovieId,
    McpPlayKind Kind,
    DateTime StartedAt,
    double SecondsWatched);

/// <summary>get_library_statistics: what GET /statistics/{area} answers (<see cref="LibraryStatistics"/>), and the area
/// <c>watched</c>, which only this tool has.</summary>
public sealed record McpLibraryStatistics(
    McpStatisticsArea Area,
    DateTime ComputedAt,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] StatisticsOverview? Overview = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] StatisticsStorage? Storage = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] StatisticsLibrary? Library = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] StatisticsActors? Actors = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] StatisticsScenes? Scenes = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] McpWatchedStatistics? Watched = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull), Description("Only with watched: says that it isn't being recorded now.")] string? WatchHistoryNote = null);

/// <summary>What the Watched tab of System > Statistics shows, without its chart by month. The seconds include what was too
/// short for a play; <c>secondsWatched</c> includes the <c>secondsInClips</c>. <c>moviesWatched</c> counts the movies with a
/// file that were played themselves, not only a clip of them. An actor gets a movie's plays and time in full, a clip's only
/// when they are in it.</summary>
public sealed record McpWatchedStatistics(
    [property: Description("Movies and clips, also what was too short for a play.")] double SecondsWatched,
    double SecondsInClips,
    int MoviePlays,
    int ClipPlays,
    int MoviesWithFile,
    [property: Description("Of the movies with a file, those played themselves, not only a clip.")] int MoviesWatched,
    DateTime? RecordedSince,
    [property: Description("Without clip plays.")] IReadOnlyList<McpWatchedMoviePlays> TopMoviesByPlays,
    [property: Description("With the time of their clips.")] IReadOnlyList<McpWatchedMovieTime> TopMoviesByTime,
    IReadOnlyList<McpWatchedClip> TopScenes,
    IReadOnlyList<McpWatchedClip> TopHighlights,
    IReadOnlyList<McpWatchedClip> TopApexes,
    [property: Description("Of movies and clips.")] IReadOnlyList<McpWatchedActorPlays> TopActorsByPlays,
    IReadOnlyList<McpWatchedActorTime> TopActorsByTime);

/// <summary><c>id</c> is null when the movie was deleted, here and in <see cref="McpWatchedMovieTime"/>.</summary>
public sealed record McpWatchedMoviePlays([property: Description("null: deleted.")] int? Id, string Code, int Plays);

public sealed record McpWatchedMovieTime([property: Description("null: deleted.")] int? Id, string Code, double SecondsWatched);

/// <summary>A clip that still exists, with its movie's code and id.</summary>
public sealed record McpWatchedClip(int Id, int MovieId, string Code, string Title, double StartSeconds, int Plays);

public sealed record McpWatchedActorPlays(int Id, string Name, int Plays);

public sealed record McpWatchedActorTime(int Id, string Name, double SecondsWatched);
