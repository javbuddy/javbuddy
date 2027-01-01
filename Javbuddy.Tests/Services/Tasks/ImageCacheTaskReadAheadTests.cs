using Javbuddy.Models;
using Javbuddy.Services.DeoVr;
using Javbuddy.Services.Images;
using Javbuddy.Services.Tasks;
using Javbuddy.Tests.TestSupport;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using SkiaSharp;

namespace Javbuddy.Tests.Services.Tasks;

/// <summary>The Image Cache task reads the rows of many images at once, long before it gets to the last of them (#671). These
/// run it on real files, with the real services.</summary>
public sealed class ImageCacheTaskReadAheadTests : IDisposable
{
    private readonly SelectCommandCounter selects = new();
    private readonly TestDbContextFactory factory;
    private readonly TempImageCache cache = new() { CreatesShardFolders = true };
    private readonly TempDirectory library = new();
    private readonly InMemoryObjectStoreProvider stores = new();

    public ImageCacheTaskReadAheadTests() => factory = new TestDbContextFactory(selects);

    public void Dispose()
    {
        factory.Dispose();
        cache.Dispose();
        library.Dispose();
    }

    private async Task AddMovieAsync(string code, int stills = 0, bool fanart = true)
    {
        var folder = library.AddMovieFolder(code);
        await File.WriteAllBytesAsync(Path.Combine(folder, "poster.jpg"), TestImages.Jpeg(60, 90, SKColors.Red));
        if (fanart) await File.WriteAllBytesAsync(Path.Combine(folder, "fanart.jpg"), TestImages.Jpeg(90, 60, SKColors.Red));
        for (var i = 1; i <= stills; i++)
        {
            Directory.CreateDirectory(Path.Combine(folder, "extrafanart"));
            await File.WriteAllBytesAsync(Path.Combine(folder, "extrafanart", $"fanart{i}.jpg"), TestImages.Jpeg(90, 60, SKColors.Red));
        }
        await factory.AddAsync(new Movie { Code = code, Status = MovieStatus.Got });
    }

    /// <param name="afterReadingAhead">Done once the task has read the rows, before it gets to the first image.</param>
    /// <param name="beforeConfirming">Done before the task reads again the rows of what it found no image for.</param>
    /// <param name="afterConfirming">Done right after that, before the cleanup.</param>
    private async Task<string> RunAsync(Func<Task>? afterReadingAhead = null, Func<Task>? beforeConfirming = null, Func<Task>? afterConfirming = null)
    {
        var folders = TestLocalLibrary.Over(factory, library.Path);
        ILocalImageCacheService images = new LocalImageCacheService(folders, cache, factory, TestServices.JavbuddyMetrics(),
            Substitute.For<IImageCacheMaintenanceService>(), new InFlightImageConversions(), NullLogger<LocalImageCacheService>.Instance, TimeProvider.System);
        images = new Interrupted(images, afterReadingAhead, beforeConfirming, afterConfirming);
        var store = TestServices.ActorImageDataStore(stores);
        var task = TestServices.ImageCacheTask(folders, folders, images, Substitute.For<IActorImageCacheService>(), cache, factory, store,
            actorPhotoService: TestServices.ActorPhotoService(factory, cache, store));
        return (await task.RunAsync(CancellationToken.None, new Progress<TaskProgress>()))!;
    }

    [Theory]
    [MemberData(nameof(TestImages.Unconvertible), MemberType = typeof(TestImages))]
    public async Task AnImageThatCantBeConvertedAnyMore_CountsAsFailed_AndKeepsItsCachedCopy(byte[] image)
    {
        await AddMovieAsync("ABC-001", stills: 1);
        await RunAsync();
        var cached = cache.Files;
        foreach (var file in Directory.EnumerateFiles(library.Path, "*.jpg", SearchOption.AllDirectories)) await File.WriteAllBytesAsync(file, image);

        var summary = await RunAsync();

        Assert.Contains("0 images cached/up to date", summary);
        Assert.Contains("6 failed", summary);
        Assert.Equal(6, cached.Count);
        Assert.Equal(cached.Order(), cache.Files.Order());
    }

