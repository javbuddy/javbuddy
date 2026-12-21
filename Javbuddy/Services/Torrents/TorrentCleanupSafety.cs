using Javbuddy.Services.QBittorrent;

namespace Javbuddy.Services.Torrents;

/// <summary>Pure check behind <see cref="ITorrentSortService.CheckCleanupAllowedAsync"/>: which of the torrent's
/// own files have no same-size copy in the movie's library folder. A move (or hard link) into the library keeps
/// the byte size, so a torrent file with no such counterpart may be the only copy, e.g. javinizer-go skipped it as
/// a duplicate of an older copy already in the library, or left it in place.</summary>
public static class TorrentCleanupSafety
{
    /// <summary>Files smaller than this fraction of the torrent's largest file are treated as extras (samples,
    /// covers, subtitles, .nfo) that javinizer-go doesn't organize, not as the movie itself.</summary>
    public const int SignificantFileDivisor = 4;

    /// <summary>The torrent's significant files (at least 1/<see cref="SignificantFileDivisor"/> of its largest
    /// file) whose size matches none of <paramref name="libraryVideoSizes"/>, by name. Empty when every one has a
    /// counterpart, or when the torrent lists no files.</summary>
    public static List<string> FindFilesMissingFromLibrary(IEnumerable<QBittorrentFileDto> torrentFiles, IEnumerable<long> libraryVideoSizes)
    {
        var files = torrentFiles.Where(f => f.Size > 0 && !string.IsNullOrWhiteSpace(f.Name)).ToList();
        if (files.Count == 0) return [];

        var threshold = files.Max(f => f.Size) / SignificantFileDivisor;
        var sizes = libraryVideoSizes.ToHashSet();
        return files
            .Where(f => f.Size >= threshold && !sizes.Contains(f.Size))
            .Select(f => f.Name!)
            .OrderBy(name => name, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }
}
