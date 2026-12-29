using Javbuddy.Models;
using Javbuddy.Services.Common;
using Javbuddy.Services.QBittorrent;
using Javbuddy.Services.VrMerge;

namespace Javbuddy.Services.Torrents;

/// <summary>A file named in a <see cref="TorrentCleanupWarning"/>. <paramref name="LastWriteUtc"/> is only known for files
/// Javbuddy can see itself, not for the torrent's; it tells a replaced file of the same size apart.</summary>
public sealed record TorrentCleanupFile(string Name, long Size, bool IsLink = false, DateTime? LastWriteUtc = null);

/// <summary>Files that deleting the torrent removes although no library video has their size, so they may be the only copy.
/// The user has to acknowledge exactly this warning before <see cref="ITorrentSortService.CleanupSourceAsync"/> deletes
/// them.</summary>
/// <param name="Code">The movie's code, or those of a pack's movies, separated by commas.</param>
/// <param name="UnmatchedFiles">The torrent's files without a counterpart in the library.</param>
/// <param name="LibraryFolder">The movie's library folder, or those of a pack's movies.</param>
/// <param name="LibraryVideos">All the videos in there.</param>
/// <param name="MergedVideo">The library video that is about as large as the unmatched files together, when those are parts
/// of one release: they were probably merged into it. Only the sizes were compared, so this doesn't say that the merge is
/// complete.</param>
/// <param name="LeftoverMerge">A video that the merge step seems to have written into the torrent's folder and that Javbuddy
/// couldn't match to a library video by size, with its path as qBittorrent sees it: the merged movie may not be sorted yet.
/// Its size is 0 when Javbuddy can't see it. qBittorrent leaves it in place, as it isn't one of the torrent's files.</param>
public sealed record TorrentCleanupWarning(
    string Code,
    IReadOnlyList<TorrentCleanupFile> UnmatchedFiles,
    string LibraryFolder,
    IReadOnlyList<TorrentCleanupFile> LibraryVideos,
    TorrentCleanupFile? MergedVideo = null,
    TorrentCleanupFile? LeftoverMerge = null)
{
    /// <summary>Whether both name the same files, so that acknowledging one covers the other.</summary>
    public bool NamesSameFilesAs(TorrentCleanupWarning? other) =>
        other is not null
        && LibraryFolder == other.LibraryFolder
        && LeftoverMerge == other.LeftoverMerge
        && UnmatchedFiles.SequenceEqual(other.UnmatchedFiles)
        && LibraryVideos.SequenceEqual(other.LibraryVideos);
}

/// <summary>Pure checks behind <see cref="ITorrentSortService.CheckCleanupAllowedAsync"/>: which of the torrent's
/// own files have no same-size copy in the movie's library folder. A move (or hard link) into the library keeps
/// the byte size, so a torrent file with no such counterpart may be the only copy, e.g. javinizer-go skipped it as
/// a duplicate of an older copy already in the library, or left it in place. VR parts merged before sorting never have
/// one, so this is a warning and not a refusal.</summary>
public static class TorrentCleanupSafety
{
    /// <summary>How far a merged video's size may be from its parts' together. Merging copies the streams, so only the
    /// container's overhead differs.</summary>
    private const double MergedSizeTolerance = 0.02;

    /// <summary>The torrent's significant files whose size matches none of <paramref name="libraryVideoSizes"/>, by name. Empty
    /// when every one has a counterpart, or when the torrent lists no files. A file that is
    /// <see cref="ReleaseFileRules.IsSmall"/> next to the largest one counts only when it can be a movie or a part of one.</summary>
    public static List<TorrentCleanupFile> FindFilesMissingFromLibrary(IEnumerable<QBittorrentFileDto> torrentFiles, IEnumerable<long> libraryVideoSizes)
    {
        var files = torrentFiles.Where(f => f.Size > 0 && !string.IsNullOrWhiteSpace(f.Name)).ToList();
        if (files.Count == 0) return [];

        var largest = files.Max(f => f.Size);
        var sizes = libraryVideoSizes.ToHashSet();
        var smallParts = ReleaseFileRules.FindSmallParts([.. files.Where(f => MediaFileTypes.IsReleaseVideo(f.Name)).Select(f => (f.Name!, f.Size))], largest);
        return Sorted(files.Where(f => (!ReleaseFileRules.IsSmall(f.Size, largest) || CanBeMovie(f.Name!)) && !sizes.Contains(f.Size)).Select(f => new TorrentCleanupFile(f.Name!, f.Size)));

        bool CanBeMovie(string path) => MediaFileTypes.IsReleaseVideo(path) && !ReleaseFileRules.IsSampleName(FileName(path))
            && (smallParts.Contains(path) || ReleaseFileRules.GetMovieKey(FileName(path)) is not null);
    }

