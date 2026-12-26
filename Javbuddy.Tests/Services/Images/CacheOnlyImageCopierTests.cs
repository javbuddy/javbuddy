using Javbuddy.Models;
using Javbuddy.Services.Images;
using Javbuddy.Services.Infrastructure;
using Javbuddy.Services.Tasks;
using Javbuddy.Tests.TestSupport;
using Microsoft.EntityFrameworkCore;
using SkiaSharp;

namespace Javbuddy.Tests.Services.Images;

/// <summary>Images an older version kept nowhere but in the image cache.</summary>
public sealed class CacheOnlyImageCopierTests : IDisposable
{
    private readonly TestDbContextFactory factory = new();
    private readonly TempImageCache cache = new();
    private readonly InMemoryObjectStoreProvider stores = new();

    private InMemoryObjectStore Covers => stores.Get(ObjectStoreArea.MovieCovers);

    private InMemoryObjectStore ActorImages => stores.Get(ObjectStoreArea.ActorImages);

    private CacheOnlyImageCopier Copier => TestServices.CacheOnlyImageCopier(factory, cache, stores);

    public void Dispose()
    {
        cache.Dispose();
        factory.Dispose();
    }

    [Fact]
    public async Task CopyAsync_CopiesEachImageOnce_AndNamesItACopy()
    {
        byte[] crop = Webp(300, 425), portrait = Webp(500, 500), photo = Webp(640, 480);
        await SeedAsync(crop, portrait, photo);

        Assert.Equal(3, (await Copier.CopyAsync()).Copied);
        Assert.Equal(0, (await Copier.CopyAsync()).Copied);

        Assert.Equal(crop, Covers[Assert.Single(Covers.Keys)]);
        Assert.Equal(["ABC-123.copy.webp"], Covers.Keys);
        Assert.Equal(2, ActorImages.Keys.Count);
        Assert.All(ActorImages.Keys, key => Assert.EndsWith(".copy.webp", key));

        await using var db = await factory.CreateDbContextAsync();
        var rows = await db.ActorImages.ToListAsync();
        var source = Assert.Single(rows.Select(row => (row.SourceStorageId, row.SourceExtension)).Distinct());
        var dataStore = TestServices.ActorImageDataStore(stores);
        Assert.Equal(portrait, await dataStore.ReadAsync(source.SourceStorageId!.Value, source.SourceExtension));
        // The copy is the portrait as cropped already.
        Assert.All(rows, row => Assert.Null(row.CropWidth));
        var photoRow = await db.ActorPhotos.SingleAsync();
        Assert.Equal(photo, await dataStore.ReadAsync(photoRow.SourceStorageId!.Value, photoRow.SourceExtension));
    }

    [Fact]
    public async Task CopyAsync_SkipsWhatHasAnOriginal_IsNotAnImage_OrBelongsToNothing()
    {
        await using (var db = await factory.CreateDbContextAsync())
        {
            db.Movies.AddRange(new Movie { Code = "ABC-123" }, new Movie { Code = "ABC-124" }, new Movie { Code = "ABC-125" });
            db.Actors.Add(new Actor { FirstName = "Yua" });
            db.CachedImages.AddRange(
                Crop("ABC-123", "full", cache.Add(Webp(10, 10))),
                Crop("ABC-124", "full", cache.Add("broken"u8.ToArray())),
                Crop("GONE-1", "full", cache.Add(Webp(10, 10))),
                new CachedImage { Code = "ABC-125", Role = "poster", Variant = "full", StorageId = cache.Add(Webp(10, 10)), SourceUrl = "https://example.com/cover.jpg" });
            await db.SaveChangesAsync();
            db.ActorImages.Add(new ActorImage { ActorId = 1, SourceMovieCode = "custom", Variant = "full", StorageId = cache.Add(Webp(10, 10)), SourceStorageId = Guid.NewGuid(), SourceExtension = ".png" });
            db.ActorImages.Add(new ActorImage { ActorId = 99, SourceMovieCode = "custom", Variant = "full", StorageId = cache.Add(Webp(10, 10)) });
            await db.SaveChangesAsync();
        }
        await new Javbuddy.Services.Movies.MovieCoverStore(stores, TimeProvider.System).SaveAsync("ABC-123", [1]);

        var result = await Copier.CopyAsync();

        Assert.Equal((0, 0), (result.Copied, result.NotCopied.Count));
        Assert.Equal(["ABC-123.jpg"], Covers.Keys);
        Assert.Empty(ActorImages.Keys);
    }

