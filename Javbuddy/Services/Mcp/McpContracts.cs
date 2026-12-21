using Javbuddy.Services.Api;

namespace Javbuddy.Services.Mcp;

// The few results only the MCP tools have. Most wrap the REST contracts (Services/Api); the movie write tools answer a
// compact movie state instead of the full MovieDetail, so a one-field change doesn't send the whole movie back into the
// assistant's context. A tool's structured content is always a JSON object, so a list comes wrapped in McpList.

/// <summary>A list result: <c>items</c>, in order.</summary>
public sealed record McpList<T>(IReadOnlyList<T> Items);

/// <summary>add_movie and add_discovery_candidate: the movie's state, and whether this call added it (false: the
/// library already tracked it, under <c>matchedCode</c>).</summary>
public sealed record McpMovieAdd(bool Added, string? MatchedCode, McpMovieState Movie);

/// <summary>dismiss_discovery_candidate: the candidate is dismissed (it already was, or is now).</summary>
public sealed record McpDiscoveryDismiss(int CandidateId, bool Dismissed);

/// <summary>delete_movie, delete_actor, delete_tag, delete_actor_photo and delete_actor_album: what was deleted.
/// <c>kind</c> is movie, actor, tag, photo or album; <c>name</c> the movie's code, the actor's name, the tag's label,
/// the name of the actor whose photo it was, or the album's name, as they were.</summary>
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
    bool HasBrokenBFrames,
    IReadOnlyList<McpMovieTag> Tags,
    IReadOnlyList<McpCastName> Cast,
    MovieReviewState Review,
    ApiNfoDrift NfoDrift,
    string WebUrl);

/// <summary>One of a movie's tags: its id and label.</summary>
public sealed record McpMovieTag(int Id, string Label);

/// <summary>One name in a movie's cast, with the tracked actor it matched (null when none).</summary>
public sealed record McpCastName(string Name, int? ActorId);

/// <summary>update_movie_metadata and apply_movie_metadata: the movie's state, and each edited or applied field's value
/// now, as text (a date as "2024-05-01", the runtime in minutes, cast and genres as the movie stores them); null is an
/// empty field. <c>warning</c> is set when the edits were saved but something around them wasn't done.</summary>
public sealed record McpMovieMetadataResult(McpMovieState Movie, IReadOnlyDictionary<string, string?> Fields, string? Warning);

/// <summary>search_releases: the movie's releases with the most seeders, most first (at most
/// <see cref="McpDownloadTools.MaxReleases"/>), and <c>total</c>, how many Prowlarr found. Each <c>releaseId</c> grabs
/// its release until <c>expiresAt</c>; <c>disabledIndexers</c> are the indexers Prowlarr skipped.</summary>
public sealed record McpReleaseSearch(
    int MovieId,
    string Code,
    int Total,
    DateTime? ExpiresAt,
    IReadOnlyList<ReleaseItem> Releases,
    IReadOnlyList<DisabledIndexer> DisabledIndexers);

/// <summary>get_actor_photos: an actor's albums, all of them, and one page of their photos, newest first.</summary>
public sealed record McpActorGallery(int ActorId, IReadOnlyList<ActorAlbumItem> Albums, Page<ActorPhotoItem> Photos);
