using Javbuddy.Models;
using Javbuddy.Services.Images;
using Javbuddy.Services.Metrics;
using Javbuddy.Tests.TestSupport;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using SkiaSharp;

namespace Javbuddy.Tests.Services.Images;

public class LocalImageCacheServiceTests : IDisposable
{
    private readonly TempImageCache cache = new() { FlatLayout = true };

    public void Dispose()
    {
        cache.Dispose();
        GC.SuppressFinalize(this);
    }

    private static LocalImageCacheService CreateService(
        TestDbContextFactory factory,
        ILocalImageCache cache,
        ITestLocalLibrary? libraryClient = null,
        JavbuddyMetrics? metrics = null,
        InFlightImageConversions? inFlightConversions = null,
        ILogger<LocalImageCacheService>? logger = null)
    {
        libraryClient ??= Substitute.For<ITestLocalLibrary>();
        metrics ??= TestServices.JavbuddyMetrics();
        var maintenance = Substitute.For<IImageCacheMaintenanceService>();
        return new LocalImageCacheService(libraryClient, cache, factory, metrics, maintenance, inFlightConversions ?? new InFlightImageConversions(), logger ?? NullLogger<LocalImageCacheService>.Instance, TimeProvider.System);
    }

    [Fact]
    public async Task GetOrCreateAsync_SourceOffline_ReturnsCachedFile_WhenUnexpiredCacheExists()
    {
        using var factory = new TestDbContextFactory();
        var storageId = Guid.NewGuid();
        var cachedFilePath = cache.GetStoragePath(storageId);
        await File.WriteAllTextAsync(cachedFilePath, "fake webp bytes");

        await factory.AddAsync(new CachedImage
        {
            Code = "ABC-123",
            Role = LocalImageCacheService.RolePoster,
            Index = 0,
            Variant = LocalImageCacheService.VariantThumb,
            StorageId = storageId,
            UpdatedAt = DateTime.UtcNow,
        });

        var libraryClient = Substitute.For<ITestLocalLibrary>();
        // Source file is offline/unreachable on disk
        libraryClient.ResolveFirstExistingLocalFilePathAsync("ABC-123", Arg.Any<string[]>(), Arg.Any<CancellationToken>())
            .Returns((string?)null);

        var service = CreateService(factory, cache, libraryClient);

        var result = await service.GetOrCreateAsync("ABC-123", LocalImageCacheService.RolePoster, 0, LocalImageCacheService.VariantThumb);

        Assert.NotNull(result);
        Assert.Equal(cachedFilePath, result);
    }

    [Fact]
    public async Task GetOrCreateAsync_ServesACachedImageStoredUnderTheCodeInAnotherCase()
    {
        using var factory = new TestDbContextFactory();
        var storageId = Guid.NewGuid();
        var cachedFilePath = cache.GetStoragePath(storageId);
        await File.WriteAllTextAsync(cachedFilePath, "fake webp bytes");

        await factory.AddAsync(new CachedImage
        {
            Code = "abc-123",
            Role = LocalImageCacheService.RolePoster,
            Index = 0,
            Variant = LocalImageCacheService.VariantThumb,
            StorageId = storageId,
            UpdatedAt = DateTime.UtcNow,
        });

        var libraryClient = Substitute.For<ITestLocalLibrary>();
        libraryClient.ResolveFirstExistingLocalFilePathAsync("ABC-123", Arg.Any<string[]>(), Arg.Any<CancellationToken>())
            .Returns((string?)null);

        var result = await CreateService(factory, cache, libraryClient)
            .GetOrCreateAsync("ABC-123", LocalImageCacheService.RolePoster, 0, LocalImageCacheService.VariantThumb);

        Assert.Equal(cachedFilePath, result);
    }

    [Fact]
    public async Task GetOrCreateAsync_SourceOffline_ReturnsNull_WhenNoCacheExists()
    {
        using var factory = new TestDbContextFactory();
        var libraryClient = Substitute.For<ITestLocalLibrary>();
        libraryClient.ResolveFirstExistingLocalFilePathAsync("ABC-123", Arg.Any<string[]>(), Arg.Any<CancellationToken>())
            .Returns((string?)null);

        var service = CreateService(factory, cache, libraryClient);

        var result = await service.GetOrCreateAsync("ABC-123", LocalImageCacheService.RolePoster, 0, LocalImageCacheService.VariantThumb);

        Assert.Null(result);
    }

