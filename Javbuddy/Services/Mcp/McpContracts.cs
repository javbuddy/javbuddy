using System.ComponentModel;
using System.Text.Json.Serialization;
using Javbuddy.Services.Api;

namespace Javbuddy.Services.Mcp;

// The results only the MCP tools have. Most wrap the REST contracts (Services/Api); the tools that change a movie or an
// actor answer a compact state instead of the full MovieDetail or ActorDetail, so a one-field change doesn't send
// everything back into the assistant's context. A tool's structured content is always a JSON object, so a list comes in
// ItemList or Page.
// Some clients send every tool's schema to the model at the start of each conversation, so a schema has no field its tool
// never fills. Where a REST contract has one, the tool gets a record of its own here without it, and so does a tool that
// answers more than the others.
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
    [property: Description("When the movie just added had been deleted before, else null.")] DateTime? DeletedAt,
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

/// <summary>get_movie: <see cref="MovieDetail"/> without what only adding a movie answers.</summary>
public sealed record McpMovieDetail(
    int Id,
    string Code,
    string? Title,
    string? OriginalTitle,
    string? Description,
    string? Director,
    string? Studio,
    string? Label,
    string? Series,
    DateOnly? ReleaseDate,
    int? RuntimeMinutes,
    double? RatingScore,
    int? RatingVotes,
    ApiMovieStatus Status,
    bool IsFavorite,
    bool IsVr,
    ApiContentType ContentType,
    MovieReviewState Review,
    DateTime AddedAt,
    IReadOnlyList<MovieTagItem> Tags,
    IReadOnlyList<string> Genres,
    IReadOnlyList<GenreItem> GenreItems,
    IReadOnlyList<CastMember> Cast,
    IReadOnlyList<MovieVersion> Versions,
    [property: Description("Which side changed.")] ApiNfoDrift NfoDrift,
    string? PosterUrl,
    string WebUrl,
    string? JellyfinUrl,
    string? StreamUrl,
    string? MatchedCode);

/// <summary>get_actor: <see cref="ActorDetail"/> without what only a change to an actor answers.</summary>
public sealed record McpActorDetail(
    int Id,
    string Name,
    string? FirstName,
    string? LastName,
    string? JapaneseNameKanji,
    string? JapaneseNameKana,
    IReadOnlyList<ActorAliasItem> Aliases,
    bool IsFavorite,
    bool IsRetired,
    bool IsTransgender,
    [property: Description("Unidentified performer.")] bool IsPlaceholder,
    DateOnly? BirthDate,
    int? Age,
    int? HeightCm,
    string? CupSize,
    int? BustCm,
    int? WaistCm,
    int? HipsCm,
    int MovieCount,
    int OwnedCount,
    int WantedCount,
    DateTime AddedAt,
    string? ImageUrl,
    bool HasUploadedPortrait,
    string WebUrl,
    string MissingReleasesUrl);

/// <summary>set_actor_favorite: the actor's id, name and flags. The other tools that change an actor answer the same, and
/// what they change; get_actor has the whole profile.</summary>
public sealed record McpActorState(
    int Id,
    string Name,
    bool IsFavorite,
    bool IsRetired,
    bool IsTransgender,
    [property: Description("Unidentified performer.")] bool IsPlaceholder,
    string WebUrl);

/// <summary>add_actor: the actor's state, and how many movies were linked to them.</summary>
public sealed record McpActorAdded(
    int Id,
    string Name,
    bool IsFavorite,
    bool IsRetired,
    bool IsTransgender,
    [property: Description("Unidentified performer.")] bool IsPlaceholder,
    string WebUrl,
    [property: Description("Movies that were linked to the actor.")] int LinkedMovies);

/// <summary>update_actor: the actor's state, each edited field's value now, as text (a date as "1993-08-16", a size in
/// centimeters as a number, a flag as true or false; null is an empty field), and the aliases, which a new name adds the old
/// one to.</summary>
public sealed record McpActorUpdated(
    int Id,
    string Name,
    bool IsFavorite,
    bool IsRetired,
    bool IsTransgender,
    [property: Description("Unidentified performer.")] bool IsPlaceholder,
    string WebUrl,
    [property: Description("Each edited field's value now.")] IReadOnlyDictionary<string, string?> Fields,
    IReadOnlyList<ActorAliasItem> Aliases);