    [Fact]
    public async Task APurge_CopiesThemFirst_AndTheyAreShownAgain()
    {
        await SeedAsync(Webp(300, 425), Webp(500, 500), Webp(640, 480));

        await TestServices.ImageCacheMaintenanceService(cache, factory, new ImageCacheSizeTracker(), stores).PurgeAsync();

        Assert.Empty(cache.Files);
        Assert.NotNull((await TestServices.MovieCoverCropCache(factory, cache, stores).GetOrCreateAsync("ABC-123", "full"))!.Value.FilePath);
        var dataStore = TestServices.ActorImageDataStore(stores);
        var (portrait, _) = await TestServices.ActorImageCacheService(NSubstitute.Substitute.For<ITestLocalLibrary>(), cache, factory,
            NSubstitute.Substitute.For<IImageCacheMaintenanceService>(), dataStore: dataStore).GetOrCreateBothAsync(1);
        Assert.True(File.Exists(portrait));
        var (photo, _) = await TestServices.ActorPhotoService(factory, cache, dataStore).GetOrCreateBothAsync(1);
        Assert.True(File.Exists(photo));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task WhenTheObjectStoreFails_APurgeOrEvictionKeepsTheirFiles(bool evict)
    {
        await SeedAsync(Webp(300, 425), Webp(500, 500), Webp(640, 480));
        var cacheOnly = cache.Files.ToHashSet();
        cache.Settings = ImageCacheSettings.Default with { MaxSizeBytes = 1 };
        cache.Add(Webp(20, 20));
        Covers.WriteFailure = ActorImages.WriteFailure = new IOException("disk full");
        var maintenance = TestServices.ImageCacheMaintenanceService(cache, factory, new ImageCacheSizeTracker(), stores);

        if (evict) await maintenance.EvictIfOverLimitAsync();
        else await maintenance.PurgeAsync();

        Assert.Equal(cacheOnly, cache.Files.ToHashSet());

        Covers.WriteFailure = ActorImages.WriteFailure = null;
        Assert.Equal(3, (await Copier.CopyAsync()).Copied);
    }

    // The backup's rows know nothing of the copies, and the purge deleted the cached files: the copies are all there is.
    [Fact]
    public async Task ADatabaseRestoredFromBeforeTheCopy_KeepsItsCopies_AndIsLinkedToThemAgain()
    {
        byte[] portrait = Webp(500, 500), photo = Webp(640, 480);
        await SeedAsync(Webp(300, 425), portrait, photo);
        await TestServices.ImageCacheMaintenanceService(cache, factory, new ImageCacheSizeTracker(), stores).PurgeAsync();
        await using (var db = await factory.CreateDbContextAsync())
        {
            await db.ActorImages.ExecuteUpdateAsync(set => set.SetProperty(i => i.SourceStorageId, (Guid?)null).SetProperty(i => i.SourceExtension, (string?)null)
                .SetProperty(i => i.CropX, 0.1).SetProperty(i => i.CropY, 0.1).SetProperty(i => i.CropWidth, 0.5).SetProperty(i => i.CropHeight, 0.5));
            await db.ActorPhotos.ExecuteUpdateAsync(set => set.SetProperty(p => p.SourceStorageId, (Guid?)null).SetProperty(p => p.SourceExtension, (string?)null));
        }
        foreach (var key in ActorImages.Keys.ToList()) ActorImages.SetLastModified(key, DateTimeOffset.UtcNow.AddDays(-2));
        var dataStore = TestServices.ActorImageDataStore(stores);

        await new LibraryMaintenanceTask(factory, dataStore, new Javbuddy.Services.Movies.MovieCoverStore(stores, TimeProvider.System),
                new TempFolders(null, Path.Combine(Path.GetTempPath(), $"javbuddy-test-none-{Guid.NewGuid():N}")),
                Microsoft.Extensions.Logging.Abstractions.NullLogger<LibraryMaintenanceTask>.Instance, TimeProvider.System)
            .RunAsync(CancellationToken.None, new Progress<TaskProgress>());
        await Copier.CopyAsync();

        await using var verify = await factory.CreateDbContextAsync();
        var portraits = await verify.ActorImages.ToListAsync();
        Assert.All(portraits, row => Assert.Null(row.CropWidth));
        Assert.Equal(portrait, await dataStore.ReadAsync(portraits[0].SourceStorageId!.Value, portraits[0].SourceExtension));
        var photoRow = await verify.ActorPhotos.SingleAsync();
        Assert.Equal(photo, await dataStore.ReadAsync(photoRow.SourceStorageId!.Value, photoRow.SourceExtension));
    }

    // An HTTP client's timeout is an OperationCanceledException that nobody asked for.
    [Fact]
    public async Task CopyAsync_AStoreThatTimesOut_LeavesTheImageForTheNextRun_AndGoesOn()
    {
        await SeedAsync(Webp(300, 425), Webp(500, 500), Webp(640, 480));
        Covers.WriteFailure = new TaskCanceledException("timed out");

        var result = await Copier.CopyAsync();

        Assert.Equal((2, 2), (result.Copied, result.NotCopied.Count));
    }

    private async Task SeedAsync(byte[] crop, byte[] portrait, byte[] photo)
    {
        await using var db = await factory.CreateDbContextAsync();
        db.Movies.Add(new Movie { Code = "ABC-123", Status = MovieStatus.Missing });
        db.Actors.Add(new Actor { FirstName = "Yua" });
        // The case of a code doesn't matter to the database.
        db.CachedImages.AddRange(Crop("abc-123", "thumb", cache.Add(Webp(30, 42))), Crop("abc-123", "full", cache.Add(crop)));
        await db.SaveChangesAsync();
        db.ActorImages.AddRange(Portrait("thumb", Webp(40, 40)), Portrait("full", portrait));
        db.ActorPhotos.Add(new ActorPhoto { ActorId = 1, ThumbStorageId = cache.Add(Webp(64, 48)), FullStorageId = cache.Add(photo) });
        await db.SaveChangesAsync();

        ActorImage Portrait(string variant, byte[] bytes) => new()
        {
            ActorId = 1,
            SourceMovieCode = ActorImageCacheService.SourceMovieCodeCustom,
            Variant = variant,
            StorageId = cache.Add(bytes),
            CropX = 0.1,
            CropY = 0.1,
            CropWidth = 0.5,
            CropHeight = 0.5,
        };
    }

    private static CachedImage Crop(string code, string variant, Guid storageId) =>
        new() { Code = code, Role = LocalImageCacheService.RolePoster, Variant = variant, StorageId = storageId, SourceUrl = "custom" };

    private static byte[] Webp(int width, int height)
    {
        using var bitmap = new SKBitmap(width, height);
        bitmap.Erase(SKColors.Teal);
        using var data = bitmap.Encode(SKEncodedImageFormat.Webp, 80);
        return data.ToArray();
    }
}
