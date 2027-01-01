using System.Net;
using Javbuddy.Models;
using Javbuddy.Services.Images;
using Javbuddy.Services.Infrastructure;
using Javbuddy.Tests.TestSupport;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;
using NSubstitute;

namespace Javbuddy.Tests.Services.Images;

public class ActorImageCacheServiceTests
{
    [Fact]
    public async Task GetOrCreateBothAsync_ActorNotFound_ReturnsNull()
    {
        using var factory = new TestDbContextFactory();
        var client = Substitute.For<ITestLocalLibrary>();
        var cache = Substitute.For<ILocalImageCache>();
        var maintenance = Substitute.For<IImageCacheMaintenanceService>();

        var service = TestServices.ActorImageCacheService(client, cache, factory, maintenance);
        var (thumb, full) = await service.GetOrCreateBothAsync(999);

        Assert.Null(thumb);
        Assert.Null(full);
        await client.DidNotReceiveWithAnyArgs().ResolveActorImagePathAsync(default!, Arg.Any<IReadOnlyList<string>>(), default);
    }

    [Fact]
    public async Task GetOrCreateBothAsync_NoLinkedMovies_ReturnsNull()
    {
        using var factory = new TestDbContextFactory();
        await factory.AddAsync(new Actor { FirstName = "Tsubomi" });

        var client = Substitute.For<ITestLocalLibrary>();
        var cache = Substitute.For<ILocalImageCache>();
        var maintenance = Substitute.For<IImageCacheMaintenanceService>();

        var service = TestServices.ActorImageCacheService(client, cache, factory, maintenance);
        var (thumb, full) = await service.GetOrCreateBothAsync(1);

        Assert.Null(thumb);
        Assert.Null(full);
        await client.DidNotReceiveWithAnyArgs().ResolveActorImagePathAsync(default!, Arg.Any<IReadOnlyList<string>>(), default);
    }

    [Fact]
    public async Task GetOrCreateBothAsync_AnUnidentifiedPerformerWithoutAnUploadedPortrait_IsNeverLookedUpByName()
    {
        using var factory = new TestDbContextFactory();
        await using (var db = await factory.CreateDbContextAsync())
        {
            var movie = new Movie { Code = "ABC-123" };
            db.Movies.Add(movie);
            await db.SaveChangesAsync();
            var placeholder = new Actor { FirstName = "Redhead", LastName = "ABC-123", PlaceholderMovieId = movie.Id };
            db.MovieActors.Add(new MovieActor { MovieId = movie.Id, Actor = placeholder });
            await db.SaveChangesAsync();
        }
        var client = Substitute.For<ITestLocalLibrary>();
        var service = TestServices.ActorImageCacheService(client, Substitute.For<ILocalImageCache>(), factory, Substitute.For<IImageCacheMaintenanceService>());

        var (thumb, full) = await service.GetOrCreateBothAsync(1);

        Assert.Null(thumb);
        Assert.Null(full);
        await client.DidNotReceiveWithAnyArgs().ResolveActorImagePathAsync(default!, Arg.Any<IReadOnlyList<string>>(), default);
    }

    [Fact]
    public async Task GetOrCreateBothAsync_ConcurrentMissesForOneActor_ShareOneResolution()
    {
        using var factory = new TestDbContextFactory();
        await using (var db = await factory.CreateDbContextAsync())
        {
            var actor = new Actor { FirstName = "Yui", LastName = "Hatano" };
            var movie = new Movie { Code = "FGAN-188", Title = "Test Movie" };
            db.Actors.Add(actor);
            db.Movies.Add(movie);
            await db.SaveChangesAsync();
            db.MovieActors.Add(new MovieActor { ActorId = actor.Id, MovieId = movie.Id });
            await db.SaveChangesAsync();
        }

        var client = Substitute.For<ITestLocalLibrary>();
        var release = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var resolveCalls = 0;
        client.ResolveActorImagePathAsync("FGAN-188", Arg.Any<IReadOnlyList<string>>(), Arg.Any<CancellationToken>())
            .Returns(_ =>
            {
                Interlocked.Increment(ref resolveCalls);
                return release.Task;
            });

        var service = TestServices.ActorImageCacheService(client, Substitute.For<ILocalImageCache>(), factory, Substitute.For<IImageCacheMaintenanceService>());
        var first = service.GetOrCreateBothAsync(1);
        var second = service.GetOrCreateBothAsync(1);
        await Poll.UntilAsync(() => Volatile.Read(ref resolveCalls) > 0);
        await Task.Delay(100);
        release.SetResult(null);
        await Task.WhenAll(first, second);

        Assert.Equal(1, resolveCalls);
    }

    [Fact]
    public async Task GetOrCreateBothAsync_GeneratesSwappedCandidateWhenLastNameEmpty()
    {
        using var factory = new TestDbContextFactory();
        await using (var db = await factory.CreateDbContextAsync())
        {
            var actor = new Actor { FirstName = "Momose Askura", LastName = null };
            var movie = new Movie { Code = "FGAN-188", Title = "Test Movie" };
            db.Actors.Add(actor);
            db.Movies.Add(movie);
            await db.SaveChangesAsync();

            db.MovieActors.Add(new MovieActor { ActorId = actor.Id, MovieId = movie.Id });
            await db.SaveChangesAsync();
        }

        var client = Substitute.For<ITestLocalLibrary>();
        var cache = Substitute.For<ILocalImageCache>();
        var maintenance = Substitute.For<IImageCacheMaintenanceService>();

        IReadOnlyList<string>? capturedCandidates = null;
        client.ResolveActorImagePathAsync("FGAN-188", Arg.Do<IReadOnlyList<string>>(c => capturedCandidates = c), Arg.Any<CancellationToken>())
            .Returns((string?)null);

        var service = TestServices.ActorImageCacheService(client, cache, factory, maintenance);
        await service.GetOrCreateBothAsync(1);

        Assert.NotNull(capturedCandidates);
        Assert.Contains("Momose Askura", capturedCandidates);
        Assert.Contains("Askura Momose", capturedCandidates);
    }

    [Fact]
    public async Task GetOrCreateBothAsync_GeneratesCompactJapaneseCandidates()
    {
        using var factory = new TestDbContextFactory();
        await using (var db = await factory.CreateDbContextAsync())
        {
            var actor = new Actor
            {
                FirstName = "Noa",
                LastName = "Araki",
                JapaneseNameKanji = "新木 希空",
                JapaneseNameKana = "あらき のあ"
            };
            var movie = new Movie { Code = "SIVR-505", Title = "Test VR" };
            db.Actors.Add(actor);
            db.Movies.Add(movie);
            await db.SaveChangesAsync();

            db.MovieActors.Add(new MovieActor { ActorId = actor.Id, MovieId = movie.Id });
            await db.SaveChangesAsync();
        }

        var client = Substitute.For<ITestLocalLibrary>();
        var cache = Substitute.For<ILocalImageCache>();
        var maintenance = Substitute.For<IImageCacheMaintenanceService>();

        IReadOnlyList<string>? capturedCandidates = null;
        client.ResolveActorImagePathAsync("SIVR-505", Arg.Do<IReadOnlyList<string>>(c => capturedCandidates = c), Arg.Any<CancellationToken>())
            .Returns((string?)null);

        var service = TestServices.ActorImageCacheService(client, cache, factory, maintenance);
        await service.GetOrCreateBothAsync(1);

        Assert.NotNull(capturedCandidates);
        Assert.Contains("新木 希空", capturedCandidates);
        Assert.Contains("新木希空", capturedCandidates);
        Assert.Contains("あらき のあ", capturedCandidates);
        Assert.Contains("あらきのあ", capturedCandidates);
    }

    [Fact]
    public async Task SaveCustomImageAsync_WithoutCrop_SavesThumbAndFullCustomImages()
    {
        using var factory = new TestDbContextFactory();
        using var cache = new TempImageCache { FlatLayout = true };
        var client = Substitute.For<ITestLocalLibrary>();
        var maintenance = Substitute.For<IImageCacheMaintenanceService>();

        var actorId = (await factory.AddAsync(new Actor { FirstName = "Yua", LastName = "Mikami" })).Id;

        var service = TestServices.ActorImageCacheService(client, cache, factory, maintenance);
        var sampleBytes = TestImages.Png(400, 400, SkiaSharp.SKColors.LimeGreen);

        var (thumbPath, fullPath) = await service.SaveCustomImageAsync(actorId, sampleBytes);

        Assert.NotNull(thumbPath);
        Assert.NotNull(fullPath);
        Assert.True(File.Exists(thumbPath));
        Assert.True(File.Exists(fullPath));

        await using (var db = await factory.CreateDbContextAsync())
        {
            var records = db.ActorImages.Where(ai => ai.ActorId == actorId).ToList();
            Assert.Equal(2, records.Count);
            Assert.All(records, r => Assert.Equal(ActorImageCacheService.SourceMovieCodeCustom, r.SourceMovieCode));
            Assert.All(records, r => Assert.True(BlurHashes.IsValid(r.BlurHash)));
        }

        var hasCustom = await service.HasCustomImageAsync(actorId);
        Assert.True(hasCustom);
    }

    [Fact]
    public async Task SaveCustomImageAsync_WithCrop_AppliesCropAndSaves()
    {
        using var factory = new TestDbContextFactory();
        using var cache = new TempImageCache { FlatLayout = true };
        var client = Substitute.For<ITestLocalLibrary>();
        var maintenance = Substitute.For<IImageCacheMaintenanceService>();

        var actorId = (await factory.AddAsync(new Actor { FirstName = "Karen", LastName = "Kaede" })).Id;

        var service = TestServices.ActorImageCacheService(client, cache, factory, maintenance);
        var sampleBytes = TestImages.Png(600, 400, SkiaSharp.SKColors.LimeGreen);
        var crop = new NormalizedCropRect(0.1, 0.1, 0.5, 0.5);

        var (thumbPath, fullPath) = await service.SaveCustomImageAsync(actorId, sampleBytes, crop);

        Assert.NotNull(thumbPath);
        Assert.NotNull(fullPath);
        Assert.True(File.Exists(thumbPath));
        Assert.True(File.Exists(fullPath));

        using var fullBitmap = SkiaSharp.SKBitmap.Decode(fullPath);
        Assert.NotNull(fullBitmap);
        // Crop was 0.5 width / 0.5 height of 600x400 -> 300x200
        Assert.Equal(300, fullBitmap.Width);
        Assert.Equal(200, fullBitmap.Height);
    }

    [Fact]
    public async Task GetOrCreateBothAsync_WhenCustomImageExists_ReturnsCustomWithoutResolvingLibrary()
    {
        using var factory = new TestDbContextFactory();
        using var cache = new TempImageCache { FlatLayout = true };
        var client = Substitute.For<ITestLocalLibrary>();
        var maintenance = Substitute.For<IImageCacheMaintenanceService>();

        int actorId;
        await using (var db = await factory.CreateDbContextAsync())
        {
            var actor = new Actor { FirstName = "Eimi", LastName = "Fukada" };
            var movie = new Movie { Code = "ABW-001", Title = "Movie" };
            db.Actors.Add(actor);
            db.Movies.Add(movie);
            await db.SaveChangesAsync();
            db.MovieActors.Add(new MovieActor { ActorId = actor.Id, MovieId = movie.Id });
            await db.SaveChangesAsync();
            actorId = actor.Id;
        }

        var service = TestServices.ActorImageCacheService(client, cache, factory, maintenance);
        var sampleBytes = TestImages.Png(300, 300, SkiaSharp.SKColors.LimeGreen);
        var (savedThumb, savedFull) = await service.SaveCustomImageAsync(actorId, sampleBytes);

        // Call GetOrCreateBothAsync: should return the saved custom images directly
        var (retrievedThumb, retrievedFull) = await service.GetOrCreateBothAsync(actorId);

        Assert.Equal(savedThumb, retrievedThumb);
        Assert.Equal(savedFull, retrievedFull);
        await client.DidNotReceiveWithAnyArgs().ResolveActorImagePathAsync(default!, Arg.Any<IReadOnlyList<string>>(), default);
    }