    [Fact]
    public async Task GetOrCreateBothAsync_SourceOffline_ReturnsCachedPaths_WhenUnexpiredCacheExists()
    {
        using var factory = new TestDbContextFactory();
        var thumbId = Guid.NewGuid();
        var fullId = Guid.NewGuid();
        var thumbPath = cache.GetStoragePath(thumbId);
        var fullPath = cache.GetStoragePath(fullId);
        await File.WriteAllTextAsync(thumbPath, "thumb bytes");
        await File.WriteAllTextAsync(fullPath, "full bytes");

        await factory.AddRangeAsync(
            new CachedImage
            {
                Code = "ABC-123",
                Role = LocalImageCacheService.RolePoster,
                Index = 0,
                Variant = LocalImageCacheService.VariantThumb,
                StorageId = thumbId,
                UpdatedAt = DateTime.UtcNow,
            },
            new CachedImage
            {
                Code = "ABC-123",
                Role = LocalImageCacheService.RolePoster,
                Index = 0,
                Variant = LocalImageCacheService.VariantFull,
                StorageId = fullId,
                UpdatedAt = DateTime.UtcNow,
            });

        var libraryClient = Substitute.For<ITestLocalLibrary>();
        libraryClient.ResolveFirstExistingLocalFilePathAsync("ABC-123", Arg.Any<string[]>(), Arg.Any<CancellationToken>())
            .Returns((string?)null);

        var service = CreateService(factory, cache, libraryClient);

        var (resolvedThumb, resolvedFull) = await service.GetOrCreateBothAsync("ABC-123", LocalImageCacheService.RolePoster, 0);

        Assert.Equal(thumbPath, resolvedThumb);
        Assert.Equal(fullPath, resolvedFull);
    }

    [Fact]
    public async Task GetOrCreateBothAsync_SourceOffline_ReturnsNulls_WhenNoCacheExists()
    {
        using var factory = new TestDbContextFactory();
        var libraryClient = Substitute.For<ITestLocalLibrary>();
        libraryClient.ResolveFirstExistingLocalFilePathAsync("ABC-123", Arg.Any<string[]>(), Arg.Any<CancellationToken>())
            .Returns((string?)null);

        var service = CreateService(factory, cache, libraryClient);

        var (resolvedThumb, resolvedFull) = await service.GetOrCreateBothAsync("ABC-123", LocalImageCacheService.RolePoster, 0);

        Assert.Null(resolvedThumb);
        Assert.Null(resolvedFull);
    }

    [Fact]
    public async Task GetOrCreateAsync_OriginalVariant_ReturnsExtraFanartSourceFile_WithoutConverting()
    {
        using var factory = new TestDbContextFactory();
        var libraryClient = Substitute.For<ITestLocalLibrary>();
        libraryClient.ResolveExtraFanartFilePathAsync("ABC-123", 0, Arg.Any<CancellationToken>())
            .Returns("/library/ABC-123/extrafanart/01.jpg");

        var service = CreateService(factory, cache, libraryClient);

        var result = await service.GetOrCreateAsync("ABC-123", LocalImageCacheService.RoleExtraFanart, 0, LocalImageCacheService.VariantOriginal);

        Assert.Equal("/library/ABC-123/extrafanart/01.jpg", result);
        await using var db = await factory.CreateDbContextAsync();
        Assert.False(await db.CachedImages.AnyAsync(c => c.Code == "ABC-123"));
    }

    [Fact]
    public async Task GetOrCreateAsync_OriginalVariant_ReturnsNull_ForNonExtraFanartRoles()
    {
        using var factory = new TestDbContextFactory();
        var libraryClient = Substitute.For<ITestLocalLibrary>();
        libraryClient.ResolveFirstExistingLocalFilePathAsync("ABC-123", Arg.Any<string[]>(), Arg.Any<CancellationToken>())
            .Returns("/library/ABC-123/poster.jpg");

        var service = CreateService(factory, cache, libraryClient);

        var result = await service.GetOrCreateAsync("ABC-123", LocalImageCacheService.RolePoster, 0, LocalImageCacheService.VariantOriginal);

        Assert.Null(result);
    }

