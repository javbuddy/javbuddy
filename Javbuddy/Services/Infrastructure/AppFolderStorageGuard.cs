using Javbuddy.Services.Images;

namespace Javbuddy.Services.Infrastructure;

/// <summary>Refuses to start in a container when a storage setting points into the app's own folder (<c>/app</c>) and
/// nothing can be written there. The Docker image's program files belong to root, so a relative path such as
/// <c>Data Source=Javbuddy.db</c>, or an emptied setting that falls back to a folder under the content root, would
/// otherwise fail later and less clearly: SQLite error 14, pages answering 500, uploads that aren't kept. A volume mounted under
/// <c>/app</c> is fine as long as it's writable. Outside a container nothing is checked.</summary>
public static class AppFolderStorageGuard
{
    /// <summary>Throws an <see cref="InvalidOperationException"/> naming each setting and path.</summary>
    public static void Validate(IConfiguration configuration, string contentRootPath)
    {
        // Set by Microsoft's .NET base images.
        if (Environment.GetEnvironmentVariable("DOTNET_RUNNING_IN_CONTAINER") is not ("true" or "1")) return;
        var message = FindProblems(Locations(configuration, contentRootPath), contentRootPath, WhyNotWritable);
        if (message is not null) throw new InvalidOperationException(message);
    }

    /// <summary>Every folder Javbuddy keeps files in, resolved the way the services that use them resolve them.</summary>
    public static IReadOnlyList<DurableLocation> Locations(IConfiguration configuration, string contentRootPath)
    {
        var locations = ImageCachePathGuard.DurableLocations(configuration, contentRootPath)
            .Where(location => location.Name != ImageCachePathGuard.ContentRootName)
            .Append(new("image cache", "ImageCache__Path", LocalImageCache.ResolveRootPath(configuration, contentRootPath)))
            .ToList();
        if (configuration["DataProtection:KeysPath"] is { } keys && !string.IsNullOrWhiteSpace(keys))
        {
            locations.Add(new("key ring", "DataProtection__KeysPath", keys));
        }
        return locations;
    }

    /// <summary>The configuration error for every location in the app folder that can't be written to, or null when there is
    /// none. <paramref name="whyNotWritable"/> gives the reason for a path, or null when it is writable.</summary>
    public static string? FindProblems(IEnumerable<DurableLocation> locations, string contentRootPath, Func<string, string?> whyNotWritable)
    {
        var appFolder = ImageCachePathGuard.Normalize(contentRootPath);
        var problems = locations
            .Select(location => (location, path: ImageCachePathGuard.Normalize(location.Path)))
            .Where(item => ImageCachePathGuard.IsSameOrInside(item.path, appFolder))
            .Select(item => (item.location, item.path, reason: whyNotWritable(item.path)))
            .Where(item => item.reason is not null)
            .Select(item => $"the {item.location.Name} ({item.location.Setting}) is '{item.path}': {item.reason}")
            .ToList();
        if (problems.Count == 0) return null;

        return $"Javbuddy can't store its files in its own program folder '{appFolder}', which is read-only for it: {string.Join("; ", problems)}. "
            + "Remove the setting to use the Docker image's default (under /data, /cache or /objects), or set it to an absolute "
            + "path on a mounted volume that the container's user can write to. A relative or empty path ends up in the program folder. "
            + "Files an earlier version kept there are only in its old container: if you still have that, copy them out (docker cp) before you delete it.";
    }

    /// <summary>Tries to create a file in the folder, or in the nearest parent that exists. Returns the error, or null when
    /// that worked.</summary>
    public static string? WhyNotWritable(string path)
    {
        var folder = path;
        while (!Directory.Exists(folder) && Path.GetDirectoryName(folder) is { } parent)
        {
            folder = parent;
        }

        try
        {
            using var probe = new FileStream(Path.Combine(folder, $".javbuddy-write-test-{Guid.NewGuid():N}"),
                FileMode.CreateNew, FileAccess.Write, FileShare.None, 1, FileOptions.DeleteOnClose);
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return $"can't create a file in '{folder}' ({ex.GetType().Name})";
        }
    }
}
