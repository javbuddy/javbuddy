using Javbuddy.Services.Monitoring;

namespace Javbuddy.Screenshots;

/// <summary>Made-up disks for System &gt; Status, in place of this machine's.</summary>
internal sealed class DemoDiskSpace : IDiskSpaceService
{
    private const long Terabyte = 1_000_000_000_000;

    private static readonly List<DiskSpaceInfo> Disks =
    [
        new("/data", 312_000_000_000, Terabyte / 2, null, "Data"),
        new("/media/jav", 2_900_000_000_000, 8 * Terabyte, null, "Library 1"),
        new("/media/vr", 640_000_000_000, 4 * Terabyte, null, "Library 2"),
        new("/data/image-cache", 312_000_000_000, Terabyte / 2, "Image Cache", "Image Cache"),
    ];

    public Task<List<DiskSpaceInfo>> GetDiskSpaceAsync(CancellationToken ct = default) => Task.FromResult(Disks);

    public Task<List<DiskSpaceInfo>> GetDiskSpaceAsync(string dataDirectory, string imageCachePath, CancellationToken ct = default) => Task.FromResult(Disks);

    public Task<List<DiskLocation>> GetLocationsAsync(CancellationToken ct = default) =>
        Task.FromResult(Disks.ConvertAll(d => new DiskLocation(d.Location, d.Label, d.Name!)));
}
