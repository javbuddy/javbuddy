using Javbuddy.Services.Movies;

namespace Javbuddy.Services.LocalLibrary;

/// <summary>What the library scan makes of one folder below a root.</summary>
public enum LibraryFolderKind
{
    /// <summary>Never a movie, and not searched either (hidden, or a sidecar folder such as <c>extrafanart</c>).</summary>
    Ignored,

    /// <summary>A movie's folder. Movies aren't searched for inside it.</summary>
    Movie,

    /// <summary>Not a movie itself, e.g. a studio folder; its subfolders are looked at.</summary>
    Group,

    /// <summary>Doesn't look like a movie, but too deep to search further, so it's taken as one by its name.</summary>
    DepthLimit
}

/// <summary>Which folders below a library root are movies. Pure, so <see cref="LibraryFolderResolver"/> uses it for the
/// folders on disk and Torrent sort for the ones javinizer-go is about to create.</summary>
public static class LibraryFolderRules
{
    /// <summary>How many folders may sit between a root and a movie's folder.</summary>
    private const int MaxGroupFolders = 2;

    private static readonly HashSet<string> IgnoredDirectoryNames = new(StringComparer.OrdinalIgnoreCase)
    {
        MovieFolderFiles.ExtraFanartFolderName, "extrathumbs", "sample", "samples", "proof", "subs", "subtitles", "featurettes", ".actors", "actors", ".actor", "actor"
    };

    // Made by the file system, Windows, a Mac or a NAS, often empty or unreadable, and never where a drive is mounted.
    private static readonly HashSet<string> SystemFolderNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "lost+found", "$RECYCLE.BIN", "System Volume Information", "#recycle", "#snapshot", "@eaDir",
        "@Recycle", "@Recently-Snapshot", "Network Trash Folder", "Temporary Items"
    };

    /// <summary>Whether a group folder (as <see cref="Models.Movie.LocalGroupFolder"/> stores it) is a system folder or in
    /// one, so that finding it empty doesn't suggest a drive that isn't mounted, nor finding it unreadable that movies
    /// may be hidden in it.</summary>
    public static bool IsInSystemFolder(string groupFolder) => groupFolder.Split('/').Any(SystemFolderNames.Contains);

    /// <summary>Classifies one folder. <paramref name="depth"/> is 0 directly below the root;
    /// <paramref name="holdsMovieFiles"/> is only asked when the name doesn't settle it.</summary>
    public static LibraryFolderKind Classify(string name, int depth, Func<bool> holdsMovieFiles)
    {
        if (name.StartsWith('.') || IgnoredDirectoryNames.Contains(name)) return LibraryFolderKind.Ignored;
        if (IsMovieCode(name) || holdsMovieFiles()) return LibraryFolderKind.Movie;
        return depth < MaxGroupFolders ? LibraryFolderKind.Group : LibraryFolderKind.DepthLimit;
    }

    /// <summary>Whether a file directly in a folder makes it a movie's: an .nfo or a video.</summary>
    public static bool IsMovieFile(string fileName)
    {
        var ext = Path.GetExtension(fileName);
        return string.Equals(ext, ".nfo", StringComparison.OrdinalIgnoreCase)
            || MovieVersionParser.VideoExtensions.Contains(ext, StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>Whether a movie whose files (<paramref name="fileNames"/>) sit in the last of
    /// <paramref name="folders"/>, the folder names from the root down, is found in that folder, rather than in one above
    /// it or not at all.</summary>
    public static bool IsFoundInLastFolder(IReadOnlyList<string> folders, string code, IReadOnlyCollection<string> fileNames)
    {
        for (var depth = 0; depth < folders.Count; depth++)
        {
            var isLast = depth == folders.Count - 1;

            // The resolver tries root/code first, whatever the code looks like.
            if (depth == 0 && string.Equals(folders[depth], code, StringComparison.OrdinalIgnoreCase)) return isLast;

            switch (Classify(folders[depth], depth, () => isLast && fileNames.Any(IsMovieFile)))
            {
                case LibraryFolderKind.Movie or LibraryFolderKind.DepthLimit:
                    return isLast;
                case LibraryFolderKind.Ignored:
                    return false;
            }
        }

        return false;
    }

    /// <summary>Whether <paramref name="code"/> finds a movie's folder with this name: the code is the whole name or the code
    /// within it ("ABCD-123 [Studio] - Title"), ignoring case and zero-padding ("SAVR-01195" for "SAVR-1195").</summary>
    public static bool IsFoundBy(string folderName, string code) =>
        IsSameCode(folderName, code) || CodeNormalization.ExtractMovieCode(folderName) is { } extracted && IsSameCode(extracted, code);

    private static bool IsSameCode(string name, string code) =>
        string.Equals(name, code, StringComparison.OrdinalIgnoreCase)
        || CodeNormalization.GetZeroPaddingToleranceKey(code) is { } key && CodeNormalization.GetZeroPaddingToleranceKey(name) == key;

    private static bool IsMovieCode(string name) =>
        CodeNormalization.ExtractMovieCode(name) is { Length: > 0 } extracted
        && string.Equals(extracted, name, StringComparison.OrdinalIgnoreCase);
}