    /// <summary>Recognizes a merge from the files alone, for one made outside Javbuddy or before it kept records of its own
    /// (see <see cref="AreAllMerged"/>): the parts that the merge
    /// step would find in the torrent, and the library video that is about as large as all of them together. Null unless
    /// the parts include every one of the <paramref name="missing"/> files and none of them is in the library itself.</summary>
    public static (List<TorrentCleanupFile> Parts, TorrentCleanupFile MergedVideo)? FindMergedVideo(
        IEnumerable<QBittorrentFileDto> torrentFiles, IReadOnlyCollection<TorrentCleanupFile> missing, IReadOnlyCollection<TorrentCleanupFile> libraryVideos)
    {
        // The merge step looks at one folder at a time.
        var folders = torrentFiles
            .Where(f => f.Size > 0 && !string.IsNullOrWhiteSpace(f.Name))
            .GroupBy(f => f.Name![..(f.Name!.LastIndexOf('/') + 1)]);
        foreach (var folder in folders)
        {
            var parts = VrPartDetector.DetectParts(folder.Select(f => new VrFileEntry(f.Name!, f.Name![folder.Key.Length..], f.Size)).ToList());
            if (parts.Count < 2 || missing.Any(m => parts.All(p => p.Path != m.Name))) continue;
            if (parts.Any(p => libraryVideos.Any(v => v.Size == p.SizeBytes))) continue;

            var total = parts.Sum(p => p.SizeBytes);
            var merged = libraryVideos
                .Where(v => Math.Abs(v.Size - total) <= total * MergedSizeTolerance)
                .MinBy(v => Math.Abs(v.Size - total));
            if (merged is not null) return (Sorted(parts.Select(p => new TorrentCleanupFile(p.Path, p.SizeBytes))), merged);
        }

        return null;
    }

    /// <summary>Whether every one of the <paramref name="missing"/> files is a part of a merge Javbuddy made and verified, and
    /// each merged video is in the library with the size it had then.</summary>
    public static bool AreAllMerged(IReadOnlyCollection<TorrentCleanupFile> missing, IReadOnlyCollection<TorrentMerge> recorded, IReadOnlyCollection<TorrentCleanupFile> libraryVideos)
    {
        var parts = recorded
            .Where(m => m.MergedSize > 0 && libraryVideos.Any(v => v.Size == m.MergedSize))
            .SelectMany(m => m.Parts)
            .Select(p => (FileName(p.Path), p.Size))
            .ToHashSet();
        return missing.All(m => parts.Contains((FileName(m.Name), m.Size)));
    }

    /// <summary>Whether a file of the torrent (its path within it) is one of these, whose paths start wherever the program that
    /// named them sees the download.</summary>
    public static bool IsAmong(string torrentFile, IEnumerable<string> paths) =>
        paths.Any(p => p.Replace('\\', '/').EndsWith("/" + torrentFile, StringComparison.Ordinal));

    private static string FileName(string path) => path[(path.LastIndexOfAny(['/', '\\']) + 1)..];

    private static List<TorrentCleanupFile> Sorted(IEnumerable<TorrentCleanupFile> files) =>
        files.OrderBy(f => f.Name, StringComparer.OrdinalIgnoreCase).ThenBy(f => f.Name, StringComparer.Ordinal).ToList();
}