    [Theory]
    [InlineData(1)]
    [InlineData(6)]
    public async Task ARunThatFindsEverythingCached_ReadsAFixedNumberOfTimes(int count)
    {
        for (var i = 1; i <= count; i++)
        {
            await AddMovieAsync($"ABC-{i:000}", stills: 3);
            await AddMovieAsync($"DEF-{i:000}", fanart: false);
            await factory.AddAsync(new Movie { Code = $"GHI-{i:000}", Status = MovieStatus.Missing });
        }
        var actor = await factory.AddAsync(new Actor { FirstName = "Someone" });
        var upload = await TestServices.ActorPhotoService(factory, cache, TestServices.ActorImageDataStore(stores))
            .UploadAsync(actor.Id, [.. Enumerable.Range(0, count).Select(_ => TestImages.Png(30, 20))], albumId: null);
        Assert.True(upload.Success, upload.ErrorMessage);
        var images = count * (2 + 3 + 1 + 1) * 2;
        Assert.Contains($", {images} images cached", await RunAsync());
        var files = cache.Files.Order().ToList();
        Assert.Equal(images, files.Count);

        selects.Reset();
        var summary = await RunAsync();

        Assert.Contains($", {images} images cached", summary);
        Assert.Equal(files, cache.Files.Order());
        Assert.Equal(21, selects.Count);
    }

    private sealed class Interrupted(ILocalImageCacheService inner, Func<Task>? beforeFirstImage, Func<Task>? beforeConfirming, Func<Task>? afterConfirming) : ILocalImageCacheService
    {
        private Func<Task>? pending = beforeFirstImage;

        public async Task<(string? ThumbPath, string? FullPath)> GetOrCreateBothAsync(string code, string role, int index, CancellationToken ct = default, IReadOnlyCollection<CachedImage>? known = null)
        {
            if (pending is { } run)
            {
                pending = null;
                await run();
            }
            return await inner.GetOrCreateBothAsync(code, role, index, ct, known);
        }

        public Task<(string? ThumbPath, string? FullPath)> GetOrCreateBothFromSourceAsync(string code, string role, int index, string? srcPath, CancellationToken ct = default, IReadOnlyCollection<CachedImage>? known = null) =>
            inner.GetOrCreateBothFromSourceAsync(code, role, index, srcPath, ct, known);

        public async Task<IReadOnlyList<(string Code, string Role)>> FindCachedWithoutSourceAsync(IReadOnlyCollection<(string Code, string Role)> images, CancellationToken ct = default)
        {
            if (beforeConfirming is not null) await beforeConfirming();
            var found = await inner.FindCachedWithoutSourceAsync(images, ct);
            if (afterConfirming is not null) await afterConfirming();
            return found;
        }

        public Task<string?> GetOrCreateAsync(string code, string role, int index, string variant, CancellationToken ct = default) => inner.GetOrCreateAsync(code, role, index, variant, ct);

        public Task<string?> ResolveSourcePathAsync(string code, string role, int index, CancellationToken ct = default) => inner.ResolveSourcePathAsync(code, role, index, ct);
    }

    private const string Marker = "written by something else meanwhile";

    private string PosterFile => Path.Combine(library.Path, "ABC-001", "poster.jpg");

    private async Task<List<CachedImage>> PosterRowsAsync()
    {
        await using var db = await factory.CreateDbContextAsync();
        return await db.CachedImages.AsNoTracking().Where(c => c.Role == LocalImageCacheService.RolePoster).OrderBy(c => c.Variant).ToListAsync();
    }

