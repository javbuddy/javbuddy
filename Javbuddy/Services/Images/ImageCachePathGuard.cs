using Javbuddy.Data;
using Javbuddy.Services.Backups;
using Javbuddy.Services.Infrastructure;

namespace Javbuddy.Services.Images;

/// <summary>A durable location the image cache root must not contain: what it is, the setting that moves it, and its path.</summary>
public sealed record DurableLocation(string Name, string Setting, string Path);

/// <summary>Keeps durable files out of the image cache root. The cache is disposable, so it must be a dedicated directory:
/// the app refuses to start when the root contains (or is), as configured, the object store, the data directory, the
/// backup folder or the content root (<see cref="Validate"/>), and warns when it holds the Data Protection key folder, or
/// any of them through a symbolic link (<see cref="FindWarning(IConfiguration, string)"/>). Cache maintenance only deletes the cache's own files,
/// so what the warning is about is somebody emptying the folder by hand. The reverse, the cache inside one of them, is the
/// default layout (<c>&lt;ContentRoot&gt;/cache</c>) and is allowed.</summary>
public static class ImageCachePathGuard
{
    /// <summary>The <see cref="DurableLocation.Name"/> of the app's own folder, the only location no setting moves.</summary>
    public const string ContentRootName = "content root";

    private const string KeyRingName = "key ring";

    /// <summary>Throws an <see cref="InvalidOperationException"/> naming both paths when the configured cache root
    /// contains or equals a durable location.</summary>
    public static void Validate(IConfiguration configuration, string contentRootPath)
    {
        var message = FindConflicts(LocalImageCache.ResolveRootPath(configuration, contentRootPath),
            DurableLocations(configuration, contentRootPath).Where(location => location.Name != KeyRingName));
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
            locations.Add(new(KeyRingName, "DataProtection__KeysPath", keys));
        }
        return locations;
    }

    /// <summary>The configuration error for every durable location inside or equal to cacheRoot, or null when there is none.</summary>
    public static string? FindConflicts(string cacheRoot, IEnumerable<DurableLocation> durableLocations)
    {
        var cache = Normalize(cacheRoot);
        var problems = durableLocations
            .Select(location => (location, path: Normalize(location.Path)))
            .Where(item => IsSameOrInside(item.path, cache))
            .Select(item => string.Equals(item.path, cache, PathComparison)
                ? $"the {item.location.Name} ({item.location.Setting}) '{item.path}' is the same directory"
                : $"it contains the {item.location.Name} ({item.location.Setting}) '{item.path}'")
            .ToList();
        if (problems.Count == 0) return null;

        return $"The image cache path (ImageCache__Path) '{cache}' is not a dedicated directory: {string.Join("; ", problems)}. "
            + "The image cache is disposable and cache maintenance deletes files under it, so ImageCache__Path must be a "
            + "dedicated directory that holds nothing else. Point it at its own folder (for example /cache in Docker, or "
            + "<ContentRoot>/cache, the default when it's unset).";
    }

    /// <summary>What to log at startup when the cache root holds the key folder, or a durable location through a symbolic
    /// link, or null. Not a refusal: such a setup works, and stopping it on an update would be worse than the risk.</summary>
    public static string? FindWarning(IConfiguration configuration, string contentRootPath) =>
        FindWarning(LocalImageCache.ResolveRootPath(configuration, contentRootPath), DurableLocations(configuration, contentRootPath));

    private static string? FindWarning(string cacheRoot, IEnumerable<DurableLocation> durableLocations)
    {
        var cache = Normalize(cacheRoot);
        var realCache = PathContainment.ResolveLinks(cacheRoot);
        var held = durableLocations
            .Select(location => (location, path: Normalize(location.Path), realPath: PathContainment.ResolveLinks(location.Path)))
            .Where(item => IsSameOrInside(item.path, cache) || IsSameOrInside(item.realPath, realCache))
            .Select(item => $"the {item.location.Name} ({item.location.Setting}) {Describe(item.path, item.realPath)}")
            .ToList();
        if (held.Count == 0) return null;

        return $"The image cache folder (ImageCache__Path) {Describe(cache, realCache)} also holds {string.Join(" and ", held)}. "
            + "Javbuddy's own cache cleanup leaves that alone, but emptying the cache folder by hand would delete it. "
            + "To be safe, give ImageCache__Path a folder of its own; the images are cached again.";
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
