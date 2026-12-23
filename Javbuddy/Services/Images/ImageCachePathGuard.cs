using Javbuddy.Data;
using Javbuddy.Services.Backups;
using Javbuddy.Services.Infrastructure;

namespace Javbuddy.Services.Images;

/// <summary>A durable location the image cache root must not contain: what it is, the setting that moves it, and its path.</summary>
public sealed record DurableLocation(string Name, string Setting, string Path);

/// <summary>Refuses to start when the image cache root contains (or is) a durable location: the object store, the data
/// directory, the backup folder, the Data Protection key folder or the content root. Symbolic links are followed. The
/// cache is disposable, and its maintenance (the Image Cache task's sweep, eviction and Purge cache) deletes files under
/// it, so it must be a dedicated directory. The reverse, the cache inside one of them, is the default layout
/// (<c>&lt;ContentRoot&gt;/cache</c>) and is allowed.</summary>
public static class ImageCachePathGuard
{
    /// <summary>The <see cref="DurableLocation.Name"/> of the app's own folder, the only location no setting moves.</summary>
    public const string ContentRootName = "content root";

    /// <summary>Throws an <see cref="InvalidOperationException"/> naming both paths when the configured cache root
    /// contains or equals a durable location.</summary>
    public static void Validate(IConfiguration configuration, string contentRootPath)
    {
        var message = FindConflicts(LocalImageCache.ResolveRootPath(configuration, contentRootPath), DurableLocations(configuration, contentRootPath));
        if (message is not null) throw new InvalidOperationException(message);
    }

    /// <summary>The durable locations in effect, resolved the same way the services that use them resolve them.</summary>
    public static IReadOnlyList<DurableLocation> DurableLocations(IConfiguration configuration, string contentRootPath)
    {
        List<DurableLocation> locations =
        [
            new("object store", "ObjectStore__Path", FileSystemObjectStore.ResolveRoot(configuration, contentRootPath)),
            new("data directory", "ConnectionStrings__Default or Data__Path", DataDirectory.Resolve(configuration)),
            new("backup folder", "Backup__Path", BackupLocation.Resolve(configuration).Folder),
            new(ContentRootName, "the app's install folder", contentRootPath),
        ];
        // Unset, the framework picks a folder of its own.
        if (configuration["DataProtection:KeysPath"] is { } keys && !string.IsNullOrWhiteSpace(keys))
        {
            locations.Add(new("key ring", "DataProtection__KeysPath", keys));
        }
        return locations;
    }

    /// <summary>The configuration error for every durable location inside or equal to cacheRoot, or null when there is none.
    /// The paths are compared as configured and with their symbolic links followed: either overlap is refused.</summary>
    public static string? FindConflicts(string cacheRoot, IEnumerable<DurableLocation> durableLocations)
    {
        var cache = Normalize(cacheRoot);
        var realCache = PathContainment.ResolveLinks(cacheRoot);
        var problems = new List<string>();
        foreach (var location in durableLocations)
        {
            var path = Normalize(location.Path);
            var realPath = PathContainment.ResolveLinks(location.Path);
            if (!IsSameOrInside(path, cache) && !IsSameOrInside(realPath, realCache)) continue;

            var same = string.Equals(path, cache, PathComparison) || string.Equals(realPath, realCache, PathComparison);
            var shown = Describe(path, realPath);
            problems.Add(same
                ? $"the {location.Name} ({location.Setting}) {shown} is the same directory"
                : $"it contains the {location.Name} ({location.Setting}) {shown}");
        }
        if (problems.Count == 0) return null;

        return $"The image cache path (ImageCache__Path) {Describe(cache, realCache)} is not a dedicated directory: {string.Join("; ", problems)}. "
            + "The image cache is disposable and cache maintenance deletes files under it, so ImageCache__Path must be a "
            + "dedicated directory that holds nothing else. Point it at its own folder (for example /cache in Docker, or "
            + "<ContentRoot>/cache, the default when it's unset); the images are cached again. To keep it where it is instead, "
            + "move each folder named above out of it, with its files, while Javbuddy is stopped, and change that folder's setting (or link) to match.";
    }

    private static string Describe(string path, string realPath) =>
        string.Equals(path, realPath, PathComparison) ? $"'{path}'" : $"'{path}' (which is '{realPath}' through a symbolic link)";

    /// <summary>True when path is root or lies under it. Both must already be normalized.</summary>
    public static bool IsSameOrInside(string path, string root)
    {
        if (string.Equals(path, root, PathComparison)) return true;
        var prefix = Path.EndsInDirectorySeparator(root) ? root : root + Path.DirectorySeparatorChar;
        return path.StartsWith(prefix, PathComparison);
    }

    /// <summary>The full path without a trailing separator (except a filesystem root such as <c>/</c>).</summary>
    public static string Normalize(string path) => Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));

    /// <summary>Windows and macOS filesystems are case-insensitive by default; Linux ones are case-sensitive.</summary>
    private static StringComparison PathComparison =>
        OperatingSystem.IsWindows() || OperatingSystem.IsMacOS() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
}
