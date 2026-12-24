using System.Text;
using Javbuddy.Services.Infrastructure;

namespace Javbuddy.Services.Torrents;

/// <summary>Where qBittorrent keeps a torrent's files, with the paths already rewritten to Javbuddy's view where a path
/// mapping covers them. <paramref name="FileNames"/> are relative to <paramref name="SavePath"/>.</summary>
public sealed record TorrentFileLocation(string SavePath, string? ContentPath, IReadOnlyCollection<string> FileNames);

/// <summary>Whether a torrent's files are the library's own files rather than a second copy of them, in which case
/// deleting the torrent deletes the movie. A hard link or a copy is a directory entry of its own, so it isn't one of
/// those. Used by <see cref="ITorrentSortService.CheckCleanupAllowedAsync"/>, next to the size comparison in
/// <see cref="TorrentCleanupSafety"/>, which a file compared with itself always passes. Paths are compared ignoring
/// case, since a wrong match only refuses a cleanup.</summary>
public static class TorrentLibraryOverlap
{
    private enum EntryState { Unknown, Absent, Present }

    /// <summary>Why deleting the torrent's files could delete library files, or null when it can't.
    /// <paramref name="libraryVideoNames"/> are the video files directly in <paramref name="movieFolder"/>.</summary>
    public static string? FindProblem(
        TorrentFileLocation torrent,
        IEnumerable<string> libraryRoots,
        string movieFolder,
        IReadOnlyCollection<string> libraryVideoNames)
    {
        var entries = torrent.FileNames
            .Select(name => SplitLast($"{ToSlashes(torrent.SavePath).TrimEnd('/')}/{ToSlashes(name)}"))
            .ToList();

        // Only the folders are resolved, never the files: deleting a torrent entry that is itself a symbolic link into
        // the library removes the link.
        var folders = entries.Select(e => e.Folder).Append(torrent.SavePath);
        if (!string.IsNullOrWhiteSpace(torrent.ContentPath)) folders = folders.Append(SplitLast(ToSlashes(torrent.ContentPath)).Folder);
        var roots = libraryRoots.Where(r => !string.IsNullOrWhiteSpace(r)).SelectMany(PathForms).Distinct().ToList();
        var inLibrary = folders.Distinct().FirstOrDefault(folder => PathForms(folder).Any(f => roots.Any(r => IsSameOrInside(f, r))));
        if (inLibrary is not null)
        {
            return $"The torrent's files are inside your library ({inLibrary}), so deleting them would delete them from the library too. To stop seeding, remove the torrent in qBittorrent without deleting its files.";
        }

        // qBittorrent may see the library under a path that no mapping covers. Its path for a library file still ends in
        // the movie's folder and the file name, as only a folder further up is mounted elsewhere. A download can be named
        // like that as well, so then the file itself has to show that it isn't the library's.
        foreach (var libraryFolder in PathForms(movieFolder))
        {
            foreach (var videoName in libraryVideoNames)
            {
                var libraryTail = $"/{SplitLast(libraryFolder).Name}/{Comparable(videoName)}";
                foreach (var (folder, name) in entries)
                {
                    foreach (var torrentFolder in PathForms(folder))
                    {
                        if (!$"{torrentFolder}/{Comparable(name)}".EndsWith(libraryTail, StringComparison.OrdinalIgnoreCase)) continue;

                        var state = LookUp(folder, name);
                        if (state == EntryState.Unknown)
                        {
                            return $"Javbuddy can't tell whether {folder}/{name} is the file in your library or another copy, because it can't see that folder. If qBittorrent and Javbuddy see it at different paths, add a path mapping with a Javbuddy prefix in Settings > Connections.";
                        }

                        if (string.Equals(torrentFolder, libraryFolder, StringComparison.OrdinalIgnoreCase)
                            || state == EntryState.Present && IsSameFolder(folder, movieFolder))
                        {
                            return $"{folder}/{name} is the file in your library, not another copy, so deleting the torrent's files would delete the movie. To stop seeding, remove the torrent in qBittorrent without deleting its files.";
                        }
                    }
                }
            }
        }

        return null;
    }

    /// <summary>Whether the folder has this entry. Read from the listing, as <see cref="File.Exists"/> also says no when
    /// access is denied.</summary>
    private static EntryState LookUp(string folder, string name)
    {
        if (!Path.IsPathFullyQualified(folder)) return EntryState.Unknown;
        try
        {
            return Directory.EnumerateFileSystemEntries(folder)
                .Any(e => string.Equals(Comparable(Path.GetFileName(e)), Comparable(name), StringComparison.OrdinalIgnoreCase))
                ? EntryState.Present
                : EntryState.Absent;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return EntryState.Unknown;
        }
    }

    /// <summary>Whether both paths reach one folder, e.g. through two mounts of it, which no path shows. .NET has no API for
    /// a folder's identity, but one folder has one modification time, and two folders practically never share theirs.</summary>
    private static bool IsSameFolder(string folder, string otherFolder)
    {
        try
        {
            var before = Directory.GetLastWriteTimeUtc(folder);
            var other = Directory.GetLastWriteTimeUtc(otherFolder);
            var after = Directory.GetLastWriteTimeUtc(folder);
            // Written to in between: can't tell, so treated as the same.
            return before != after || before == other;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return true;
        }
    }

    /// <summary>The path as written and with its symbolic links followed. One that isn't absolute here (a Windows
    /// path from qBittorrent on another machine) is only normalized.</summary>
    private static IEnumerable<string> PathForms(string path)
    {
        if (!Path.IsPathFullyQualified(path)) return [Comparable(path)];
        return new[] { Comparable(Path.GetFullPath(path)), Comparable(PathContainment.ResolveLinks(path)) }.Distinct();
    }

    private static bool IsSameOrInside(string path, string folder) =>
        string.Equals(path, folder, StringComparison.OrdinalIgnoreCase)
        || path.StartsWith(folder + "/", StringComparison.OrdinalIgnoreCase);

    private static (string Folder, string Name) SplitLast(string path)
    {
        var trimmed = path.TrimEnd('/');
        var separator = trimmed.LastIndexOf('/');
        return separator < 0 ? ("", trimmed) : (separator == 0 ? "/" : trimmed[..separator], trimmed[(separator + 1)..]);
    }

    private static string ToSlashes(string path) => path.Replace('\\', '/');

    /// <summary>Forward slashes, none at the end, and composed characters: macOS and some network shares report accents and
    /// kana decomposed.</summary>
    private static string Comparable(string path)
    {
        var slashed = ToSlashes(path).TrimEnd('/');
        try
        {
            return slashed.Normalize(NormalizationForm.FormC);
        }
        catch (ArgumentException)
        {
            // Not valid Unicode, e.g. a file name in another encoding.
            return slashed;
        }
    }
}
