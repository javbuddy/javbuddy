using Javbuddy.Data;
using Javbuddy.Services.Images;
using Javbuddy.Services.Infrastructure;
using Javbuddy.Services.LocalLibrary;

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

    /// <summary>The locations <see cref="GetDiskSpaceAsync(CancellationToken)"/> is to report, in its order, without
    /// touching the library roots: one on a network share can be slow to answer, so one that turns out unreachable is
    /// still listed here.</summary>
    Task<List<DiskLocation>> GetLocationsAsync(CancellationToken ct = default);
}

/// <summary>A location whose disk space is reported; see <see cref="DiskSpaceInfo"/> for the members.</summary>
public sealed record DiskLocation(string Location, string? Label, string Name)
{
    public bool IsLibraryRoot { get; init; }
}

/// <param name="Name">A short name that says what the location is without showing where it is ("Data", "Library 2"), for
/// the public API and MCP, which never reveal a server path. Label is for the System &gt; Status page, which shows both.</param>
public sealed record DiskSpaceInfo(string Location, long FreeBytes, long TotalBytes, string? Label = null, string? Name = null)
{
    public long UsedBytes => Math.Max(0, TotalBytes - FreeBytes);
}

public sealed class DiskSpaceService(
    ILibraryFolderResolver folderResolver,
    IObjectStoreProvider objectStores,
    ILocalImageCache imageCache,
    IConfiguration configuration,
    IWebHostEnvironment environment) : IDiskSpaceService
{
    public Task<List<DiskSpaceInfo>> GetDiskSpaceAsync(CancellationToken ct = default) =>
        GetDiskSpaceAsync(ResolveDataDirectory(configuration, environment.ContentRootPath), imageCache.RootPath, ct);

    /// <summary>The data directory in effect (<see cref="DataDirectory"/>: the SQLite DB's folder, or <c>Data:Path</c> on
    /// Postgres), with Program.cs's own connection-string fallback; a relative path is taken from the content root. The DB,
    /// image cache and DataProtection key ring are meant to live together under it (see Dockerfile), so System &gt; Status
    /// shows it for checking a volume mount.</summary>
    public static string ResolveDataDirectory(IConfiguration configuration, string contentRootPath) =>
        DataDirectory.Resolve(configuration, contentRootPath);

    public async Task<List<DiskLocation>> GetLocationsAsync(CancellationToken ct = default)
    {
        var locations = await GetLocationsAsync(ResolveDataDirectory(configuration, environment.ContentRootPath), imageCache.RootPath, ct);
        // The app's own folders are at hand, and one can be missing for long: the object store until something is stored.
        return locations.FindAll(l => l.IsLibraryRoot || TryGetDriveInfo(l.Location) is not null);
    }

    private async Task<List<DiskLocation>> GetLocationsAsync(string dataDirectory, string imageCachePath, CancellationToken ct)
    {
        var locations = new List<DiskLocation> { new(dataDirectory, null, "Data") };
        var roots = (await folderResolver.GetRootPathsAsync(ct)).ToList();
        locations.AddRange(roots.Select((path, i) => new DiskLocation(path, null, roots.Count > 1 ? $"Library {i + 1}" : "Library") { IsLibraryRoot = true }));
        locations.Add(new(imageCachePath, "Image Cache", "Image Cache"));
        if (objectStores.LocalRoot is { } objectStoreRoot) locations.Add(new(objectStoreRoot, "Object Store", "Object Store"));
        return [.. locations.DistinctBy(l => l.Location, StringComparer.OrdinalIgnoreCase)];
    }

    public async Task<List<DiskSpaceInfo>> GetDiskSpaceAsync(string dataDirectory, string imageCachePath, CancellationToken ct = default)
    {
        var result = new List<DiskSpaceInfo>();
        foreach (var (path, label, name) in await GetLocationsAsync(dataDirectory, imageCachePath, ct))
        {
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
