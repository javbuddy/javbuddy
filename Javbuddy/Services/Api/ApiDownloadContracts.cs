using System.ComponentModel;
using System.Text.Json.Serialization;

namespace Javbuddy.Services.Api;

// The /api/v1 release and download contracts: Prowlarr searches and grabs, the download queue, its history, the
// deleted-movie history and qBittorrent's own torrent list (see ApiContracts.cs for the conventions). They never carry
// a release's or download's URL (a Prowlarr download link holds Prowlarr's API key) or a server path (save or content
// path): a release is grabbed by its opaque releaseId, and a download's destination is a name.

/// <summary>Where a download stands: <c>queued</c> (sent to qBittorrent, not yet seen there), <c>downloading</c>,
/// <c>seeding</c> (finished and uploading), <c>completed</c> (finished and stopped), <c>error</c>, or <c>removed</c>
/// (taken out of the queue, in the history only).</summary>
[JsonConverter(typeof(ApiEnumConverter<DownloadStatus>))]
public enum DownloadStatus
{
    [JsonStringEnumMemberName("queued")] Queued,
    [JsonStringEnumMemberName("downloading")] Downloading,
    [JsonStringEnumMemberName("seeding")] Seeding,
    [JsonStringEnumMemberName("completed")] Completed,
    [JsonStringEnumMemberName("removed")] Removed,
    [JsonStringEnumMemberName("error")] Error,
}

/// <summary>Whether a finished download can be sorted into the library: <c>notLookedUp</c> (nobody has looked up its movie),
/// <c>lookingUp</c>, <c>ready</c> (every check passes), <c>needsYou</c> (the user has to settle something, or the sort
/// failed), <c>unavailable</c> (it couldn't be looked up or checked, or hasn't been checked since Javbuddy
/// started), <c>queued</c> (in the sort queue) or <c>sorting</c>.</summary>
[JsonConverter(typeof(ApiEnumConverter<DownloadSortState>))]
public enum DownloadSortState
{
    [JsonStringEnumMemberName("notLookedUp")] NotLookedUp,
    [JsonStringEnumMemberName("lookingUp")] LookingUp,
    [JsonStringEnumMemberName("ready")] Ready,
    [JsonStringEnumMemberName("needsYou")] NeedsYou,
    [JsonStringEnumMemberName("unavailable")] Unavailable,
    [JsonStringEnumMemberName("queued")] Queued,
    [JsonStringEnumMemberName("sorting")] Sorting,
}

/// <summary>A qBittorrent torrent's state, grouped as Activity › Torrents filters it: <c>downloading</c>,
/// <c>finished</c> (seeding or stopped after finishing), <c>paused</c> (stopped before finishing), <c>error</c>, or
/// <c>other</c> for a passing state (moving, checking resume data) or an unknown one.</summary>
[JsonConverter(typeof(ApiEnumConverter<ClientTorrentState>))]
public enum ClientTorrentState
{
    [JsonStringEnumMemberName("downloading")] Downloading,
    [JsonStringEnumMemberName("finished")] Finished,
    [JsonStringEnumMemberName("paused")] Paused,
    [JsonStringEnumMemberName("error")] Error,
    [JsonStringEnumMemberName("other")] Other,
}

/// <summary>The resolution a release's title names: <c>2160p</c> (also for "4K" and "UHD"), <c>1080p</c> (also for "FHD"),
/// <c>720p</c> or <c>480p</c>.</summary>
[JsonConverter(typeof(ApiEnumConverter<ReleaseResolution>))]
public enum ReleaseResolution
{
    [JsonStringEnumMemberName("2160p")] P2160,
    [JsonStringEnumMemberName("1080p")] P1080,
    [JsonStringEnumMemberName("720p")] P720,
    [JsonStringEnumMemberName("480p")] P480,
}

/// <summary>POST /movies/{id}/releases/search: Prowlarr's results for the movie's code, most seeders first. Each release's
/// <c>releaseId</c> grabs it through POST /movies/{id}/grab until <c>expiresAt</c> (30 minutes; null when nothing was
/// found). <c>movieStatus</c> is the movie's own status, and <c>activeDownloadIds</c> are its downloads in GET /queue that
/// haven't failed, newest first (empty when there is none). <c>disabledIndexers</c> are the indexers Prowlarr
/// skipped.</summary>
public sealed record ReleaseSearch(
    int MovieId,
    string Code,
    ApiMovieStatus MovieStatus,
    [property: Description("Its downloads in the queue without an error, newest first.")] IReadOnlyList<int> ActiveDownloadIds,
    DateTime? ExpiresAt,
    IReadOnlyList<ReleaseItem> Releases,
    IReadOnlyList<DisabledIndexer> DisabledIndexers);

