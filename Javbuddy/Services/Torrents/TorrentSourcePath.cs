using Javbuddy.Services.Common;

namespace Javbuddy.Services.Torrents;

/// <summary>Where a torrent's files live on qBittorrent's side, for the sort wizard's scan/merge steps and the cleanup preview.</summary>
public static class TorrentSourcePath
{
    /// <summary>The torrent's own folder when it has one, else its content path (or save path when that's unknown).
    /// qBittorrent's content_path is the file itself for a torrent with a single file, even when that file sits inside
    /// the torrent's own folder ("SNOS-509/SNOS-509.mp4"): a video in a folder below the save path is in such a folder,
    /// so that folder is returned. A single video directly in the save path (a folder shared with other torrents), or
    /// anywhere outside it, is returned as it is.</summary>
    public static string Resolve(string? contentPath, string? savePath)
    {
        if (string.IsNullOrWhiteSpace(contentPath)) return savePath ?? "";
        if (!MediaFileTypes.IsReleaseVideo(contentPath)) return contentPath;

        var separator = contentPath.LastIndexOfAny(['/', '\\']);
        if (separator <= 0) return contentPath;

        var folder = contentPath[..separator];
        if (string.IsNullOrWhiteSpace(savePath)) return contentPath;

        // Only a folder inside the save path is the torrent's own; content elsewhere (a stale row still pointing into
        // qBittorrent's incomplete-downloads folder) may sit in a folder shared by other torrents.
        var normalizedFolder = TrimTrailingSlashes(folder);
        var normalizedSave = TrimTrailingSlashes(savePath);
        var isInsideSavePath = normalizedFolder.Length > normalizedSave.Length
            && normalizedFolder[normalizedSave.Length] == '/'
            && normalizedFolder.StartsWith(normalizedSave, StringComparison.OrdinalIgnoreCase);
        return isInsideSavePath ? folder : contentPath;
    }

    private static string TrimTrailingSlashes(string value) => value.Replace('\\', '/').TrimEnd('/');
}