    /// <summary>A movie whose images the task cached before, and whose poster has changed since, so that the rows it reads ahead
    /// say to convert the poster.</summary>
    private async Task AddMovieWithAnOutdatedPosterAsync()
    {
        await AddMovieAsync("ABC-001");
        await RunAsync();
        await File.WriteAllBytesAsync(PosterFile, TestImages.Jpeg(120, 180, SKColors.Blue));
        File.SetLastWriteTimeUtc(PosterFile, DateTime.UtcNow.AddHours(1));
    }

    [Fact]
    public async Task APosterSomethingElseConvertedMeanwhile_IsNotOverwritten()
    {
        await AddMovieWithAnOutdatedPosterAsync();
        var source = new FileInfo(PosterFile);

        await RunAsync(async () =>
        {
            await using var db = await factory.CreateDbContextAsync();
            await db.CachedImages.Where(c => c.Role == LocalImageCacheService.RolePoster).ExecuteUpdateAsync(set => set
                .SetProperty(c => c.SourceLength, source.Length)
                .SetProperty(c => c.SourceLastWriteUtc, source.LastWriteTimeUtc));
            foreach (var row in await PosterRowsAsync()) await File.WriteAllTextAsync(cache.GetStoragePath(row.StorageId), Marker);
        });

        Assert.All(await PosterRowsAsync(), row => Assert.Equal(Marker, File.ReadAllText(cache.GetStoragePath(row.StorageId))));
    }

    [Fact]
    public async Task APosterStoredAgainUnderNewIdsMeanwhile_IsConvertedIntoThose_NotIntoTheOldFiles()
    {
        await AddMovieWithAnOutdatedPosterAsync();
        var old = await PosterRowsAsync();
        Guid[] ids = [Guid.NewGuid(), Guid.NewGuid()];

        await RunAsync(async () =>
        {
            foreach (var row in old) await File.WriteAllTextAsync(cache.GetStoragePath(row.StorageId), Marker);
            await using var db = await factory.CreateDbContextAsync();
            foreach (var (i, row) in old.Index()) await db.CachedImages.Where(c => c.Id == row.Id).ExecuteUpdateAsync(set => set.SetProperty(c => c.StorageId, ids[i]));
        });

        Assert.Equal(ids, (await PosterRowsAsync()).Select(row => row.StorageId));
        Assert.All(ids, id => Assert.True(File.Exists(cache.GetStoragePath(id))));
        Assert.All(old, row => Assert.Equal(Marker, File.ReadAllText(cache.GetStoragePath(row.StorageId))));
    }