/// <summary>add_actor_alias: the actor's state, all their aliases, and how many movies credited under the new one weren't
/// linked to the actor before.</summary>
public sealed record McpActorAliasAdded(
    int Id,
    string Name,
    bool IsFavorite,
    bool IsRetired,
    bool IsTransgender,
    [property: Description("Unidentified performer.")] bool IsPlaceholder,
    string WebUrl,
    IReadOnlyList<ActorAliasItem> Aliases,
    [property: Description("Movies that weren't linked to the actor before.")] int LinkedMovies);

/// <summary>remove_actor_alias: the actor's state, and the aliases they still have.</summary>
public sealed record McpActorAliasRemoved(
    int Id,
    string Name,
    bool IsFavorite,
    bool IsRetired,
    bool IsTransgender,
    [property: Description("Unidentified performer.")] bool IsPlaceholder,
    string WebUrl,
    IReadOnlyList<ActorAliasItem> Aliases);

/// <summary>set_actor_portrait: the actor's state, and their picture now.</summary>
public sealed record McpActorPortraitSet(
    int Id,
    string Name,
    bool IsFavorite,
    bool IsRetired,
    bool IsTransgender,
    [property: Description("Unidentified performer.")] bool IsPlaceholder,
    string WebUrl,
    string? ImageUrl,
    bool HasUploadedPortrait);

/// <summary>reset_actor_portrait: the actor's state, their picture now (null when there is no other), and whether there was
/// an uploaded portrait to remove.</summary>
public sealed record McpActorPortraitReset(
    int Id,
    string Name,
    bool IsFavorite,
    bool IsRetired,
    bool IsTransgender,
    [property: Description("Unidentified performer.")] bool IsPlaceholder,
    string WebUrl,
    string? ImageUrl,
    bool HasUploadedPortrait,
    bool Changed);

/// <summary>merge_actors: the state of the actor that was kept, with the profile fields filled from the merged actor and
/// their values now, as in <see cref="McpActorUpdated"/> (empty when none were), and the aliases and the number of movies they
/// have now.</summary>
public sealed record McpActorMerged(
    int Id,
    string Name,
    bool IsFavorite,
    bool IsRetired,
    bool IsTransgender,
    [property: Description("Unidentified performer.")] bool IsPlaceholder,
    string WebUrl,
    [property: Description("The values of the fields filled from the merged actor.")] IReadOnlyDictionary<string, string?> Fields,
    IReadOnlyList<ActorAliasItem> Aliases,
    int MovieCount);

/// <summary>A tag in list_tags, and after update_tag: <see cref="TagItem"/> without what only creating a tag
/// answers.</summary>
public sealed record McpTag(
    int Id,
    string Name,
    string Label,
    int? ParentTagId,
    string? ParentName,
    int MovieCount,
    [property: Description("Scenes with the tag itself.")] int SceneCount,
    int SubtagCount,
    bool NeedsReview,
    DateTime AddedAt);

/// <summary>approve_tags: how many of the tags were awaiting review.</summary>
public sealed record McpTagsApproved(TagBulkAction Action, int Updated);

/// <summary>ignore_tags: how many were ignored, the tags left alone, and what each that is gone was on.</summary>
public sealed record McpTagsIgnored(
    TagBulkAction Action,
    [property: Description("How many were ignored.")] int Updated,
    [property: Description("The tags left alone.")] IReadOnlyList<TagBulkSkipped> Skipped,
    [property: Description("The tags that are gone.")] IReadOnlyList<McpIgnoredTag> Tags);

/// <summary>A tag that was ignored, and what it was on, as in <see cref="TagTakenOffItem"/>.</summary>
public sealed record McpIgnoredTag(
    int Id,
    string Name,
    [property: Description("Movies that had it, themselves or through a clip.")] int MovieCount,
    [property: Description("Scenes that had it themselves.")] int SceneCount,
    [property: Description("Movies that had it themselves, not only through a clip (at most 200).")] IReadOnlyList<int> MovieIds);