/// <summary>One release. <c>ageDays</c> is Prowlarr's age; <c>protocol</c> is torrent, or null when Prowlarr
/// doesn't say. Usenet releases are left out, since Javbuddy grabs to qBittorrent. <c>parsedCode</c> is the code in the title,
/// the first one when it has several, and <c>matchesMovie</c> whether that is the movie searched for; both are null when no code
/// was found. <c>resolution</c> is null when the title names none of the four.</summary>
public sealed record ReleaseItem(
    string ReleaseId,
    string? Title,
    string? Indexer,
    int IndexerId,
    long SizeBytes,
    int? Seeders,
    int? Leechers,
    int? Grabs,
    int AgeDays,
    DateTime? PublishDate,
    string? Protocol,
    string? ParsedCode,
    [property: Description("Whether parsedCode is this movie's.")] bool? MatchesMovie,
    ReleaseResolution? Resolution);

/// <summary>An indexer Prowlarr skipped: switched off (<c>disabledUntil</c> null) or blocked for a while after repeated
/// failures.</summary>
public sealed record DisabledIndexer(int Id, string Name, string Reason, DateTime? DisabledUntil);

/// <summary>POST /movies/{id}/grab: a <c>releaseId</c> from POST /movies/{id}/releases/search for the same movie.</summary>
public sealed record ReleaseGrabRequest([ApiNotNull] string? ReleaseId);

/// <summary>The release sent to qBittorrent for the movie. It shows in GET /queue at once, as <c>queued</c> until the next
/// qBittorrent sync sees it. Its releaseId is used up. <c>downloadId</c> is the download's <c>id</c> there. <c>warning</c> is only
/// there when the title names another movie, the movie was already owned, or it already had an active download; the release was
/// sent all the same.</summary>
public sealed record ReleaseGrab(
    int MovieId,
    string Code,
    string? Title,
    string? Indexer,
    long SizeBytes,
    int DownloadId,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Warning = null);

/// <summary>A download in the queue (grabbed, or taken over from qBittorrent, and not yet sorted or removed).
/// <c>progress</c> (0-1), <c>downloadSpeedBytesPerSec</c> and <c>etaSeconds</c> are live from qBittorrent when it
/// answered, else as of the last sync; <c>etaSeconds</c> is null when there's no estimate. <c>hash</c> is null until
/// the sync finds the torrent. <c>addedOutsideJavbuddy</c> marks a taken-over torrent, which removing only stops
/// tracking. <c>error</c> says what went wrong with the download, null when nothing did.
/// <c>webUrl</c> is the movie's Javbuddy page. <c>sortState</c> and <c>sortQuestions</c> are only there for a finished download
/// or one in the sort queue: whether it can be sorted, and everything that is in the way, as sentences for the user (empty when
/// nothing is). They are as of the last check; reading the queue starts none.</summary>
public sealed record QueueItem(
    int Id,
    int MovieId,
    string MovieCode,
    string? ReleaseTitle,
    string? Indexer,
    long? SizeBytes,
    DownloadStatus Status,
    double? Progress,
    long? DownloadSpeedBytesPerSec,
    long? EtaSeconds,
    DateTime GrabbedAt,
    DateTime? CompletedAt,
    string? Hash,
    bool AddedOutsideJavbuddy,
    string? Error,
    string WebUrl,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull), Description("Only for a download that has finished or is in the sort queue: whether it can be sorted into the library.")] DownloadSortState? SortState = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull), Description("Comes with sortState: what the user has to settle first, or why it couldn't be looked up or checked.")] IReadOnlyList<string>? SortQuestions = null);

/// <summary>A download whose movie is being looked up from now on. No route returns this, only the MCP tool
/// look_up_download.</summary>
public sealed record DownloadLookup(int DownloadId, string Code);

/// <summary>A download added to the sort queue, with what it was queued with. <c>destination</c> is the name of the library
/// folder its files go to, never a path. With <c>deletesDownload</c> the torrent and its files are deleted once it is sorted and
/// Javbuddy's checks allow it; with <c>keepsSeeding</c> the library gets copies, and that waits for the seeding goal.
/// <c>warning</c> is only there when something speaks against sorting it unattended. No route returns this, only the MCP tool
/// sort_download.</summary>
public sealed record DownloadSort(
    int DownloadId,
    string Code,
    [property: Description("The library folder's name.")] string Destination,
    [property: Description("The torrent and its downloaded files are deleted after the sort.")] bool DeletesDownload,
    [property: Description("The library gets copies, and the torrent seeds on.")] bool KeepsSeeding,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Warning = null);

/// <summary>GET /queue: the queue, newest grab first. <c>liveProgress</c> is false when qBittorrent couldn't be asked
/// (not configured or unreachable), so progress is as of the last sync.</summary>
public sealed record QueueList(IReadOnlyList<QueueItem> Items, bool LiveProgress);

/// <summary>GET /queue/status: how many downloads are in the queue and how many are in each status. <c>completed</c>
/// is finished and stopped, waiting to be sorted.</summary>
public sealed record QueueStatus(int Count, int Queued, int Downloading, int Seeding, int Completed, int Errors);

/// <summary>POST /queue/remove: up to 500 queue ids.</summary>
public sealed record QueueRemoveRequest([ApiNotNull, ApiLimits(Min = 1, Max = ApiDownloadOperations.MaxRemoveIds)] IReadOnlyList<int>? Ids);

