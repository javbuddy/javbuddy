using System.Text.Json.Serialization;

namespace Javbuddy.Services.QBittorrent;

// Mirrors qBittorrent's WebUI API v2 GET /api/v2/torrents/info response.
// Field names verified against the qBittorrent WebUI API spec — confirm against a live
// instance if a running version behaves differently.

public sealed class QBittorrentTorrentDto
{
    [JsonPropertyName("hash")]
    public string? Hash { get; set; }

    [JsonPropertyName("name")]
    public string? Name { get; set; }

    /// <summary>Of the files chosen for downloading.</summary>
    [JsonPropertyName("size")]
    public long Size { get; set; }

    /// <summary>Of all files.</summary>
    [JsonPropertyName("total_size")]
    public long TotalSize { get; set; }

    [JsonPropertyName("progress")]
    public double Progress { get; set; }

    [JsonPropertyName("dlspeed")]
    public long DlSpeed { get; set; }

    [JsonPropertyName("eta")]
    public long Eta { get; set; }

    [JsonPropertyName("state")]
    public string? State { get; set; }

    [JsonPropertyName("save_path")]
    public string? SavePath { get; set; }

    /// <summary>The torrent's folder for incomplete downloads, or empty when it uses none. Also reported for a finished torrent,
    /// whose files aren't there any more.</summary>
    [JsonPropertyName("download_path")]
    public string? DownloadPath { get; set; }

    /// <summary>The torrent's own folder, or empty when it has none.</summary>
    [JsonPropertyName("root_path")]
    public string? RootPath { get; set; }

    /// <summary>Absolute path of the torrent's actual content — the root folder for a
    /// multi-file torrent, or the file itself for a single-file torrent. Unlike save_path
    /// (the download root), this already includes any per-torrent subfolder qBittorrent
    /// created, so it's the right value to look for its files in when sorting.</summary>
    [JsonPropertyName("content_path")]
    public string? ContentPath { get; set; }

    /// <summary>Empty string for an uncategorized torrent.</summary>
    [JsonPropertyName("category")]
    public string? Category { get; set; }

    [JsonPropertyName("tags")]
    public string? Tags { get; set; }

    [JsonPropertyName("added_on")]
    public long AddedOn { get; set; }

    [JsonPropertyName("completion_on")]
    public long CompletionOn { get; set; }

    /// <summary>-1 for a ratio of 9999 and more.</summary>
    [JsonPropertyName("ratio")]
    public double? Ratio { get; set; }

    [JsonPropertyName("seeding_time")]
    public long? SeedingTime { get; set; }

    /// <summary>The address of a tracker that works, empty when none does. Holds the user's passkey on private trackers, so it
    /// is neither stored nor logged.</summary>
    [JsonPropertyName("tracker")]
    public string? Tracker { get; set; }
}

/// <summary>One entry of GET /api/v2/torrents/files (verified against qBittorrent's torrentscontroller.cpp).</summary>
public sealed class QBittorrentFileDto
{
    /// <summary>Path relative to the torrent's save path, "/"-separated, including the torrent's own folder
    /// ("SNOS-509/SNOS-509.mp4").</summary>
    [JsonPropertyName("name")]
    public string? Name { get; set; }

    [JsonPropertyName("size")]
    public long Size { get; set; }
}
