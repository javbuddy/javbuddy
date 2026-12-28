using Javbuddy.Models;
using Javbuddy.Services.QBittorrent;

namespace Javbuddy.Services.Torrents;

/// <summary>Copies qBittorrent's live torrent state onto TorrentDownload rows: <see cref="Apply"/> for the Queue
/// page's already-loaded rows (in memory only; nothing is saved), <see cref="ApplyLiveState"/> for the full state the
/// sync (and taking a torrent over) persists.</summary>
public static class TorrentLiveProgress
{
    /// <summary>Copies progress, download speed and ETA onto each row whose hash (case-insensitive)
    /// matches a live torrent. Rows without a hash or without a live match are left as they were.</summary>
    public static void Apply(IEnumerable<TorrentDownload> rows, IEnumerable<QBittorrentTorrentDto> live)
    {
        var byHash = live
            .Where(t => t.Hash is not null)
            .ToDictionary(t => t.Hash!, t => t, StringComparer.OrdinalIgnoreCase);

        foreach (var row in rows)
        {
            if (row.Hash is not null && byHash.TryGetValue(row.Hash, out var liveTorrent))
            {
                row.Progress = liveTorrent.Progress;
                row.DownloadSpeedBytesPerSec = liveTorrent.DlSpeed;
                row.EtaSeconds = liveTorrent.Eta;
                ApplySeeding(row, liveTorrent);
            }
        }
    }

    /// <summary>Copies qBittorrent's live state onto the row; returns true when the row's Status or
    /// CompletedAt changed (as opposed to just progress/speed/ETA/paths).</summary>
    public static bool ApplyLiveState(TorrentDownload row, QBittorrentTorrentDto live)
    {
        row.Progress = live.Progress;
        row.DownloadSpeedBytesPerSec = live.DlSpeed;
        row.EtaSeconds = live.Eta;
        ApplySeeding(row, live);
        var previousStatus = row.Status;
        var previousCompletedAt = row.CompletedAt;
        row.Status = MapStatus(live.State);
        row.SavePath = live.SavePath;
        row.ContentPath = live.ContentPath;
        if (live.CompletionOn > 0)
        {
            row.CompletedAt = DateTimeOffset.FromUnixTimeSeconds(live.CompletionOn).UtcDateTime;
        }
        return row.Status != previousStatus || row.CompletedAt != previousCompletedAt;
    }

    private static void ApplySeeding(TorrentDownload row, QBittorrentTorrentDto live)
    {
        row.Ratio = live.Ratio ?? row.Ratio;
        row.SeedingSeconds = live.SeedingTime ?? row.SeedingSeconds;
        row.TrackerHost = SeedGoals.HostOf(live.Tracker) ?? row.TrackerHost;
    }

    // qBittorrent's post-completion states, mapped to two distinct statuses: Seeding while it's
    // still actively (or waiting to) upload, Completed once it's been paused/stopped. Newer
    // qBittorrent versions renamed pausedUP/pausedDL to stoppedUP/stoppedDL — both are handled.
    private static TorrentDownloadStatus MapStatus(string? state) => state switch
    {
        "error" or "missingFiles" => TorrentDownloadStatus.Error,
        "uploading" or "stalledUP" or "forcedUP" or "queuedUP" => TorrentDownloadStatus.Seeding,
        "pausedUP" or "stoppedUP" or "checkingUP" => TorrentDownloadStatus.Completed,
        _ => TorrentDownloadStatus.Downloading
    };
}
