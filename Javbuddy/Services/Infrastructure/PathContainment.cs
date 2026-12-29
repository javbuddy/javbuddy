namespace Javbuddy.Services.Infrastructure;

/// <summary>Whether a path lies inside a folder. Both sides are normalized with
/// <see cref="Path.GetFullPath(string)"/> and the folder ends in exactly one separator, so ".." segments
/// and a sibling sharing the folder's name prefix ("/lib2" against "/lib") don't pass. The check is
/// lexical: symlinks are not resolved (see <see cref="ResolveLinks"/>). Comparison is case-insensitive on Windows only.</summary>
public static class PathContainment
{
    /// <summary>Whether path resolves to somewhere inside folder. The folder path itself does not count, but the
    /// same path written with a trailing separator does (unchanged behavior of the two helpers this replaced).</summary>
    public static bool IsInside(string folder, string path)
    {
        var fullFolder = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
        var fullPath = Path.GetFullPath(path);
        // A filesystem root ("/", "C:\") keeps its separator.
        var prefix = Path.EndsInDirectorySeparator(fullFolder) ? fullFolder : fullFolder + Path.DirectorySeparatorChar;
        return fullPath.StartsWith(prefix, Comparison) && !string.Equals(fullPath, fullFolder, Comparison);
    }

    /// <summary>Whether path resolves to somewhere inside any of folders; blank entries are skipped.</summary>
    public static bool IsInsideAny(string path, IEnumerable<string> folders)
    {
        foreach (var folder in folders)
        {
            if (string.IsNullOrWhiteSpace(folder)) continue;
            if (IsInside(folder, path)) return true;
        }
        return false;
    }

    // Linux gives up on a path after this many links too.
    private const int MaxLinks = 40;

    /// <summary>The full path with every symbolic link in it followed, also links inside a link's target, without a
    /// trailing separator. Nothing has to exist: a missing part is kept as written, and so is one that can't be read,
    /// which can't be told from a plain folder. A path with a link loop is returned with its links unfollowed.
    /// Never throws for the state of the filesystem.</summary>
    public static string ResolveLinks(string path)
    {
        var fullPath = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        var resolved = Path.GetPathRoot(fullPath)!;
        var pending = new Stack<string>();
        PushSegments(pending, fullPath[resolved.Length..]);
        var links = 0;
        while (pending.TryPop(out var segment))
        {
            if (segment == ".") continue;
            if (segment == "..")
            {
                // Only a link's target has these; the root's parent is the root.
                resolved = Path.GetDirectoryName(resolved) ?? resolved;
                continue;
            }

            var next = Path.Combine(resolved, segment);
            if (LinkTarget(next) is not { Length: > 0 } target)
            {
                resolved = next;
                continue;
            }

            if (++links > MaxLinks) return fullPath;
            var targetRoot = Path.GetPathRoot(target)!;
            if (targetRoot.Length > 0) resolved = Path.GetPathRoot(Path.GetFullPath(target))!;
            PushSegments(pending, target[targetRoot.Length..]);
        }
        return Path.TrimEndingDirectorySeparator(resolved);
    }

    private static void PushSegments(Stack<string> pending, string relativePath)
    {
        var segments = relativePath.Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar], StringSplitOptions.RemoveEmptyEntries);
        for (var i = segments.Length - 1; i >= 0; i--) pending.Push(segments[i]);
    }

    private static string? LinkTarget(string path)
    {
        try
        {
            return new DirectoryInfo(path).LinkTarget;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static StringComparison Comparison =>
        OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
}
