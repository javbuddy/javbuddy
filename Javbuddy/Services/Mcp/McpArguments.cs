using System.Text.Json.Serialization;
using Javbuddy.Services.Api;

namespace Javbuddy.Services.Mcp;

// The closed-set tool arguments that have no API-owned enum, because the REST routes take them as query strings. Each
// member's name is the exact value the REST route takes, so a tool's input schema lists the same values (as "enum")
// that the route documents. Where an API enum exists (ApiMovieStatus, ApiContentType, ClipType, FilterOptionKind,
// TagRuleKind, JavinizerField) the tools take it directly. McpEnumArguments checks every enum argument against the schema
// before a tool runs.

/// <summary>list_movies' sorts: the REST <c>sort</c> of GET /movies (<see cref="ApiMovieOperations.SortFields"/>).</summary>
[JsonConverter(typeof(ApiEnumConverter<McpMovieSort>))]
public enum McpMovieSort
{
    [JsonStringEnumMemberName("added")] Added,
    [JsonStringEnumMemberName("code")] Code,
    [JsonStringEnumMemberName("size")] Size,
    [JsonStringEnumMemberName("bitrate")] Bitrate,
    [JsonStringEnumMemberName("status")] Status,
    [JsonStringEnumMemberName("release")] Release,
    [JsonStringEnumMemberName("runtime")] Runtime,
    [JsonStringEnumMemberName("favorites")] Favorites,
    [JsonStringEnumMemberName("scenes")] Scenes,
    [JsonStringEnumMemberName("highlights")] Highlights,
    [JsonStringEnumMemberName("apexes")] Apexes,
    [JsonStringEnumMemberName("cast")] Cast,
}

/// <summary>list_movies' <c>nfoDrift</c>: what a movie's own <c>nfoDrift</c> can be (<see cref="ApiNfoDrift"/>), or
/// <c>any</c> for every kind but none.</summary>
[JsonConverter(typeof(ApiEnumConverter<McpNfoDrift>))]
public enum McpNfoDrift
{
    [JsonStringEnumMemberName("any")] Any,
    [JsonStringEnumMemberName("none")] None,
    [JsonStringEnumMemberName("javbuddyChanged")] JavbuddyChanged,
    [JsonStringEnumMemberName("externalEdit")] ExternalEdit,
    [JsonStringEnumMemberName("bothChanged")] BothChanged,
    [JsonStringEnumMemberName("unreadable")] Unreadable,
}

/// <summary>get_library_statistics' areas: those of GET /statistics/{area} (<see cref="StatisticsArea"/>), and
/// <c>watched</c>, which the JSON API doesn't have and which needs <c>Mcp__AllowWatchHistory</c>.</summary>
[JsonConverter(typeof(ApiEnumConverter<McpStatisticsArea>))]
public enum McpStatisticsArea
{
    [JsonStringEnumMemberName("overview")] Overview,
    [JsonStringEnumMemberName("storage")] Storage,
    [JsonStringEnumMemberName("library")] Library,
    [JsonStringEnumMemberName("actors")] Actors,
    [JsonStringEnumMemberName("scenes")] Scenes,
    [JsonStringEnumMemberName("watched")] Watched,
}

/// <summary>list_cleanup_queue's orders: the REST <c>order</c> of GET /movies/cleanup-queue
/// (<see cref="ApiMovieOperations.CleanupOrders"/>).</summary>
[JsonConverter(typeof(ApiEnumConverter<McpCleanupOrder>))]
public enum McpCleanupOrder
{
    [JsonStringEnumMemberName("largest")] Largest,
    [JsonStringEnumMemberName("oldest")] Oldest,
}

/// <summary>find_clips' sorts: the REST <c>sort</c> of GET /clips (<see cref="ApiClipOperations.Sorts"/>).</summary>
[JsonConverter(typeof(ApiEnumConverter<McpClipSort>))]
public enum McpClipSort
{
    [JsonStringEnumMemberName("release")] Release,
    [JsonStringEnumMemberName("added")] Added,
}

/// <summary>The sorts of list_tags and list_actor_tags: the REST <c>sort</c> of GET /tags (<see cref="ApiTagOperations.Sorts"/>).</summary>
[JsonConverter(typeof(ApiEnumConverter<McpTagSort>))]
public enum McpTagSort
{
    [JsonStringEnumMemberName("name")] Name,
    [JsonStringEnumMemberName("mostUsed")] MostUsed,
    [JsonStringEnumMemberName("leastUsed")] LeastUsed,
    [JsonStringEnumMemberName("newest")] Newest,
}

/// <summary>browse_catalog's <c>status</c>: the REST <c>status</c> of GET /catalog/releases
/// (<see cref="ApiCatalogOperations.Statuses"/>). A filter, not a status: <c>wanted</c> takes in what is
/// downloading.</summary>
[JsonConverter(typeof(ApiEnumConverter<McpCatalogStatus>))]
public enum McpCatalogStatus
{
    [JsonStringEnumMemberName("all")] All,
    [JsonStringEnumMemberName("untracked")] Untracked,
    [JsonStringEnumMemberName("wanted")] Wanted,
    [JsonStringEnumMemberName("got")] Got,
}

/// <summary>browse_catalog's <c>vr</c> and <c>compilation</c>: the REST flags of GET /catalog/releases
/// (<see cref="ApiCatalogOperations.Flags"/>).</summary>
[JsonConverter(typeof(ApiEnumConverter<McpCatalogFlag>))]
public enum McpCatalogFlag
{
    [JsonStringEnumMemberName("any")] Any,
    [JsonStringEnumMemberName("only")] Only,
    [JsonStringEnumMemberName("exclude")] Exclude,
}

/// <summary>review_movie's actions (<see cref="ApiMovieWriteOperations.ReviewActions"/>).</summary>
[JsonConverter(typeof(ApiEnumConverter<McpReviewAction>))]
public enum McpReviewAction
{
    [JsonStringEnumMemberName("snooze")] Snooze,
    [JsonStringEnumMemberName("unsnooze")] Unsnooze,
    [JsonStringEnumMemberName("blacklist")] Blacklist,
    [JsonStringEnumMemberName("unblacklist")] Unblacklist,
    [JsonStringEnumMemberName("reviewed")] Reviewed,
}

/// <summary>list_client_torrents' <c>status</c>: the REST <c>status</c> of GET /torrents
/// (<see cref="ApiDownloadOperations.TorrentStatuses"/>).</summary>
[JsonConverter(typeof(ApiEnumConverter<McpTorrentStatus>))]
public enum McpTorrentStatus
{
    [JsonStringEnumMemberName("all")] All,
    [JsonStringEnumMemberName("downloading")] Downloading,
    [JsonStringEnumMemberName("finished")] Finished,
    [JsonStringEnumMemberName("paused")] Paused,
    [JsonStringEnumMemberName("error")] Error,
}