    [Fact]
    public async Task DeleteCustomImageAsync_RemovesFilesAndDatabaseRecords()
    {
        using var factory = new TestDbContextFactory();
        using var cache = new TempImageCache { FlatLayout = true };
        var client = Substitute.For<ITestLocalLibrary>();
        var maintenance = Substitute.For<IImageCacheMaintenanceService>();

        var actorId = (await factory.AddAsync(new Actor { FirstName = "Rion" })).Id;

        var service = TestServices.ActorImageCacheService(client, cache, factory, maintenance);
        var sampleBytes = TestImages.Png(200, 200, SkiaSharp.SKColors.LimeGreen);
        var (thumbPath, fullPath) = await service.SaveCustomImageAsync(actorId, sampleBytes);

        Assert.True(File.Exists(thumbPath));
        Assert.True(File.Exists(fullPath));
        Assert.True(await service.HasCustomImageAsync(actorId));

        var deleted = await service.DeleteCustomImageAsync(actorId);
        Assert.True(deleted);

        Assert.False(File.Exists(thumbPath));
        Assert.False(File.Exists(fullPath));
        Assert.False(await service.HasCustomImageAsync(actorId));

        await using (var db = await factory.CreateDbContextAsync())
        {
            var count = db.ActorImages.Count(ai => ai.ActorId == actorId);
            Assert.Equal(0, count);
        }
    }

    [Fact]
    public async Task TransferImagesAsync_TransfersCustomImageToTargetWhenTargetHasNone()
    {
        using var factory = new TestDbContextFactory();
        using var cache = new TempImageCache { FlatLayout = true };
        var client = Substitute.For<ITestLocalLibrary>();
        var maintenance = Substitute.For<IImageCacheMaintenanceService>();

        var source = new Actor { FirstName = "Source" };
        var target = new Actor { FirstName = "Target" };
        await factory.AddRangeAsync(source, target);
        var sourceId = source.Id;
        var targetId = target.Id;

        var service = TestServices.ActorImageCacheService(client, cache, factory, maintenance);
        var sampleBytes = TestImages.Png(200, 200, SkiaSharp.SKColors.LimeGreen);
        var (thumbPath, fullPath) = await service.SaveCustomImageAsync(sourceId, sampleBytes);

        Assert.True(File.Exists(thumbPath));
        Assert.True(File.Exists(fullPath));

        await TransferAsync(factory, service, sourceId, targetId);

        Assert.True(await service.HasCustomImageAsync(targetId));
        Assert.False(await service.HasCustomImageAsync(sourceId));
        Assert.True(File.Exists(thumbPath));
        Assert.True(File.Exists(fullPath));
    }

