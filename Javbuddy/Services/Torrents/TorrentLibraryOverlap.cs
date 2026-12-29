using System.Text;
using Javbuddy.Services.Infrastructure;

namespace Javbuddy.Services.Torrents;

/// <summary>Whether a torrent's files are the library's own files rather than a second copy of them, in which case
/// deleting the torrent deletes the movie. Used by <see cref="ITorrentSortService.CheckCleanupAllowedAsync"/>, next to
/// the size comparison in <see cref="TorrentCleanupSafety"/>, which a file compared with itself always passes. Names and
/// paths are compared ignoring case, since a wrong match only refuses a cleanup.</summary>
public static class TorrentLibraryOverlap
{
    private static readonly EnumerationOptions MovieFileOptions = new()
    {
        AttributesToSkip = FileAttributes.Hidden | FileAttributes.System | FileAttributes.ReparsePoint,
        IgnoreInaccessible = false
    };

    /// <summary>The folders a torrent's files are in, as qBittorrent sees them. <paramref name="fileNames"/> are relative to
    /// <paramref name="savePath"/> and use forward slashes on every system.</summary>
    public static List<string> Folders(string savePath, string? contentPath, IEnumerable<string> fileNames)
    {
        var folders = new List<string> { savePath };
        var contentEnd = contentPath?.LastIndexOfAny(['/', '\\']) ?? -1;
        if (contentEnd > 0) folders.Add(contentPath![..contentEnd]);
        folders.AddRange(fileNames.Where(name => name.Contains('/')).Select(name => $"{savePath.TrimEnd('/', '\\')}/{name[..name.LastIndexOf('/')]}"));
        return folders.Distinct().ToList();
    }

    /// <summary>The first of these folders (as Javbuddy sees them) that is in a library root, also through symbolic
    /// links, or null.</summary>
    public static string? FindInLibrary(IEnumerable<string> folders, IEnumerable<string> libraryRoots)
    {
        var roots = libraryRoots.Where(r => !string.IsNullOrWhiteSpace(r)).SelectMany(PathForms).ToList();
        return folders.FirstOrDefault(folder => PathForms(folder).Any(f => roots.Any(r =>
            string.Equals(f, r, StringComparison.OrdinalIgnoreCase) || f.StartsWith(r + "/", StringComparison.OrdinalIgnoreCase))));
    }

    /// <summary>The names of the movie folder's files that qBittorrent would list too if it looked into the same folder.
    /// It leaves out hidden files and links that lead nowhere in its container; a name that isn't valid Unicode may read
    /// differently there. Throws when the folder can't be read.</summary>
    public static HashSet<string> ListMovieFiles(string movieFolder) =>
        Directory.EnumerateFiles(movieFolder, "*", MovieFileOptions)
            .Select(path => Comparable(Path.GetFileName(path)))
            .Where(name => !name.Contains('\uFFFD'))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

    /// <summary>Whether a folder with these files can be the movie's folder, whatever path it is reached by: then it has all
    /// of the movie's files. A download that was moved, copied or hard-linked lacks at least the .nfo and artwork that
    /// sorting adds to the library.</summary>
    public static bool CanBeMovieFolder(IEnumerable<string> folderFiles, HashSet<string> movieFiles) =>
        movieFiles.IsSubsetOf(folderFiles.Select(Comparable));

    /// <summary>The path as written and with its symbolic links followed. One that isn't absolute here (a Windows
    /// path from qBittorrent on another machine) is only normalized.</summary>
    internal static IEnumerable<string> PathForms(string path) =>
        Path.IsPathFullyQualified(path)
            ? [Comparable(Path.GetFullPath(path)), Comparable(PathContainment.ResolveLinks(path))]
            : [Comparable(path)];

    /// <summary>Forward slashes, none at the end, and composed characters: macOS and some network shares report accents and
    /// kana decomposed.</summary>
    internal static string Comparable(string path)
    {
        var slashed = path.Replace('\\', '/').TrimEnd('/');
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
