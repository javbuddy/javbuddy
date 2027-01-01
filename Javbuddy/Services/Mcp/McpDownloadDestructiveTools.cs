using System.ComponentModel;
using Javbuddy.Services.Api;
using Javbuddy.Services.Movies;
using Javbuddy.Services.QBittorrent;
using Javbuddy.Services.Torrents;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace Javbuddy.Services.Mcp;

/// <summary>The download tools that act on qBittorrent: grabbing a release starts a real download, and removing a
/// download takes its torrent out of qBittorrent (its downloaded files are kept; no tool deletes files). Offered only
/// with <c>Mcp__AllowDestructive=true</c> (<c>McpEndpoints.DestructiveToolTypes</c>).</summary>
[McpServerToolType]
public sealed class McpDownloadDestructiveTools(
    IMovieDetailQueryService details,
    IQBittorrentClient qBittorrent,
    ITorrentGrabService grabs,
    ITorrentQueueService queue,
    ApiHandoffCache handoffs)
{
    /// <summary>The most downloads one remove_download call may remove.</summary>
    public const int MaxRemoveDownloads = 200;

    [McpServerTool(Name = "grab_release", ReadOnly = false, Destructive = true, Idempotent = false, OpenWorld = true,
        UseStructuredContent = true, OutputSchemaType = typeof(ReleaseGrab))]
    [Description("Send a release from search_releases to qBittorrent: starts a real download. The releaseId must come from a search for the same movie in the last 30 minutes, and is used up by the grab. If qBittorrent timed out or the connection to it was lost, it may have the torrent all the same: look for it with list_client_torrents before trying again, and if it's there, use take_over_torrent once it has finished downloading.")]
    public async Task<CallToolResult> GrabRelease(
        [Description("The movie's id, as search_releases returned it.")] int movieId,
        [Description("The release's releaseId from search_releases.")] string releaseId,
        CancellationToken ct = default)
    {
        // The shared operation's message names the REST route.
        if (string.IsNullOrWhiteSpace(releaseId))
        {
            return McpToolResults.Error(ApiError.Invalid("releaseId", "releaseId is required: one search_releases returned."));
        }
        return McpToolResults.From(
            await ApiDownloadOperations.GrabAsync(movieId, releaseId, details, qBittorrent, grabs, handoffs, ct),
            grab => $"Sent \"{grab.Title}\" to qBittorrent for {grab.Code} (movie id {grab.MovieId}); it's in the queue.");
    }

    [McpServerTool(Name = "remove_download", ReadOnly = false, Destructive = true, Idempotent = true, OpenWorld = true,
        UseStructuredContent = true, OutputSchemaType = typeof(QueueRemoval))]
    [Description("Take downloads out of the queue and their torrents out of qBittorrent. Downloaded files stay on disk; a taken-over torrent stays in qBittorrent and is only no longer followed. Every id must be in the queue (get_download_queue), or nothing is removed. removed lists every download that left the queue, unfollowed those of them whose torrent is still in qBittorrent. If qBittorrent doesn't remove some, the others are still removed and the error names both; retry only the ones still in the queue. One grabbed moments ago can fail because its torrent hasn't shown up yet: try it again in a minute.")]
    public async Task<CallToolResult> RemoveDownload(
        [Description("The ids of the downloads to remove (1-200; id in get_download_queue).")] int[] downloadIds,
        CancellationToken ct = default)
    {
        // Checked here so the error names this tool's argument, not the REST route's ids.
        if (downloadIds is not { Length: > 0 } || downloadIds.Length > MaxRemoveDownloads)
        {
            return McpToolResults.Error(ApiError.Invalid("downloadIds", $"downloadIds must hold between 1 and {MaxRemoveDownloads} ids."));
        }
        return McpToolResults.From(
            await ApiDownloadOperations.RemoveAsync(downloadIds, MaxRemoveDownloads, queue, qBittorrent, ct),
            SummarizeRemoval);
    }

    private static string SummarizeRemoval(QueueRemoval removal)
    {
        var deleted = removal.Removed.Count - removal.Unfollowed.Count;
        var parts = new List<string>();
        if (deleted > 0) parts.Add($"Removed {deleted} downloads from the queue and qBittorrent; their files are kept.");
        if (removal.Unfollowed.Count > 0) parts.Add($"Stopped following {removal.Unfollowed.Count} taken-over downloads; their torrents are still in qBittorrent.");
        return string.Join(" ", parts);
    }
}
