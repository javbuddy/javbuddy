namespace Javbuddy.Services.LocalLibrary;

/// <summary>Where a movie's folder was last found.</summary>
/// <param name="Code">The movie's code.</param>
/// <param name="Root">Its <see cref="Models.Movie.LocalRootPath"/>.</param>
/// <param name="GroupFolder">Its <see cref="Models.Movie.LocalGroupFolder"/>.</param>
public sealed record MovieLocation(string Code, string? Root, string? GroupFolder);

/// <summary>Decides whether a movie can be judged "gone from disk" when some library folders are offline (see
/// <see cref="ILibraryFolderResolver.GetUnreachableFoldersAsync(CancellationToken)"/>). A scan can't see inside an
/// unreachable folder, so absence there proves nothing.</summary>
public sealed class UnreachableFolders(IEnumerable<string> folders)
{
    /// <summary>What makes a folder count as unreachable, for messages: "/media (missing, or empty …)".</summary>
    public const string Reason = "missing, or empty although Javbuddy has movies in it";

    private readonly List<string> folders = folders.Select(Normalize).Distinct(StringComparer.Ordinal).ToList();

    // A trailing separator added or dropped in the configured root shouldn't make a stored root look different.
    private static string Normalize(string folder) => folder.Replace('\\', '/').TrimEnd('/');

    public static bool IsSameFolder(string a, string b) => string.Equals(Normalize(a), Normalize(b), StringComparison.Ordinal);

    public bool Any => folders.Count > 0;

    /// <summary>True when the movie's local files could be in an offline folder: its recorded root, or a folder it was
    /// recorded in below that, is offline. Without a recorded root, or when it was recorded in a system folder
    /// (<see cref="LibraryFolderRules.IsInSystemFolder"/>), any offline folder will do, and without a recorded group folder
    /// (a movie not rescanned since those are recorded) any in its root.</summary>
    public bool MayHide(string? localRootPath, string? localGroupFolder)
    {
        if (localRootPath is null || localGroupFolder is not null && LibraryFolderRules.IsInSystemFolder(localGroupFolder)) return Any;

        var root = Normalize(localRootPath);
        var parent = string.IsNullOrEmpty(localGroupFolder) ? root : $"{root}/{Normalize(localGroupFolder)}";
        return folders.Any(folder => Contains(folder, parent) || localGroupFolder is null && Contains(root, folder));
    }

    private static bool Contains(string folder, string path) =>
        path.StartsWith(folder, StringComparison.Ordinal) && (path.Length == folder.Length || path[folder.Length] == '/');
}
