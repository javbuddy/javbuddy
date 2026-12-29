using System.Data.Common;
using Javbuddy.Models;
using Javbuddy.Services.DeoVr;
using Javbuddy.Services.Images;
using Javbuddy.Services.Infrastructure;
using Javbuddy.Services.Movies;
using Javbuddy.Tests.TestSupport;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using SkiaSharp;

namespace Javbuddy.Tests.Services.Images;

public class ImageCacheMaintenanceServiceTests
{
    /// <summary>What a conversion and then the background worker do.</summary>
    private static async Task ReportAndEvictAsync(ImageCacheMaintenanceService service, long addedBytes)
    {
        service.ReportWritten(addedBytes);
        await service.EvictIfOverLimitAsync();
    }

    private static void SetLastUsed(string path, DateTime utc)
    {
        File.SetLastWriteTimeUtc(path, utc);
        File.SetLastAccessTimeUtc(path, utc);
    }

    [Fact]
    public async Task GetStatsAsync_CountsRowsAndOnDiskFiles()
    {
        using var factory = new TestDbContextFactory();
        using var cache = new TempImageCache { CreatesShardFolders = true };

        var movieImageId = Guid.NewGuid();
        var actorImageId = Guid.NewGuid();
        await factory.AddRangeAsync(
            new CachedImage { Code = "ABC-123", Role = "poster", Variant = "thumb", StorageId = movieImageId },
            new ActorImage { ActorId = 1, SourceMovieCode = "ABC-123", Variant = "thumb", StorageId = actorImageId });
        await File.WriteAllTextAsync(cache.GetStoragePath(movieImageId), "abcdefghij"); // 10 bytes
        await File.WriteAllTextAsync(cache.GetStoragePath(actorImageId), "abcde"); // 5 bytes

        var service = TestServices.ImageCacheMaintenanceService(cache, factory, new ImageCacheSizeTracker());
        var stats = await service.GetStatsAsync();

        Assert.Equal(1, stats.MovieImageRows);
        Assert.Equal(1, stats.ActorImageRows);
        Assert.Equal(2, stats.FileCount);
        Assert.Equal(15, stats.TotalBytes);
    }

    [Fact]
    public async Task GetStatsAsync_CountsPreviewVideos()
    {
        // Scene/highlight hover previews are .webm files in the same cache.
        using var factory = new TestDbContextFactory();
        using var cache = new TempImageCache { CreatesShardFolders = true };
        ILocalImageCache imageCache = cache;

        await File.WriteAllTextAsync(imageCache.GetStoragePath(Guid.NewGuid()), "abcdefghij"); // 10 bytes
        await File.WriteAllTextAsync(imageCache.GetStoragePath(Guid.NewGuid(), "preview"), "abcde"); // 5 bytes

        var stats = await TestServices.ImageCacheMaintenanceService(cache, factory, new ImageCacheSizeTracker()).GetStatsAsync();

        Assert.Equal(2, stats.FileCount);
        Assert.Equal(15, stats.TotalBytes);
    }

    [Fact]
    public async Task GetStatsAsync_SplitsStillImagesFromPreviewVideosAndTimelines()
    {
        // The .webm previews are reported apart from the .webp stills, so
        // are the .jpg DeoVR timeline mosaics.
        using var factory = new TestDbContextFactory();
        using var cache = new TempImageCache { CreatesShardFolders = true };
        ILocalImageCache imageCache = cache;

        await File.WriteAllTextAsync(imageCache.GetStoragePath(Guid.NewGuid()), "abcdefghij"); // 10 bytes
        await File.WriteAllTextAsync(imageCache.GetStoragePath(Guid.NewGuid()), "abc"); // 3 bytes
        await File.WriteAllTextAsync(imageCache.GetStoragePath(Guid.NewGuid(), "preview"), "abcde"); // 5 bytes
        await File.WriteAllTextAsync(imageCache.GetStoragePath(Guid.NewGuid(), DeoVrTimeline.CacheVariant), "abcdefg"); // 7 bytes

        var stats = await TestServices.ImageCacheMaintenanceService(cache, factory, new ImageCacheSizeTracker()).GetStatsAsync();

        Assert.Equal(2, stats.StillImageFileCount);
        Assert.Equal(13, stats.StillImageBytes);
        Assert.Equal(1, stats.PreviewFileCount);
        Assert.Equal(5, stats.PreviewBytes);
        Assert.Equal(1, stats.TimelineFileCount);
        Assert.Equal(7, stats.TimelineBytes);
        Assert.Equal(4, stats.FileCount);
        Assert.Equal(25, stats.TotalBytes);
    }

