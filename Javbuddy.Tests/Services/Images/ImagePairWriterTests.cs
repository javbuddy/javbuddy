using Javbuddy.Services.Images;
using Javbuddy.Tests.TestSupport;
using NSubstitute;

namespace Javbuddy.Tests.Services.Images;

public sealed class ImagePairWriterTests : IDisposable
{
    private readonly TempImageCache cache = new();
    private readonly IImageCacheMaintenanceService maintenance = Substitute.For<IImageCacheMaintenanceService>();
    private readonly Guid thumbId = Guid.NewGuid();
    private readonly Guid fullId = Guid.NewGuid();
    private readonly List<string> steps = [];

    public void Dispose() => cache.Dispose();

    private string ThumbPath => cache.GetStoragePath(thumbId);

    private string FullPath => cache.GetStoragePath(fullId);

    private Task<(string ThumbPath, string FullPath)> WriteAsync(bool keepsFull) =>
        ImagePairWriter.WriteAsync(cache, maintenance, thumbId, fullId, [1, 2], [3, 4, 5],
            upsertRows: () => Step("upsert"),
            deleteFullRow: keepsFull ? null : () => Step("delete full row"),
            CancellationToken.None);

    private Task Step(string name)
    {
        steps.Add($"{name}: thumb {File.Exists(ThumbPath)}, full {File.Exists(FullPath)}");
        return Task.CompletedTask;
    }

    [Fact]
    public async Task KeepingBoth_WritesBothFiles_ThenTheirRows()
    {
        Assert.Equal((ThumbPath, FullPath), await WriteAsync(keepsFull: true));

        Assert.Equal(["upsert: thumb True, full True"], steps);
        Assert.Equal([1, 2], await File.ReadAllBytesAsync(ThumbPath));
        Assert.Equal([3, 4, 5], await File.ReadAllBytesAsync(FullPath));
        maintenance.Received(1).ReportWritten(5);
    }

    [Fact]
    public async Task ThumbnailsMode_WritesOnlyTheThumb_AndDropsAnEarlierFullVariantAfterTheUpsert()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(FullPath)!);
        await File.WriteAllBytesAsync(FullPath, [9]);

        Assert.Equal((ThumbPath, FullPath), await WriteAsync(keepsFull: false));

        Assert.Equal(["upsert: thumb True, full True", "delete full row: thumb True, full False"], steps);
        Assert.Equal([ThumbPath], cache.Files);
        maintenance.Received(1).ReportWritten(2);
    }

    [Fact]
    public async Task WhenTheFullFileCannotBeWritten_TheThumbStays_AndNothingIsRecorded()
    {
        // A directory in its place, which no file can be moved over.
        Directory.CreateDirectory(FullPath);

        await Assert.ThrowsAnyAsync<Exception>(() => WriteAsync(keepsFull: true));

        Assert.Empty(steps);
        Assert.Equal([ThumbPath], cache.Files);
        maintenance.DidNotReceiveWithAnyArgs().ReportWritten(default);
    }
}