/// <summary>merge_tags: how many were merged into <c>targetTagId</c>, and how many movies and scenes each that is gone was
/// on.</summary>
public sealed record McpTagsMerged(
    TagBulkAction Action,
    [property: Description("How many were merged.")] int Updated,
    int TargetTagId,
    [property: Description("The tags that are gone.")] IReadOnlyList<McpMergedTag> Tags);

/// <summary>A tag that was merged away: <see cref="McpIgnoredTag"/> without the movies, which have the target now.</summary>
public sealed record McpMergedTag(
    int Id,
    string Name,
    [property: Description("Movies that had it, themselves or through a clip.")] int MovieCount,
    [property: Description("Scenes that had it themselves.")] int SceneCount);

/// <summary>delete_tag: what <see cref="McpDeleted"/> has, and what the tag was on, as in
/// <see cref="TagTakenOffItem"/>.</summary>
public sealed record McpTagDeleted(
    string Kind,
    int Id,
    [property: Description("With its parent, if it had one: Parent › Name.")] string Name,
    [property: Description("Movies that had it, themselves or through a clip.")] int MovieCount,
    [property: Description("Scenes that had it themselves.")] int SceneCount,
    [property: Description("Movies that had it themselves, not only through a clip (at most 200).")] IReadOnlyList<int> MovieIds);

/// <summary>delete_movie, delete_actor, delete_actor_photo and delete_actor_album: what was deleted.
/// <c>kind</c> is movie, actor, photo or album; <c>name</c> the movie's code, the actor's name, the name of the actor whose
/// photo it was, or the album's name, as they were.</summary>
public sealed record McpDeleted(string Kind, int Id, string Name);

/// <summary>A movie as the movie write tools answer it: what those tools change, and no more (get_movie has the full
/// detail). <c>tags</c> are all its tags, each with the id untag_movie takes and its label ("Parent › Name" for a
/// subtag); <c>cast</c> each name with the tracked actor it matched (null when none); <c>review</c> its Cleanup review
/// state; <c>nfoDrift</c> the .nfo drift last recorded.</summary>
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
    string WebUrl);

/// <summary>set_movie_status: the movie's state (<see cref="McpMovieState"/>), and a <c>warning</c> when the status won't
/// last.</summary>
public sealed record McpMovieStatusSet(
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
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull), Description("Why the status won't last.")] string? Warning = null);

/// <summary>untag_movie: the movie's state (<see cref="McpMovieState"/>), and whether its clips still give it the
/// tag.</summary>
public sealed record McpMovieUntagged(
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
    bool StillFromClips);

/// <summary>One of a movie's tags: its id and label.</summary>
public sealed record McpMovieTag(int Id, string Label);

/// <summary>One name in a movie's cast, with the tracked actor it matched (null when none).</summary>
public sealed record McpCastName(string Name, int? ActorId);

/// <summary>update_movie_metadata: the movie's state, and each edited field's value now, as text (a date as "2024-05-01");
/// null is an empty field. <c>warning</c> is set when the edits were saved but something around them wasn't done.</summary>
public sealed record McpMovieMetadataUpdated(
    McpMovieState Movie,
    IReadOnlyDictionary<string, string?> Fields,
    [property: Description("Saved, but this part was not done.")] string? Warning);

/// <summary>apply_movie_metadata: the movie's state, and each named field's value now, as in
/// <see cref="McpMovieMetadataUpdated"/> (the runtime in minutes, cast and genres as the movie stores them). Of the fields it
/// was asked to apply, <c>applied</c> are those that changed and <c>unchanged</c> those that didn't.</summary>
public sealed record McpMovieMetadataApplied(
    McpMovieState Movie,
    IReadOnlyDictionary<string, string?> Fields,
    IReadOnlyList<JavinizerField> Applied,
    IReadOnlyList<JavinizerField> Unchanged);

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
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull), Description("Says that plays aren't being recorded now.")] string? WatchHistoryNote = null);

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
