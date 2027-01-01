using Javbuddy.Models;
using Javbuddy.Services.Actors;
using Javbuddy.Services.DeoVr;
using Javbuddy.Services.Images;
using Javbuddy.Services.Tasks;
using Javbuddy.Tests.TestSupport;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using NSubstitute;
using SkiaSharp;

namespace Javbuddy.Tests.Services.Tasks;

public class ImageCacheTaskTests
{
    /// <summary>Writes a cache file that predates the run by more than the sweep's margin.</summary>
    private static async Task WriteOldFileAsync(string path, string content)
    {
        await File.WriteAllTextAsync(path, content);
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddDays(-1));
    }

    private static IProgress<TaskProgress> NoopProgress => new Progress<TaskProgress>();

    private static IDeoVrSettingsService DeoVrSettings(bool enabled)
    {
        var settings = Substitute.For<IDeoVrSettingsService>();
        settings.GetEffectiveAsync(Arg.Any<CancellationToken>()).Returns(new DeoVrSettings { Enabled = enabled });
        return settings;
    }

    private static ITestLocalLibrary CreateLocalLibraryClient()
    {
        var client = Substitute.For<ITestLocalLibrary>();
        client.GetRootPathsAsync(Arg.Any<CancellationToken>()).Returns(new List<string>());
        client.ListExtraFanartFileNamesAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(new List<string>());
        client.SetUnreachableFolders();
        client.ResolveMovieFolderPathAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns((string?)null);
        return client;
    }

    // Each default stub is only applied when the caller didn't already supply (and presumably
    // pre-configure) that dependency itself — NSubstitute has "most recently configured wins" for
    // an overlapping matcher, so unconditionally re-stubbing an Arg.Any<> catch-all here would
    // silently clobber a caller's own more specific setup (e.g. ListExtraFanartFileNamesAsync for
    // one particular code) done before calling this helper.
    private static ImageCacheTask CreateTask(
        TestDbContextFactory factory,
        TempImageCache cache,
        ILocalImageCacheService? movieImageCacheService = null,
        IActorImageCacheService? actorImageCacheService = null,
        ITestLocalLibrary? localLibraryClient = null,
        IActorPhotoService? actorPhotoService = null,
        IDeoVrSettingsService? deoVrSettingsService = null,
        IDeoVrThumbnailService? deoVrThumbnailService = null,
        IDeoVrTimelineService? deoVrTimelineService = null,
        IActorImageDataStore? dataStore = null)
    {
        if (movieImageCacheService is null)
        {
            movieImageCacheService = Substitute.For<ILocalImageCacheService>();
            movieImageCacheService.GetOrCreateBothAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<int>(), Arg.Any<CancellationToken>(), Arg.Any<IReadOnlyCollection<CachedImage>?>())
                .Returns(((string?)null, (string?)null));
        }

        if (actorImageCacheService is null)
        {
            actorImageCacheService = Substitute.For<IActorImageCacheService>();
            actorImageCacheService.GetOrCreateBothAsync(Arg.Any<int>(), Arg.Any<CancellationToken>())
                .Returns(((string?)null, (string?)null));
        }

        if (localLibraryClient is null)
        {
            localLibraryClient = CreateLocalLibraryClient();
            localLibraryClient.GetRootPathsAsync(Arg.Any<CancellationToken>())
                .Returns(new List<string>());
            localLibraryClient.ListExtraFanartFileNamesAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
                .Returns(new List<string>());
        }

        if (actorPhotoService is null)
        {
            actorPhotoService = Substitute.For<IActorPhotoService>();
            actorPhotoService.GetOrRepairBothAsync(Arg.Any<int>(), Arg.Any<CancellationToken>())
                .Returns(((string?)null, (string?)null, false));
        }

        return TestServices.ImageCacheTask(localLibraryClient, localLibraryClient, movieImageCacheService, actorImageCacheService, cache, factory, dataStore, actorPhotoService: actorPhotoService,
            deoVrSettingsService: deoVrSettingsService, deoVrThumbnailService: deoVrThumbnailService, deoVrTimelineService: deoVrTimelineService);
    }

    [Fact]
    public async Task RunAsync_CachesEveryTrackedMovieAndActor()
    {
        using var factory = new TestDbContextFactory();
        using var cache = new TempImageCache { CreatesShardFolders = true };
        await factory.AddRangeAsync(new Movie { Code = "ABC-123" }, new Actor { FirstName = "Someone" });

        var movieService = Substitute.For<ILocalImageCacheService>();
        var actorService = Substitute.For<IActorImageCacheService>();
        var task = CreateTask(factory, cache, movieService, actorService);

        var summary = await task.RunAsync(CancellationToken.None, NoopProgress);

        await movieService.Received(1).GetOrCreateBothAsync("ABC-123", LocalImageCacheService.RolePoster, 0, Arg.Any<CancellationToken>(), Arg.Any<IReadOnlyCollection<CachedImage>?>());
        await movieService.Received(1).GetOrCreateBothAsync("ABC-123", LocalImageCacheService.RoleFanart, 0, Arg.Any<CancellationToken>(), Arg.Any<IReadOnlyCollection<CachedImage>?>());
        await actorService.Received(1).GetOrCreateBothAsync(Arg.Any<int>(), Arg.Any<CancellationToken>());
        Assert.Contains("1 movies / 1 actors", summary);
    }

    [Fact]
    public async Task RunAsync_HandsEachImageItsOwnRows_InEveryBatchOfMovies()
    {
        using var factory = new TestDbContextFactory();
        using var cache = new TempImageCache { CreatesShardFolders = true };
        var codes = Enumerable.Range(1, 401).Select(i => $"ABC-{i:000}").ToList();
        // The case of a code doesn't matter to the database.
        await factory.AddRangeAsync(codes.SelectMany<string, object>(code => [new Movie { Code = code }, Thumb(code.ToLowerInvariant(), Guid.NewGuid())]));
        var given = new List<(string Code, string Role, string? RowCode)>();
        var service = Substitute.For<ILocalImageCacheService>();
        service.GetOrCreateBothAsync(default!, default!, default, default, default).ReturnsForAnyArgs(call =>
        {
            given.Add((call.ArgAt<string>(0), call.ArgAt<string>(1), call.ArgAt<IReadOnlyCollection<CachedImage>?>(4)?.SingleOrDefault()?.Code));
            return ("thumb", "full");
        });

        await CreateTask(factory, cache, service).RunAsync(CancellationToken.None, NoopProgress);

        Assert.Equal(
            codes.SelectMany<string, (string, string, string?)>(code => [(code, LocalImageCacheService.RolePoster, code.ToLowerInvariant()), (code, LocalImageCacheService.RoleFanart, null)]).Order(),
            given.Order());
    }

    [Fact]
    public async Task RunAsync_ComputesThePlaceholderBlurHashOfThumbnailsCachedWithoutOne()
    {
        using var factory = new TestDbContextFactory();
        using var cache = new TempImageCache { CreatesShardFolders = true };
        var readable = Guid.NewGuid();
        var missing = Guid.NewGuid();
        var corrupt = Guid.NewGuid();
        var alreadyColored = Guid.NewGuid();
        File.WriteAllBytes(cache.GetStoragePath(readable), ImageConverter.ConvertBytesToBothWebP(TestImages.Png(40, 60, SKColors.Red)).ThumbBytes);
        File.WriteAllBytes(cache.GetStoragePath(corrupt), [1, 2, 3]);
        File.WriteAllBytes(cache.GetStoragePath(alreadyColored), ImageConverter.ConvertBytesToBothWebP(TestImages.Png(40, 60, SKColors.Blue)).ThumbBytes);
        using (var db = factory.CreateDbContext())
        {
            string[] codes = ["ABC-123", "ABC-124", "ABC-125", "ABC-126"];
            db.Movies.AddRange(codes.Select(c => new Movie { Code = c }));
            db.CachedImages.AddRange(
                Thumb("ABC-123", readable),
                Thumb("ABC-124", missing),
                Thumb("ABC-125", corrupt),
                Thumb("ABC-126", alreadyColored, "LEHV6nWB2yk8pyo0adR*.7kCMdnj"));
            db.SaveChanges();
        }

        var service = Substitute.For<ILocalImageCacheService>();
        service.GetOrCreateBothAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<int>(), Arg.Any<CancellationToken>(), Arg.Any<IReadOnlyCollection<CachedImage>?>())
            .Returns(((string?)"thumb", (string?)"full"));
        var task = CreateTask(factory, cache, service);

        var summary = await task.RunAsync(CancellationToken.None, NoopProgress);

        // Only the readable row is filled; a missing or corrupt file is skipped without failing the run,
        // and a row that already has a hash is never overwritten.
        Assert.Contains("1 poster placeholders computed", summary);
        using (var db = factory.CreateDbContext())
        {
            var colors = db.CachedImages.ToDictionary(c => c.Code, c => c.BlurHash);
            // WebP is lossy, so pure red comes back within a channel or two of #ff0000.
            var red = BlurHashes.AverageColor(colors["ABC-123"])!;
            Assert.True(BlurHashes.IsValid(colors["ABC-123"]));
            Assert.InRange(Convert.ToInt32(red[1..3], 16), 250, 255);
            Assert.InRange(Convert.ToInt32(red[3..5], 16), 0, 6);
            Assert.InRange(Convert.ToInt32(red[5..7], 16), 0, 6);
            Assert.Null(colors["ABC-124"]);
            Assert.Null(colors["ABC-125"]);
            Assert.Equal("LEHV6nWB2yk8pyo0adR*.7kCMdnj", colors["ABC-126"]);
        }

        // Nothing left to do on the next run.
        Assert.DoesNotContain("poster placeholders computed", await task.RunAsync(CancellationToken.None, NoopProgress));
    }

    [Fact]
    public async Task RunAsync_ComputesThePlaceholderBlurHashOfPortraitsCachedWithoutOne()
    {
        using var factory = new TestDbContextFactory();
        using var cache = new TempImageCache { CreatesShardFolders = true };
        const string known = "LEHV6nWB2yk8pyo0adR*.7kCMdnj";
        var (readable, missing, hashed) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        File.WriteAllBytes(cache.GetStoragePath(readable), ImageConverter.ConvertBytesToBothWebP(TestImages.Png(40, 40, SKColors.Red)).ThumbBytes);
        var actors = new[] { "Aoi", "Rin", "Mei" }.Select(name => new Actor { FirstName = name }).ToList();
        using (var db = factory.CreateDbContext())
        {
            db.Actors.AddRange(actors);
            db.SaveChanges();
            ActorImage Portrait(int actor, Guid storageId, string? hash = null) =>
                new() { ActorId = actors[actor].Id, Variant = "thumb", SourceMovieCode = "ABC-123", StorageId = storageId, BlurHash = hash };
            db.ActorImages.AddRange(Portrait(0, readable), Portrait(1, missing), Portrait(2, hashed, known));
            db.SaveChanges();
        }
        var task = CreateTask(factory, cache);

        Assert.Contains("1 portrait placeholders computed", await task.RunAsync(CancellationToken.None, NoopProgress));

        using (var db = factory.CreateDbContext())
        {
            var hashes = db.ActorImages.ToDictionary(a => a.ActorId, a => a.BlurHash);
            Assert.True(BlurHashes.IsValid(hashes[actors[0].Id]));
            Assert.Null(hashes[actors[1].Id]);
            Assert.Equal(known, hashes[actors[2].Id]);
        }
        Assert.DoesNotContain("portrait placeholders computed", await task.RunAsync(CancellationToken.None, NoopProgress));
    }

    private static CachedImage Thumb(string code, Guid storageId, string? color = null) => new()
    {
        Code = code,
        Role = LocalImageCacheService.RolePoster,
        Variant = LocalImageCacheService.VariantThumb,
        StorageId = storageId,
        BlurHash = color,
    };

    [Fact]
    public async Task RunAsync_WhileDeoVrIsEnabled_PregeneratesEachMoviesDeoVrThumbnail()
    {
        using var factory = new TestDbContextFactory();
        using var cache = new TempImageCache { CreatesShardFolders = true };
        await factory.AddAsync(new Movie { Code = "ABC-123" });

        var thumbnails = Substitute.For<IDeoVrThumbnailService>();
        thumbnails.PregenerateAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(true);
        var task = CreateTask(factory, cache, deoVrSettingsService: DeoVrSettings(enabled: true), deoVrThumbnailService: thumbnails);

        var summary = await task.RunAsync(CancellationToken.None, NoopProgress);

        await thumbnails.Received(1).PregenerateAsync("ABC-123", Arg.Any<CancellationToken>());
        Assert.Contains("1 images cached/up to date", summary);
    }

    [Fact]
    public async Task RunAsync_WhileDeoVrIsOff_SkipsDeoVrThumbnails()
    {
        using var factory = new TestDbContextFactory();
        using var cache = new TempImageCache { CreatesShardFolders = true };
        await factory.AddAsync(new Movie { Code = "ABC-123" });

        var thumbnails = Substitute.For<IDeoVrThumbnailService>();
        var task = CreateTask(factory, cache, deoVrSettingsService: DeoVrSettings(enabled: false), deoVrThumbnailService: thumbnails);

        await task.RunAsync(CancellationToken.None, NoopProgress);

        await thumbnails.DidNotReceiveWithAnyArgs().PregenerateAsync(default!, default);
    }

    [Fact]
    public async Task RunAsync_DeoVrThumbnailFailure_IsCountedAndTheRunContinues()
    {
        using var factory = new TestDbContextFactory();
        using var cache = new TempImageCache { CreatesShardFolders = true };
        await factory.AddRangeAsync(new Movie { Code = "ABC-123" }, new Movie { Code = "DEF-456" });

        var thumbnails = Substitute.For<IDeoVrThumbnailService>();
        thumbnails.PregenerateAsync("ABC-123", Arg.Any<CancellationToken>()).Returns<bool?>(_ => throw new IOException("disk full"));
        thumbnails.PregenerateAsync("DEF-456", Arg.Any<CancellationToken>()).Returns(true);
        var task = CreateTask(factory, cache, deoVrSettingsService: DeoVrSettings(enabled: true), deoVrThumbnailService: thumbnails);

        var summary = await task.RunAsync(CancellationToken.None, NoopProgress);

        await thumbnails.Received(1).PregenerateAsync("DEF-456", Arg.Any<CancellationToken>());
        Assert.Contains("1 images cached/up to date, 1 failed", summary);
    }

    [Fact]
    public async Task RunAsync_WhileDeoVrIsEnabled_PregeneratesEachMoviesDeoVrTimeline()
    {
        using var factory = new TestDbContextFactory();
        using var cache = new TempImageCache { CreatesShardFolders = true };
        await factory.AddRangeAsync(new Movie { Code = "ABC-123" }, new Movie { Code = "DEF-456" });

        var timelines = Substitute.For<IDeoVrTimelineService>();
        timelines.PregenerateAsync("ABC-123", Arg.Any<CancellationToken>()).Returns(true);
        timelines.PregenerateAsync("DEF-456", Arg.Any<CancellationToken>()).Returns<bool?>(_ => throw new IOException("disk full"));
        var task = CreateTask(factory, cache, deoVrSettingsService: DeoVrSettings(enabled: true), deoVrTimelineService: timelines);

        var summary = await task.RunAsync(CancellationToken.None, NoopProgress);

        await timelines.Received(1).PregenerateAsync("ABC-123", Arg.Any<CancellationToken>());
        await timelines.Received(1).PregenerateAsync("DEF-456", Arg.Any<CancellationToken>());
        Assert.Contains("1 images cached/up to date, 1 failed", summary);
    }

    [Fact]
    public async Task RunAsync_WhileDeoVrIsOff_SkipsDeoVrTimelines_AndKeepsTheirCache()
    {
        using var factory = new TestDbContextFactory();
        using var cache = new TempImageCache { CreatesShardFolders = true };
        var row = new CachedImage { Code = "ABC-123", Role = DeoVrTimeline.CacheRole, Variant = DeoVrTimeline.CacheVariant, StorageId = Guid.NewGuid() };
        await factory.AddRangeAsync(new Movie { Code = "ABC-123" }, row);
        var path = ((ILocalImageCache)cache).GetStoragePath(row);
        await File.WriteAllTextAsync(path, "mosaic bytes");

        var timelines = Substitute.For<IDeoVrTimelineService>();
        var task = CreateTask(factory, cache, deoVrSettingsService: DeoVrSettings(enabled: false), deoVrTimelineService: timelines);

        await task.RunAsync(CancellationToken.None, NoopProgress);

        await timelines.DidNotReceiveWithAnyArgs().PregenerateAsync(default!, default);
        using var verifyDb = factory.CreateDbContext();
        Assert.Single(verifyDb.CachedImages);
        Assert.True(File.Exists(path));
    }

    [Fact]
    public async Task RunAsync_DeoVrTimelineOfAMovieWithoutATrickplaySet_IsPruned()
    {
        using var factory = new TestDbContextFactory();
        using var cache = new TempImageCache { CreatesShardFolders = true };
        var row = new CachedImage
        {
            Code = "ABC-123",
            Role = DeoVrTimeline.CacheRole,
            Variant = DeoVrTimeline.CacheVariant,
            StorageId = Guid.NewGuid(),
            UpdatedAt = DateTime.UtcNow.AddMinutes(-5),
        };
        await factory.AddRangeAsync(new Movie { Code = "ABC-123" }, row);
        var path = ((ILocalImageCache)cache).GetStoragePath(row);
        await File.WriteAllTextAsync(path, "stale mosaic bytes");

        var timelines = Substitute.For<IDeoVrTimelineService>();
        timelines.PregenerateAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns((bool?)null);
        var task = CreateTask(factory, cache, deoVrSettingsService: DeoVrSettings(enabled: true), deoVrTimelineService: timelines);

        await task.RunAsync(CancellationToken.None, NoopProgress);

        using var verifyDb = factory.CreateDbContext();
        Assert.Empty(verifyDb.CachedImages);
        Assert.False(File.Exists(path), "the stale DeoVR timeline should be swept");
    }

    [Fact]
    public async Task RunAsync_DeoVrTimelineCachedDuringTheRun_IsNotPruned()
    {
        using var factory = new TestDbContextFactory();
        using var cache = new TempImageCache { CreatesShardFolders = true };
        await factory.AddAsync(new Movie { Code = "ABC-123" });

        // The movie pass finds no trickplay set, then a DeoVR request caches a mosaic from one saved just after.
        var timelines = Substitute.For<IDeoVrTimelineService>();
        timelines.PregenerateAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(_ =>
        {
            using var db = factory.CreateDbContext();
            db.CachedImages.Add(new CachedImage
            {
                Code = "ABC-123",
                Role = DeoVrTimeline.CacheRole,
                Variant = DeoVrTimeline.CacheVariant,
                StorageId = Guid.NewGuid(),
                UpdatedAt = DateTime.UtcNow.AddSeconds(1),
            });
            db.SaveChanges();
            return (bool?)null;
        });
        var task = CreateTask(factory, cache, deoVrSettingsService: DeoVrSettings(enabled: true), deoVrTimelineService: timelines);

        await task.RunAsync(CancellationToken.None, NoopProgress);

        using var verifyDb = factory.CreateDbContext();
        Assert.Single(verifyDb.CachedImages);
    }

    [Fact]
    public async Task RunAsync_WithTheCacheDisabled_KeepsDeoVrTimelineRows()
    {
        using var factory = new TestDbContextFactory();
        using var cache = new TempImageCache { CreatesShardFolders = true, Settings = ImageCacheSettings.Default with { Mode = ImageCacheMode.Disabled } };
        await factory.AddRangeAsync(
            new Movie { Code = "ABC-123" },
            new CachedImage { Code = "ABC-123", Role = DeoVrTimeline.CacheRole, Variant = DeoVrTimeline.CacheVariant, StorageId = Guid.NewGuid() });

        var timelines = Substitute.For<IDeoVrTimelineService>();
        timelines.PregenerateAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns((bool?)null);
        var task = CreateTask(factory, cache, deoVrSettingsService: DeoVrSettings(enabled: true), deoVrTimelineService: timelines);

        await task.RunAsync(CancellationToken.None, NoopProgress);

        using var verifyDb = factory.CreateDbContext();
        Assert.Single(verifyDb.CachedImages);
    }

    [Fact]
    public async Task RunAsync_CachesEveryActorPhoto()
    {
        using var factory = new TestDbContextFactory();
        using var cache = new TempImageCache { CreatesShardFolders = true };
        int photoId;
        using (var db = factory.CreateDbContext())
        {
            var actor = new Actor { FirstName = "Someone" };
            db.Actors.Add(actor);
            db.SaveChanges();
            var photo = new ActorPhoto { ActorId = actor.Id };
            db.ActorPhotos.Add(photo);
            db.SaveChanges();
            photoId = photo.Id;
        }

        var photoService = Substitute.For<IActorPhotoService>();
        photoService.GetOrRepairBothAsync(photoId, Arg.Any<CancellationToken>(), Arg.Any<ActorPhoto?>())
            .Returns(("/path/thumb.webp", "/path/full.webp", false));
        var task = CreateTask(factory, cache, actorPhotoService: photoService);

        var summary = await task.RunAsync(CancellationToken.None, NoopProgress);

        await photoService.Received(1).GetOrRepairBothAsync(photoId, Arg.Any<CancellationToken>(), Arg.Any<ActorPhoto?>());
        Assert.Contains("1 photos", summary);
        Assert.Contains("2 images cached/up to date", summary);
    }

    [Fact]
    public async Task RunAsync_ConvertsATruncatedPhotoFileAgain_FromItsOriginal()
    {
        using var factory = new TestDbContextFactory();
        using var cache = new TempImageCache();
        var store = TestServices.ActorImageDataStore();
        var photos = TestServices.ActorPhotoService(factory, cache, store);
        var actorId = (await factory.AddAsync(new Actor { FirstName = "Someone" })).Id;
        var photoId = (await photos.UploadAsync(actorId, [TestImages.Png(300, 200, SKColors.Red)], albumId: null)).PhotoIds.Single();
        var full = (await photos.GetOrCreateBothAsync(photoId)).FullPath!;
        var whole = await File.ReadAllBytesAsync(full);
        await File.WriteAllBytesAsync(full, whole[..(whole.Length / 2)]);

        await CreateTask(factory, cache, actorPhotoService: photos, dataStore: store).RunAsync(CancellationToken.None, NoopProgress);

        Assert.Equal(whole, await File.ReadAllBytesAsync(full));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)] // only the thumbnail is left
    [InlineData(true, true)] // both are, the full image cut off
    public async Task RunAsync_PhotoWhoseOriginalCantBeConverted_CountsAsFailed_AndKeepsWhatIsThere(bool thumbCached, bool truncatedFullCached)
    {
        using var factory = new TestDbContextFactory();
        using var cache = new TempImageCache();
        var store = TestServices.ActorImageDataStore();
        var photos = TestServices.ActorPhotoService(factory, cache, store);
        var sourceId = Guid.NewGuid();
        // Stored directly: an upload would refuse it.
        await store.StageAsync(sourceId, new MemoryStream(TestImages.PngHeaderOnly(30_000, 30_000)), ".png");
        await store.CommitAsync(sourceId);
        var photo = await factory.AddAsync(new ActorPhoto
        {
            ActorId = (await factory.AddAsync(new Actor { FirstName = "Someone" })).Id,
            ThumbStorageId = Guid.NewGuid(),
            FullStorageId = Guid.NewGuid(),
            SourceStorageId = sourceId,
            SourceExtension = ".png",
        });
        var thumbPath = cache.GetStoragePath(photo.ThumbStorageId);
        var fullPath = cache.GetStoragePath(photo.FullStorageId);
        Directory.CreateDirectory(Path.GetDirectoryName(thumbPath)!);
        Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
        var webp = ImageConverter.ConvertBytesToBothWebP(TestImages.Png(300, 200, SKColors.Red)).FullBytes;
        if (thumbCached) await File.WriteAllBytesAsync(thumbPath, webp);
        if (truncatedFullCached) await File.WriteAllBytesAsync(fullPath, webp[..(webp.Length / 2)]);

        var summary = await CreateTask(factory, cache, actorPhotoService: photos, dataStore: store).RunAsync(CancellationToken.None, NoopProgress);

        Assert.Contains("0 images cached/up to date", summary);
        Assert.Contains("2 failed", summary);
        Assert.Equal(thumbCached, File.Exists(thumbPath));
        Assert.Equal(truncatedFullCached, File.Exists(fullPath));
        Assert.NotNull(await store.ReadAsync(sourceId, ".png"));
    }

    [Fact]
    public async Task RunAsync_ActorPhotoFailure_SkipsPhotoAndReportsFailure()
    {
        using var factory = new TestDbContextFactory();
        using var cache = new TempImageCache { CreatesShardFolders = true };
        int photoId;
        using (var db = factory.CreateDbContext())
        {
            var actor = new Actor { FirstName = "Someone" };
            db.Actors.Add(actor);
            db.SaveChanges();
            var photo = new ActorPhoto { ActorId = actor.Id };
            db.ActorPhotos.Add(photo);
            db.SaveChanges();
            photoId = photo.Id;
        }

        var photoService = Substitute.For<IActorPhotoService>();
        photoService.GetOrRepairBothAsync(photoId, Arg.Any<CancellationToken>(), Arg.Any<ActorPhoto?>())
            .Returns<(string?, string?, bool)>(_ => throw new IOException("Disk failure"));
        var task = CreateTask(factory, cache, actorPhotoService: photoService);

        var summary = await task.RunAsync(CancellationToken.None, NoopProgress);

        Assert.Contains("1 photos", summary);
        Assert.Contains("2 failed", summary);
    }

    [Fact]
    public async Task RunAsync_ActorImageDecodeFailure_SkipsThatActorAndContinuesWithTheRest()
    {
        using var factory = new TestDbContextFactory();
        using var cache = new TempImageCache { CreatesShardFolders = true };
        var bad = new Actor { FirstName = "Bad" };
        var good = new Actor { FirstName = "Good" };
        await factory.AddRangeAsync(bad, good);
        var badActorId = bad.Id;
        var goodActorId = good.Id;

        var actorService = Substitute.For<IActorImageCacheService>();
        actorService.GetOrCreateBothAsync(badActorId, Arg.Any<CancellationToken>())
            .Returns<(string?, string?)>(_ => throw new InvalidOperationException("Could not decode image: bad.jpg"));
        actorService.GetOrCreateBothAsync(goodActorId, Arg.Any<CancellationToken>())
            .Returns(("thumb-path", "full-path"));

        var task = CreateTask(factory, cache, actorImageCacheService: actorService);

        var summary = await task.RunAsync(CancellationToken.None, NoopProgress);

        await actorService.Received(1).GetOrCreateBothAsync(goodActorId, Arg.Any<CancellationToken>());
        Assert.Contains("2 actors", summary);
        Assert.Contains("failed", summary);
    }

    [Fact]
    public async Task RunAsync_MovieImageDecodeFailure_SkipsThatRoleAndContinuesWithTheRest()
    {
        using var factory = new TestDbContextFactory();
        using var cache = new TempImageCache { CreatesShardFolders = true };
        await factory.AddAsync(new Movie { Code = "ABC-123" });

        var movieService = Substitute.For<ILocalImageCacheService>();
        movieService.GetOrCreateBothAsync("ABC-123", LocalImageCacheService.RolePoster, 0, Arg.Any<CancellationToken>(), Arg.Any<IReadOnlyCollection<CachedImage>?>())
            .Returns<(string?, string?)>(_ => throw new InvalidOperationException("Could not decode image: poster.jpg"));
        movieService.GetOrCreateBothAsync("ABC-123", LocalImageCacheService.RoleFanart, 0, Arg.Any<CancellationToken>(), Arg.Any<IReadOnlyCollection<CachedImage>?>())
            .Returns(("thumb-path", "full-path"));

        var task = CreateTask(factory, cache, movieImageCacheService: movieService);

        var summary = await task.RunAsync(CancellationToken.None, NoopProgress);

        await movieService.Received(1).GetOrCreateBothAsync("ABC-123", LocalImageCacheService.RoleFanart, 0, Arg.Any<CancellationToken>(), Arg.Any<IReadOnlyCollection<CachedImage>?>());
        Assert.Contains("failed", summary);
    }

    [Fact]
    public async Task RunAsync_PrunesCachedImagesForAMovieNoLongerTracked()
    {
        using var factory = new TestDbContextFactory();
        using var cache = new TempImageCache { CreatesShardFolders = true };
        var storageId = Guid.NewGuid();
        await factory.AddAsync(new CachedImage { Code = "GONE-001", Role = "poster", Variant = "thumb", StorageId = storageId });

        var task = CreateTask(factory, cache);
        var summary = await task.RunAsync(CancellationToken.None, NoopProgress);

        using var verifyDb = factory.CreateDbContext();
        Assert.Empty(verifyDb.CachedImages);
        Assert.Contains("pruned 1 orphaned rows", summary);
    }

    [Fact]
    public async Task RunAsync_PrunesActorImagesForAnActorNoLongerTracked()
    {
        using var factory = new TestDbContextFactory();
        using var cache = new TempImageCache { CreatesShardFolders = true };
        await factory.AddAsync(new ActorImage { ActorId = 999, SourceMovieCode = "ABC-123", Variant = "thumb", StorageId = Guid.NewGuid() });

        var task = CreateTask(factory, cache);
        var summary = await task.RunAsync(CancellationToken.None, NoopProgress);

        using var verifyDb = factory.CreateDbContext();
        Assert.Empty(verifyDb.ActorImages);
        Assert.Contains("pruned 1 orphaned rows", summary);
    }

    [Fact]
    public async Task RunAsync_PrunesBothKindsInOnePass_WithACombinedRowCount()
    {
        using var factory = new TestDbContextFactory();
        using var cache = new TempImageCache { CreatesShardFolders = true };
        await factory.AddRangeAsync(
            new CachedImage { Code = "GONE-001", Role = "poster", Variant = "thumb", StorageId = Guid.NewGuid() },
            new ActorImage { ActorId = 999, SourceMovieCode = "ABC-123", Variant = "thumb", StorageId = Guid.NewGuid() });

        var task = CreateTask(factory, cache);
        var summary = await task.RunAsync(CancellationToken.None, NoopProgress);

        using var verifyDb = factory.CreateDbContext();
        Assert.Empty(verifyDb.CachedImages);
        Assert.Empty(verifyDb.ActorImages);
        Assert.Contains("pruned 2 orphaned rows", summary);
    }

    [Fact]
    public async Task RunAsync_SweepsAStrayFileNeitherTableReferences_ButKeepsBothLiveKinds()
    {
        // The core reason these two tasks were combined: a single sweep computed from BOTH tables'
        // live StorageIds at once, instead of two separate sweeps each having to separately query
        // the other task's table to avoid deleting its files.
        using var factory = new TestDbContextFactory();
        using var cache = new TempImageCache { CreatesShardFolders = true };

        var liveMovieImageId = Guid.NewGuid();
        var liveActorImageId = Guid.NewGuid();
        var strayId = Guid.NewGuid();

        await factory.AddRangeAsync(
            new Movie { Code = "ABC-123" },
            new Actor { FirstName = "Someone" },
            new CachedImage { Code = "ABC-123", Role = "poster", Variant = "thumb", StorageId = liveMovieImageId },
            new ActorImage { ActorId = 1, SourceMovieCode = "ABC-123", Variant = "thumb", StorageId = liveActorImageId });

        await File.WriteAllTextAsync(cache.GetStoragePath(liveMovieImageId), "movie image bytes");
        await File.WriteAllTextAsync(cache.GetStoragePath(liveActorImageId), "actor image bytes");
        await WriteOldFileAsync(cache.GetStoragePath(strayId), "orphaned bytes");

        // Its local source still exists (not the sourceless-poster case covered by a dedicated
        // test below), so the poster row must not be pruned as stale.
        var movieImageCacheService = Substitute.For<ILocalImageCacheService>();
        movieImageCacheService.GetOrCreateBothAsync("ABC-123", LocalImageCacheService.RolePoster, 0, Arg.Any<CancellationToken>(), Arg.Any<IReadOnlyCollection<CachedImage>?>())
            .Returns(("thumb-path", "full-path"));
        movieImageCacheService.GetOrCreateBothAsync("ABC-123", LocalImageCacheService.RoleFanart, 0, Arg.Any<CancellationToken>(), Arg.Any<IReadOnlyCollection<CachedImage>?>())
            .Returns(((string?)null, (string?)null));

        var task = CreateTask(factory, cache, movieImageCacheService: movieImageCacheService);
        var summary = await task.RunAsync(CancellationToken.None, NoopProgress);

        Assert.True(File.Exists(cache.GetStoragePath(liveMovieImageId)), "a live movie image must survive the sweep");
        Assert.True(File.Exists(cache.GetStoragePath(liveActorImageId)), "a live actor image must survive the sweep");
        Assert.False(File.Exists(cache.GetStoragePath(strayId)), "a stray file referenced by neither table should be swept");
        Assert.Contains("1 orphaned files", summary);
    }

    [Fact]
    public async Task RunAsync_SweepNeverDeletesFilesOutsideTheCacheLayout()
    {
        // Regression for #265: the sweep used to delete every unreferenced .webp/.webm/.jpg anywhere under the cache root,
        // including durable files (actor photo originals, trickplay sheets) of a folder nested there.
        using var factory = new TestDbContextFactory();
        using var cache = new TempImageCache { CreatesShardFolders = true };
        var strayId = Guid.NewGuid();
        await WriteOldFileAsync(cache.GetStoragePath(strayId), "orphaned bytes");
        var name = Guid.NewGuid().ToString("N");
        string[] durable =
        [
            Path.Combine(cache.RootPath, "objects", "actor-images", name[..2], name + ".jpg"),
            Path.Combine(cache.RootPath, "objects", "trickplay", "ABC-123", "main", "0.webp"),
            Path.Combine(cache.RootPath, name[..2], "portrait.jpg"),
        ];
        foreach (var path in durable)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            await File.WriteAllTextAsync(path, "durable bytes");
        }

        var summary = await CreateTask(factory, cache).RunAsync(CancellationToken.None, NoopProgress);

        Assert.False(File.Exists(cache.GetStoragePath(strayId)), "a stray cache file is still swept");
        Assert.All(durable, path => Assert.True(File.Exists(path), $"{path} is not a cache file and must survive the sweep"));
        Assert.Contains("1 orphaned files", summary);
    }

    [Fact]
    public async Task RunAsync_SweepsAGeneratorTempFileLeftByAnInterruptedRun()
    {
        // ClipMediaGenerator writes <id>.tmp.webm and only moves it into place on success: a cancelled ffmpeg run or a
        // killed process leaves it behind, and nothing but the sweep cleans it up.
        using var factory = new TestDbContextFactory();
        using var cache = new TempImageCache { CreatesShardFolders = true };
        ILocalImageCache imageCache = cache;
        var leftover = ILocalImageCache.TempPath(imageCache.GetStoragePath(Guid.NewGuid(), "preview"));
        Directory.CreateDirectory(Path.GetDirectoryName(leftover)!);
        await WriteOldFileAsync(leftover, "half a video");

        await CreateTask(factory, cache).RunAsync(CancellationToken.None, NoopProgress);

        Assert.False(File.Exists(leftover));
    }

    [Fact]
    public async Task RunAsync_SweepsAnAnimatedWebpPreview_ButKeepsItsWebmVideo()
    {
        // A preview row now expects a .webm under its storage id, so the animated WebP
        // written there before is stale even though its storage id is still referenced.
        using var factory = new TestDbContextFactory();
        using var cache = new TempImageCache { CreatesShardFolders = true };
        ILocalImageCache imageCache = cache;

        var preview = new CachedImage { Code = "ABC-123", Role = "scene", Index = 1, Variant = "preview", StorageId = Guid.NewGuid() };
        using (var db = factory.CreateDbContext())
        {
            var movie = new Movie { Code = "ABC-123" };
            db.Movies.Add(movie);
            db.SaveChanges();
            // The row's Index is its scene's id, so the scene must exist for the row to be kept.
            var scene = new Scene { MovieId = movie.Id, StartSeconds = 0 };
            db.Scenes.Add(scene);
            db.SaveChanges();
            preview.Index = scene.Id;
            db.CachedImages.Add(preview);
            db.SaveChanges();
        }
        var legacyPath = imageCache.GetStoragePath(preview.StorageId);
        var videoPath = imageCache.GetStoragePath(preview);
        await WriteOldFileAsync(legacyPath, "animated webp bytes");
        await File.WriteAllTextAsync(videoPath, "webm bytes");

        var movieImageCacheService = Substitute.For<ILocalImageCacheService>();
        movieImageCacheService.GetOrCreateBothAsync(default!, default!, default, default).ReturnsForAnyArgs(((string?)null, (string?)null));

        var summary = await CreateTask(factory, cache, movieImageCacheService: movieImageCacheService).RunAsync(CancellationToken.None, NoopProgress);

        Assert.Equal(".webm", Path.GetExtension(videoPath));
        Assert.True(File.Exists(videoPath), "the preview video must survive the sweep");
        Assert.False(File.Exists(legacyPath), "the old animated WebP preview should be swept");
        Assert.Contains("1 orphaned files", summary);
    }

    [Fact]
    public async Task RunAsync_PosterWithNoLocalSourceOnAStillTrackedMovie_IsPruned()
    {
        // The movie itself is still tracked, but its poster.jpg was deleted on disk — the stale
        // CachedImages row/file must be pruned even though the code stays live.
        using var factory = new TestDbContextFactory();
        using var cache = new TempImageCache { CreatesShardFolders = true };
        var storageId = Guid.NewGuid();
        await factory.AddRangeAsync(
            new Movie { Code = "ABC-123" },
            new CachedImage { Code = "ABC-123", Role = LocalImageCacheService.RolePoster, Variant = "thumb", StorageId = storageId });
        await File.WriteAllTextAsync(cache.GetStoragePath(storageId), "stale poster bytes");

        var movieImageCacheService = Substitute.For<ILocalImageCacheService>();
        movieImageCacheService.GetOrCreateBothAsync("ABC-123", LocalImageCacheService.RolePoster, 0, Arg.Any<CancellationToken>(), Arg.Any<IReadOnlyCollection<CachedImage>?>())
            .Returns(((string?)null, (string?)null)); // no local source: poster.jpg is gone
        movieImageCacheService.GetOrCreateBothAsync("ABC-123", LocalImageCacheService.RoleFanart, 0, Arg.Any<CancellationToken>(), Arg.Any<IReadOnlyCollection<CachedImage>?>())
            .Returns(((string?)null, (string?)null));

        var task = CreateTask(factory, cache, movieImageCacheService: movieImageCacheService);
        var summary = await task.RunAsync(CancellationToken.None, NoopProgress);

        using var verifyDb = factory.CreateDbContext();
        Assert.Empty(verifyDb.CachedImages);
        Assert.False(File.Exists(cache.GetStoragePath(storageId)), "the stale poster file should be swept");
        Assert.Contains("pruned 1 orphaned rows", summary);
    }

    [Fact]
    public async Task RunAsync_DeoVrThumbnailOfAMovieWhoseFanartIsGone_IsPruned()
    {
        using var factory = new TestDbContextFactory();
        using var cache = new TempImageCache { CreatesShardFolders = true };
        var row = new CachedImage { Code = "ABC-123", Role = DeoVrThumbnailService.CacheRole, Variant = DeoVrThumbnailService.CacheVariant, StorageId = Guid.NewGuid() };
        await factory.AddRangeAsync(new Movie { Code = "ABC-123" }, row);
        var path = ((ILocalImageCache)cache).GetStoragePath(row);
        await File.WriteAllTextAsync(path, "stale thumbnail bytes");

        // The default movie image service finds no local poster or fanart.
        var task = CreateTask(factory, cache);
        await task.RunAsync(CancellationToken.None, NoopProgress);

        using var verifyDb = factory.CreateDbContext();
        Assert.Empty(verifyDb.CachedImages);
        Assert.False(File.Exists(path), "the stale DeoVR thumbnail should be swept");
    }

    [Fact]
    public async Task RunAsync_ExtrafanartBeyondCurrentLiveCount_IsPruned()
    {
        using var factory = new TestDbContextFactory();
        using var cache = new TempImageCache { CreatesShardFolders = true };
        await factory.AddRangeAsync(
            new Movie { Code = "ABC-123" },
            new CachedImage { Code = "ABC-123", Role = LocalImageCacheService.RoleExtraFanart, Index = 0, Variant = "thumb", StorageId = Guid.NewGuid() },
            new CachedImage { Code = "ABC-123", Role = LocalImageCacheService.RoleExtraFanart, Index = 1, Variant = "thumb", StorageId = Guid.NewGuid() });

        var localLibraryClient = CreateLocalLibraryClient();
        // Only one extrafanart file exists live now (index 0) — index 1's row is stale.
        localLibraryClient.ListExtraFanartFileNamesAsync("ABC-123", Arg.Any<CancellationToken>())
            .Returns(new List<string> { "fanart1.jpg" });

        var task = CreateTask(factory, cache, localLibraryClient: localLibraryClient);
        await task.RunAsync(CancellationToken.None, NoopProgress);

        using var verifyDb = factory.CreateDbContext();
        var remaining = Assert.Single(verifyDb.CachedImages);
        Assert.Equal(0, remaining.Index);
    }

    [Fact]
    public async Task RunAsync_SceneHighlightAndApexRowsOfDeletedItems_ArePruned_AndLiveOnesKept()
    {
        using var factory = new TestDbContextFactory();
        using var cache = new TempImageCache { CreatesShardFolders = true };
        int liveScene, liveHighlight, liveApex;
        using (var db = factory.CreateDbContext())
        {
            var movie = new Movie { Code = "ABC-123" };
            db.Movies.Add(movie);
            db.SaveChanges();
            var scene = new Scene { MovieId = movie.Id, StartSeconds = 0 };
            var highlight = new MovieHighlight { MovieId = movie.Id, StartSeconds = 0, EndSeconds = 5 };
            var apex = new MovieApex { MovieId = movie.Id, Seconds = 3 };
            db.AddRange(scene, highlight, apex);
            db.SaveChanges();
            (liveScene, liveHighlight, liveApex) = (scene.Id, highlight.Id, apex.Id);

            foreach (var (role, id) in new[] { ("scene", liveScene), ("highlight", liveHighlight), ("apex", liveApex) })
            {
                db.CachedImages.Add(new CachedImage { Code = "ABC-123", Role = role, Index = id, Variant = "thumb", StorageId = Guid.NewGuid() });
                db.CachedImages.Add(new CachedImage { Code = "ABC-123", Role = role, Index = id + 1000, Variant = "thumb", StorageId = Guid.NewGuid() });
            }
            db.SaveChanges();
        }

        await CreateTask(factory, cache).RunAsync(CancellationToken.None, NoopProgress);

        using var verifyDb = factory.CreateDbContext();
        var kept = verifyDb.CachedImages.ToList();
        Assert.Equal(3, kept.Count);
        Assert.All(kept, c => Assert.True(c.Index < 1000));
    }

    [Fact]
    public async Task RunAsync_ExtrafanartFolderIsListedOncePerMovie_NotOncePerImage()
    {
        using var factory = new TestDbContextFactory();
        using var cache = new TempImageCache { CreatesShardFolders = true };
        await factory.AddAsync(new Movie { Code = "ABC-123" });

        var localLibraryClient = CreateLocalLibraryClient();
        localLibraryClient.ListExtraFanartFileNamesAsync("ABC-123", Arg.Any<CancellationToken>())
            .Returns(new List<string> { "a.jpg", "b.jpg", "c.jpg" });
        localLibraryClient.ResolveMovieFolderPathAsync("ABC-123", Arg.Any<CancellationToken>()).Returns("/lib/ABC-123");
        var movieService = Substitute.For<ILocalImageCacheService>();
        movieService.GetOrCreateBothAsync(default!, default!, default, default).ReturnsForAnyArgs(((string?)null, (string?)null));
        movieService.GetOrCreateBothFromSourceAsync(default!, default!, default, default, default).ReturnsForAnyArgs(("/t", "/f"));

        await CreateTask(factory, cache, movieImageCacheService: movieService, localLibraryClient: localLibraryClient)
            .RunAsync(CancellationToken.None, NoopProgress);

        await localLibraryClient.Received(1).ListExtraFanartFileNamesAsync("ABC-123", Arg.Any<CancellationToken>());
        await movieService.Received(1).GetOrCreateBothFromSourceAsync("ABC-123", LocalImageCacheService.RoleExtraFanart, 2,
            Path.Combine("/lib/ABC-123", "extrafanart", "c.jpg"), Arg.Any<CancellationToken>(), Arg.Any<IReadOnlyCollection<CachedImage>?>());
    }

    [Fact]
    public async Task RunAsync_PrunesMoreOrphanedRowsThanOneDeleteBatch()
    {
        using var factory = new TestDbContextFactory();
        using var cache = new TempImageCache { CreatesShardFolders = true };
        using (var db = factory.CreateDbContext())
        {
            db.Movies.Add(new Movie { Code = "KEEP-001" });
            db.CachedImages.Add(new CachedImage { Code = "KEEP-001", Role = LocalImageCacheService.RolePoster, Variant = "thumb", StorageId = Guid.NewGuid(), SourceUrl = "custom" });
            for (var i = 0; i < 1200; i++)
            {
                db.CachedImages.Add(new CachedImage { Code = "GONE-001", Role = LocalImageCacheService.RoleExtraFanart, Index = i, Variant = "thumb", StorageId = Guid.NewGuid() });
            }
            db.SaveChanges();
        }

        var summary = await CreateTask(factory, cache).RunAsync(CancellationToken.None, NoopProgress);

        using var verifyDb = factory.CreateDbContext();
        Assert.Equal("KEEP-001", Assert.Single(verifyDb.CachedImages).Code);
        Assert.Contains("pruned 1200 orphaned rows", summary);
    }

    [Fact]
    public async Task RunAsync_MissingMovieWithCustomOrRemoteSourceUrl_IsNotPrunedAsSourceless()
    {
        // A Missing movie with a remote or custom cropped poster has SourceUrl set.
        // It has no local source file, but must NEVER be pruned as sourceless by ImageCacheTask.
        using var factory = new TestDbContextFactory();
        using var cache = new TempImageCache { CreatesShardFolders = true };
        var storageId = Guid.NewGuid();
        await factory.AddRangeAsync(
            new Movie { Code = "MISSING-001", Status = MovieStatus.Missing },
            new CachedImage
            {
                Code = "MISSING-001",
                Role = LocalImageCacheService.RolePoster,
                Variant = "thumb",
                StorageId = storageId,
                SourceUrl = "custom",
            });
        await File.WriteAllTextAsync(cache.GetStoragePath(storageId), "custom cropped poster bytes");

        var movieImageCacheService = Substitute.For<ILocalImageCacheService>();
        movieImageCacheService.GetOrCreateBothAsync("MISSING-001", LocalImageCacheService.RolePoster, 0, Arg.Any<CancellationToken>(), Arg.Any<IReadOnlyCollection<CachedImage>?>())
            .Returns(((string?)null, (string?)null)); // no local source: Missing movie

        var task = CreateTask(factory, cache, movieImageCacheService: movieImageCacheService);
        var summary = await task.RunAsync(CancellationToken.None, NoopProgress);

        using var verifyDb = factory.CreateDbContext();
        var kept = Assert.Single(verifyDb.CachedImages);
        Assert.Equal("MISSING-001", kept.Code);
        Assert.True(File.Exists(cache.GetStoragePath(storageId)), "custom cropped poster file must be preserved");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]  // an unmounted drive's empty mount folder is still there
    public async Task RunAsync_WhenAllConfiguredRootsAreOffline_SkipsSourcelessPruning(bool mountFolderExists)
    {
        // When configured media library roots are unmounted/offline, sourceless images must not be wiped.
        using var factory = new TestDbContextFactory();
        using var cache = new TempImageCache { CreatesShardFolders = true };
        var storageId = Guid.NewGuid();
        await factory.AddRangeAsync(
            new Movie { Code = "ABC-123" },
            new CachedImage
            {
                Code = "ABC-123",
                Role = LocalImageCacheService.RolePoster,
                Variant = "thumb",
                StorageId = storageId,
            });
        await File.WriteAllTextAsync(cache.GetStoragePath(storageId), "live poster bytes");

        var localLibraryClient = CreateLocalLibraryClient();
        localLibraryClient.GetRootPathsAsync(Arg.Any<CancellationToken>())
            .Returns(new List<string> { mountFolderExists ? Path.GetTempPath() : "/nonexistent/unmounted/share/path" });
        localLibraryClient.AnyRootReachableAsync(Arg.Any<CancellationToken>()).Returns(false);

        var movieImageCacheService = Substitute.For<ILocalImageCacheService>();
        movieImageCacheService.GetOrCreateBothAsync("ABC-123", LocalImageCacheService.RolePoster, 0, Arg.Any<CancellationToken>(), Arg.Any<IReadOnlyCollection<CachedImage>?>())
            .Returns(((string?)null, (string?)null)); // offline share -> returns null

        var task = CreateTask(factory, cache, movieImageCacheService: movieImageCacheService, localLibraryClient: localLibraryClient);
        await task.RunAsync(CancellationToken.None, NoopProgress);

        using var verifyDb = factory.CreateDbContext();
        var kept = Assert.Single(verifyDb.CachedImages);
        Assert.Equal("ABC-123", kept.Code);
        Assert.True(File.Exists(cache.GetStoragePath(storageId)), "cached poster must be preserved when roots are offline");
    }

    // MOVIES-1: a drive mounted at /media/vr is away, the rest of the root isn't.
    [Fact]
    public async Task RunAsync_DriveInAGroupFolderIsOffline_KeepsOnlyItsMoviesImages()
    {
        using var factory = new TestDbContextFactory();
        using var cache = new TempImageCache { CreatesShardFolders = true };
        var kept = new HashSet<Guid>();
        using (var db = factory.CreateDbContext())
        {
            foreach (var (code, status, group) in new[]
            {
                ("ABC-001", MovieStatus.Got, "vr/Studio"),
                ("ABC-002", MovieStatus.Got, "flat"),
                ("ABC-003", MovieStatus.Missing, "vr/Studio"),
            })
            {
                db.Movies.Add(new Movie { Code = code, Status = status, LocalRootPath = "/media", LocalGroupFolder = group });
                foreach (var role in new[] { LocalImageCacheService.RolePoster, LocalImageCacheService.RoleFanart, LocalImageCacheService.RoleExtraFanart })
                {
                    var image = new CachedImage { Code = code, Role = role, Variant = "thumb", StorageId = Guid.NewGuid() };
                    db.CachedImages.Add(image);
                    if (code == "ABC-001") kept.Add(image.StorageId);
                }
            }
            db.SaveChanges();
        }
        var library = CreateLocalLibraryClient();
        library.GetRootPathsAsync(Arg.Any<CancellationToken>()).Returns(["/media"]);
        library.AnyRootReachableAsync(Arg.Any<CancellationToken>()).Returns(true);
        library.SetUnreachableFolders("/media/vr");
        var images = Substitute.For<ILocalImageCacheService>();
        images.GetOrCreateBothAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<int>(), Arg.Any<CancellationToken>(), Arg.Any<IReadOnlyCollection<CachedImage>?>()).Returns(((string?)null, (string?)null));

        await CreateTask(factory, cache, movieImageCacheService: images, localLibraryClient: library).RunAsync(CancellationToken.None, NoopProgress);

        using var verifyDb = factory.CreateDbContext();
        Assert.Equal(kept, verifyDb.CachedImages.Select(c => c.StorageId).ToHashSet());
    }

    /// <summary>Not being able to look for a movie's images doesn't mean it has none.</summary>
    [Fact]
    public async Task RunAsync_MovieFolderCannotBeRead_KeepsItsImages_AndSaysSo()
    {
        if (!RestrictedFolder.Applies) return;
        using var factory = new TestDbContextFactory();
        using var cache = new TempImageCache { CreatesShardFolders = true };
        using var library = new TempDirectory();
        var unreadable = library.AddMovieFolder("ABC-001");
        library.AddMovieFolder("ABC-002");
        var noScreenshots = library.AddMovieFolder("ABC-003/extrafanart");
        var studio = library.AddMovieFolder("Studio");
        // Moved there since the last rescan.
        library.AddMovieFolder("Studio/ABC-004");
        using (var db = factory.CreateDbContext())
        {
            foreach (var code in new[] { "ABC-001", "ABC-002", "ABC-003", "ABC-004" })
            {
                db.Movies.Add(new Movie { Code = code, Status = MovieStatus.Got, LocalRootPath = library.Path, LocalGroupFolder = "" });
                foreach (var role in new[] { LocalImageCacheService.RolePoster, LocalImageCacheService.RoleFanart, LocalImageCacheService.RoleExtraFanart })
                {
                    db.CachedImages.Add(new CachedImage { Code = code, Role = role, Variant = "thumb", StorageId = Guid.NewGuid() });
                }
            }
            db.SaveChanges();
        }
        var images = Substitute.For<ILocalImageCacheService>();
        images.GetOrCreateBothAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<int>(), Arg.Any<CancellationToken>(), Arg.Any<IReadOnlyCollection<CachedImage>?>()).Returns(((string?)null, (string?)null));
        var actorImages = Substitute.For<IActorImageCacheService>();
        var logger = new ListLogger<ImageCacheTask>();
        var client = TestLocalLibrary.Over(factory, library.Path);

        using (new RestrictedFolder(unreadable, UnixFileMode.None))
        using (new RestrictedFolder(noScreenshots, UnixFileMode.None))
        using (new RestrictedFolder(studio, UnixFileMode.None))
        {
            await TestServices.ImageCacheTask(client, client, images, actorImages, cache, factory, logger: logger).RunAsync(CancellationToken.None, NoopProgress);
        }

        using var verifyDb = factory.CreateDbContext();
        Assert.Equal(["ABC-001", "ABC-003", "ABC-004"], verifyDb.CachedImages.Select(c => c.Code).Distinct().OrderBy(c => c).ToList());
        Assert.Equal(9, verifyDb.CachedImages.Count());
        var warnings = logger.Entries.Where(e => e.Level == LogLevel.Warning).Select(e => e.Message).ToList();
        Assert.Equal(3, warnings.Count);
        Assert.All([unreadable, noScreenshots, studio], folder => Assert.Single(warnings, w => w.StartsWith($"Library folder {folder} couldn't be read", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task RunAsync_NeverSweepsFilesWrittenDuringTheRun()
    {
        // Regression for #300: an image converted, or a preview still being encoded, while the cleanup runs isn't among the rows
        // it read, and used to be deleted as unreferenced.
        using var factory = new TestDbContextFactory();
        using var cache = new TempImageCache { CreatesShardFolders = true };
        ILocalImageCache imageCache = cache;
        await factory.AddAsync(new Movie { Code = "ABC-123" });
        var converted = cache.GetStoragePath(Guid.NewGuid());
        var encoding = ILocalImageCache.TempPath(imageCache.GetStoragePath(Guid.NewGuid(), "preview"));
        Directory.CreateDirectory(Path.GetDirectoryName(encoding)!);
        var images = Substitute.For<ILocalImageCacheService>();
        images.GetOrCreateBothAsync(default!, default!, default, default).ReturnsForAnyArgs(_ =>
        {
            File.WriteAllText(converted, "just converted");
            File.WriteAllText(encoding, "half a video");
            return ((string?)null, (string?)null);
        });

        await CreateTask(factory, cache, movieImageCacheService: images).RunAsync(CancellationToken.None, NoopProgress);

        Assert.True(File.Exists(converted));
        Assert.True(File.Exists(encoding));
    }

    [Fact]
    public async Task RunAsync_KeepsTheImagesOfAnActorAndAMovieAddedDuringTheRun()
    {
        using var factory = new TestDbContextFactory();
        using var cache = new TempImageCache { CreatesShardFolders = true };
        await factory.AddRangeAsync(new Movie { Code = "ABC-123" }, new Actor { FirstName = "First" });
        var actorImages = Substitute.For<IActorImageCacheService>();
        actorImages.GetOrCreateBothAsync(default, default).ReturnsForAnyArgs(_ =>
        {
            // Both lists of what's tracked have been read by now.
            using var db = factory.CreateDbContext();
            var actor = new Actor { FirstName = "Second" };
            db.Actors.Add(actor);
            db.Movies.Add(new Movie { Code = "NEW-001" });
            db.SaveChanges();
            db.CachedImages.Add(new CachedImage { Code = "NEW-001", Role = "poster", Variant = "thumb", StorageId = Guid.NewGuid() });
            db.ActorImages.Add(new ActorImage { ActorId = actor.Id, SourceMovieCode = "NEW-001", Variant = "thumb", StorageId = Guid.NewGuid() });
            db.ActorPhotos.Add(new ActorPhoto { ActorId = actor.Id, ThumbStorageId = Guid.NewGuid(), FullStorageId = Guid.NewGuid() });
            db.SaveChanges();
            return ((string?)null, (string?)null);
        });

        await CreateTask(factory, cache, actorImageCacheService: actorImages).RunAsync(CancellationToken.None, NoopProgress);

        using var verifyDb = factory.CreateDbContext();
        Assert.Single(verifyDb.CachedImages);
        Assert.Single(verifyDb.ActorImages);
        Assert.Single(verifyDb.ActorPhotos);
    }

    [Fact]
    public async Task RunAsync_CleanupReadsEveryBatchOfRows()
    {
        // More rows than one cleanup batch, alternating live and orphaned: each is judged, and only the live ones' files stay.
        using var factory = new TestDbContextFactory();
        using var cache = new TempImageCache { CreatesShardFolders = true };
        var rows = Enumerable.Range(0, 2300)
            .Select(i => new CachedImage { Code = i % 2 == 0 ? "ABC-123" : "GONE-001", Role = "poster", Index = i, Variant = "full", StorageId = Guid.NewGuid() })
            .ToList();
        using (var db = factory.CreateDbContext())
        {
            db.Movies.Add(new Movie { Code = "ABC-123" });
            db.CachedImages.AddRange(rows);
            db.SaveChanges();
        }
        foreach (var row in rows) await WriteOldFileAsync(cache.GetStoragePath(row.StorageId), "x");
        var images = Substitute.For<ILocalImageCacheService>();
        images.GetOrCreateBothAsync(default!, default!, default, default).ReturnsForAnyArgs(("thumb", "full"));

        var summary = await CreateTask(factory, cache, movieImageCacheService: images).RunAsync(CancellationToken.None, NoopProgress);

        Assert.Contains("pruned 1150 orphaned rows / 1150 orphaned files", summary);
        using var verifyDb = factory.CreateDbContext();
        Assert.Equal(1150, verifyDb.CachedImages.Count(c => c.Code == "ABC-123"));
        Assert.All(rows, row => Assert.Equal(row.Code == "ABC-123", File.Exists(cache.GetStoragePath(row.StorageId))));
    }

    [Fact]
    public async Task RunAsync_ActorImageMergedIntoAnotherActorDuringCleanup_KeepsItAndItsOriginal()
    {
        var merge = new BeforeDeleteInterceptor("ActorImages");
        using var factory = new TestDbContextFactory(merge);
        using var cache = new TempImageCache { CreatesShardFolders = true };
        var target = new Actor { FirstName = "Target" };
        var moved = new ActorImage { ActorId = 9999, SourceMovieCode = "custom", Variant = "thumb", StorageId = Guid.NewGuid(), SourceStorageId = Guid.NewGuid(), SourceExtension = ".jpg" };
        var orphan = new ActorImage { ActorId = 9998, SourceMovieCode = "custom", Variant = "thumb", StorageId = Guid.NewGuid(), SourceStorageId = Guid.NewGuid(), SourceExtension = ".jpg" };
        await factory.AddRangeAsync(target, moved, orphan);
        foreach (var image in new[] { moved, orphan }) await WriteOldFileAsync(cache.GetStoragePath(image.StorageId), "portrait");
        merge.Action = () =>
        {
            using var db = factory.CreateDbContext();
            db.ActorImages.Where(a => a.Id == moved.Id).ExecuteUpdate(set => set.SetProperty(a => a.ActorId, target.Id));
        };
        var dataStore = Substitute.For<IActorImageDataStore>();

        await CreateTask(factory, cache, dataStore: dataStore).RunAsync(CancellationToken.None, NoopProgress);

        Assert.Null(merge.Action);
        using var verifyDb = factory.CreateDbContext();
        Assert.Equal(moved.Id, Assert.Single(verifyDb.ActorImages).Id);
        Assert.True(File.Exists(cache.GetStoragePath(moved.StorageId)));
        Assert.False(File.Exists(cache.GetStoragePath(orphan.StorageId)));
        await dataStore.DidNotReceive().DeleteAsync(moved.SourceStorageId!.Value, Arg.Any<string?>(), Arg.Any<CancellationToken>());
        await dataStore.Received(1).DeleteAsync(orphan.SourceStorageId!.Value, ".jpg", Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task RunAsync_ImageReconvertedDuringCleanup_KeepsItsRowAndFile()
    {
        var reconvert = new BeforeDeleteInterceptor("CachedImages");
        using var factory = new TestDbContextFactory(reconvert);
        using var cache = new TempImageCache { CreatesShardFolders = true };
        var image = new CachedImage { Code = "GONE-001", Role = "poster", Variant = "thumb", StorageId = Guid.NewGuid(), UpdatedAt = DateTime.UtcNow.AddDays(-1) };
        await factory.AddAsync(image);
        var path = cache.GetStoragePath(image.StorageId);
        await WriteOldFileAsync(path, "old");
        reconvert.Action = () =>
        {
            File.WriteAllText(path, "new");
            using var db = factory.CreateDbContext();
            db.CachedImages.ExecuteUpdate(set => set.SetProperty(c => c.UpdatedAt, DateTime.UtcNow));
        };

        await CreateTask(factory, cache).RunAsync(CancellationToken.None, NoopProgress);

        Assert.Null(reconvert.Action);
        using var verifyDb = factory.CreateDbContext();
        Assert.Single(verifyDb.CachedImages);
        Assert.Equal("new", await File.ReadAllTextAsync(path));
    }

    [Fact]
    public async Task RunAsync_CancelledDuringTheFileSweep_EndsAsCancelled_NotAsFinished()
    {
        using var factory = new TestDbContextFactory();
        using var cache = new TempImageCache { CreatesShardFolders = true };
        using var cts = new CancellationTokenSource();
        var stray = cache.GetStoragePath(Guid.NewGuid());
        await WriteOldFileAsync(stray, "stray");
        // Cancelled when the sweep reads the cache folder, after the last database query.
        var cancelling = new CancellingCache(cache, cts);
        var library = CreateLocalLibraryClient();
        var movies = Substitute.For<ILocalImageCacheService>();
        var actors = Substitute.For<IActorImageCacheService>();
        var task = TestServices.ImageCacheTask(library, library, movies, actors, cancelling, factory);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => task.RunAsync(cts.Token, NoopProgress));

        Assert.True(File.Exists(stray));
    }

    private sealed class CancellingCache(ILocalImageCache inner, CancellationTokenSource cts) : ILocalImageCache
    {
        public string RootPath
        {
            get
            {
                cts.Cancel();
                return inner.RootPath;
            }
        }

        public int QualityFull => inner.QualityFull;

        public int QualityThumb => inner.QualityThumb;

        public ImageCacheSettings Settings => inner.Settings;

        public string GetStoragePath(Guid storageId) => inner.GetStoragePath(storageId);
    }
}