    [Fact]
    public async Task PurgeAsync_RemovesTimelineMosaics()
    {
        using var factory = new TestDbContextFactory();
        using var cache = new TempImageCache { CreatesShardFolders = true };
        ILocalImageCache imageCache = cache;
        var path = imageCache.GetStoragePath(Guid.NewGuid(), DeoVrTimeline.CacheVariant);
        await File.WriteAllTextAsync(path, "mosaic");

        await TestServices.ImageCacheMaintenanceService(cache, factory, new ImageCacheSizeTracker()).PurgeAsync();

        Assert.False(File.Exists(path));
    }

    [Fact]
    public async Task PurgeAsync_LeavesFilesOutsideTheCacheLayout()
    {
        // Regression for #265: Purge cache only deletes the cache's own files, never another .jpg/.webp under its root.
        using var factory = new TestDbContextFactory();
        using var cache = new TempImageCache { CreatesShardFolders = true };
        var cached = cache.GetStoragePath(Guid.NewGuid());
        await File.WriteAllTextAsync(cached, "cached");
        var name = Guid.NewGuid().ToString("N");
        string[] durable =
        [
            Path.Combine(cache.RootPath, "objects", "actor-images", name[..2], name + ".jpg"),
            Path.Combine(cache.RootPath, "photos", "holiday.jpg"),
            Path.Combine(cache.RootPath, name[..2], "not-a-guid.webp"),
            Path.Combine(cache.RootPath, "clip-exports", name + ".webm"),
        ];
        foreach (var path in durable)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            await File.WriteAllTextAsync(path, "durable");
        }

        await TestServices.ImageCacheMaintenanceService(cache, factory, new ImageCacheSizeTracker()).PurgeAsync();

