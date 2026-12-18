using Javbuddy.Services.Images;
using Javbuddy.Services.Infrastructure;
using Javbuddy.Services.LocalLibrary;
using Microsoft.Data.Sqlite;

namespace Javbuddy.Services.Monitoring;

/// <summary>Backs the System &gt; Status page's Disk Space section (see the reference Sonarr/Radarr
/// screenshot on the driving issue): free/total space for every filesystem location Javbuddy
/// reads from or writes to.</summary>
public interface IDiskSpaceService
{
    /// <summary>The locations in effect: the data directory (<see cref="DiskSpaceService.ResolveDataDirectory"/>), the
    /// library roots, the image cache (ILocalImageCache.RootPath) and the object store's local folder.</summary>
    Task<List<DiskSpaceInfo>> GetDiskSpaceAsync(CancellationToken ct = default);

    /// <summary>dataDirectory is the directory holding the SQLite DB and imageCachePath the image
    /// cache's root. The durable object store reports its own local folder, and is left out
    /// when it has none. Locations whose drive can't be resolved (a path that doesn't
    /// exist, an unmounted network share) are silently omitted, same precedent as
    /// DiskSpaceGuard.CheckFreeSpace.</summary>
    Task<List<DiskSpaceInfo>> GetDiskSpaceAsync(string dataDirectory, string imageCachePath, CancellationToken ct = default);
}

/// <param name="Name">A short name that says what the location is without showing where it is ("Data", "Library 2"), for
/// the public API and MCP, which never reveal a server path. Label is for the System &gt; Status page, which shows both.</param>
public record DiskSpaceInfo(string Location, long FreeBytes, long TotalBytes, string? Label = null, string? Name = null)
{
    public long UsedBytes => Math.Max(0, TotalBytes - FreeBytes);
}

public class DiskSpaceService(
    ILocalLibraryClient localLibraryClient,
    IObjectStoreProvider objectStores,
    ILocalImageCache imageCache,
    IConfiguration configuration,
    IWebHostEnvironment environment) : IDiskSpaceService
{
    public Task<List<DiskSpaceInfo>> GetDiskSpaceAsync(CancellationToken ct = default) =>
        GetDiskSpaceAsync(ResolveDataDirectory(configuration, environment.ContentRootPath), imageCache.RootPath, ct);

    /// <summary>The directory holding the SQLite DB, with Program.cs's own connection-string fallback, so it reports
    /// the directory actually in effect rather than just what's configured; a relative path is taken from the content
    /// root. The DB, image cache and DataProtection key ring are meant to live together under it (see Dockerfile), so
    /// System &gt; Status shows it for checking a volume mount.</summary>
    public static string ResolveDataDirectory(IConfiguration configuration, string contentRootPath)
    {
        var connectionString = configuration.GetConnectionString("Default") ?? "Data Source=Javbuddy.db";
        var dataSource = new SqliteConnectionStringBuilder(connectionString).DataSource;
        var directory = Path.GetDirectoryName(dataSource);
        if (string.IsNullOrEmpty(directory))
        {
            directory = contentRootPath;
        }
        else if (!Path.IsPathRooted(directory))
        {
            directory = Path.GetFullPath(directory, contentRootPath);
        }

        return directory;
    }

    public async Task<List<DiskSpaceInfo>> GetDiskSpaceAsync(string dataDirectory, string imageCachePath, CancellationToken ct = default)
    {
        var locations = new List<(string Path, string? Label, string Name)> { (dataDirectory, null, "Data") };
        var roots = (await localLibraryClient.GetRootPathsAsync(ct)).ToList();
        locations.AddRange(roots.Select((path, i) => (path, (string?)null, roots.Count > 1 ? $"Library {i + 1}" : "Library")));
        locations.Add((imageCachePath, "Image Cache", "Image Cache"));
        if (objectStores.LocalRoot is { } objectStoreRoot) locations.Add((objectStoreRoot, "Object Store", "Object Store"));

        var result = new List<DiskSpaceInfo>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (path, label, name) in locations)
        {
            if (!seen.Add(path)) continue;

            var drive = TryGetDriveInfo(path);
            if (drive is null) continue;

            result.Add(new DiskSpaceInfo(path, drive.AvailableFreeSpace, drive.TotalSize, label, name));
        }

        return result;
    }

    private static DriveInfo? TryGetDriveInfo(string path)
    {
        try
        {
            var drive = new DriveInfo(path);
            return drive.IsReady ? drive : null;
        }
        catch (ArgumentException)
        {
            return null;
        }
        catch (IOException)
        {
            return null;
        }
    }
}
