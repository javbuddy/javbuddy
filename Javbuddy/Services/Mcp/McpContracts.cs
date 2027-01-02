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
/// <c>metadataSource</c>; when it looked and found none, <c>metadataError</c> says why.</summary>
public sealed record McpMovieAdd(
    bool Added,
    string? MatchedCode,
    McpMovieState Movie,
    bool MetadataFound,
    AddedMetadataSource? MetadataSource,
    string? MetadataError);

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

/// <summary>delete_movie, delete_actor, delete_tag, delete_actor_photo and delete_actor_album: what was deleted.
/// <c>kind</c> is movie, actor, tag, photo or album; <c>name</c> the movie's code, the actor's name, the tag's label,
/// the name of the actor whose photo it was, or the album's name, as they were.</summary>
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