    [Fact]
    public async Task DownloadAndCacheRemoteImageAsync_DownloadsAndCachesRemoteImage()
    {
        using var factory = new TestDbContextFactory();
        using var cache = new TempImageCache { FlatLayout = true };
        var client = Substitute.For<ITestLocalLibrary>();
        var maintenance = Substitute.For<IImageCacheMaintenanceService>();

        var actor = new Actor
        {
            FirstName = "Noa",
            LastName = "Araki"
        };
        await factory.AddAsync(actor);
        var actorId = actor.Id;

        var sampleBytes = TestImages.Png(300, 300, SkiaSharp.SKColors.LimeGreen);
        var requestCount = 0;
        var handler = new FakeHttpMessageHandler((req, _) =>
        {
            requestCount++;
            Assert.Equal("https://pics.dmm.co.jp/mono/actjpgs/araki_noa.jpg", req.RequestUri?.ToString());
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(sampleBytes)
            });
        });
        var httpFactory = new FakeHttpClientFactory(handler);

        var service = TestServices.ActorImageCacheService(client, cache, factory, maintenance, httpFactory);
        var (thumbPath, fullPath) = await service.DownloadAndCacheRemoteImageAsync(actorId, "https://pics.dmm.co.jp/mono/actjpgs/araki_noa.jpg");

        Assert.NotNull(thumbPath);
        Assert.NotNull(fullPath);
        Assert.True(File.Exists(thumbPath));
        Assert.True(File.Exists(fullPath));
        Assert.Equal(1, requestCount);

        await using (var db = await factory.CreateDbContextAsync())
        {
            var rows = await db.ActorImages.Where(ai => ai.ActorId == actorId).ToListAsync();
            Assert.Equal(2, rows.Count);
            Assert.All(rows, r =>
            {
                Assert.Equal(ActorImageCacheService.SourceMovieCodeRemote, r.SourceMovieCode);
                Assert.Equal("https://pics.dmm.co.jp/mono/actjpgs/araki_noa.jpg", r.SourceUrl);
                Assert.True(BlurHashes.IsValid(r.BlurHash));
            });
        }
    }

    [Fact]
    public async Task DownloadAndCacheRemoteImageAsync_RejectsDefunctUrls_WithoutMakingHttpRequest()
    {
        using var factory = new TestDbContextFactory();
        using var cache = new TempImageCache { FlatLayout = true };
        var client = Substitute.For<ITestLocalLibrary>();
        var maintenance = Substitute.For<IImageCacheMaintenanceService>();

        var actorId = (await factory.AddAsync(new Actor { FirstName = "Noa", LastName = "Araki" })).Id;

        var httpCalled = false;
        var handler = new FakeHttpMessageHandler((_, _) =>
        {
            httpCalled = true;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK));
        });
        var httpFactory = new FakeHttpClientFactory(handler);

        var service = TestServices.ActorImageCacheService(client, cache, factory, maintenance, httpFactory);
        var (thumbPath, fullPath) = await service.DownloadAndCacheRemoteImageAsync(actorId, "https://pics.r18.com/mono/actjpgs/araki_noa.jpg");

        Assert.Null(thumbPath);
        Assert.Null(fullPath);
        Assert.False(httpCalled);

        await using (var db = await factory.CreateDbContextAsync())
        {
            Assert.False(await db.ActorImages.AnyAsync(ai => ai.ActorId == actorId));
        }
    }

    [Fact]
    public async Task GetOrCreateBothAsync_ReturnsExistingCachedRemoteImage_WithoutMakingHttpRequests()
    {
        using var factory = new TestDbContextFactory();
        using var cache = new TempImageCache { FlatLayout = true };
        var client = Substitute.For<ITestLocalLibrary>();
        var maintenance = Substitute.For<IImageCacheMaintenanceService>();

        var actor = new Actor
        {
            FirstName = "Noa",
            LastName = "Araki"
        };
        await factory.AddAsync(actor);
        var actorId = actor.Id;

        var sampleBytes = TestImages.Png(300, 300, SkiaSharp.SKColors.LimeGreen);
        var requestCount = 0;
        var handler = new FakeHttpMessageHandler((_, _) =>
        {
            requestCount++;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(sampleBytes)
            });
        });
        var httpFactory = new FakeHttpClientFactory(handler);

        var service = TestServices.ActorImageCacheService(client, cache, factory, maintenance, httpFactory);

        // Download at import time
        var (thumb1, full1) = await service.DownloadAndCacheRemoteImageAsync(actorId, "https://pics.dmm.co.jp/mono/actjpgs/araki_noa.jpg");
        Assert.Equal(1, requestCount);

        // Runtime GetOrCreateBothAsync should reuse the cached image with zero outbound HTTP requests
        var (thumb2, full2) = await service.GetOrCreateBothAsync(actorId);
        Assert.Equal(1, requestCount);
        Assert.Equal(thumb1, thumb2);
        Assert.Equal(full1, full2);
    }

    private static async Task<int> AddActorWithAMovieAsync(TestDbContextFactory factory)
    {
        await using var db = await factory.CreateDbContextAsync();
        var actor = new Actor { FirstName = "Noa", LastName = "Araki" };
        db.MovieActors.Add(new MovieActor { Movie = new Movie { Code = "ABC-123" }, Actor = actor });
        await db.SaveChangesAsync();
        return actor.Id;
    }

    private static ITestLocalLibrary LibraryWithoutActorImages()
    {
        var client = Substitute.For<ITestLocalLibrary>();
        client.ResolveActorImagePathAsync(Arg.Any<string>(), Arg.Any<IReadOnlyList<string>>(), Arg.Any<CancellationToken>()).Returns((string?)null);
        return client;
    }

    private static FakeHttpClientFactory ServingASampleImage() =>
        new(new FakeHttpMessageHandler((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new ByteArrayContent(TestImages.Png(300, 300, SkiaSharp.SKColors.LimeGreen)),
        })));

    [Theory]
    [InlineData(ActorImageCacheService.VariantThumb)]
    [InlineData(ActorImageCacheService.VariantFull)]
    public async Task GetOrCreateAsync_APortraitAlreadyCached_IsServedWithoutLookingInTheLibrary(string variant)
    {
        using var factory = new TestDbContextFactory();
        using var cache = new TempImageCache { FlatLayout = true };
        var client = LibraryWithoutActorImages();
        var actorId = await AddActorWithAMovieAsync(factory);
        var service = TestServices.ActorImageCacheService(client, cache, factory, Substitute.For<IImageCacheMaintenanceService>(), ServingASampleImage());
        var (thumb, full) = await service.DownloadAndCacheRemoteImageAsync(actorId, "https://pics.dmm.co.jp/mono/actjpgs/araki_noa.jpg");

        var result = await service.GetOrCreateAsync(actorId, variant);

        Assert.Equal(ImageServingResultKind.LocalFile, result.Kind);
        Assert.Equal(variant == ActorImageCacheService.VariantThumb ? thumb : full, result.FilePath);
        await client.DidNotReceiveWithAnyArgs().ResolveActorImagePathAsync(default!, Arg.Any<IReadOnlyList<string>>(), default);
    }

    [Fact]
    public async Task GetOrCreateAsync_WithNoPortraitCached_LooksInTheLibrary()
    {
        using var factory = new TestDbContextFactory();
        using var cache = new TempImageCache { FlatLayout = true };
        var client = LibraryWithoutActorImages();
        var actorId = await AddActorWithAMovieAsync(factory);
        var service = TestServices.ActorImageCacheService(client, cache, factory, Substitute.For<IImageCacheMaintenanceService>());

        var result = await service.GetOrCreateAsync(actorId, ActorImageCacheService.VariantThumb);

        Assert.Equal(ImageServingResultKind.NotFound, result.Kind);
        await client.Received(1).ResolveActorImagePathAsync("ABC-123", Arg.Any<IReadOnlyList<string>>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task GetOrCreateAsync_WithNoPortraitAnywhere_LooksInTheLibraryAgainOnlyAfterAFewMinutes()
    {
        using var factory = new TestDbContextFactory();
        using var cache = new TempImageCache { FlatLayout = true };
        var client = LibraryWithoutActorImages();
        var actorId = await AddActorWithAMovieAsync(factory);
        var time = new FakeTimeProvider();
        var missing = new MissingActorPortraits(time);

        // Each request has its own service.
        for (var i = 0; i < 3; i++) await RequestAsync();
        await client.Received(1).ResolveActorImagePathAsync("ABC-123", Arg.Any<IReadOnlyList<string>>(), Arg.Any<CancellationToken>());

        time.Advance(MissingActorPortraits.Lifetime);
        await RequestAsync();
        await client.Received(2).ResolveActorImagePathAsync("ABC-123", Arg.Any<IReadOnlyList<string>>(), Arg.Any<CancellationToken>());

        async Task RequestAsync()
        {
            var service = TestServices.ActorImageCacheService(client, cache, factory, Substitute.For<IImageCacheMaintenanceService>(), missingPortraits: missing);
            Assert.Equal(ImageServingResultKind.NotFound, (await service.GetOrCreateAsync(actorId, ActorImageCacheService.VariantThumb)).Kind);
        }
    }

    [Theory]
    [InlineData("rename")]
    [InlineData("alias")]
    [InlineData("movie")]
    public async Task GetOrCreateAsync_AfterAChangeToWhatThePortraitIsLookedUpBy_LooksInTheLibraryWithinAMinute(string change)
    {
        using var factory = new TestDbContextFactory();
        using var cache = new TempImageCache { FlatLayout = true };
        var client = LibraryWithoutActorImages();
        var actorId = await AddActorWithAMovieAsync(factory);
        var time = new FakeTimeProvider();
        var service = TestServices.ActorImageCacheService(client, cache, factory, Substitute.For<IImageCacheMaintenanceService>(), missingPortraits: new MissingActorPortraits(time));
        await service.GetOrCreateAsync(actorId, ActorImageCacheService.VariantThumb);
        client.ClearReceivedCalls();

        await using (var db = await factory.CreateDbContextAsync())
        {
            var actor = await db.Actors.SingleAsync();
            if (change == "rename") actor.FirstName = "Renamed";
            if (change == "alias") db.ActorAliases.Add(new ActorAlias { ActorId = actorId, Name = "Other Name" });
            if (change == "movie") db.MovieActors.Add(new MovieActor { ActorId = actorId, Movie = new Movie { Code = "NEW-001" } });
            await db.SaveChangesAsync();
        }
        time.Advance(MissingActorPortraits.UncheckedLifetime);
        await service.GetOrCreateAsync(actorId, ActorImageCacheService.VariantThumb);

        await client.Received(1).ResolveActorImagePathAsync("ABC-123", Arg.Any<IReadOnlyList<string>>(), Arg.Any<CancellationToken>());
    }

    [Theory]
    [InlineData("with a movie")]
    [InlineData("without movies")]
    [InlineData("unidentified")]
    public async Task GetOrCreateAsync_WithNoPortraitAnywhere_AsksTheDatabaseOnceForTheNextMinute(string kind)
    {
        var selects = new SelectCommandCounter();
        using var factory = new TestDbContextFactory(selects);
        using var cache = new TempImageCache { FlatLayout = true };
        var actorId = await AddActorWithAMovieAsync(factory);
        await using (var db = await factory.CreateDbContextAsync())
        {
            if (kind == "without movies") await db.MovieActors.ExecuteDeleteAsync();
            if (kind == "unidentified") (await db.Actors.SingleAsync()).PlaceholderMovieId = (await db.Movies.SingleAsync()).Id;
            await db.SaveChangesAsync();
        }
        var time = new FakeTimeProvider();
        var missing = new MissingActorPortraits(time);

        await RequestAsync();
        selects.Reset();
        for (var i = 0; i < 5; i++) await RequestAsync();
        Assert.Equal(5, selects.Count);

        // Then the names and movies are compared once, which is good for another minute.
        time.Advance(MissingActorPortraits.UncheckedLifetime);
        await RequestAsync();
        selects.Reset();
        await RequestAsync();
        Assert.Equal(1, selects.Count);

        async Task RequestAsync()
        {
            var service = TestServices.ActorImageCacheService(LibraryWithoutActorImages(), cache, factory, Substitute.For<IImageCacheMaintenanceService>(), missingPortraits: missing);
            Assert.Equal(ImageServingResultKind.NotFound, (await service.GetOrCreateAsync(actorId, ActorImageCacheService.VariantThumb)).Kind);
        }
    }

    [Fact]
    public async Task GetOrCreateAsync_APortraitPutIntoTheFolder_IsFoundAfterAFewMinutes_HoweverOftenItWasAskedFor()
    {
        using var factory = new TestDbContextFactory();
        using var cache = new TempImageCache { FlatLayout = true };
        var client = LibraryWithoutActorImages();
        var actorId = await AddActorWithAMovieAsync(factory);
        var time = new FakeTimeProvider();
        var service = TestServices.ActorImageCacheService(client, cache, factory, Substitute.For<IImageCacheMaintenanceService>(), missingPortraits: new MissingActorPortraits(time));

        // The last time half a minute before the answer runs out, then right when it does.
        foreach (var next in new[] { 1.5, 1.5, 1.5, 0.5 })
        {
            await service.GetOrCreateAsync(actorId, ActorImageCacheService.VariantThumb);
            time.Advance(TimeSpan.FromMinutes(next));
        }
        await service.GetOrCreateAsync(actorId, ActorImageCacheService.VariantThumb);

        await client.Received(2).ResolveActorImagePathAsync("ABC-123", Arg.Any<IReadOnlyList<string>>(), Arg.Any<CancellationToken>());
    }

    /// <summary>What stores a portrait right after none was found, in the cache modes that serve or keep it differently.</summary>
    [Theory]
    [InlineData("upload", ImageCacheMode.LocalMovies)]
    [InlineData("upload", ImageCacheMode.Thumbnails)]
    [InlineData("upload", ImageCacheMode.Disabled)]
    [InlineData("download", ImageCacheMode.Thumbnails)]
    [InlineData("merge", ImageCacheMode.LocalMovies)]
    public async Task GetOrCreateAsync_APortraitStoredAfterNoneWasFound_IsServedAtOnce(string how, ImageCacheMode mode)
    {
        using var factory = new TestDbContextFactory();
        using var cache = new TempImageCache { FlatLayout = true, Settings = new ImageCacheSettings(mode, null, null) };
        var actorId = await AddActorWithAMovieAsync(factory);
        var other = await factory.AddAsync(new Actor { FirstName = "Other" });
        var service = TestServices.ActorImageCacheService(LibraryWithoutActorImages(), cache, factory, Substitute.For<IImageCacheMaintenanceService>(), ServingASampleImage());
        string[] variants = [ActorImageCacheService.VariantThumb, ActorImageCacheService.VariantFull];
        foreach (var variant in variants) Assert.Equal(ImageServingResultKind.NotFound, (await service.GetOrCreateAsync(actorId, variant)).Kind);

        if (how == "upload") await service.SaveCustomImageAsync(actorId, TestImages.Png(300, 300, SkiaSharp.SKColors.LimeGreen));
        if (how == "download") await service.DownloadAndCacheRemoteImageAsync(actorId, "https://pics.dmm.co.jp/mono/actjpgs/araki_noa.jpg");
        if (how == "merge")
        {
            var (thumb, full) = await service.SaveCustomImageAsync(other.Id, TestImages.Png(300, 300, SkiaSharp.SKColors.LimeGreen));
            await TransferAsync(factory, service, other.Id, actorId);
            // Cleared from the cache meanwhile, so they have to be made again from the stored original.
            File.Delete(thumb!);
            File.Delete(full!);
        }

        foreach (var variant in variants) Assert.Equal(ImageServingResultKind.LocalFile, (await service.GetOrCreateAsync(actorId, variant)).Kind);
    }

    [Fact]
    public async Task GetOrCreateAsync_APortraitDownloadedAfterNoneWasFound_IsServedAtOnce()
    {
        using var factory = new TestDbContextFactory();
        using var cache = new TempImageCache { FlatLayout = true };
        var actorId = await AddActorWithAMovieAsync(factory);
        var service = TestServices.ActorImageCacheService(LibraryWithoutActorImages(), cache, factory, Substitute.For<IImageCacheMaintenanceService>(), ServingASampleImage());
        Assert.Equal(ImageServingResultKind.NotFound, (await service.GetOrCreateAsync(actorId, ActorImageCacheService.VariantThumb)).Kind);

        var (thumb, _) = await service.DownloadAndCacheRemoteImageAsync(actorId, "https://pics.dmm.co.jp/mono/actjpgs/araki_noa.jpg");

        Assert.NotNull(thumb);
        Assert.Equal(thumb, (await service.GetOrCreateAsync(actorId, ActorImageCacheService.VariantThumb)).FilePath);
        // Also when the file has to be restored from the stored source, which the remembered answer mustn't prevent.
        File.Delete(thumb);
        Assert.Equal(thumb, (await service.GetOrCreateAsync(actorId, ActorImageCacheService.VariantThumb)).FilePath);
    }

    [Fact]
    public async Task GetOrCreateBothAsync_LooksInTheLibrary_EvenWhenNoneWasFoundJustBefore()
    {
        using var factory = new TestDbContextFactory();
        using var cache = new TempImageCache { FlatLayout = true };
        var client = LibraryWithoutActorImages();
        var actorId = await AddActorWithAMovieAsync(factory);
        var service = TestServices.ActorImageCacheService(client, cache, factory, Substitute.For<IImageCacheMaintenanceService>());
        await service.GetOrCreateAsync(actorId, ActorImageCacheService.VariantThumb);

        await service.GetOrCreateBothAsync(actorId);

        await client.Received(2).ResolveActorImagePathAsync("ABC-123", Arg.Any<IReadOnlyList<string>>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task GetOrCreateAsync_ACachedPortraitWhoseFileIsGone_LooksInTheLibrary_AndRestoresIt()
    {
        using var factory = new TestDbContextFactory();
        using var cache = new TempImageCache { FlatLayout = true };
        var client = LibraryWithoutActorImages();
        var actorId = await AddActorWithAMovieAsync(factory);
        var service = TestServices.ActorImageCacheService(client, cache, factory, Substitute.For<IImageCacheMaintenanceService>(), ServingASampleImage());
        var (thumb, _) = await service.DownloadAndCacheRemoteImageAsync(actorId, "https://pics.dmm.co.jp/mono/actjpgs/araki_noa.jpg");
        File.Delete(thumb!);

        var result = await service.GetOrCreateAsync(actorId, ActorImageCacheService.VariantThumb);

        await client.Received(1).ResolveActorImagePathAsync("ABC-123", Arg.Any<IReadOnlyList<string>>(), Arg.Any<CancellationToken>());
        Assert.Equal(thumb, result.FilePath);
        Assert.True(File.Exists(thumb));
    }

    [Fact]
    public async Task GetOrCreateBothAsync_WhenNoImageAvailable_MakesZeroHttpRequests()
    {
        using var factory = new TestDbContextFactory();
        using var cache = new TempImageCache { FlatLayout = true };
        var client = Substitute.For<ITestLocalLibrary>();
        var maintenance = Substitute.For<IImageCacheMaintenanceService>();

        var actorId = (await factory.AddAsync(new Actor { FirstName = "Noa", LastName = "Araki" })).Id;

        var httpCalled = false;
        var handler = new FakeHttpMessageHandler((_, _) =>
        {
            httpCalled = true;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK));
        });
        var httpFactory = new FakeHttpClientFactory(handler);

        var service = TestServices.ActorImageCacheService(client, cache, factory, maintenance, httpFactory);
        var (thumb, full) = await service.GetOrCreateBothAsync(actorId);

        Assert.Null(thumb);
        Assert.Null(full);
        Assert.False(httpCalled);
    }

    [Fact]
    public async Task GetOrCreateBothAsync_LocalActorsImageTakesPrecedence()
    {
        using var factory = new TestDbContextFactory();
        using var cache = new TempImageCache { FlatLayout = true };
        var client = Substitute.For<ITestLocalLibrary>();
        var maintenance = Substitute.For<IImageCacheMaintenanceService>();

        int actorId;
        var localDir = Path.Combine(cache.RootPath, "local-actors");
        Directory.CreateDirectory(localDir);
        var localHeadshot = Path.Combine(localDir, "Noa Araki.jpg");
        File.WriteAllBytes(localHeadshot, TestImages.Png(400, 400, SkiaSharp.SKColors.LimeGreen));

        await using (var db = await factory.CreateDbContextAsync())
        {
            var actor = new Actor
            {
                FirstName = "Noa",
                LastName = "Araki"
            };
            var movie = new Movie { Code = "SIVR-505" };
            db.Actors.Add(actor);
            db.Movies.Add(movie);
            await db.SaveChangesAsync();

            db.MovieActors.Add(new MovieActor { ActorId = actor.Id, MovieId = movie.Id });
            await db.SaveChangesAsync();
            actorId = actor.Id;
        }

        client.ResolveActorImagePathAsync("SIVR-505", Arg.Any<IReadOnlyList<string>>(), Arg.Any<CancellationToken>())
            .Returns(localHeadshot);

        var httpCalled = false;
        var handler = new FakeHttpMessageHandler((_, _) =>
        {
            httpCalled = true;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
        });
        var httpFactory = new FakeHttpClientFactory(handler);

        var service = TestServices.ActorImageCacheService(client, cache, factory, maintenance, httpFactory);
        var (thumbPath, fullPath) = await service.GetOrCreateBothAsync(actorId);

        Assert.NotNull(thumbPath);
        Assert.NotNull(fullPath);
        Assert.False(httpCalled, "HTTP request should not be made when a local image is found");
        await using var saved = await factory.CreateDbContextAsync();
        Assert.All(await saved.ActorImages.ToListAsync(), r => Assert.True(BlurHashes.IsValid(r.BlurHash)));

        await using (var db = await factory.CreateDbContextAsync())
        {
            var rows = await db.ActorImages.Where(ai => ai.ActorId == actorId).ToListAsync();
            Assert.All(rows, r =>
            {
                Assert.Equal("SIVR-505", r.SourceMovieCode);
                Assert.Null(r.SourceUrl);
            });
        }
    }

    [Fact]
    public async Task TransferImagesAsync_DuplicateSourcePortrait_DeletesItsStoredOriginal_ButKeepsTheTargets()
    {
        using var factory = new TestDbContextFactory();
        using var cache = new TempImageCache { FlatLayout = true };
        var dataStore = Substitute.For<IActorImageDataStore>();
        Guid sourceOriginal = Guid.NewGuid(), targetOriginal = Guid.NewGuid();
        int sourceId, targetId;
        await using (var db = await factory.CreateDbContextAsync())
        {
            var source = new Actor { FirstName = "Source" };
            var target = new Actor { FirstName = "Target" };
            db.Actors.AddRange(source, target);
            await db.SaveChangesAsync();
            sourceId = source.Id;
            targetId = target.Id;
            db.ActorImages.AddRange(
                new ActorImage { ActorId = sourceId, Variant = "thumb", SourceMovieCode = "SRC-001", StorageId = Guid.NewGuid(), SourceStorageId = sourceOriginal, SourceExtension = ".png" },
                new ActorImage { ActorId = sourceId, Variant = "full", SourceMovieCode = "SRC-001", StorageId = Guid.NewGuid(), SourceStorageId = sourceOriginal, SourceExtension = ".png" },
                new ActorImage { ActorId = targetId, Variant = "thumb", SourceMovieCode = "TGT-001", StorageId = Guid.NewGuid(), SourceStorageId = targetOriginal, SourceExtension = ".png" },
                new ActorImage { ActorId = targetId, Variant = "full", SourceMovieCode = "TGT-001", StorageId = Guid.NewGuid(), SourceStorageId = targetOriginal, SourceExtension = ".png" });
            await db.SaveChangesAsync();
        }

        var service = TestServices.ActorImageCacheService(Substitute.For<ITestLocalLibrary>(), cache, factory,
            Substitute.For<IImageCacheMaintenanceService>(), dataStore: dataStore);
        await TransferAsync(factory, service, sourceId, targetId);

        await dataStore.Received(1).DeleteAsync(sourceOriginal, ".png", Arg.Any<CancellationToken>());
        await dataStore.DidNotReceive().DeleteAsync(targetOriginal, Arg.Any<string?>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task TransferImagesAsync_KeepsAnOriginalThatOneOfThePortraitsRowsStillUses()
    {
        using var factory = new TestDbContextFactory();
        using var cache = new TempImageCache { FlatLayout = true };
        var dataStore = Substitute.For<IActorImageDataStore>();
        var source = new Actor { FirstName = "Source" };
        var target = new Actor { FirstName = "Target" };
        await factory.AddRangeAsync(source, target);
        var original = Guid.NewGuid();
        // As cached in thumbnails mode, the target has no full image, so of the source's pair only the thumbnail is redundant.
        await factory.AddRangeAsync(
            new ActorImage { ActorId = source.Id, Variant = "thumb", SourceMovieCode = "SRC-001", StorageId = Guid.NewGuid(), SourceStorageId = original, SourceExtension = ".png" },
            new ActorImage { ActorId = source.Id, Variant = "full", SourceMovieCode = "SRC-001", StorageId = Guid.NewGuid(), SourceStorageId = original, SourceExtension = ".png" },
            new ActorImage { ActorId = target.Id, Variant = "thumb", SourceMovieCode = "TGT-001", StorageId = Guid.NewGuid() });
        var service = TestServices.ActorImageCacheService(Substitute.For<ITestLocalLibrary>(), cache, factory,
            Substitute.For<IImageCacheMaintenanceService>(), dataStore: dataStore);

        await TransferAsync(factory, service, source.Id, target.Id);

        Assert.Empty(dataStore.ReceivedCalls());
        await using var db = await factory.CreateDbContextAsync();
        Assert.Equal(["full", "thumb"], await db.ActorImages.Where(image => image.ActorId == target.Id).Select(image => image.Variant).OrderBy(v => v).ToListAsync());
        Assert.Equal(2, await db.ActorImages.CountAsync());
    }

    [Theory]
    [InlineData(ActorImageCacheService.SourceMovieCodeCustom)]
    [InlineData(ActorImageCacheService.SourceMovieCodeRemote)]
    [InlineData("SRC-001")]
    public async Task TransferImagesAsync_TargetsUploadedPortraitWinsOverAnyOfTheSource(string sourceMovieCode)
    {
        using var factory = new TestDbContextFactory();
        using var cache = new TempImageCache { FlatLayout = true };
        var dataStore = Substitute.For<IActorImageDataStore>();
        var source = new Actor { FirstName = "Source" };
        var target = new Actor { FirstName = "Target" };
        await factory.AddRangeAsync(source, target);
        Guid sourceOriginal = Guid.NewGuid(), targetOriginal = Guid.NewGuid();
        await factory.AddRangeAsync(
            new ActorImage { ActorId = source.Id, Variant = "thumb", SourceMovieCode = sourceMovieCode, StorageId = Guid.NewGuid(), SourceStorageId = sourceOriginal, SourceExtension = ".png" },
            new ActorImage { ActorId = source.Id, Variant = "full", SourceMovieCode = sourceMovieCode, StorageId = Guid.NewGuid(), SourceStorageId = sourceOriginal, SourceExtension = ".png" },
            new ActorImage { ActorId = target.Id, Variant = "thumb", SourceMovieCode = ActorImageCacheService.SourceMovieCodeCustom, StorageId = Guid.NewGuid(), SourceStorageId = targetOriginal, SourceExtension = ".png" },
            new ActorImage { ActorId = target.Id, Variant = "full", SourceMovieCode = ActorImageCacheService.SourceMovieCodeCustom, StorageId = Guid.NewGuid(), SourceStorageId = targetOriginal, SourceExtension = ".png" });
        var service = TestServices.ActorImageCacheService(Substitute.For<ITestLocalLibrary>(), cache, factory,
            Substitute.For<IImageCacheMaintenanceService>(), dataStore: dataStore);

        await TransferAsync(factory, service, source.Id, target.Id);

        await dataStore.Received(1).DeleteAsync(sourceOriginal, ".png", Arg.Any<CancellationToken>());
        Assert.Single(dataStore.ReceivedCalls());
        await using var db = await factory.CreateDbContextAsync();
        var rows = await db.ActorImages.ToListAsync();
        Assert.Equal(2, rows.Count);
        Assert.All(rows, row => Assert.Equal((target.Id, (Guid?)targetOriginal), (row.ActorId, row.SourceStorageId)));
    }

    [Fact]
    public async Task TransferImagesAsync_LocalImageOnSourceSupersedesRemoteFallbackOnTarget()
    {
        using var factory = new TestDbContextFactory();
        using var cache = new TempImageCache { FlatLayout = true };
        var client = Substitute.For<ITestLocalLibrary>();
        var maintenance = Substitute.For<IImageCacheMaintenanceService>();

        var source = new Actor { FirstName = "Source" };
        var target = new Actor { FirstName = "Target" };
        await factory.AddRangeAsync(source, target);
        var sourceId = source.Id;
        var targetId = target.Id;

        var sampleBytes = TestImages.Png(200, 200, SkiaSharp.SKColors.LimeGreen);
        var handler = new FakeHttpMessageHandler((_, _) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(sampleBytes) }));
        var httpFactory = new FakeHttpClientFactory(handler);

        var service = TestServices.ActorImageCacheService(client, cache, factory, maintenance, httpFactory);

        // Target gets cached from remote URL
        var (targetThumb, _) = await service.DownloadAndCacheRemoteImageAsync(targetId, "https://example.com/target.jpg");
        Assert.True(File.Exists(targetThumb));

        // Source gets a simulated local movie image in DB
        var sourceStorageIdThumb = Guid.NewGuid();
        var sourceStorageIdFull = Guid.NewGuid();
        var sourceThumbPath = cache.GetStoragePath(sourceStorageIdThumb);
        var sourceFullPath = cache.GetStoragePath(sourceStorageIdFull);
        Directory.CreateDirectory(Path.GetDirectoryName(sourceThumbPath)!);
        File.WriteAllBytes(sourceThumbPath, sampleBytes);
        File.WriteAllBytes(sourceFullPath, sampleBytes);

        await factory.AddRangeAsync(
            new ActorImage { ActorId = sourceId, Variant = "thumb", SourceMovieCode = "SRC-001", StorageId = sourceStorageIdThumb },
            new ActorImage { ActorId = sourceId, Variant = "full", SourceMovieCode = "SRC-001", StorageId = sourceStorageIdFull });

        await TransferAsync(factory, service, sourceId, targetId);

        // Target's remote image should have been replaced by source's local movie image
        await using (var db = await factory.CreateDbContextAsync())
        {
            var targetRows = await db.ActorImages.Where(ai => ai.ActorId == targetId).ToListAsync();
            Assert.Equal(2, targetRows.Count);
            Assert.All(targetRows, r => Assert.Equal("SRC-001", r.SourceMovieCode));
        }
        Assert.False(File.Exists(targetThumb), "Target's superseded remote storage file should be deleted");
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(null)]
    public async Task DownloadImageFromUrlAsync_EmptyOrWhitespaceUrl_ReturnsError(string? url)
    {
        using var factory = new TestDbContextFactory();
        var client = Substitute.For<ITestLocalLibrary>();
        var cache = Substitute.For<ILocalImageCache>();
        var maintenance = Substitute.For<IImageCacheMaintenanceService>();

        var service = TestServices.ActorImageCacheService(client, cache, factory, maintenance);
        var result = await service.DownloadImageFromUrlAsync(url!);

        Assert.False(result.Success);
        Assert.Equal("Please enter an image URL.", result.ErrorMessage);
    }

    [Theory]
    [InlineData("not-a-valid-url")]
    [InlineData("ftp://example.com/photo.jpg")]
    [InlineData("file:///C:/photo.jpg")]
    public async Task DownloadImageFromUrlAsync_InvalidUrl_ReturnsError(string url)
    {
        using var factory = new TestDbContextFactory();
        var client = Substitute.For<ITestLocalLibrary>();
        var cache = Substitute.For<ILocalImageCache>();
        var maintenance = Substitute.For<IImageCacheMaintenanceService>();

        var service = TestServices.ActorImageCacheService(client, cache, factory, maintenance);
        var result = await service.DownloadImageFromUrlAsync(url);

        Assert.False(result.Success);
        Assert.Equal("Please enter a valid HTTP or HTTPS image URL.", result.ErrorMessage);
    }

    [Fact]
    public async Task DownloadImageFromUrlAsync_DefunctDomain_ReturnsErrorWithoutMakingHttpRequest()
    {
        using var factory = new TestDbContextFactory();
        var client = Substitute.For<ITestLocalLibrary>();
        var cache = Substitute.For<ILocalImageCache>();
        var maintenance = Substitute.For<IImageCacheMaintenanceService>();

        var httpCalled = false;
        var handler = new FakeHttpMessageHandler((_, _) =>
        {
            httpCalled = true;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK));
        });
        var httpFactory = new FakeHttpClientFactory(handler);

        var service = TestServices.ActorImageCacheService(client, cache, factory, maintenance, httpFactory);
        var result = await service.DownloadImageFromUrlAsync("https://pics.r18.com/mono/actjpgs/test.jpg");

        Assert.False(result.Success);
        Assert.Equal("The provided image URL is on a defunct domain (r18.com) and cannot be downloaded.", result.ErrorMessage);
        Assert.False(httpCalled);
    }

    [Fact]
    public async Task DownloadImageFromUrlAsync_NotFound_Returns404Error()
    {
        using var factory = new TestDbContextFactory();
        var client = Substitute.For<ITestLocalLibrary>();
        var cache = Substitute.For<ILocalImageCache>();
        var maintenance = Substitute.For<IImageCacheMaintenanceService>();

        var handler = FakeHttpMessageHandler.ReturningStatus(HttpStatusCode.NotFound);
        var httpFactory = new FakeHttpClientFactory(handler);

        var service = TestServices.ActorImageCacheService(client, cache, factory, maintenance, httpFactory);
        var result = await service.DownloadImageFromUrlAsync("https://example.com/missing.jpg");

        Assert.False(result.Success);
        Assert.Equal("Image not found at the specified URL (HTTP 404).", result.ErrorMessage);
    }

    [Fact]
    public async Task DownloadImageFromUrlAsync_HttpError_ReturnsGenericHttpError()
    {
        using var factory = new TestDbContextFactory();
        var client = Substitute.For<ITestLocalLibrary>();
        var cache = Substitute.For<ILocalImageCache>();
        var maintenance = Substitute.For<IImageCacheMaintenanceService>();

        var handler = FakeHttpMessageHandler.ReturningStatus(HttpStatusCode.InternalServerError);
        var httpFactory = new FakeHttpClientFactory(handler);

        var service = TestServices.ActorImageCacheService(client, cache, factory, maintenance, httpFactory);
        var result = await service.DownloadImageFromUrlAsync("https://example.com/server-error.jpg");

        Assert.False(result.Success);
        Assert.Contains("HTTP 500", result.ErrorMessage);
    }

    [Fact]
    public async Task DownloadImageFromUrlAsync_HtmlContentType_ReturnsNotAnImageError()
    {
        using var factory = new TestDbContextFactory();
        var client = Substitute.For<ITestLocalLibrary>();
        var cache = Substitute.For<ILocalImageCache>();
        var maintenance = Substitute.For<IImageCacheMaintenanceService>();

        var handler = new FakeHttpMessageHandler((_, _) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("<html><body>Page</body></html>", System.Text.Encoding.UTF8, "text/html")
            }));
        var httpFactory = new FakeHttpClientFactory(handler);

        var service = TestServices.ActorImageCacheService(client, cache, factory, maintenance, httpFactory);
        var result = await service.DownloadImageFromUrlAsync("https://example.com/page.html");

        Assert.False(result.Success);
        Assert.Contains("The URL did not return an image (received 'text/html')", result.ErrorMessage);
    }

    [Fact]
    public async Task DownloadImageFromUrlAsync_ContentLengthExceeds20Mb_ReturnsLimitError()
    {
        using var factory = new TestDbContextFactory();
        var client = Substitute.For<ITestLocalLibrary>();
        var cache = Substitute.For<ILocalImageCache>();
        var maintenance = Substitute.For<IImageCacheMaintenanceService>();

        var handler = new FakeHttpMessageHandler((_, _) =>
        {
            var msg = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(new byte[100])
            };
            msg.Content.Headers.ContentLength = 25 * 1024 * 1024;
            return Task.FromResult(msg);
        });
        var httpFactory = new FakeHttpClientFactory(handler);

        var service = TestServices.ActorImageCacheService(client, cache, factory, maintenance, httpFactory);
        var result = await service.DownloadImageFromUrlAsync("https://example.com/huge.jpg");

        Assert.False(result.Success);
        Assert.Equal("Image size exceeds 20 MB limit.", result.ErrorMessage);
    }

    [Fact]
    public async Task DownloadImageFromUrlAsync_ContentLengthExceedsConfiguredLimit_ReturnsLimitError()
    {
        using var factory = new TestDbContextFactory();
        var client = Substitute.For<ITestLocalLibrary>();
        var cache = Substitute.For<ILocalImageCache>();
        var maintenance = Substitute.For<IImageCacheMaintenanceService>();

        var handler = new FakeHttpMessageHandler((_, _) =>
        {
            var msg = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(new byte[100])
            };
            msg.Content.Headers.ContentLength = 6 * 1024 * 1024;
            return Task.FromResult(msg);
        });
        var httpFactory = new FakeHttpClientFactory(handler);

        var customSettings = new ImageUploadSettings(5);
        var service = TestServices.ActorImageCacheService(client, cache, factory, maintenance, httpFactory, uploadSettings: customSettings);
        var result = await service.DownloadImageFromUrlAsync("https://example.com/huge.jpg");

        Assert.False(result.Success);
        Assert.Equal("Image size exceeds 5 MB limit.", result.ErrorMessage);
    }

    [Fact]
    public async Task DownloadImageFromUrlAsync_CorruptOrUnsupportedImage_ReturnsError()
    {
        using var factory = new TestDbContextFactory();
        var client = Substitute.For<ITestLocalLibrary>();
        var cache = Substitute.For<ILocalImageCache>();
        var maintenance = Substitute.For<IImageCacheMaintenanceService>();

        var handler = new FakeHttpMessageHandler((_, _) =>
        {
            var msg = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(new byte[] { 1, 2, 3, 4, 5, 6, 7, 8 })
            };
            msg.Content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("image/jpeg");
            return Task.FromResult(msg);
        });
        var httpFactory = new FakeHttpClientFactory(handler);

        var service = TestServices.ActorImageCacheService(client, cache, factory, maintenance, httpFactory);
        var result = await service.DownloadImageFromUrlAsync("https://example.com/corrupt.jpg");

        Assert.False(result.Success);
        Assert.Equal("Unsupported or corrupted image file. Please provide a valid JPEG, PNG, or WebP image.", result.ErrorMessage);
    }

    [Fact]
    public async Task DownloadImageFromUrlAsync_ValidPngImage_ReturnsSuccessWithBytesAndContentType()
    {
        using var factory = new TestDbContextFactory();
        var client = Substitute.For<ITestLocalLibrary>();
        var cache = Substitute.For<ILocalImageCache>();
        var maintenance = Substitute.For<IImageCacheMaintenanceService>();

        var samplePng = TestImages.Png(200, 200, SkiaSharp.SKColors.LimeGreen);
        var handler = new FakeHttpMessageHandler((_, _) =>
        {
            var msg = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(samplePng)
            };
            msg.Content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("image/png");
            return Task.FromResult(msg);
        });
        var httpFactory = new FakeHttpClientFactory(handler);

        var service = TestServices.ActorImageCacheService(client, cache, factory, maintenance, httpFactory);
        var result = await service.DownloadImageFromUrlAsync("https://example.com/actor.png");

        Assert.True(result.Success);
        Assert.NotNull(result.Bytes);
        Assert.Equal("image/png", result.ContentType);
        Assert.Equal(samplePng.Length, result.Bytes.Length);
    }

    [Fact]
    public async Task DownloadImageFromUrlAsync_ValidJpegImage_ReturnsSuccessWithBytesAndContentType()
    {
        using var factory = new TestDbContextFactory();
        var client = Substitute.For<ITestLocalLibrary>();
        var cache = Substitute.For<ILocalImageCache>();
        var maintenance = Substitute.For<IImageCacheMaintenanceService>();

        var sampleJpeg = TestImages.Jpeg(150, 150, SkiaSharp.SKColors.Transparent, 90);

        var handler = new FakeHttpMessageHandler((_, _) =>
        {
            var msg = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(sampleJpeg)
            };
            msg.Content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("image/jpeg");
            return Task.FromResult(msg);
        });
        var httpFactory = new FakeHttpClientFactory(handler);

        var service = TestServices.ActorImageCacheService(client, cache, factory, maintenance, httpFactory);
        var result = await service.DownloadImageFromUrlAsync("https://example.com/actor.jpeg");

        Assert.True(result.Success);
        Assert.NotNull(result.Bytes);
        Assert.Equal("image/jpeg", result.ContentType);
        Assert.Equal(sampleJpeg.Length, result.Bytes.Length);
    }

    [Fact]
    public async Task DownloadImageFromUrlAsync_HttpRequestException_ReturnsErrorMessage()
    {
        using var factory = new TestDbContextFactory();
        var client = Substitute.For<ITestLocalLibrary>();
        var cache = Substitute.For<ILocalImageCache>();
        var maintenance = Substitute.For<IImageCacheMaintenanceService>();

        var handler = FakeHttpMessageHandler.Throwing(new HttpRequestException("Connection reset by peer"));
        var httpFactory = new FakeHttpClientFactory(handler);

        var service = TestServices.ActorImageCacheService(client, cache, factory, maintenance, httpFactory);
        var result = await service.DownloadImageFromUrlAsync("https://example.com/broken.jpg");

        Assert.False(result.Success);
        Assert.Contains("Connection reset by peer", result.ErrorMessage);
    }

    [Fact]
    public async Task GetOrCreateAsync_VariantSource_ServesStoredSource_WhenSourceExists()
    {
        using var factory = new TestDbContextFactory();
        var sourceStorageId = Guid.NewGuid();
        var tempFile = Path.GetTempFileName();
        try
        {
            await using (var db = await factory.CreateDbContextAsync())
            {
                var actor = new Actor { FirstName = "Yua", LastName = "Mikami" };
                db.Actors.Add(actor);
                await db.SaveChangesAsync();

                db.ActorImages.Add(new ActorImage
                {
                    ActorId = actor.Id,
                    Variant = ActorImageCacheService.VariantFull,
                    SourceMovieCode = ActorImageCacheService.SourceMovieCodeCustom,
                    StorageId = Guid.NewGuid(),
                    SourceStorageId = sourceStorageId,
                    SourceExtension = ".jpg",
                    CropWidth = 0.5
                });
                db.ActorImages.Add(new ActorImage
                {
                    ActorId = actor.Id,
                    Variant = ActorImageCacheService.VariantThumb,
                    SourceMovieCode = ActorImageCacheService.SourceMovieCodeCustom,
                    StorageId = Guid.NewGuid(),
                    SourceStorageId = sourceStorageId,
                    SourceExtension = ".jpg",
                    CropWidth = 0.5
                });
                await db.SaveChangesAsync();
            }

            var client = Substitute.For<ITestLocalLibrary>();
            var cache = Substitute.For<ILocalImageCache>();
            var maintenance = Substitute.For<IImageCacheMaintenanceService>();
            var dataStore = Substitute.For<IActorImageDataStore>();
            var stored = new StoredObject($"{sourceStorageId:N}.jpg", File.OpenRead(tempFile), 0, DateTimeOffset.UnixEpoch, "\"test\"");
            dataStore.OpenReadAsync(sourceStorageId, ".jpg", Arg.Any<CancellationToken>()).Returns(stored);

            var service = TestServices.ActorImageCacheService(client, cache, factory, maintenance, dataStore: dataStore);
            var result = await service.GetOrCreateAsync(1, ActorImageCacheService.VariantSource);

            Assert.Equal(ImageServingResultKind.Stored, result.Kind);
            Assert.Same(stored, result.Object);
            await stored.DisposeAsync();
        }
        finally
        {
            if (File.Exists(tempFile)) File.Delete(tempFile);
        }
    }

    [Fact]
    public async Task GetOrCreateAsync_VariantSource_FallsBackToFullPath_WhenSourceFileNotFound()
    {
        using var factory = new TestDbContextFactory();
        var thumbStorageId = Guid.NewGuid();
        var fullStorageId = Guid.NewGuid();
        var tempThumbFile = Path.GetTempFileName();
        var tempFullFile = Path.GetTempFileName();
        try
        {
            await using (var db = await factory.CreateDbContextAsync())
            {
                var actor = new Actor { FirstName = "Yua", LastName = "Mikami" };
                db.Actors.Add(actor);
                await db.SaveChangesAsync();

                db.ActorImages.Add(new ActorImage
                {
                    ActorId = actor.Id,
                    Variant = ActorImageCacheService.VariantFull,
                    SourceMovieCode = ActorImageCacheService.SourceMovieCodeCustom,
                    StorageId = fullStorageId
                });
                db.ActorImages.Add(new ActorImage
                {
                    ActorId = actor.Id,
                    Variant = ActorImageCacheService.VariantThumb,
                    SourceMovieCode = ActorImageCacheService.SourceMovieCodeCustom,
                    StorageId = thumbStorageId
                });
                await db.SaveChangesAsync();
            }

            var client = Substitute.For<ITestLocalLibrary>();
            var cache = Substitute.For<ILocalImageCache>();
            cache.GetStoragePath(thumbStorageId).Returns(tempThumbFile);
            cache.GetStoragePath(fullStorageId).Returns(tempFullFile);
            var maintenance = Substitute.For<IImageCacheMaintenanceService>();

            var service = TestServices.ActorImageCacheService(client, cache, factory, maintenance);
            var result = await service.GetOrCreateAsync(1, ActorImageCacheService.VariantSource);

            Assert.Equal(ImageServingResult.LocalFile(tempFullFile), result);
        }
        finally
        {
            if (File.Exists(tempThumbFile)) File.Delete(tempThumbFile);
            if (File.Exists(tempFullFile)) File.Delete(tempFullFile);
        }
    }

    [Theory]
    [InlineData("ABP-123")]
    [InlineData(ActorImageCacheService.SourceMovieCodeRemote)]
    [InlineData(ActorImageCacheService.SourceMovieCodeCustom)]
    public async Task SaveCustomImageAsync_DeletesPreviousSourceWhateverItsOrigin(string previousSourceCode)
    {
        using var factory = new TestDbContextFactory();
        using var cache = new TempImageCache { FlatLayout = true };
        var dataStore = Substitute.For<IActorImageDataStore>();
        var (actorId, previousSourceId) = await SeedActorWithSourcedImageAsync(factory, previousSourceCode);

        var service = TestServices.ActorImageCacheService(Substitute.For<ITestLocalLibrary>(), cache, factory,
            Substitute.For<IImageCacheMaintenanceService>(), dataStore: dataStore);
        await service.SaveCustomImageAsync(actorId, TestImages.Png(400, 400, SkiaSharp.SKColors.LimeGreen));

        await dataStore.Received(1).DeleteAsync(previousSourceId, ".png", Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task SaveCustomImageAsync_RecordsSourceExtension_SoTheSourceOpensWithoutListing()
    {
        using var factory = new TestDbContextFactory();
        using var cache = new TempImageCache { FlatLayout = true };
        var stores = new InMemoryObjectStoreProvider();
        var (actorId, _) = await SeedActorWithSourcedImageAsync(factory, "ABP-123");

        var service = TestServices.ActorImageCacheService(Substitute.For<ITestLocalLibrary>(), cache, factory,
            Substitute.For<IImageCacheMaintenanceService>(), dataStore: new ActorImageDataStore(stores, Path.Combine(Path.GetTempPath(), $"javbuddy-test-staging-{Guid.NewGuid():N}")));
        await service.SaveCustomImageAsync(actorId, TestImages.Png(400, 400, SkiaSharp.SKColors.LimeGreen));

        await using (var db = await factory.CreateDbContextAsync())
        {
            var rows = await db.ActorImages.Where(image => image.ActorId == actorId).ToListAsync();
            Assert.Equal(2, rows.Count);
            Assert.All(rows, row => Assert.Equal(".png", row.SourceExtension));
        }

        var objects = stores.Get(ObjectStoreArea.ActorImages);
        var listsBefore = objects.ListCount;
        var result = await service.GetOrCreateAsync(actorId, ActorImageCacheService.VariantSource);
        Assert.Equal(ImageServingResultKind.Stored, result.Kind);
        await result.Object!.DisposeAsync();
        Assert.Equal(listsBefore, objects.ListCount);
    }

    [Theory]
    [InlineData("ABP-123")]
    [InlineData(ActorImageCacheService.SourceMovieCodeRemote)]
    [InlineData(ActorImageCacheService.SourceMovieCodeCustom)] // custom rows whose cached files are gone get replaced
    public async Task DownloadAndCacheRemoteImageAsync_DeletesPreviousSourceWhateverItsOrigin(string previousSourceCode)
    {
        using var factory = new TestDbContextFactory();
        using var cache = new TempImageCache { FlatLayout = true };
        var dataStore = Substitute.For<IActorImageDataStore>();
        var (actorId, previousSourceId) = await SeedActorWithSourcedImageAsync(factory, previousSourceCode);
        var sampleBytes = TestImages.Png(300, 300, SkiaSharp.SKColors.LimeGreen);
        var httpFactory = new FakeHttpClientFactory(new FakeHttpMessageHandler((_, _) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(sampleBytes) })));

        var service = TestServices.ActorImageCacheService(Substitute.For<ITestLocalLibrary>(), cache, factory,
            Substitute.For<IImageCacheMaintenanceService>(), httpFactory, dataStore: dataStore);
        var (thumbPath, _) = await service.DownloadAndCacheRemoteImageAsync(actorId, "https://pics.dmm.co.jp/mono/actjpgs/araki_noa.jpg");

        Assert.NotNull(thumbPath);
        await dataStore.Received(1).DeleteAsync(previousSourceId, ".png", Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task GetOrCreateBothAsync_RestoringCustomImageFromSource_ReportsTheWrittenBytes()
    {
        using var factory = new TestDbContextFactory();
        using var cache = new TempImageCache { FlatLayout = true };
        var client = Substitute.For<ITestLocalLibrary>();
        var maintenance = Substitute.For<IImageCacheMaintenanceService>();
        var (actorId, sourceStorageId) = await SeedActorWithSourcedImageAsync(factory, ActorImageCacheService.SourceMovieCodeCustom);
        var dataStore = Substitute.For<IActorImageDataStore>();
        dataStore.ReadAsync(sourceStorageId, ".png", Arg.Any<CancellationToken>()).Returns(TestImages.Png(300, 300, SkiaSharp.SKColors.LimeGreen));
        var service = TestServices.ActorImageCacheService(client, cache, factory, maintenance, dataStore: dataStore);

        var (thumb, full) = await service.GetOrCreateBothAsync(actorId);

        Assert.NotNull(thumb);
        Assert.NotNull(full);
        maintenance.Received(1).ReportWritten(new FileInfo(thumb).Length + new FileInfo(full).Length);
    }

    // The full variant of a library portrait is the library's own file in thumbnails mode. A JPEG only decodes at eighths of
    // its size: the nearest one to a 400 px thumbnail is 275 px here.
    [Fact]
    public async Task GetOrCreateBothAsync_ThumbnailsMode_StoresOnlyTheThumbnail_AndConvertsItOnce()
    {
        using var factory = new TestDbContextFactory();
        using var cache = new TempImageCache { FlatLayout = true, Settings = new(ImageCacheMode.Thumbnails, null, null) };
        using var library = new TempImageCache();
        var sourcePath = Path.Combine(library.RootPath, "Yui Hatano.jpg");
        await File.WriteAllBytesAsync(sourcePath, TestImages.Jpeg(1480, 2200, SkiaSharp.SKColors.SteelBlue));
        await factory.AddAsync(new MovieActor { Actor = new Actor { FirstName = "Yui", LastName = "Hatano" }, Movie = new Movie { Code = "FGAN-188" } });
        var client = Substitute.For<ITestLocalLibrary>();
        client.ResolveActorImagePathAsync("FGAN-188", Arg.Any<IReadOnlyList<string>>(), Arg.Any<CancellationToken>()).Returns(sourcePath);
        var maintenance = Substitute.For<IImageCacheMaintenanceService>();
        var service = TestServices.ActorImageCacheService(client, cache, factory, maintenance);

        var first = await service.GetOrCreateBothAsync(1);
        var second = await service.GetOrCreateBothAsync(1);

        Assert.Equal(sourcePath, first.FullPath);
        Assert.Equal(first, second);
        maintenance.Received(1).ReportWritten(new FileInfo(first.ThumbPath!).Length);
        await AssertOnlyTheThumbnailIsStoredAsync(factory, cache, first.ThumbPath);
    }

    [Fact]
    public async Task DownloadAndCacheRemoteImageAsync_ThumbnailsMode_StoresOnlyTheThumbnail_AndRestoresOnlyThat()
    {
        using var factory = new TestDbContextFactory();
        using var cache = new TempImageCache { FlatLayout = true, Settings = new(ImageCacheMode.Thumbnails, null, null) };
        await factory.AddAsync(new Actor { FirstName = "Noa", LastName = "Araki" });
        var bytes = TestImages.Jpeg(1480, 2200, SkiaSharp.SKColors.SteelBlue);
        var service = TestServices.ActorImageCacheService(Substitute.For<ITestLocalLibrary>(), cache, factory, Substitute.For<IImageCacheMaintenanceService>(),
            new FakeHttpClientFactory(Responding(() => new ByteArrayContent(bytes))));

        var (thumbPath, fullPath) = await service.DownloadAndCacheRemoteImageAsync(1, "https://pics.dmm.co.jp/mono/actjpgs/araki_noa.jpg");

        Assert.Equal(thumbPath, fullPath);
        await AssertOnlyTheThumbnailIsStoredAsync(factory, cache, thumbPath);

        // As after a purge: rebuilt from the stored original, and still no larger than a thumbnail.
        File.Delete(thumbPath!);
        Assert.Equal((thumbPath, thumbPath), await service.GetOrCreateBothAsync(1));
        await AssertOnlyTheThumbnailIsStoredAsync(factory, cache, thumbPath);
    }

    [Fact]
    public async Task GetOrCreateBothAsync_ThumbnailsMode_SucceedsWhenTheOldFullSizeFileCannotBeDeleted()
    {
        using var factory = new TestDbContextFactory();
        using var cache = new TempImageCache { FlatLayout = true, Settings = new(ImageCacheMode.Thumbnails, null, null) };
        using var library = new TempImageCache();
        var sourcePath = Path.Combine(library.RootPath, "Yui Hatano.jpg");
        await File.WriteAllBytesAsync(sourcePath, TestImages.Jpeg(1480, 2200, SkiaSharp.SKColors.SteelBlue));
        var actorId = await SeedActorWithUndeletableFullImageAsync(factory, cache, "FGAN-188");
        await factory.AddAsync(new MovieActor { ActorId = actorId, Movie = new Movie { Code = "FGAN-188" } });
        var client = Substitute.For<ITestLocalLibrary>();
        client.ResolveActorImagePathAsync("FGAN-188", Arg.Any<IReadOnlyList<string>>(), Arg.Any<CancellationToken>()).Returns(sourcePath);

        var (thumbPath, fullPath) = await TestServices.ActorImageCacheService(client, cache, factory, Substitute.For<IImageCacheMaintenanceService>())
            .GetOrCreateBothAsync(actorId);

        Assert.Equal(sourcePath, fullPath);
        await AssertOnlyTheThumbnailIsStoredAsync(factory, cache, thumbPath);
    }

    [Fact]
    public async Task DownloadAndCacheRemoteImageAsync_ThumbnailsMode_SucceedsWhenTheOldFullSizeFileCannotBeDeleted()
    {
        using var factory = new TestDbContextFactory();
        using var cache = new TempImageCache { FlatLayout = true, Settings = new(ImageCacheMode.Thumbnails, null, null) };
        var actorId = await SeedActorWithUndeletableFullImageAsync(factory, cache, ActorImageCacheService.SourceMovieCodeRemote);
        var bytes = TestImages.Jpeg(1480, 2200, SkiaSharp.SKColors.SteelBlue);
        var service = TestServices.ActorImageCacheService(Substitute.For<ITestLocalLibrary>(), cache, factory, Substitute.For<IImageCacheMaintenanceService>(),
            new FakeHttpClientFactory(Responding(() => new ByteArrayContent(bytes))));

        var (thumbPath, fullPath) = await service.DownloadAndCacheRemoteImageAsync(actorId, "https://pics.dmm.co.jp/mono/actjpgs/hatano_yui.jpg");

        Assert.Equal(thumbPath, fullPath);
        await AssertOnlyTheThumbnailIsStoredAsync(factory, cache, thumbPath);
    }

    /// <summary>An actor whose stored full variant can't be deleted: its path is a directory, which File.Delete refuses on
    /// every platform, also for root.</summary>
    private static async Task<int> SeedActorWithUndeletableFullImageAsync(TestDbContextFactory factory, TempImageCache cache, string sourceMovieCode)
    {
        var storageId = Guid.NewGuid();
        await using var db = await factory.CreateDbContextAsync();
        var actor = new Actor { FirstName = "Yui", LastName = "Hatano" };
        db.Actors.Add(actor);
        await db.SaveChangesAsync();
        db.ActorImages.Add(new ActorImage { ActorId = actor.Id, Variant = ActorImageCacheService.VariantFull, StorageId = storageId, SourceMovieCode = sourceMovieCode });
        await db.SaveChangesAsync();
        Directory.CreateDirectory(cache.GetStoragePath(storageId));
        return actor.Id;
    }

    private static async Task AssertOnlyTheThumbnailIsStoredAsync(TestDbContextFactory factory, TempImageCache cache, string? thumbPath)
    {
        Assert.Equal([thumbPath!], Directory.GetFiles(cache.RootPath, "*.webp"));
        using (var thumb = SkiaSharp.SKBitmap.Decode(thumbPath)) Assert.Equal(ImageConverter.ThumbMaxEdge, thumb.Height);
        await using var db = await factory.CreateDbContextAsync();
        Assert.Equal(ActorImageCacheService.VariantThumb, Assert.Single(await db.ActorImages.ToListAsync()).Variant);
    }

    private static async Task<(int ActorId, Guid SourceStorageId)> SeedActorWithSourcedImageAsync(TestDbContextFactory factory, string sourceMovieCode)
    {
        var sourceStorageId = Guid.NewGuid();
        await using var db = await factory.CreateDbContextAsync();
        var actor = new Actor { FirstName = "Noa", LastName = "Araki" };
        db.Actors.Add(actor);
        await db.SaveChangesAsync();
        foreach (var variant in new[] { ActorImageCacheService.VariantThumb, ActorImageCacheService.VariantFull })
        {
            db.ActorImages.Add(new ActorImage
            {
                ActorId = actor.Id,
                Variant = variant,
                SourceMovieCode = sourceMovieCode,
                StorageId = Guid.NewGuid(),
                SourceStorageId = sourceStorageId,
                SourceExtension = ".png",
                SourceUrl = "https://pics.dmm.co.jp/mono/actjpgs/old.jpg",
                UpdatedAt = DateTime.UtcNow
            });
        }
        await db.SaveChangesAsync();
        return (actor.Id, sourceStorageId);
    }

    [Theory]
    [MemberData(nameof(TestImages.Unconvertible), MemberType = typeof(TestImages))]
    public async Task GetOrCreateAsync_ALibraryPortraitThatCantBeConverted_IsNotFound_ButAFailureForTheTask(byte[] image)
    {
        using var factory = new TestDbContextFactory();
        using var cache = new TempImageCache();
        var actorId = await AddActorWithAMovieAsync(factory);
        var path = Path.Combine(cache.RootPath, "portrait.jpg");
        await File.WriteAllBytesAsync(path, image);
        var library = Substitute.For<ITestLocalLibrary>();
        library.ResolveActorImagePathAsync(default!, Arg.Any<IReadOnlyList<string>>(), default).ReturnsForAnyArgs(path);
        var logger = new ListLogger<ActorImageCacheService>();
        var service = TestServices.ActorImageCacheService(library, cache, factory, Substitute.For<IImageCacheMaintenanceService>(), logger: logger);

        Assert.Equal(ImageServingResultKind.NotFound, (await service.GetOrCreateAsync(actorId, ActorImageCacheService.VariantThumb)).Kind);

        // One names the file, the other the actor left without a portrait.
        var warnings = logger.Entries.Where(entry => entry.Level == LogLevel.Warning).ToList();
        Assert.Equal(2, warnings.Count);
        Assert.Contains(path, warnings[0].Message);
        Assert.All(warnings, warning => Assert.Null(warning.Exception));
        await Assert.ThrowsAnyAsync<UnconvertibleImageException>(() => service.GetOrCreateBothAsync(actorId));
    }

    [Theory]
    [MemberData(nameof(UnconvertibleStoredPortraits))]
    public async Task GetOrCreateAsync_AStoredPortraitThatCantBeConverted_ServesWhatIsCached_AndKeepsTheOriginal(string sourceMovieCode, byte[] image)
    {
        using var factory = new TestDbContextFactory();
        using var cache = new TempImageCache();
        var (actorId, sourceId) = await SeedActorWithSourcedImageAsync(factory, sourceMovieCode);
        var store = TestServices.ActorImageDataStore();
        await store.StageAsync(sourceId, new MemoryStream(image), ".png");
        await store.CommitAsync(sourceId);
        var service = TestServices.ActorImageCacheService(LibraryWithoutActorImages(), cache, factory, Substitute.For<IImageCacheMaintenanceService>(), dataStore: store);

        Assert.Equal(ImageServingResultKind.NotFound, (await service.GetOrCreateAsync(actorId, ActorImageCacheService.VariantThumb)).Kind);

        // The cache cleanup removes files one by one, so the thumb can outlast the full image.
        await using var db = await factory.CreateDbContextAsync();
        var thumb = await db.ActorImages.SingleAsync(row => row.Variant == ActorImageCacheService.VariantThumb);
        var thumbPath = cache.GetStoragePath(thumb.StorageId);
        Directory.CreateDirectory(Path.GetDirectoryName(thumbPath)!);
        await File.WriteAllBytesAsync(thumbPath, [1]);
        service = TestServices.ActorImageCacheService(LibraryWithoutActorImages(), cache, factory, Substitute.For<IImageCacheMaintenanceService>(), dataStore: store);

        Assert.Equal(thumbPath, (await service.GetOrCreateAsync(actorId, ActorImageCacheService.VariantFull)).FilePath);
        Assert.NotNull(await store.ReadAsync(sourceId, ".png"));
    }

    [Fact]
    public async Task GetOrCreateAsync_AnUploadedPortraitThatCantBeConverted_IsNotReplacedByALibraryPicture()
    {
        using var factory = new TestDbContextFactory();
        using var cache = new TempImageCache();
        var (actorId, sourceId) = await SeedActorWithSourcedImageAsync(factory, ActorImageCacheService.SourceMovieCodeCustom);
        await factory.AddAsync(new MovieActor { ActorId = actorId, MovieId = (await factory.AddAsync(new Movie { Code = "ABC-123" })).Id });
        var store = TestServices.ActorImageDataStore();
        await store.StageAsync(sourceId, new MemoryStream([1, 2, 3, 4]), ".png");
        await store.CommitAsync(sourceId);
        var path = Path.Combine(cache.RootPath, "portrait.png");
        await File.WriteAllBytesAsync(path, TestImages.Png(300, 300));
        var library = Substitute.For<ITestLocalLibrary>();
        library.ResolveActorImagePathAsync(default!, Arg.Any<IReadOnlyList<string>>(), default).ReturnsForAnyArgs(path);
        var service = TestServices.ActorImageCacheService(library, cache, factory, Substitute.For<IImageCacheMaintenanceService>(), dataStore: store);

        Assert.Equal(ImageServingResultKind.NotFound, (await service.GetOrCreateAsync(actorId, ActorImageCacheService.VariantThumb)).Kind);

        await using var db = await factory.CreateDbContextAsync();
        Assert.All(await db.ActorImages.ToListAsync(), row => Assert.Equal((ActorImageCacheService.SourceMovieCodeCustom, sourceId), (row.SourceMovieCode, row.SourceStorageId)));
        Assert.NotNull(await store.ReadAsync(sourceId, ".png"));
    }

    // #795: the newest movie's file is tried first, and ended the search.
    [Theory]
    [MemberData(nameof(TestImages.Unconvertible), MemberType = typeof(TestImages))]
    public async Task GetOrCreateAsync_ALibraryPortraitThatCantBeConverted_IsPassedOverForTheNextMovies(byte[] image)
    {
        using var factory = new TestDbContextFactory();
        using var cache = new TempImageCache();
        var (actorId, library) = await AddActorWithPortraitsAsync(factory, cache, image, TestImages.Png(300, 300));
        var logger = new ListLogger<ActorImageCacheService>();
        var service = TestServices.ActorImageCacheService(library, cache, factory, Substitute.For<IImageCacheMaintenanceService>(), logger: logger);

        var result = await service.GetOrCreateAsync(actorId, ActorImageCacheService.VariantThumb);

        Assert.True(File.Exists(result.FilePath));
        Assert.False(result.IsStandIn);
        Assert.Contains("0.png", Assert.Single(logger.Entries, entry => entry.Level == LogLevel.Warning).Message);
        await using var db = await factory.CreateDbContextAsync();
        Assert.All(await db.ActorImages.ToListAsync(), row => Assert.Equal("ABC-001", row.SourceMovieCode));
        // The next scan finds it up to date, not to be converted again.
        var written = File.GetLastWriteTimeUtc(result.FilePath!);
        Assert.Equal(result.FilePath, (await service.GetOrCreateBothAsync(actorId)).ThumbPath);
        Assert.Equal(written, File.GetLastWriteTimeUtc(result.FilePath!));
    }

    [Theory]
    [InlineData(ImageCacheMode.LocalMovies)]
    [InlineData(ImageCacheMode.Thumbnails)]
    public async Task GetOrCreateAsync_ALibraryPortraitThatCantBeConverted_IsPassedOverForTheDownloadedOne(ImageCacheMode mode)
    {
        using var factory = new TestDbContextFactory();
        using var cache = new TempImageCache { Settings = new(mode, null, null) };
        var (actorId, sourceId) = await SeedActorWithSourcedImageAsync(factory, ActorImageCacheService.SourceMovieCodeRemote);
        var library = await AddPortraitsAsync(factory, cache, actorId, [1, 2, 3, 4]);
        var store = TestServices.ActorImageDataStore();
        await store.StageAsync(sourceId, new MemoryStream(TestImages.Png(300, 300)), ".png");
        await store.CommitAsync(sourceId);
        var service = TestServices.ActorImageCacheService(library, cache, factory, Substitute.For<IImageCacheMaintenanceService>(), dataStore: store);

        var result = await service.GetOrCreateAsync(actorId, ActorImageCacheService.VariantThumb);

        Assert.True(File.Exists(result.FilePath));
        await using var db = await factory.CreateDbContextAsync();
        Assert.All(await db.ActorImages.ToListAsync(), row => Assert.Equal((ActorImageCacheService.SourceMovieCodeRemote, sourceId), (row.SourceMovieCode, row.SourceStorageId)));
        // With its cached files there, it is used as it is.
        Assert.Equal(result.FilePath, (await service.GetOrCreateBothAsync(actorId)).ThumbPath);
    }

    [Fact]
    public async Task GetOrCreateBothAsync_WithOnlyPortraitsThatCantBeConverted_Fails_AndKeepsTheStoredOriginal()
    {
        using var factory = new TestDbContextFactory();
        using var cache = new TempImageCache();
        var (actorId, sourceId) = await SeedActorWithSourcedImageAsync(factory, ActorImageCacheService.SourceMovieCodeRemote);
        var library = await AddPortraitsAsync(factory, cache, actorId, [1, 2, 3, 4], TestImages.PngHeaderOnly(30_000, 30_000));
        var store = TestServices.ActorImageDataStore();
        await store.StageAsync(sourceId, new MemoryStream([5, 6, 7, 8]), ".png");
        await store.CommitAsync(sourceId);
        var logger = new ListLogger<ActorImageCacheService>();
        var service = TestServices.ActorImageCacheService(library, cache, factory, Substitute.For<IImageCacheMaintenanceService>(), dataStore: store, logger: logger);

        await Assert.ThrowsAnyAsync<UnconvertibleImageException>(() => service.GetOrCreateBothAsync(actorId));

        Assert.Equal(3, logger.Entries.Count(entry => entry.Level == LogLevel.Warning));
        Assert.NotNull(await store.ReadAsync(sourceId, ".png"));
    }

    // Another movie's picture would take its place, and its stored original would be deleted.
    [Fact]
    public async Task GetOrCreateBothAsync_WhenTheFileOfTheCachedPortraitGoesBad_KeepsThatPortrait()
    {
        using var factory = new TestDbContextFactory();
        using var cache = new TempImageCache();
        var (actorId, library) = await AddActorWithPortraitsAsync(factory, cache, TestImages.Png(300, 300), TestImages.Png(200, 200));
        var store = TestServices.ActorImageDataStore();
        var service = TestServices.ActorImageCacheService(library, cache, factory, Substitute.For<IImageCacheMaintenanceService>(), dataStore: store);
        var (thumbPath, _) = await service.GetOrCreateBothAsync(actorId);
        var cached = await File.ReadAllBytesAsync(thumbPath!);
        await File.WriteAllBytesAsync(Path.Combine(cache.RootPath, "0.png"), [1, 2, 3, 4]);

        await Assert.ThrowsAnyAsync<UnconvertibleImageException>(() => service.GetOrCreateBothAsync(actorId));

        Assert.Equal(cached, await File.ReadAllBytesAsync(thumbPath!));
        await using (var db = await factory.CreateDbContextAsync())
        {
            var row = await db.ActorImages.FirstAsync();
            Assert.Equal("ABC-000", row.SourceMovieCode);
            Assert.NotNull(await store.ReadAsync(row.SourceStorageId!.Value, row.SourceExtension));
        }

        // With its cached files gone, a usable portrait is better than none.
        foreach (var file in Directory.GetFiles(cache.RootPath, "*.webp", SearchOption.AllDirectories)) File.Delete(file);
        Assert.True(File.Exists((await service.GetOrCreateBothAsync(actorId)).ThumbPath));
        await using var after = await factory.CreateDbContextAsync();
        Assert.All(await after.ActorImages.ToListAsync(), row => Assert.Equal("ABC-001", row.SourceMovieCode));
    }

    private static async Task<(int ActorId, ITestLocalLibrary Library)> AddActorWithPortraitsAsync(TestDbContextFactory factory, TempImageCache cache, params byte[][] images)
    {
        var actor = await factory.AddAsync(new Actor { FirstName = "Noa", LastName = "Araki" });
        return (actor.Id, await AddPortraitsAsync(factory, cache, actor.Id, images));
    }

    /// <summary>A movie of the actor's for each of these portraits, ABC-000 with the first one being the newest.</summary>
    private static async Task<ITestLocalLibrary> AddPortraitsAsync(TestDbContextFactory factory, TempImageCache cache, int actorId, params byte[][] images)
    {
        var library = Substitute.For<ITestLocalLibrary>();
        for (var i = 0; i < images.Length; i++)
        {
            var code = $"ABC-00{i}";
            var path = Path.Combine(cache.RootPath, $"{i}.png");
            await File.WriteAllBytesAsync(path, images[i]);
            var movie = await factory.AddAsync(new Movie { Code = code, CreatedAt = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddDays(-i) });
            await factory.AddAsync(new MovieActor { ActorId = actorId, MovieId = movie.Id });
            library.ResolveActorImagePathAsync(code, Arg.Any<IReadOnlyList<string>>(), Arg.Any<CancellationToken>()).Returns(path);
        }
        return library;
    }

    public static TheoryData<string, byte[]> UnconvertibleStoredPortraits
    {
        get
        {
            var data = new TheoryData<string, byte[]>();
            foreach (var image in TestImages.Unconvertible)
            {
                data.Add(ActorImageCacheService.SourceMovieCodeCustom, image);
                data.Add(ActorImageCacheService.SourceMovieCodeRemote, image);
            }
            return data;
        }
    }

    private static ActorImageCacheService DownloadService(TestDbContextFactory factory, HttpMessageHandler handler, ImageUploadSettings? uploadSettings = null) =>
        TestServices.ActorImageCacheService(Substitute.For<ITestLocalLibrary>(), Substitute.For<ILocalImageCache>(), factory,
            Substitute.For<IImageCacheMaintenanceService>(), new FakeHttpClientFactory(handler), uploadSettings: uploadSettings);

    private static FakeHttpMessageHandler Responding(Func<HttpContent> content) =>
        new((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = content() }));

    [Fact]
    public async Task DownloadImageFromUrlAsync_ValidImageWithoutContentLength_Succeeds()
    {
        var png = TestImages.Png(4, 4, SkiaSharp.SKColors.Red);
        using var factory = new TestDbContextFactory();
        var service = DownloadService(factory, Responding(() => new StreamContent(new ControlledStream(png))));

        var result = await service.DownloadImageFromUrlAsync("https://example.com/photo.png");

        Assert.True(result.Success);
        Assert.Equal("image/png", result.ContentType);
        Assert.Equal(png, result.Bytes);
    }

    [Fact]
    public async Task DownloadImageFromUrlAsync_MalformedImage_ReturnsCorruptedError()
    {
        using var factory = new TestDbContextFactory();
        var service = DownloadService(factory, Responding(() => new ByteArrayContent("not an image"u8.ToArray())));

        var result = await service.DownloadImageFromUrlAsync("https://example.com/photo.png");

        Assert.False(result.Success);
        Assert.Equal("Unsupported or corrupted image file. Please provide a valid JPEG, PNG, or WebP image.", result.ErrorMessage);
    }

    [Fact]
    public async Task DownloadImageFromUrlAsync_EmptyBody_ReturnsEmptyError()
    {
        using var factory = new TestDbContextFactory();
        var service = DownloadService(factory, Responding(() => new ByteArrayContent([])));

        var result = await service.DownloadImageFromUrlAsync("https://example.com/photo.png");

        Assert.Equal("The downloaded image was empty.", result.ErrorMessage);
    }

    [Fact]
    public async Task DownloadImageFromUrlAsync_DeclaredOversize_ReturnsSizeError()
    {
        using var factory = new TestDbContextFactory();
        var service = DownloadService(factory, Responding(() => new ByteArrayContent(new byte[1024 * 1024 + 1])), new ImageUploadSettings(MaxSizeMb: 1));

        var result = await service.DownloadImageFromUrlAsync("https://example.com/photo.png");

        Assert.Equal("Image size exceeds 1 MB limit.", result.ErrorMessage);
    }

    [Fact]
    public async Task DownloadImageFromUrlAsync_ChunkedOversize_ReturnsSizeError()
    {
        using var factory = new TestDbContextFactory();
        var service = DownloadService(factory, Responding(() => new StreamContent(new ControlledStream(new byte[1024 * 1024 + 1]))), new ImageUploadSettings(MaxSizeMb: 1));

        var result = await service.DownloadImageFromUrlAsync("https://example.com/photo.png");

        Assert.Equal("Image size exceeds 1 MB limit.", result.ErrorMessage);
    }

    [Fact]
    public async Task DownloadImageFromUrlAsync_Timeout_ReturnsTimeoutError()
    {
        using var factory = new TestDbContextFactory();
        var service = DownloadService(factory, FakeHttpMessageHandler.Throwing(new TaskCanceledException("timed out")));

        var result = await service.DownloadImageFromUrlAsync("https://example.com/photo.png");

        Assert.Equal("Request timed out while downloading the image.", result.ErrorMessage);
    }

    [Fact]
    public async Task DownloadImageFromUrlAsync_MidStreamFailure_ReturnsReadError()
    {
        using var factory = new TestDbContextFactory();
        var service = DownloadService(factory, Responding(() => new StreamContent(new ControlledStream(new byte[10], ControlledStream.AfterData.Throw))));

        var result = await service.DownloadImageFromUrlAsync("https://example.com/photo.png");

        Assert.Equal("Error reading image content: connection reset mid-stream", result.ErrorMessage);
    }

    [Fact]
    public async Task DownloadImageFromUrlAsync_CallerCancelledMidStream_Propagates()
    {
        using var factory = new TestDbContextFactory();
        var service = DownloadService(factory, Responding(() => new StreamContent(new ControlledStream(new byte[10], ControlledStream.AfterData.BlockUntilCancelled))));
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(50));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => service.DownloadImageFromUrlAsync("https://example.com/photo.png", cts.Token));
    }

    [Fact]
    public async Task DownloadImageFromUrlAsync_CallerCancelledBeforeResponse_Propagates()
    {
        using var factory = new TestDbContextFactory();
        var service = DownloadService(factory, new FakeHttpMessageHandler(async (_, token) =>
        {
            await Task.Delay(Timeout.Infinite, token);
            return new HttpResponseMessage(HttpStatusCode.OK);
        }));
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(50));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => service.DownloadImageFromUrlAsync("https://example.com/photo.png", cts.Token));
    }

    [Fact]
    public async Task DownloadImageFromUrlAsync_UsesTheGuardedImportClient()
    {
        using var factory = new TestDbContextFactory();
        var http = Substitute.For<IHttpClientFactory>();
        http.CreateClient(Arg.Any<string>()).Returns(_ => new HttpClient(new FakeHttpMessageHandler((_, _) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent([1, 2, 3]) }))));
        var service = TestServices.ActorImageCacheService(Substitute.For<ITestLocalLibrary>(), Substitute.For<ILocalImageCache>(), factory,
            Substitute.For<IImageCacheMaintenanceService>(), http);

        await service.DownloadImageFromUrlAsync("https://example.com/a.jpg");

        http.Received(1).CreateClient(RemoteImageDownloader.ImportClientName);
    }

    [Fact]
    public async Task DownloadAndCacheRemoteImageAsync_UsesTheGuardedImportClient()
    {
        using var factory = new TestDbContextFactory();
        using var cache = new TempImageCache { FlatLayout = true };
        var actorId = (await factory.AddAsync(new Actor { FirstName = "Noa", LastName = "Araki" })).Id;
        var sampleBytes = TestImages.Png(300, 300, SkiaSharp.SKColors.LimeGreen);
        var http = Substitute.For<IHttpClientFactory>();
        http.CreateClient(Arg.Any<string>()).Returns(_ => new HttpClient(new FakeHttpMessageHandler((_, _) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(sampleBytes) }))));
        var service = TestServices.ActorImageCacheService(Substitute.For<ITestLocalLibrary>(), cache, factory,
            Substitute.For<IImageCacheMaintenanceService>(), http);

        await service.DownloadAndCacheRemoteImageAsync(actorId, "https://pics.dmm.co.jp/mono/actjpgs/araki_noa.jpg");

        http.Received(1).CreateClient(RemoteImageDownloader.ImportClientName);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task DeletingAPortrait_WhenItsRowsCantBeDeleted_KeepsTheStoredOriginal(bool customOnly)
    {
        var refuse = new RefusingSaves();
        using var factory = new TestDbContextFactory(refuse);
        var actor = new Actor { FirstName = "Yui" };
        await using (var db = await factory.CreateDbContextAsync())
        {
            db.Actors.Add(actor);
            await db.SaveChangesAsync();
            db.ActorImages.Add(new ActorImage { ActorId = actor.Id, Variant = "thumb", SourceMovieCode = ActorImageCacheService.SourceMovieCodeCustom, StorageId = Guid.NewGuid(), SourceStorageId = Guid.NewGuid(), SourceExtension = ".jpg" });
            await db.SaveChangesAsync();
        }
        var store = Substitute.For<IActorImageDataStore>();
        var cache = Substitute.For<ILocalImageCache>();
        cache.GetStoragePath(Arg.Any<Guid>()).Returns(call => Path.Combine(Path.GetTempPath(), $"no-such-image-{call.Arg<Guid>():N}"));
        var service = TestServices.ActorImageCacheService(Substitute.For<ITestLocalLibrary>(), cache, factory, Substitute.For<IImageCacheMaintenanceService>(), dataStore: store);
        Task Delete() => customOnly ? service.DeleteCustomImageAsync(actor.Id) : DeleteAllAsync();
        async Task DeleteAllAsync()
        {
            await using var db = await factory.CreateDbContextAsync();
            var discarded = await service.RemoveAllForActorAsync(db, actor.Id);
            await db.SaveChangesAsync();
            await service.DeleteFilesAsync(discarded);
        }

        refuse.On = true;
        await Assert.ThrowsAsync<DatabaseMaintenanceException>(Delete);
        Assert.Empty(store.ReceivedCalls());

        refuse.On = false;
        await Delete();
        Assert.Single(store.ReceivedCalls());
    }

    /// <summary>What a merge does with the images: in one save, then the files.</summary>
    private static async Task TransferAsync(TestDbContextFactory factory, ActorImageCacheService service, int sourceId, int targetId)
    {
        await using var db = await factory.CreateDbContextAsync();
        var discarded = await service.TransferImagesAsync(db, sourceId, targetId);
        await db.SaveChangesAsync();
        await service.DeleteFilesAsync(discarded);
    }

    private sealed class RefusingSaves : Microsoft.EntityFrameworkCore.Diagnostics.SaveChangesInterceptor
    {
        public bool On { get; set; }

        public override ValueTask<Microsoft.EntityFrameworkCore.Diagnostics.InterceptionResult<int>> SavingChangesAsync(
            Microsoft.EntityFrameworkCore.Diagnostics.DbContextEventData eventData, Microsoft.EntityFrameworkCore.Diagnostics.InterceptionResult<int> result, CancellationToken cancellationToken = default) =>
            On ? throw new DatabaseMaintenanceException() : ValueTask.FromResult(result);
    }
}