/// <summary>The downloads taken out of the queue (<c>removed</c>), with their torrents taken out of qBittorrent (the torrent
/// only; downloaded files stay). <c>unfollowed</c> lists those of them whose torrent was taken over, and so is still in
/// qBittorrent and only no longer followed.</summary>
public sealed record QueueRemoval(
    IReadOnlyList<int> Removed,
    [property: Description("Those of removed whose torrent is still in qBittorrent.")] IReadOnlyList<int> Unfollowed);

/// <summary>A download that is still in the queue, because qBittorrent didn't remove it, its torrent hasn't
/// shown up there yet or it is being sorted, and why.</summary>
public sealed record QueueRemovalFailure(int Id, string Error);

/// <summary>The 502 of a queue removal: a ProblemDetails that also lists the downloads that were removed all the same
/// (<c>removed</c> and <c>unfollowed</c>, as in the 200) and the ones that weren't (retry those).</summary>
// The route builds the answer from the problem's extensions; this record only documents it.
public sealed record QueueRemovalProblem(
    string Type,
    string Title,
    int Status,
    string Detail,
    IReadOnlyList<int> Removed,
    IReadOnlyList<int> Unfollowed,
    IReadOnlyList<QueueRemovalFailure> Failed);

/// <summary>A download that left the queue: sorted (<c>sortedAt</c>), removed (<c>removedAt</c>), or both.
/// <c>error</c> is as in GET /queue.</summary>
public sealed record HistoryItem(
    int Id,
    int MovieId,
    string MovieCode,
    string? ReleaseTitle,
    string? Indexer,
    long? SizeBytes,
    DownloadStatus Status,
    DateTime GrabbedAt,
    DateTime? CompletedAt,
    DateTime? SortedAt,
    DateTime? RemovedAt,
    bool AddedOutsideJavbuddy,
    string? Error,
    string WebUrl);

/// <summary>A movie removed from the library, newest first. <c>previousStatus</c> is what it was when deleted.
/// <c>webUrl</c> is the page for its code. <c>deletionId</c> numbers the deletion record: it isn't a movie id, and no
/// route takes it.</summary>
public sealed record DeletedMovieItem(
    [property: Description("Numbers the deletion record, not a movie id.")] int DeletionId,
    string Code,
    string? Title,
    ApiMovieStatus PreviousStatus,
    DateTime DeletedAt,
    string WebUrl);

/// <summary>A torrent in qBittorrent, whoever added it. <c>state</c> is qBittorrent's own; <c>status</c> groups it.
/// <c>trackedDownloadId</c>/<c>trackedMovieCode</c> name the download following it, in the queue or already sorted
/// (null when none); <c>suggestedCode</c> is the code its name suggests, for POST /torrents/{hash}/takeover.</summary>
public sealed record ClientTorrentItem(
    string Hash,
    string? Name,
    long SizeBytes,
    double Progress,
    string? State,
    ClientTorrentState Status,
    string? Category,
    IReadOnlyList<string> Tags,
    long DownloadSpeedBytesPerSec,
    long? EtaSeconds,
    DateTime? AddedAt,
    DateTime? CompletedAt,
    [property: Description("The download following it; can be in the history.")] int? TrackedDownloadId,
    string? TrackedMovieCode,
    string? SuggestedCode);

/// <summary>POST /torrents/{hash}/takeover: the code of the movie the torrent is (added when the library
/// doesn't track it, as POST /movies does, and matched as in /movies/status).</summary>
public sealed record TorrentTakeoverRequest([ApiNotNull, ApiLimits(Max = ApiMovieWriteOperations.MaxCodeLength)] string? Code);

/// <summary>The download that follows the torrent: the new one, or the one that already did. Its fields are those of a download in
/// GET /queue, without <c>sortState</c> and <c>sortQuestions</c>. <c>sortedAt</c> is set when the torrent was already sorted: the download is then in GET /history and not in the
/// queue, and nothing was changed. <c>added</c> is whether the movie was newly added to the library, and <c>deletedAt</c> when
/// that movie had been deleted from it before, null when it never was. <c>warning</c> is only there
/// when the torrent already followed a download that isn't of the code's movie, and names the download's. A pack is also of its
/// other movies, unless they were left out of the sort.</summary>
public sealed record TorrentTakeover(
    int Id,
    int MovieId,
    string MovieCode,
    string? ReleaseTitle,
    string? Indexer,
    long? SizeBytes,
    DownloadStatus Status,
    double? Progress,
    long? DownloadSpeedBytesPerSec,
    long? EtaSeconds,
    DateTime GrabbedAt,
    DateTime? CompletedAt,
    [property: Description("Set when it was already sorted; it's then in the history.")] DateTime? SortedAt,
    string? Hash,
    bool AddedOutsideJavbuddy,
    string? Error,
    string WebUrl,
    [property: Description("The movie was newly added.")] bool Added,
    [property: Description("When the movie just added had been deleted from the library before; null if it wasn't.")] DateTime? DeletedAt,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Warning = null);