    [Fact]
    public async Task GetOrCreateAsync_ConcurrentMissesForOneImage_ConvertOnce()
    {
        using var factory = TestDbContextFactory.WithConnectionPerContext();
        var sourceDir = Path.Combine(cache.RootPath, "library");
        Directory.CreateDirectory(sourceDir);
        var posterPath = Path.Combine(sourceDir, "poster.jpg");
        using (var bitmap = new SKBitmap(1600, 1076))
        {
            using (var canvas = new SKCanvas(bitmap)) canvas.Clear(SKColors.SteelBlue);
            using var data = bitmap.Encode(SKEncodedImageFormat.Jpeg, 85);
            await File.WriteAllBytesAsync(posterPath, data.ToArray());
        }

        // Hold every request at source resolution, then release them all at once, so they all
        // reach the cache-miss path together — without de-duplication each would convert.
        var release = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var libraryClient = Substitute.For<ITestLocalLibrary>();
        libraryClient.ResolveFirstExistingLocalFilePathAsync("ABC-123", Arg.Any<string[]>(), Arg.Any<CancellationToken>())
            .Returns(_ => release.Task);

        var metrics = TestServices.JavbuddyMetrics();
        using var recorder = new MetricsRecorder(metrics);
        var inFlight = new InFlightImageConversions();

        var requests = Enumerable.Range(0, 8).Select(i =>
        {
            var service = CreateService(factory, cache, libraryClient, metrics, inFlight);
            var variant = i % 2 == 0 ? LocalImageCacheService.VariantThumb : LocalImageCacheService.VariantFull;
            return service.GetOrCreateAsync("ABC-123", LocalImageCacheService.RolePoster, 0, variant);
        }).ToList();
        release.SetResult(posterPath);
        var results = await Task.WhenAll(requests);

        Assert.Single(recorder.Measurements, m => m.InstrumentName == "javbuddy_image_cache_conversions_total");
        Assert.All(results, path => Assert.True(File.Exists(path)));
        Assert.Equal(2, results.Distinct().Count());
    }

    // The placeholder BlurHash is stored with a converted poster (both rows), computed from its thumbnail;
    // other roles don't carry one.
    [Theory]
    [InlineData(LocalImageCacheService.RolePoster, true)]
    [InlineData(LocalImageCacheService.RoleFanart, false)]
    public async Task GetOrCreateAsync_StoresThePlaceholderBlurHash_ForPostersOnly(string role, bool expectColor)
    {
        using var factory = new TestDbContextFactory();
        var sourcePath = Path.Combine(cache.RootPath, role + ".jpg");
        Directory.CreateDirectory(cache.RootPath);
        using (var bitmap = new SKBitmap(600, 900))
        {
            using (var canvas = new SKCanvas(bitmap)) canvas.Clear(new SKColor(0, 0, 255));
            using var data = bitmap.Encode(SKEncodedImageFormat.Jpeg, 90);
            await File.WriteAllBytesAsync(sourcePath, data.ToArray());
        }

        var libraryClient = Substitute.For<ITestLocalLibrary>();
        libraryClient.ResolveFirstExistingLocalFilePathAsync("ABC-123", Arg.Any<string[]>(), Arg.Any<CancellationToken>())
            .Returns(sourcePath);

        await CreateService(factory, cache, libraryClient).GetOrCreateAsync("ABC-123", role, 0, LocalImageCacheService.VariantThumb);

        await using var db = await factory.CreateDbContextAsync();
        var rows = await db.CachedImages.Where(c => c.Code == "ABC-123" && c.Role == role).ToListAsync();
        Assert.Equal(2, rows.Count);
        if (expectColor)
        {
            Assert.All(rows, row =>
            {
                var color = BlurHashes.AverageColor(row.BlurHash);
                Assert.NotNull(color);
                Assert.InRange(Convert.ToInt32(color![5..7], 16), 235, 255); // blue channel
                Assert.InRange(Convert.ToInt32(color[1..3], 16), 0, 20); // red channel
            });
        }
        else
        {
            Assert.All(rows, row => Assert.Null(row.BlurHash));
        }
    }