        Assert.False(File.Exists(cached));
        Assert.All(durable, path => Assert.True(File.Exists(path), $"{path} is not a cache file and must survive a purge"));
    }

    [Fact]
    public async Task PurgeAsync_RemovesCacheFilesButRetainsActorImageMetadata()
    {
        using var factory = new TestDbContextFactory();
        using var cache = new TempImageCache { CreatesShardFolders = true };

        var movieImageId = Guid.NewGuid();
        var actorImageId = Guid.NewGuid();
        var actorPhotoThumbId = Guid.NewGuid();
        var actorPhotoFullId = Guid.NewGuid();
        await factory.AddRangeAsync(
            new Actor { Id = 1, FirstName = "Yua", LastName = "Mikami" },
            new CachedImage { Code = "ABC-123", Role = "poster", Variant = "thumb", StorageId = movieImageId },
            new ActorImage { ActorId = 1, SourceMovieCode = "ABC-123", Variant = "thumb", StorageId = actorImageId },
            new ActorPhoto { ActorId = 1, ThumbStorageId = actorPhotoThumbId, FullStorageId = actorPhotoFullId });
        await File.WriteAllTextAsync(cache.GetStoragePath(movieImageId), "movie bytes");
        await File.WriteAllTextAsync(cache.GetStoragePath(actorImageId), "actor bytes");
        await File.WriteAllTextAsync(cache.GetStoragePath(actorPhotoThumbId), "photo thumb");
        await File.WriteAllTextAsync(cache.GetStoragePath(actorPhotoFullId), "photo full");

        var service = TestServices.ImageCacheMaintenanceService(cache, factory, new ImageCacheSizeTracker());
        await service.PurgeAsync();

        using var verifyDb = factory.CreateDbContext();
        Assert.Empty(verifyDb.CachedImages);
        Assert.Single(verifyDb.ActorImages);
        Assert.Single(verifyDb.ActorPhotos);
        Assert.False(File.Exists(cache.GetStoragePath(movieImageId)));
        Assert.False(File.Exists(cache.GetStoragePath(actorImageId)));
        Assert.False(File.Exists(cache.GetStoragePath(actorPhotoThumbId)));
        Assert.False(File.Exists(cache.GetStoragePath(actorPhotoFullId)));

        var stats = await service.GetStatsAsync();
        Assert.Equal(0, stats.FileCount);
        Assert.Equal(0, stats.TotalBytes);
    }

    [Fact]
    public async Task PurgeAsync_DeletesTheRowsInBatches_AndKeepsThoseOfCoversItCouldNotCopy()
    {
        var deletes = new DeleteCounter();
        using var factory = new TestDbContextFactory(deletes);
        using var cache = new TempImageCache { CreatesShardFolders = true };
        // One in the first batch and one in the last.
        CachedImage Cover(string code) => new()
        {
            Code = code,
            Role = LocalImageCacheService.RolePoster,
            Variant = LocalImageCacheService.VariantFull,
            StorageId = cache.Add(TestImages.Jpeg(30, 42, SKColors.Red)),
            SourceUrl = MovieCoverCropCache.CustomSourceUrl,
        };
        await factory.AddRangeAsync(new Movie { Code = "OLD-001" }, new Movie { Code = "NEW-001" }, Cover("OLD-001"));
        await factory.AddRangeAsync(Enumerable.Range(0, 2100).Select(i => new CachedImage { Code = "ABC-123", Role = "extrafanart", Index = i, Variant = "thumb", StorageId = Guid.NewGuid() }));
        await factory.AddAsync(Cover("NEW-001"));
        var stores = new InMemoryObjectStoreProvider();
        stores.Get(ObjectStoreArea.MovieCovers).WriteFailure = new IOException("disk full");

        await TestServices.ImageCacheMaintenanceService(cache, factory, new ImageCacheSizeTracker(), stores).PurgeAsync();

        await using var db = await factory.CreateDbContextAsync();
        var kept = await db.CachedImages.ToListAsync();
        Assert.Equal(["NEW-001", "OLD-001"], kept.Select(c => c.Code).Order());
        Assert.All(kept, row => Assert.True(File.Exists(cache.GetStoragePath(row.StorageId))));
        Assert.Equal(2, deletes.Count);
    }

    private sealed class DeleteCounter : DbCommandInterceptor
    {
        public int Count { get; private set; }

        public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command, CommandEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (command.CommandText.StartsWith("DELETE", StringComparison.Ordinal)) Count++;
            return ValueTask.FromResult(result);
        }
    }

    [Fact]
    public async Task Eviction_EvictsOldestFileAndItsRow()
    {
        using var factory = new TestDbContextFactory();
        using var cache = new TempImageCache { CreatesShardFolders = true, Settings = ImageCacheSettings.Default with { MaxSizeBytes = 10 } };
        var oldStorageId = Guid.NewGuid();
        var newStorageId = Guid.NewGuid();
        await factory.AddRangeAsync(
            new CachedImage { Code = "OLD-001", Role = "poster", Variant = "thumb", StorageId = oldStorageId },
            new CachedImage { Code = "NEW-001", Role = "poster", Variant = "thumb", StorageId = newStorageId });
        await File.WriteAllTextAsync(cache.GetStoragePath(oldStorageId), "12345678");
        await File.WriteAllTextAsync(cache.GetStoragePath(newStorageId), "abcdefgh");
        SetLastUsed(cache.GetStoragePath(oldStorageId), DateTime.UtcNow.AddMinutes(-1));

        var service = TestServices.ImageCacheMaintenanceService(cache, factory, new ImageCacheSizeTracker());
        await ReportAndEvictAsync(service, 0);

        Assert.False(File.Exists(cache.GetStoragePath(oldStorageId)));
        Assert.True(File.Exists(cache.GetStoragePath(newStorageId)));
        await using var verifyDb = await factory.CreateDbContextAsync();
        Assert.DoesNotContain(verifyDb.CachedImages, image => image.StorageId == oldStorageId);
        Assert.Contains(verifyDb.CachedImages, image => image.StorageId == newStorageId);
    }

    [Fact]
    public async Task Eviction_EvictsOldestFilesDownToTargetRatio()
    {
        using var factory = new TestDbContextFactory();
        using var cache = new TempImageCache { CreatesShardFolders = true, Settings = ImageCacheSettings.Default with { MaxSizeBytes = 100 } };
        var storageIds = Enumerable.Range(0, 6).Select(_ => Guid.NewGuid()).ToList();
        for (var i = 0; i < storageIds.Count; i++)
        {
            var path = cache.GetStoragePath(storageIds[i]);
            await File.WriteAllTextAsync(path, new string('x', 20));
            SetLastUsed(path, DateTime.UtcNow.AddMinutes(i - storageIds.Count));
        }

        var service = TestServices.ImageCacheMaintenanceService(cache, factory, new ImageCacheSizeTracker());
        await ReportAndEvictAsync(service, 0);

        // 120 bytes against a 100-byte limit: evicting to the limit would drop only the oldest file,
        // evicting to 90% of it drops the two oldest (80 bytes left).
        Assert.False(File.Exists(cache.GetStoragePath(storageIds[0])));
        Assert.False(File.Exists(cache.GetStoragePath(storageIds[1])));
        Assert.All(storageIds.Skip(2), storageId => Assert.True(File.Exists(cache.GetStoragePath(storageId))));
    }

    [Fact]
    public async Task Eviction_EvictsTheRowsOfEveryEvictedFile_AcrossBatches()
    {
        using var factory = new TestDbContextFactory();
        using var cache = new TempImageCache { CreatesShardFolders = true, Settings = ImageCacheSettings.Default with { MaxSizeBytes = 100 } };
        var storageIds = Enumerable.Range(0, 1100).Select(_ => Guid.NewGuid()).ToList();
        using (var db = factory.CreateDbContext())
        {
            for (var i = 0; i < storageIds.Count; i++)
            {
                db.CachedImages.Add(new CachedImage { Code = $"ABC-{i}", Role = "poster", Variant = "thumb", StorageId = storageIds[i] });
                var path = cache.GetStoragePath(storageIds[i]);
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                await File.WriteAllTextAsync(path, "x");
                SetLastUsed(path, DateTime.UtcNow.AddMinutes(i - storageIds.Count));
            }
            db.SaveChanges();
        }

        await ReportAndEvictAsync(TestServices.ImageCacheMaintenanceService(cache, factory, new ImageCacheSizeTracker()), 0);

        // 1100 bytes against a 100-byte limit evicts down to 90 bytes, so 1010 files and rows go.
        using var verifyDb = factory.CreateDbContext();
        Assert.Equal(90, verifyDb.CachedImages.Count());
        Assert.Equal(90, ILocalImageCache.EnumerateFileInfos(cache.RootPath).Count());
    }

    [Fact]
    public async Task Eviction_UnderTrackedLimit_DoesNotRescanDirectory()
    {
        using var factory = new TestDbContextFactory();
        using var cache = new TempImageCache { CreatesShardFolders = true, Settings = ImageCacheSettings.Default with { MaxSizeBytes = 100 } };
        var service = TestServices.ImageCacheMaintenanceService(cache, factory, new ImageCacheSizeTracker());
        await ReportAndEvictAsync(service, 0); // first call scans the (empty) directory for a baseline

        // A file over the limit that was never reported: a rescan would evict it, so it surviving
        // the next conversions shows they didn't enumerate the directory.
        var unreportedPath = cache.GetStoragePath(Guid.NewGuid());
        await File.WriteAllTextAsync(unreportedPath, new string('x', 200));
        for (var i = 0; i < 9; i++) await ReportAndEvictAsync(service, 10);
        Assert.True(File.Exists(unreportedPath));

        // Tracked total 90 + 20 passes the limit, so this one rescans and evicts.
        await ReportAndEvictAsync(service, 20);
        Assert.False(File.Exists(unreportedPath));
    }

    [Fact]
    public async Task GetStatsAsync_RebasesTrackedSizeFromItsScan()
    {
        using var factory = new TestDbContextFactory();
        using var cache = new TempImageCache { CreatesShardFolders = true, Settings = ImageCacheSettings.Default with { MaxSizeBytes = 100 } };
        var service = TestServices.ImageCacheMaintenanceService(cache, factory, new ImageCacheSizeTracker());
        await ReportAndEvictAsync(service, 0);

        var unreportedPath = cache.GetStoragePath(Guid.NewGuid());
        await File.WriteAllTextAsync(unreportedPath, new string('x', 150));
        await service.GetStatsAsync();

        // Nothing reported, but the stats walk counted the unreported 150 bytes, so the tracked
        // total is over the limit and this rescans and evicts.
        await ReportAndEvictAsync(service, 0);
        Assert.False(File.Exists(unreportedPath));
    }

    [Fact]
    public async Task Eviction_KeepsAnOldFileThatWasServedRecently()
    {
        // Regression for #300: eviction went by write time, so a poster shown every day was evicted first for being old.
        using var factory = new TestDbContextFactory();
        using var cache = new TempImageCache { CreatesShardFolders = true, Settings = ImageCacheSettings.Default with { MaxSizeBytes = 10 } };
        ILocalImageCache imageCache = cache;
        var served = cache.GetStoragePath(Guid.NewGuid());
        var unused = cache.GetStoragePath(Guid.NewGuid());
        await File.WriteAllTextAsync(served, "12345678");
        await File.WriteAllTextAsync(unused, "abcdefgh");
        SetLastUsed(served, DateTime.UtcNow.AddDays(-30));
        SetLastUsed(unused, DateTime.UtcNow.AddDays(-2));

        imageCache.MarkServed(new FileInfo(served), DateTime.UtcNow);
        await ReportAndEvictAsync(TestServices.ImageCacheMaintenanceService(cache, factory, new ImageCacheSizeTracker()), 0);

        Assert.True(File.Exists(served));
        Assert.False(File.Exists(unused));
    }

    [Fact]
    public async Task MarkServed_SetsOnlyTheAccessTime_AndOnlyOfTheCachesOwnFiles()
    {
        using var cache = new TempImageCache { CreatesShardFolders = true };
        ILocalImageCache imageCache = cache;
        var old = new DateTime(2026, 1, 2, 3, 4, 5, 678, DateTimeKind.Utc);
        var cached = cache.GetStoragePath(Guid.NewGuid());
        var foreign = Path.Combine(cache.RootPath, "poster.webp");
        foreach (var path in new[] { cached, foreign })
        {
            await File.WriteAllTextAsync(path, "x");
            SetLastUsed(path, old);
            imageCache.MarkServed(new FileInfo(path), DateTime.UtcNow);
        }

        Assert.True(File.GetLastAccessTimeUtc(cached) > DateTime.UtcNow.AddMinutes(-5));
        Assert.Equal(old, File.GetLastWriteTimeUtc(cached)); // the ETag is made of it
        Assert.Equal(old, File.GetLastAccessTimeUtc(foreign));
    }

    [Fact]
    public async Task ReportWritten_NeverEvictsItself_TheWorkerDoes()
    {
        // Regression for #300: the image request that crossed the limit used to walk the cache and evict before answering.
        using var factory = new TestDbContextFactory();
        using var cache = new TempImageCache { CreatesShardFolders = true, Settings = ImageCacheSettings.Default with { MaxSizeBytes = 10 } };
        var path = cache.GetStoragePath(Guid.NewGuid());
        await File.WriteAllTextAsync(path, new string('x', 20));
        var tracker = new ImageCacheSizeTracker();
        var gate = new DatabaseMaintenanceGate();
        await using var services = new ServiceCollection()
            .AddScoped<IImageCacheMaintenanceService>(_ => TestServices.ImageCacheMaintenanceService(cache, factory, tracker))
            .BuildServiceProvider();
        using var worker = new ImageCacheEvictionWorker(tracker, services.GetRequiredService<IServiceScopeFactory>(), NullLogger<ImageCacheEvictionWorker>.Instance, gate);

        using (await gate.EnterExclusiveAsync())
        {
            await worker.StartAsync(CancellationToken.None);
            TestServices.ImageCacheMaintenanceService(cache, factory, tracker).ReportWritten(20);
            await Task.Delay(100);
            Assert.True(File.Exists(path), "eviction writes the database, so it waits for the vacuum");
        }

        await Poll.UntilAsync(() => !File.Exists(path), TimeSpan.FromSeconds(5), intervalMs: 25);
        Assert.False(File.Exists(path));
        await worker.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task Eviction_KeepsAnEntryRewrittenSinceTheScan()
    {
        // A cropped cover saved under its existing storage id may exist nowhere but in the cache.
        var rewrite = new BeforeDeleteInterceptor("CachedImages");
        using var factory = new TestDbContextFactory(rewrite);
        using var cache = new TempImageCache { CreatesShardFolders = true, Settings = ImageCacheSettings.Default with { MaxSizeBytes = 10 } };
        var image = new CachedImage { Code = "ABC-123", Role = "poster", Variant = "thumb", StorageId = Guid.NewGuid(), UpdatedAt = DateTime.UtcNow.AddDays(-1) };
        await factory.AddAsync(image);
        var path = cache.GetStoragePath(image.StorageId);
        await File.WriteAllTextAsync(path, new string('x', 20));
        SetLastUsed(path, DateTime.UtcNow.AddDays(-1));
        rewrite.Action = () =>
        {
            File.WriteAllText(path, "cropped");
            using var db = factory.CreateDbContext();
            db.CachedImages.ExecuteUpdate(set => set.SetProperty(c => c.UpdatedAt, DateTime.UtcNow));
        };

        await ReportAndEvictAsync(TestServices.ImageCacheMaintenanceService(cache, factory, new ImageCacheSizeTracker()), 0);

        Assert.Null(rewrite.Action);
        using var verifyDb = factory.CreateDbContext();
        Assert.Single(verifyDb.CachedImages);
        Assert.Equal("cropped", await File.ReadAllTextAsync(path));
    }
}
