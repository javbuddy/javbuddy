using System.ComponentModel;
using Javbuddy.Services.Api;
using Javbuddy.Services.Javinizer;
using Javbuddy.Services.Movies;
using Javbuddy.Services.Prowlarr;
using Javbuddy.Services.QBittorrent;
using Javbuddy.Services.Torrents;
using Javbuddy.Services.Torrents.SortQueue;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace Javbuddy.Services.Mcp;

/// <summary>The download tools that act on qBittorrent or on files, and the one that gets a download ready to be sorted:
/// grabbing a release starts a real download, sorting a finished download moves its files into the library and, if the user's
/// settings say so, deletes the download with what is left of it, and removing a download takes its torrent out of qBittorrent
/// (its downloaded files are kept). Looking up a finished download changes neither, but is only of use before sorting it, so it
/// is offered with them. Offered only with <c>Mcp__AllowDestructive=true</c>
/// (<c>McpEndpoints.DestructiveToolTypes</c>).</summary>
[McpServerToolType]
public sealed class McpDownloadDestructiveTools(
    IMovieDetailQueryService details,
    IQBittorrentClient qBittorrent,
    ITorrentGrabService grabs,
    ITorrentQueueService queue,
    ISortQueueService sorts,
    ISortReadinessService sortReadiness,
    SortReadinessTracker sortTracker,
    IConfiguration configuration,
    ApiHandoffCache handoffs)
{
    /// <summary>The most downloads one remove_download call may remove.</summary>
    public const int MaxRemoveDownloads = 200;

    [McpServerTool(Name = "grab_release", ReadOnly = false, Destructive = true, Idempotent = false, OpenWorld = true,
        UseStructuredContent = true, OutputSchemaType = typeof(ReleaseGrab))]
    [Description("Send a release from search_releases to qBittorrent: starts a real download. The releaseId must come from a search for the same movie in the last 30 minutes, and is used up by the grab. downloadId is the download's id in get_download_queue. A warning says that the title names another movie, or that the movie was already owned or downloading; the release is sent all the same, so check search_releases' matchesMovie, movieStatus and activeDownloadIds first. If qBittorrent timed out or the connection to it was lost, it may have the torrent all the same: look for it with list_client_torrents before trying again, and if it's there, use take_over_torrent once it has finished downloading.")]
    public async Task<CallToolResult> GrabRelease(
        [Description("The movie's id, as search_releases returned it.")] int movieId,
        [Description("The release's releaseId from search_releases.")] string releaseId,
        CancellationToken ct = default)
    {
        var outcome = await ApiDownloadOperations.GrabAsync(movieId, releaseId, details, qBittorrent, grabs, queue, handoffs, ct);
        if (outcome.Error is { Kind: ApiErrorKind.Gone } gone)
        {
            return McpToolResults.Error(WhyGone(movieId, releaseId) ?? gone);
        }
        return McpToolResults.From(
            outcome,
            grab => $"Sent \"{McpSummary.Title(grab.Title)}\" to qBittorrent for {McpSummary.Name(grab.Code)} (movie id {grab.MovieId}); it's download {grab.DownloadId} in the queue.{McpSummary.Warning(grab.Warning, grab.Code)}");
    }

    /// <summary>Why the releaseId can't be used when it was given out and is still known, where searching again would be
    /// the wrong advice: it was grabbed already, may have been, is being grabbed, or belongs to another movie. Null for an
    /// expired or unknown one.</summary>
    private ApiError? WhyGone(int movieId, string releaseId)
    {
        switch (handoffs.FindClaim<ReleaseResourceDto>(releaseId))
        {
            case HandoffClaimState.Running:
                return BeingGrabbed();
            case HandoffClaimState.Used:
                return ApiError.Conflict("That release was already grabbed. Check get_download_queue for its download.");
            case HandoffClaimState.Unknown:
                return ApiError.Conflict("The grab of that release broke off after it began, so it isn't known whether qBittorrent has it. Look for it with get_download_queue and list_client_torrents; if neither has it, search again with search_releases.");
        }
        return handoffs.FindOwner<ReleaseResourceDto>(releaseId) switch
        {
            null => null,
            // The other grab failed just now and gave it back.
            { } owner when owner == movieId => BeingGrabbed(),
            { } owner => ApiError.Invalid("movieId", $"That releaseId is from a search for movie id {owner}, not {movieId}. It only works with movieId {owner}."),
        };
    }

    private static ApiError BeingGrabbed() =>
        ApiError.Conflict("That release is being grabbed right now. Check get_download_queue for its download; if it isn't there, try again.");

    // Moves and deletes nothing. javinizer-go asks outside sites about the movie.
    [McpServerTool(Name = "look_up_download", ReadOnly = false, Destructive = false, Idempotent = false, OpenWorld = true,
        UseStructuredContent = true, OutputSchemaType = typeof(DownloadLookup))]
    [Description("Have the movie of a finished download looked up, as Look up on the Queue page does, which it needs before it can be sorted. Only for a download whose sortState in get_download_queue is notLookedUp, such as one just taken over. Any other is left as it is, and the error says its state: looking it up again could undo what the user chose on its sort page. Moves no files. If the user has automatic sorting on, Javbuddy may sort the download by itself once it's ready. This returns once the lookup has started: follow it with get_download_queue until its sortState is no longer lookingUp.")]
    public async Task<CallToolResult> LookUpDownload(
        [Description("The download's id in get_download_queue.")] int downloadId,
        CancellationToken ct = default) =>
        McpToolResults.From(
            await ApiSortOperations.LookUpAsync(downloadId, queue, sorts, sortReadiness, sortTracker, ct),
            lookup => $"Started looking up the movie of download {lookup.DownloadId} ({McpSummary.Name(lookup.Code)}). Follow it with get_download_queue.");

    [McpServerTool(Name = "sort_download", ReadOnly = false, Destructive = true, Idempotent = false, OpenWorld = true,
        UseStructuredContent = true, OutputSchemaType = typeof(DownloadSort))]
    [Description("Sort a finished download into the library: its files are moved there and get new names, metadata and an .nfo, as Quick sort on the Queue page does. The .nfo of a movie already owned may be rewritten. There is no undo over MCP. Only for a download whose sortState in get_download_queue is ready. It is checked again first, so one that is unavailable may work too, unless its movie isn't looked up; look_up_download is for one that is notLookedUp. For any other, nothing is moved or queued, and the error says why and what the user has to settle in the web UI. The user's settings decide where the files go (destination), whether the library gets copies because the torrent has to keep seeding (keepsSeeding), and whether the torrent and its downloaded files are deleted afterwards (deletesDownload). A warning says that the movie was already owned, or why Javbuddy leaves such a download to the user; it is sorted all the same. This returns once the sort is queued: follow it with get_download_queue, where a failed sort is needsYou, and then get_download_history, which has it once it is sorted.")]
    public async Task<CallToolResult> SortDownload(
        [Description("The download's id in get_download_queue.")] int downloadId,
        CancellationToken ct = default) =>
        McpToolResults.From(
            await ApiSortOperations.SortAsync(downloadId, queue, sorts, sortReadiness, sortTracker, JavinizerEnvConfig.GetDestinationAliases(configuration), ct),
            SummarizeSort);

    private static string SummarizeSort(DownloadSort sort)
    {
        var what = (sort.KeepsSeeding, sort.DeletesDownload) switch
        {
            (true, true) => "get copies of its files, and the download is deleted once it has seeded long enough",
            (true, false) => "get copies of its files, and the download keeps seeding",
            (false, true) => "get its files, and the download is then deleted",
            (false, false) => "get its files, and the download isn't deleted",
        };
        return $"Added download {sort.DownloadId} ({McpSummary.Name(sort.Code)}) to the sort queue: {McpSummary.Name(sort.Destination)} will {what}. Follow it with get_download_queue, then get_download_history.{McpSummary.Warning(sort.Warning, sort.Code)}";
    }

    [McpServerTool(Name = "remove_download", ReadOnly = false, Destructive = true, Idempotent = true, OpenWorld = true,
        UseStructuredContent = true, OutputSchemaType = typeof(QueueRemoval))]
    [Description("Take downloads out of the queue and their torrents out of qBittorrent. Downloaded files stay on disk; a taken-over torrent stays in qBittorrent and is only no longer followed. Every id must be in the queue (get_download_queue), or nothing is removed. removed lists every download that left the queue, unfollowed those of them whose torrent is still in qBittorrent. If qBittorrent doesn't remove some, the others are still removed and the error names both; retry only the ones still in the queue. One grabbed moments ago can fail because its torrent hasn't shown up yet: try it again in a minute.")]
    public async Task<CallToolResult> RemoveDownload(
        [Description("The ids of the downloads to remove (1-200; id in get_download_queue).")] int[] downloadIds,
        CancellationToken ct = default) =>
        McpToolResults.From(
            await ApiDownloadOperations.RemoveAsync(downloadIds, MaxRemoveDownloads, queue, qBittorrent, ct),
            SummarizeRemoval);

    private static string SummarizeRemoval(QueueRemoval removal)
    {
        var deleted = removal.Removed.Count - removal.Unfollowed.Count;
        var parts = new List<string>();
        if (deleted > 0) parts.Add($"Removed {McpSummary.Count(deleted, "download")} from the queue and qBittorrent; {McpSummary.Noun(deleted, "its", "their")} files are kept.");
        if (removal.Unfollowed.Count > 0) parts.Add($"Stopped following {McpSummary.Count(removal.Unfollowed.Count, "taken-over download")}; {McpSummary.Noun(removal.Unfollowed.Count, "its torrent is", "their torrents are")} still in qBittorrent.");
        return string.Join(" ", parts);
    }
}