    [Theory]
    [InlineData(LocalImageCacheService.RolePoster)]
    [InlineData(LocalImageCacheService.RoleFanart)]
    public async Task GetOrCreateBothAsync_ThumbnailsMode_StoresOnlyTheThumbnail_AndConvertsItOnce(string role)
    {
        using var factory = new TestDbContextFactory();
        cache.Settings = ImageCacheSettings.Default with { Mode = ImageCacheMode.Thumbnails };
        var sourcePath = await WriteSourceAsync(role + ".jpg");
        var metrics = TestServices.JavbuddyMetrics();
        using var recorder = new MetricsRecorder(metrics);
        var service = CreateService(factory, cache, LibraryWith(sourcePath), metrics);

        var first = await service.GetOrCreateBothAsync("ABC-123", role, 0);
        var second = await service.GetOrCreateBothAsync("ABC-123", role, 0);

        Assert.Equal(sourcePath, first.FullPath);
        Assert.Equal(first, second);
        Assert.Single(recorder.Measurements, m => m.InstrumentName == "javbuddy_image_cache_conversions_total");
        using (var thumb = SKBitmap.Decode(first.ThumbPath)) Assert.Equal(ImageConverter.ThumbMaxEdge, Math.Max(thumb.Width, thumb.Height));
        Assert.Equal([first.ThumbPath!], Directory.GetFiles(cache.RootPath, "*.webp"));
        await using var db = await factory.CreateDbContextAsync();
        Assert.Equal(LocalImageCacheService.VariantThumb, Assert.Single(await db.CachedImages.ToListAsync()).Variant);
    }

    [Fact]
    public async Task GetOrCreateBothAsync_ThumbnailsMode_SucceedsWhenTheOldFullSizeFileCannotBeDeleted()
    {
        using var factory = new TestDbContextFactory();
        cache.Settings = ImageCacheSettings.Default with { Mode = ImageCacheMode.Thumbnails };
        var sourcePath = await WriteSourceAsync("fanart.jpg");
        var fullStorageId = Guid.NewGuid();
        await factory.AddAsync(new CachedImage
        {
            Code = "ABC-123",
            Role = LocalImageCacheService.RoleFanart,
            Variant = LocalImageCacheService.VariantFull,
            StorageId = fullStorageId,
        });
        // File.Delete refuses a directory on every platform, also for root.
        Directory.CreateDirectory(cache.GetStoragePath(fullStorageId));

        var (thumbPath, fullPath) = await CreateService(factory, cache, LibraryWith(sourcePath))
            .GetOrCreateBothAsync("ABC-123", LocalImageCacheService.RoleFanart, 0);

        Assert.True(File.Exists(thumbPath));
        Assert.Equal(sourcePath, fullPath);
        await using var check = await factory.CreateDbContextAsync();
        Assert.Equal(LocalImageCacheService.VariantThumb, Assert.Single(await check.CachedImages.ToListAsync()).Variant);
    }

    // A JPEG only decodes at eighths of its size: the nearest one to a 400 px thumbnail is 275 px here.
    [Theory]
    [InlineData(LocalImageCacheService.RolePoster)]
    [InlineData(LocalImageCacheService.RoleFanart)]
    public async Task GetOrCreateBothAsync_ThumbnailsMode_ThumbnailIsAsLargeAsInFullMode(string role)
    {
        using var factory = new TestDbContextFactory();
        cache.Settings = ImageCacheSettings.Default with { Mode = ImageCacheMode.Thumbnails };
        var sourcePath = await WriteSourceAsync(role + ".jpg", width: 1480, height: 2200);

        var (thumbPath, _) = await CreateService(factory, cache, LibraryWith(sourcePath)).GetOrCreateBothAsync("ABC-123", role, 0);

        using var thumb = SKBitmap.Decode(thumbPath);
        Assert.Equal(ImageConverter.ThumbMaxEdge, thumb.Height);
    }

    [Theory]
    [InlineData(LocalImageCacheService.RolePoster, "poster.jfif")]
    [InlineData(LocalImageCacheService.RoleFanart, "fanart.jfif")]
    public async Task ResolveSourcePathAsync_LooksForEveryNameTheLibraryScanDoes(string role, string fileName)
    {
        using var factory = new TestDbContextFactory();
        var libraryClient = Substitute.For<ITestLocalLibrary>();
        libraryClient.ResolveFirstExistingLocalFilePathAsync("ABC-123", Arg.Is<string[]>(names => names.Contains(fileName)), Arg.Any<CancellationToken>())
            .Returns("/library/" + fileName);

        Assert.Equal("/library/" + fileName, await CreateService(factory, cache, libraryClient).ResolveSourcePathAsync("ABC-123", role, 0));
    }

