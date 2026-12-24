using System.Text.Json.Serialization;

namespace Javbuddy.Services.Api;

// The /api/v1 r18.dev catalog and discovery contracts (see ApiContracts.cs for the conventions). The catalog is the
// imported r18.dev dump; its image and trailer addresses are r18.dev's own. Release dates are calendar dates.

/// <summary>A release in the r18.dev catalog. <c>status</c> is where the library stands on it, matched as in
/// /movies/status and with the same values (<c>downloading</c> is a wanted movie with an active torrent, which the
/// <c>status</c> filter of GET /catalog/releases counts as <c>wanted</c>). <c>studio</c> is its maker;
/// <c>actressCount</c> how many actresses r18.dev credits (0 when none). <c>webUrl</c> is the tracked movie's Javbuddy
/// page, or for any other release the page that previews it.</summary>
public sealed record CatalogRelease(
    string Code,
    string? Title,
    string? OriginalTitle,
    DateOnly? ReleaseDate,
    string? Studio,
    bool IsVr,
    bool IsCompilation,
    int ActressCount,
    string? PosterUrl,
    CodeLibraryStatus Status,
    string WebUrl);

/// <summary>GET /catalog/releases/{code}: everything the dump has on one release. <c>status</c>, <c>movieId</c> and
/// <c>matchedCode</c> say where the library stands on it, as in /movies/status.</summary>
public sealed record CatalogReleaseDetail(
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
    string WebUrl);

/// <summary>A series or label in the catalog.</summary>
public sealed record CatalogRef(long Id, string Name);

/// <summary>GET /catalog/releases/{code}/related: other releases in its series, newest first, and how many there are
/// in all. <c>series</c> is null (and <c>items</c> empty) when it has none.</summary>
public sealed record CatalogRelated(CatalogRef? Series, CatalogRef? Label, IReadOnlyList<CatalogRelease> Items, int Total);

/// <summary>GET /discover: a new release found on a studio's site, awaiting a decision (Movies &gt; Discover), with what
/// deciding to add or dismiss it needs. <c>studio</c> is the studio as its site names it; <c>releaseDate</c> is null for
/// a pre-order listing without one; <c>coverUrl</c> is the studio site's image. <c>webUrl</c> is the Javbuddy page that
/// previews the code. GET /discover/{candidateId} has the rest (gallery, when it was first seen).</summary>
public sealed record DiscoverCandidateItem(
    int Id,
    string Code,
    string Title,
    string Studio,
    DateOnly? ReleaseDate,
    bool IsUpcoming,
    IReadOnlyList<DiscoverActressName> Actresses,
    string? CoverUrl,
    string WebUrl);

/// <summary>A credited actress, with the tracked actor she matched (null when none).</summary>
public sealed record DiscoverActressName(string Name, int? ActorId);

/// <summary>Where a discovered release stands: <c>new</c> awaiting a decision, <c>dismissed</c>, or <c>added</c> to the
/// library.</summary>
[JsonConverter(typeof(ApiEnumConverter<ApiDiscoverStatus>))]
public enum ApiDiscoverStatus
{
    [JsonStringEnumMemberName("new")] New,
    [JsonStringEnumMemberName("dismissed")] Dismissed,
    [JsonStringEnumMemberName("added")] Added,
}

/// <summary>GET /discover/{candidateId}: everything known about one discovered release, whatever its status
/// (<c>new</c> awaiting a decision, <c>dismissed</c> or <c>added</c>). <c>releaseDate</c> is null for a pre-order
/// listing without one; <c>coverUrl</c> and <c>galleryUrls</c> are the studio site's images. <c>webUrl</c> is the
/// Javbuddy page that previews the code.</summary>
public sealed record DiscoverCandidate(
    int Id,
    string Code,
    string Title,
    string Studio,
    DateOnly? ReleaseDate,
    bool IsUpcoming,
    ApiDiscoverStatus Status,
    string? CoverUrl,
    IReadOnlyList<string> GalleryUrls,
    IReadOnlyList<DiscoverActress> Actresses,
    DateTime FirstSeenAt,
    string WebUrl);

/// <summary>A credited actress, with the tracked actor she matched (null when none) and that actor's page.</summary>
public sealed record DiscoverActress(string Name, int? ActorId, string? ActorWebUrl);