    [Fact]
    public async Task APosterWhoseRowsWereDeletedMeanwhile_IsConvertedUnderNewIds()
    {
        await AddMovieWithAnOutdatedPosterAsync();
        var old = (await PosterRowsAsync()).Select(row => row.StorageId).ToList();

        await RunAsync(DeletePosterRowsAsync);

        var rows = await PosterRowsAsync();
        Assert.Equal(2, rows.Count);
        // Whoever deleted the rows is about to delete the files under the old ids.
        Assert.Empty(rows.Select(row => row.StorageId).Intersect(old));
        Assert.All(rows, row => Assert.True(File.Exists(cache.GetStoragePath(row.StorageId))));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)] // the rows are gone, the files not yet
    public async Task ACurrentPosterPurgedMeanwhile_IsBackAfterTheNextRunAtTheLatest(bool filesToo)
    {
        await AddMovieAsync("ABC-001");
        await RunAsync();
        var old = await PosterRowsAsync();

        await RunAsync(async () =>
        {
            await DeletePosterRowsAsync();
            if (filesToo) foreach (var row in old) File.Delete(cache.GetStoragePath(row.StorageId));
        });
        if (!filesToo) await RunAsync();

        var rows = await PosterRowsAsync();
        Assert.Equal(2, rows.Count);
        Assert.All(rows, row => Assert.True(File.Exists(cache.GetStoragePath(row.StorageId))));
    }

    private async Task DeletePosterRowsAsync()
    {
        await using var db = await factory.CreateDbContextAsync();
        await db.CachedImages.Where(c => c.Role == LocalImageCacheService.RolePoster).ExecuteDeleteAsync();
    }

    /// <summary>What the task finds no image for loses its cached rows at the end of the run.</summary>
    [Theory]
    [InlineData(true, false)] // the rows it read ahead had expired
    [InlineData(false, false)] // there were none
    [InlineData(true, true)] // only just before they are read again
    [InlineData(false, true)]
    public async Task APosterWithoutASourceCachedMeanwhile_IsNotPruned(bool hadExpiredRows, bool justBeforeConfirming)
    {
        cache.Settings = ImageCacheSettings.Default with { Ttl = TimeSpan.FromDays(30) };
        await AddMovieAsync("ABC-001");
        await RunAsync();
        File.Delete(PosterFile);
        var rows = await PosterRowsAsync();
        await SetUpdatedAsync(DateTime.UtcNow.AddDays(-40));
        if (!hadExpiredRows) await DeletePosterRowsAsync();

        await (justBeforeConfirming ? RunAsync(beforeConfirming: CacheAsync) : RunAsync(CacheAsync));

        var kept = await PosterRowsAsync();
        Assert.Equal(rows.Select(row => row.StorageId), kept.Select(row => row.StorageId));
        Assert.All(kept, row => Assert.True(File.Exists(cache.GetStoragePath(row.StorageId))));

        async Task CacheAsync()
        {
            if (!hadExpiredRows) await factory.AddRangeAsync(rows.Select(row => { row.Id = 0; return row; }));
            // Before the run started, so nothing but the caching pass keeps the rows.
            await SetUpdatedAsync(DateTime.UtcNow.AddDays(-1));
        }

        async Task SetUpdatedAsync(DateTime updatedAt)
        {
            await using var db = await factory.CreateDbContextAsync();
            await db.CachedImages.Where(c => c.Role == LocalImageCacheService.RolePoster).ExecuteUpdateAsync(set => set.SetProperty(c => c.UpdatedAt, updatedAt));
        }
    }

    [Theory]
    [InlineData(true)] // cached before the rows are read again
    [InlineData(false)] // after that, so only its being written during the run keeps it
    public async Task FanartWithoutASourceCachedMeanwhile_IsNotPruned_NorTheDeoVrThumbnailMadeFromIt(bool beforeConfirming)
    {
        await AddMovieAsync("ABC-001", fanart: false);
        var updatedAt = beforeConfirming ? DateTime.UtcNow.AddDays(-1) : DateTime.UtcNow.AddMinutes(1);
        Func<Task> cacheFanart = () => factory.AddRangeAsync(
            Row(LocalImageCacheService.RoleFanart, LocalImageCacheService.VariantThumb, cache.Add([1])),
            Row(DeoVrThumbnailService.CacheRole, DeoVrThumbnailService.CacheVariant, Guid.NewGuid()));

        await (beforeConfirming ? RunAsync(beforeConfirming: cacheFanart) : RunAsync(afterConfirming: cacheFanart));

        await using var db = await factory.CreateDbContextAsync();
        Assert.Equal(2, await db.CachedImages.CountAsync(c => c.Role != LocalImageCacheService.RolePoster));

        CachedImage Row(string role, string variant, Guid storageId) => new() { Code = "ABC-001", Role = role, Variant = variant, StorageId = storageId, UpdatedAt = updatedAt };
    }

    [Fact]
    public async Task APosterWithoutASourceOrAGoodCopy_IsStillPruned()
    {
        await AddMovieAsync("ABC-001");
        await RunAsync();
        File.Delete(PosterFile);
        cache.Settings = ImageCacheSettings.Default with { Ttl = TimeSpan.FromDays(30) };
        await using (var db = await factory.CreateDbContextAsync()) await db.CachedImages.ExecuteUpdateAsync(set => set.SetProperty(c => c.UpdatedAt, DateTime.UtcNow.AddDays(-40)));

        await RunAsync();

        Assert.Empty(await PosterRowsAsync());
    }
}