    [Theory]
    [MemberData(nameof(TestImages.Unconvertible), MemberType = typeof(TestImages))]
    public async Task GetOrCreateAsync_ASourceThatCantBeConverted_CountsAsNone_ButIsAFailureForTheTask(byte[] image)
    {
        using var factory = new TestDbContextFactory();
        var path = Path.Combine(cache.RootPath, "poster.jpg");
        await File.WriteAllBytesAsync(path, image);
        var logger = new ListLogger<LocalImageCacheService>();
        var service = CreateService(factory, cache, LibraryWith(path), logger: logger);

        Assert.Null(await service.GetOrCreateAsync("ABC-123", LocalImageCacheService.RolePoster, 0, LocalImageCacheService.VariantThumb));
        Assert.Null(await service.GetOrCreateAsync("ABC-123", LocalImageCacheService.RolePoster, 0, LocalImageCacheService.VariantFull));

        Assert.Equal(2, logger.Entries.Count);
        Assert.All(logger.Entries, entry => Assert.Equal((LogLevel.Warning, null), (entry.Level, entry.Exception)));
        await Assert.ThrowsAnyAsync<UnconvertibleImageException>(() => service.GetOrCreateBothAsync("ABC-123", LocalImageCacheService.RolePoster, 0));
    }

    [Theory]
    [MemberData(nameof(TestImages.Unconvertible), MemberType = typeof(TestImages))]
    public async Task GetOrCreateAsync_ASourceReplacedByOneThatCantBeConverted_StillServesTheCachedCopy(byte[] image)
    {
        using var factory = new TestDbContextFactory();
        var path = await WriteSourceAsync("poster.jpg");
        var service = CreateService(factory, cache, LibraryWith(path));
        var cached = await service.GetOrCreateAsync("ABC-123", LocalImageCacheService.RolePoster, 0, LocalImageCacheService.VariantThumb);
        await File.WriteAllBytesAsync(path, image);

        Assert.NotNull(cached);
        Assert.Equal(cached, await service.GetOrCreateAsync("ABC-123", LocalImageCacheService.RolePoster, 0, LocalImageCacheService.VariantThumb));
    }

    [Fact]
    public async Task GetOrCreateAsync_AStillThatCantBeConverted_DoesNotServeTheCopyOfTheOneBeforeInItsPlace()
    {
        using var factory = new TestDbContextFactory();
        var path = await WriteSourceAsync("fanart1.jpg");
        var library = Substitute.For<ITestLocalLibrary>();
        library.ResolveExtraFanartFilePathAsync("ABC-123", 0, Arg.Any<CancellationToken>()).Returns(path);
        var service = CreateService(factory, cache, library);
        Assert.NotNull(await service.GetOrCreateAsync("ABC-123", LocalImageCacheService.RoleExtraFanart, 0, LocalImageCacheService.VariantThumb));
        await File.WriteAllBytesAsync(path, [1, 2, 3, 4]);

        Assert.Null(await service.GetOrCreateAsync("ABC-123", LocalImageCacheService.RoleExtraFanart, 0, LocalImageCacheService.VariantThumb));
    }

    private async Task<string> WriteSourceAsync(string fileName, int width = 1200, int height = 1800)
    {
        var path = Path.Combine(cache.RootPath, fileName);
        using var bitmap = new SKBitmap(width, height);
        using (var canvas = new SKCanvas(bitmap)) canvas.Clear(SKColors.SteelBlue);
        using var data = bitmap.Encode(SKEncodedImageFormat.Jpeg, 85);
        await File.WriteAllBytesAsync(path, data.ToArray());
        return path;
    }

    private static ITestLocalLibrary LibraryWith(string sourcePath)
    {
        var library = Substitute.For<ITestLocalLibrary>();
        library.ResolveFirstExistingLocalFilePathAsync("ABC-123", Arg.Any<string[]>(), Arg.Any<CancellationToken>()).Returns(sourcePath);
        return library;
    }
}
