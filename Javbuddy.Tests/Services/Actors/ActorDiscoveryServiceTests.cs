using Javbuddy.Models;
using Javbuddy.Services.Actors;
using Javbuddy.Services.Images;
using Javbuddy.Services.Infrastructure;
using Javbuddy.Services.LocalLibrary;
using Javbuddy.Services.Tasks;
using Javbuddy.Tests.TestSupport;
using Microsoft.EntityFrameworkCore;
using NSubstitute;

namespace Javbuddy.Tests.Services.Actors;

public class ActorDiscoveryServiceTests
{
    [Fact]
    public async Task ScanThenImport_DiscoversNewActorsWithJapaneseKanjiAndDownloadsRemoteImageAtImportTime()
    {
        using var factory = new TestDbContextFactory();
        await factory.AddAsync(new Movie { Code = "SIVR-505", MetaActresses = "Araki Noa" });

        var localLibraryClient = Substitute.For<ITestLocalLibrary>();
        localLibraryClient.GetMovieActorsAsync("SIVR-505", Arg.Any<CancellationToken>())
            .Returns([
                new LocalActorMetadata
                {
                    Name = "Araki Noa",
                    AltName = "新木希空",
                    Thumb = "https://pics.dmm.co.jp/mono/actjpgs/araki_noa.jpg"
                }
            ]);
        localLibraryClient.ResolveActorImagePathAsync("SIVR-505", Arg.Any<IReadOnlyList<string>>(), Arg.Any<CancellationToken>())
            .Returns((string?)null);

        var imageCacheService = Substitute.For<IActorImageCacheService>();
        imageCacheService.GetOrCreateBothAsync(Arg.Any<int>(), Arg.Any<CancellationToken>())
            .Returns(((string?)null, (string?)null));
        imageCacheService.DownloadAndCacheRemoteImageAsync(Arg.Any<int>(), Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(("/cache/thumb.webp", "/cache/full.webp"));

        var service = TestServices.ActorDiscoveryService(factory, localLibraryClient, localLibraryClient, imageCacheService);
        var scan = await service.ScanFromMoviesAsync();
        var result = await service.ImportCandidatesAsync(scan.Candidates);

        Assert.Equal(1, scan.TotalFound);
        Assert.Equal(0, scan.AlreadyTracked);
        Assert.Equal(1, result.ImportedCount);
        Assert.Equal(1, result.ImagesCached);
        Assert.Equal(["Araki Noa"], result.ImportedNames);

        await using var verifyDb = await factory.CreateDbContextAsync();
        var actor = await verifyDb.Actors.Include(a => a.MovieActors).SingleAsync();
        Assert.Equal("Noa", actor.FirstName);
        Assert.Equal("Araki", actor.LastName);
        Assert.Equal("新木希空", actor.JapaneseNameKanji);

        await imageCacheService.Received(1).DownloadAndCacheRemoteImageAsync(actor.Id, "https://pics.dmm.co.jp/mono/actjpgs/araki_noa.jpg", Arg.Any<CancellationToken>());

        var link = Assert.Single(actor.MovieActors);
        Assert.Equal("SIVR-505", (await verifyDb.Movies.FindAsync(link.MovieId))!.Code);
    }

    [Fact]
    public async Task ScanFromMoviesAsync_DoesNotDuplicateExistingActorMatchedByJapaneseName_AndEnrichesMissingMetadata()
    {
        using var factory = new TestDbContextFactory();
        await factory.AddRangeAsync(
            new Actor { FirstName = "Noa", LastName = "Araki" }, // Missing Kanji
            new Movie { Code = "SIVR-505", MetaActresses = "新木希空" });

        var localLibraryClient = Substitute.For<ITestLocalLibrary>();
        localLibraryClient.GetMovieActorsAsync("SIVR-505", Arg.Any<CancellationToken>())
            .Returns([
                new LocalActorMetadata
                {
                    Name = "新木希空",
                    AltName = "Araki Noa",
                    Thumb = "https://pics.dmm.co.jp/mono/actjpgs/araki_noa.jpg"
                }
            ]);
        localLibraryClient.ResolveActorImagePathAsync("SIVR-505", Arg.Any<IReadOnlyList<string>>(), Arg.Any<CancellationToken>())
            .Returns((string?)null);

        var imageCacheService = Substitute.For<IActorImageCacheService>();
        imageCacheService.GetOrCreateBothAsync(Arg.Any<int>(), Arg.Any<CancellationToken>())
            .Returns(((string?)null, (string?)null));

        var service = TestServices.ActorDiscoveryService(factory, localLibraryClient, localLibraryClient, imageCacheService);
        var scan = await service.ScanFromMoviesAsync();

        Assert.Equal(1, scan.TotalFound);
        Assert.Equal(1, scan.AlreadyTracked);
        Assert.Empty(scan.Candidates);

        await using var verifyDb = await factory.CreateDbContextAsync();
        var actor = await verifyDb.Actors.Include(a => a.MovieActors).SingleAsync();
        Assert.Equal("Noa", actor.FirstName);
        Assert.Equal("Araki", actor.LastName);
        Assert.Equal("新木希空", actor.JapaneseNameKanji);
        Assert.Single(actor.MovieActors);
    }

    [Fact]
    public async Task ScanThenImport_DoesNotDownloadRemoteImage_WhenLocalActorImageFileExists()
    {
        using var factory = new TestDbContextFactory();
        await factory.AddAsync(new Movie { Code = "SIVR-505", MetaActresses = "Araki Noa" });

        var localLibraryClient = Substitute.For<ITestLocalLibrary>();
        localLibraryClient.GetMovieActorsAsync("SIVR-505", Arg.Any<CancellationToken>())
            .Returns([
                new LocalActorMetadata
                {
                    Name = "Araki Noa",
                    Thumb = "https://pics.dmm.co.jp/mono/actjpgs/araki_noa.jpg"
                }
            ]);
        // A local file exists in .actors/
        localLibraryClient.ResolveActorImagePathAsync("SIVR-505", Arg.Any<IReadOnlyList<string>>(), Arg.Any<CancellationToken>())
            .Returns("/media/SIVR-505/.actors/Araki Noa.jpg");

        var imageCacheService = Substitute.For<IActorImageCacheService>();
        imageCacheService.GetOrCreateBothAsync(Arg.Any<int>(), Arg.Any<CancellationToken>())
            .Returns(("/cache/thumb.webp", "/cache/full.webp"));

        var service = TestServices.ActorDiscoveryService(factory, localLibraryClient, localLibraryClient, imageCacheService);
        var scan = await service.ScanFromMoviesAsync();
        var result = await service.ImportCandidatesAsync(scan.Candidates);

        Assert.Equal(1, result.ImportedCount);
        Assert.Equal(1, result.ImagesCached);

        // Remote download should NOT be called when local image exists
        await imageCacheService.DidNotReceive().DownloadAndCacheRemoteImageAsync(Arg.Any<int>(), Arg.Any<string>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ScanFromMoviesAsync_MatchesExistingActorByAlias_DoesNotCreateDuplicate()
    {
        using var factory = new TestDbContextFactory();
        var actor = new Actor { FirstName = "Yua", LastName = "Mikami" };
        actor.Aliases.Add(new ActorAlias { Name = "Alternate Stage Name" });
        await factory.AddRangeAsync(actor, new Movie { Code = "MOV-999", MetaActresses = "Alternate Stage Name" });

        var localLibraryClient = Substitute.For<ITestLocalLibrary>();
        localLibraryClient.GetMovieActorsAsync("MOV-999", Arg.Any<CancellationToken>())
            .Returns([]);
        localLibraryClient.ResolveActorImagePathAsync(Arg.Any<string>(), Arg.Any<IReadOnlyList<string>>(), Arg.Any<CancellationToken>())
            .Returns((string?)null);

        var imageCacheService = Substitute.For<IActorImageCacheService>();
        imageCacheService.GetOrCreateBothAsync(Arg.Any<int>(), Arg.Any<CancellationToken>())
            .Returns(((string?)null, (string?)null));

        var service = TestServices.ActorDiscoveryService(factory, localLibraryClient, localLibraryClient, imageCacheService);
        var scan = await service.ScanFromMoviesAsync();

        Assert.Equal(1, scan.AlreadyTracked);
        Assert.Empty(scan.Candidates);

        await using var verifyDb = await factory.CreateDbContextAsync();
        var actors = await verifyDb.Actors.ToListAsync();
        Assert.Single(actors);
        Assert.Equal("Yua", actors[0].FirstName);
        Assert.Equal("Mikami", actors[0].LastName);
    }

    [Fact]
    public async Task ScanFromMoviesAsync_ReturnsCandidates_WithoutWritingToDatabase()
    {
        using var factory = new TestDbContextFactory();
        await factory.AddAsync(new Movie { Code = "SIVR-505", MetaActresses = "Araki Noa" });

        var localLibraryClient = Substitute.For<ITestLocalLibrary>();
        localLibraryClient.GetMovieActorsAsync("SIVR-505", Arg.Any<CancellationToken>())
            .Returns([
                new LocalActorMetadata
                {
                    Name = "Araki Noa",
                    AltName = "新木希空",
                    Thumb = "https://example.com/thumb.jpg"
                }
            ]);
        localLibraryClient.ResolveActorImagePathAsync(Arg.Any<string>(), Arg.Any<IReadOnlyList<string>>(), Arg.Any<CancellationToken>())
            .Returns((string?)null);

        var imageCacheService = Substitute.For<IActorImageCacheService>();
        var service = TestServices.ActorDiscoveryService(factory, localLibraryClient, localLibraryClient, imageCacheService);

        var scan = await service.ScanFromMoviesAsync();

        Assert.Equal(1, scan.TotalFound);
        Assert.Equal(0, scan.AlreadyTracked);
        var candidate = Assert.Single(scan.Candidates);
        Assert.Equal("Araki Noa", candidate.DisplayName);
        Assert.Equal("新木希空", candidate.JapaneseKanji);

        // Verify DB was NOT mutated with new actors
        await using var verifyDb = await factory.CreateDbContextAsync();
        Assert.Empty(await verifyDb.Actors.ToListAsync());
    }

    [Fact]
    public async Task ScanFromMoviesAsync_ConsolidatesCandidatesSharingAnyName_AcrossManyMovies()
    {
        using var factory = new TestDbContextFactory();
        await using (var db = await factory.CreateDbContextAsync())
        {
            db.Movies.AddRange(
                new Movie { Code = "AAA-001" },
                new Movie { Code = "AAA-002" },
                new Movie { Code = "AAA-003" },
                new Movie { Code = "AAA-004" });
            for (var i = 0; i < 300; i++) db.Movies.Add(new Movie { Code = $"BBB-{i:000}" });
            await db.SaveChangesAsync();
        }

        var localLibraryClient = Substitute.For<ITestLocalLibrary>();
        localLibraryClient.GetMovieActorsAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns([]);
        // The kanji alone links the first two movies' entries; a reversed name links the third; the fourth is unrelated.
        localLibraryClient.GetMovieActorsAsync("AAA-001", Arg.Any<CancellationToken>())
            .Returns([new LocalActorMetadata { Name = "Yua Mikami", AltName = "三上悠亜" }]);
        localLibraryClient.GetMovieActorsAsync("AAA-002", Arg.Any<CancellationToken>())
            .Returns([new LocalActorMetadata { Name = "三上悠亜" }]);
        localLibraryClient.GetMovieActorsAsync("AAA-003", Arg.Any<CancellationToken>())
            .Returns([new LocalActorMetadata { Name = "Mikami Yua" }]);
        localLibraryClient.GetMovieActorsAsync("AAA-004", Arg.Any<CancellationToken>())
            .Returns([new LocalActorMetadata { Name = "Someone Else" }]);
        localLibraryClient.ResolveActorImagePathAsync(Arg.Any<string>(), Arg.Any<IReadOnlyList<string>>(), Arg.Any<CancellationToken>())
            .Returns((string?)null);

        var service = TestServices.ActorDiscoveryService(factory, localLibraryClient, localLibraryClient, Substitute.For<IActorImageCacheService>());
        var scan = await service.ScanFromMoviesAsync();

        Assert.Equal(2, scan.TotalFound);
        var yua = Assert.Single(scan.Candidates, c => c.JapaneseKanji == "三上悠亜");
        Assert.Equal(["AAA-001", "AAA-002", "AAA-003"], yua.MovieCodes.Order());
    }

    [Fact]
    public async Task ImportCandidatesAsync_DoesNotSearchAgainForAHeadshotTheScanAlreadyFound()
    {
        using var factory = new TestDbContextFactory();
        await factory.AddAsync(new Movie { Code = "SIVR-505", MetaActresses = "Araki Noa" });

        var candidate = DiscoveredActorCandidate.FromName("Araki Noa", "SIVR-505");
        candidate.HasLocalHeadshot = true;
        candidate.LocalHeadshotMovieCode = "SIVR-505";

        var localLibraryClient = Substitute.For<ITestLocalLibrary>();
        var imageCacheService = Substitute.For<IActorImageCacheService>();
        imageCacheService.GetOrCreateBothAsync(Arg.Any<int>(), Arg.Any<CancellationToken>())
            .Returns(("/cache/thumb.webp", "/cache/full.webp"));

        var result = await TestServices.ActorDiscoveryService(factory, localLibraryClient, localLibraryClient, imageCacheService).ImportCandidatesAsync([candidate]);

        Assert.Equal(1, result.ImagesCached);
        await localLibraryClient.DidNotReceive().ResolveActorImagePathAsync(Arg.Any<string>(), Arg.Any<IReadOnlyList<string>>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ImportCandidatesAsync_ImportsOnlySelectedCandidates()
    {
        using var factory = new TestDbContextFactory();
        await factory.AddAsync(new Movie { Code = "SIVR-505", MetaActresses = "Araki Noa, Second Actress" });

        var candidate1 = DiscoveredActorCandidate.FromName("Araki Noa", "SIVR-505");
        candidate1.JapaneseKanji = "新木希空";
        candidate1.Thumb = "https://example.com/thumb.jpg";

        var candidate2 = DiscoveredActorCandidate.FromName("Second Actress", "SIVR-505");

        var localLibraryClient = Substitute.For<ITestLocalLibrary>();
        localLibraryClient.ResolveActorImagePathAsync(Arg.Any<string>(), Arg.Any<IReadOnlyList<string>>(), Arg.Any<CancellationToken>())
            .Returns((string?)null);

        var imageCacheService = Substitute.For<IActorImageCacheService>();
        imageCacheService.GetOrCreateBothAsync(Arg.Any<int>(), Arg.Any<CancellationToken>())
            .Returns(((string?)null, (string?)null));

        var service = TestServices.ActorDiscoveryService(factory, localLibraryClient, localLibraryClient, imageCacheService);

        // Import only candidate 1
        var importResult = await service.ImportCandidatesAsync([candidate1]);

        Assert.Equal(1, importResult.ImportedCount);
        Assert.Equal(["Araki Noa"], importResult.ImportedNames);

        await using var verifyDb = await factory.CreateDbContextAsync();
        var actors = await verifyDb.Actors.ToListAsync();
        var imported = Assert.Single(actors);
        Assert.Equal("Araki Noa", imported.DisplayName);
        Assert.Equal("新木希空", imported.JapaneseNameKanji);
    }

    [Theory]
    [InlineData("Aoi Sora, Mina")]
    [InlineData("葵、空")]
    [InlineData("Aoi，Sora")]
    [InlineData("Aoi；Sora")]
    public async Task ImportCandidatesAsync_SkipsANameWithACommaOrASemicolon_WithTheReason_AndImportsTheRest(string name)
    {
        using var factory = new TestDbContextFactory();
        var localLibraryClient = Substitute.For<ITestLocalLibrary>();
        localLibraryClient.ResolveActorImagePathAsync(Arg.Any<string>(), Arg.Any<IReadOnlyList<string>>(), Arg.Any<CancellationToken>())
            .Returns((string?)null);
        var service = TestServices.ActorDiscoveryService(factory, localLibraryClient, localLibraryClient, Substitute.For<IActorImageCacheService>());

        var result = await service.ImportCandidatesAsync([
            DiscoveredActorCandidate.FromMetadata(new LocalActorMetadata { Name = name }, "SIVR-505"),
            DiscoveredActorCandidate.FromName("Araki Noa", "SIVR-505")]);

        var failure = Assert.Single(result.Failures);
        Assert.Equal(name, failure.ActorName);
        Assert.Contains("can't contain a comma or a semicolon", failure.Reason);
        Assert.Equal(["Araki Noa"], result.ImportedNames);
        await using var db = await factory.CreateDbContextAsync();
        Assert.Equal("Araki Noa", Assert.Single(await db.Actors.ToListAsync()).DisplayName);
    }

    [Fact]
    public async Task ImportCandidatesAsync_ContinuesAfterDuplicateNameFailure_AndReportsTheRejectedActor()
    {
        using var factory = new TestDbContextFactory();
        var localLibraryClient = Substitute.For<ITestLocalLibrary>();
        var imageCacheService = Substitute.For<IActorImageCacheService>();
        imageCacheService.GetOrCreateBothAsync(Arg.Any<int>(), Arg.Any<CancellationToken>())
            .Returns(((string?)null, (string?)null));

        var service = TestServices.ActorDiscoveryService(factory, localLibraryClient, localLibraryClient, imageCacheService);
        var result = await service.ImportCandidatesAsync([
            DiscoveredActorCandidate.FromName("Before Actor", null),
            DiscoveredActorCandidate.FromName("Duplicate Actor", null),
            DiscoveredActorCandidate.FromName("Duplicate Actor ", null),
            DiscoveredActorCandidate.FromName("After Actor", null)
        ]);

        Assert.Equal(3, result.ImportedCount);
        Assert.Equal(["Before Actor", "Duplicate Actor", "After Actor"], result.ImportedNames);
        var failure = Assert.Single(result.Failures);
        Assert.Equal("Duplicate Actor", failure.ActorName);
        Assert.Equal("\"Duplicate Actor\" is already a name of actor \"Duplicate Actor\".", failure.Reason);

        await using var verifyDb = await factory.CreateDbContextAsync();
        var actorNames = (await verifyDb.Actors.OrderBy(actor => actor.Id).ToListAsync())
            .Select(actor => actor.DisplayName)
            .ToList();
        Assert.Equal(["Before Actor", "Duplicate Actor", "After Actor"], actorNames);
    }

    [Fact]
    public async Task ScanFromMoviesAsync_WhenLocalHeadshotExists_PopulatesHasLocalHeadshotAndLocalHeadshotMovieCode()
    {
        using var factory = new TestDbContextFactory();
        await factory.AddAsync(new Movie { Code = "SIVR-505", MetaActresses = "Araki Noa" });

        var localLibraryClient = Substitute.For<ITestLocalLibrary>();
        localLibraryClient.GetMovieActorsAsync("SIVR-505", Arg.Any<CancellationToken>())
            .Returns([
                new LocalActorMetadata
                {
                    Name = "Araki Noa",
                    Thumb = ".actors/Araki Noa.jpg"
                }
            ]);
        localLibraryClient.ResolveActorImagePathAsync("SIVR-505", Arg.Any<IReadOnlyList<string>>(), Arg.Any<CancellationToken>())
            .Returns("/path/to/SIVR-505/.actors/Araki Noa.jpg");

        var imageCacheService = Substitute.For<IActorImageCacheService>();
        var service = TestServices.ActorDiscoveryService(factory, localLibraryClient, localLibraryClient, imageCacheService);

        var scan = await service.ScanFromMoviesAsync();

        var candidate = Assert.Single(scan.Candidates);
        Assert.True(candidate.HasLocalHeadshot);
        Assert.Equal("SIVR-505", candidate.LocalHeadshotMovieCode);
        Assert.True(candidate.HasImage);
        Assert.Equal("Local (.nfo)", candidate.Source);
    }

    [Fact]
    public async Task ScanFromMoviesAsync_CastNameWithoutNfoEntry_ReturnsACastCandidate()
    {
        using var factory = new TestDbContextFactory();
        await factory.AddAsync(new Movie { Code = "SIVR-505", MetaActresses = "Araki Noa" });

        var localLibraryClient = Substitute.For<ITestLocalLibrary>();
        localLibraryClient.GetMovieActorsAsync("SIVR-505", Arg.Any<CancellationToken>())
            .Returns([]);
        localLibraryClient.ResolveActorImagePathAsync(Arg.Any<string>(), Arg.Any<IReadOnlyList<string>>(), Arg.Any<CancellationToken>())
            .Returns((string?)null);

        var imageCacheService = Substitute.For<IActorImageCacheService>();
        var service = TestServices.ActorDiscoveryService(factory, localLibraryClient, localLibraryClient, imageCacheService);

        var scan = await service.ScanFromMoviesAsync();

        Assert.Equal(1, scan.TotalFound);
        var candidate = Assert.Single(scan.Candidates);
        Assert.Equal("Araki Noa", candidate.DisplayName);
        Assert.Equal("Local (cast)", candidate.Source);
    }

    [Fact]
    public async Task ImportCandidatesAsync_DoesNotCreateAnyActorAliases()
    {
        using var factory = new TestDbContextFactory();
        var localLibraryClient = Substitute.For<ITestLocalLibrary>();
        var imageCacheService = Substitute.For<IActorImageCacheService>();
        imageCacheService.GetOrCreateBothAsync(Arg.Any<int>(), Arg.Any<CancellationToken>())
            .Returns(((string?)null, (string?)null));

        var service = TestServices.ActorDiscoveryService(factory, localLibraryClient, localLibraryClient, imageCacheService);

        var candidate = DiscoveredActorCandidate.FromMetadata(new LocalActorMetadata
        {
            Name = "Araki Noa",
            AltName = "新木希空",
            Aliases = ["Spurious Alias", "Other Name"]
        }, "SIVR-505");

        var result = await service.ImportCandidatesAsync([candidate]);

        Assert.Equal(1, result.ImportedCount);

        await using var verifyDb = await factory.CreateDbContextAsync();
        var actor = await verifyDb.Actors.Include(a => a.Aliases).SingleAsync();
        Assert.Equal("Araki Noa", actor.DisplayName);
        Assert.Empty(actor.Aliases);
        Assert.Equal(0, await verifyDb.ActorAliases.CountAsync());
    }

    [Fact]
    public async Task ImportCandidatesAsync_ReportsACandidateWhoseReversedNameIsAnothersAlias()
    {
        using var factory = new TestDbContextFactory();
        await factory.AddAsync(new Actor { FirstName = "Yua", LastName = "Mikami", Aliases = { new ActorAlias { Name = "Noa Araki" } } });
        var localLibraryClient = Substitute.For<ITestLocalLibrary>();
        var imageCacheService = Substitute.For<IActorImageCacheService>();
        imageCacheService.GetOrCreateBothAsync(Arg.Any<int>(), Arg.Any<CancellationToken>())
            .Returns(((string?)null, (string?)null));
        var service = TestServices.ActorDiscoveryService(factory, localLibraryClient, localLibraryClient, imageCacheService);

        var result = await service.ImportCandidatesAsync(
            [DiscoveredActorCandidate.FromName("Araki Noa", "ABC-123"), DiscoveredActorCandidate.FromName("Aoi Sora", "ABC-123")]);

        Assert.Equal(["Aoi Sora"], result.ImportedNames);
        var failure = Assert.Single(result.Failures);
        Assert.Contains("Mikami Yua", failure.Reason);
    }

    [Fact]
    public async Task ScanFromMoviesAsync_DoesNotMergeCandidatesWithDifferentLatinNamesEvenWithDuplicateJapaneseAltName()
    {
        using var factory = new TestDbContextFactory();
        await factory.AddRangeAsync(new Movie { Code = "MOV-001" }, new Movie { Code = "MOV-002" });

        var localLibraryClient = Substitute.For<ITestLocalLibrary>();
        localLibraryClient.GetMovieActorsAsync("MOV-001", Arg.Any<CancellationToken>())
            .Returns([
                new LocalActorMetadata
                {
                    Name = "Hashimoto Arina",
                    AltName = "橋本ありな"
                }
            ]);
        localLibraryClient.GetMovieActorsAsync("MOV-002", Arg.Any<CancellationToken>())
            .Returns([
                new LocalActorMetadata
                {
                    Name = "Yamagishi Ayaka",
                    AltName = "橋本ありな"
                }
            ]);
        localLibraryClient.ResolveActorImagePathAsync(Arg.Any<string>(), Arg.Any<IReadOnlyList<string>>(), Arg.Any<CancellationToken>())
            .Returns((string?)null);

        var imageCacheService = Substitute.For<IActorImageCacheService>();
        var service = TestServices.ActorDiscoveryService(factory, localLibraryClient, localLibraryClient, imageCacheService);

        var scan = await service.ScanFromMoviesAsync();

        Assert.Equal(2, scan.TotalFound);
        Assert.Equal(2, scan.Candidates.Count);

        var c1 = Assert.Single(scan.Candidates, c => c.DisplayName == "Hashimoto Arina");
        var c2 = Assert.Single(scan.Candidates, c => c.DisplayName == "Yamagishi Ayaka");
        Assert.Equal(["MOV-001"], c1.MovieCodes.ToList());
        Assert.Equal(["MOV-002"], c2.MovieCodes.ToList());
    }

    [Fact]
    public async Task ScanFromMoviesAsync_ConsolidatesCandidatesWithReversedLatinNames()
    {
        using var factory = new TestDbContextFactory();
        await factory.AddRangeAsync(new Movie { Code = "MOV-001" }, new Movie { Code = "MOV-002" });

        var localLibraryClient = Substitute.For<ITestLocalLibrary>();
        localLibraryClient.GetMovieActorsAsync("MOV-001", Arg.Any<CancellationToken>())
            .Returns([
                new LocalActorMetadata { Name = "Kana Yura" }
            ]);
        localLibraryClient.GetMovieActorsAsync("MOV-002", Arg.Any<CancellationToken>())
            .Returns([
                new LocalActorMetadata { Name = "Yura Kana" }
            ]);
        localLibraryClient.ResolveActorImagePathAsync(Arg.Any<string>(), Arg.Any<IReadOnlyList<string>>(), Arg.Any<CancellationToken>())
            .Returns((string?)null);

        var imageCacheService = Substitute.For<IActorImageCacheService>();
        var service = TestServices.ActorDiscoveryService(factory, localLibraryClient, localLibraryClient, imageCacheService);

        var scan = await service.ScanFromMoviesAsync();

        Assert.Equal(1, scan.TotalFound);
        var candidate = Assert.Single(scan.Candidates);
        Assert.Equal(2, candidate.MovieCount);
        Assert.Contains("MOV-001", candidate.MovieCodes);
        Assert.Contains("MOV-002", candidate.MovieCodes);
    }

    [Fact]
    public async Task ScanFromMoviesAsync_ReportsProgressAcrossPhases()
    {
        using var factory = new TestDbContextFactory();
        await factory.AddRangeAsync(
            new Movie { Code = "MOV-001", MetaActresses = "Actor One" },
            new Movie { Code = "MOV-002", MetaActresses = "Actor Two" });

        var localLibraryClient = Substitute.For<ITestLocalLibrary>();
        localLibraryClient.GetMovieActorsAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns([]);
        localLibraryClient.ResolveActorImagePathAsync(Arg.Any<string>(), Arg.Any<IReadOnlyList<string>>(), Arg.Any<CancellationToken>())
            .Returns((string?)null);

        var imageCacheService = Substitute.For<IActorImageCacheService>();
        var service = TestServices.ActorDiscoveryService(factory, localLibraryClient, localLibraryClient, imageCacheService);

        var progressReports = new List<TaskProgress>();
        var progress = new ImmediateProgress<TaskProgress>(progressReports.Add);

        var result = await service.ScanFromMoviesAsync(progress);

        Assert.Equal(2, result.TotalFound);
        Assert.NotEmpty(progressReports);
        Assert.Contains(progressReports, p => p.Stage == "Scanning movies");
        Assert.Contains(progressReports, p => p.Stage == "Consolidating candidates");
        Assert.Contains(progressReports, p => p.Stage == "Resolving headshots");
        Assert.Contains(progressReports, p => p.Stage == "Scan complete");
    }

    [Fact]
    public async Task ScanFromMoviesAsync_ThrowsWhenCancelled()
    {
        using var factory = new TestDbContextFactory();
        await factory.AddAsync(new Movie { Code = "MOV-001", MetaActresses = "Actor One" });

        var localLibraryClient = Substitute.For<ITestLocalLibrary>();
        var imageCacheService = Substitute.For<IActorImageCacheService>();
        var service = TestServices.ActorDiscoveryService(factory, localLibraryClient, localLibraryClient, imageCacheService);

        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await Assert.ThrowsAsync<OperationCanceledException>(() => service.ScanFromMoviesAsync(null, cts.Token));
    }

    [Fact]
    public async Task ImportCandidatesAsync_ReportsProgressAcrossPhases()
    {
        using var factory = new TestDbContextFactory();
        var localLibraryClient = Substitute.For<ITestLocalLibrary>();
        var imageCacheService = Substitute.For<IActorImageCacheService>();
        imageCacheService.GetOrCreateBothAsync(Arg.Any<int>(), Arg.Any<CancellationToken>())
            .Returns(((string?)null, (string?)null));

        var service = TestServices.ActorDiscoveryService(factory, localLibraryClient, localLibraryClient, imageCacheService);

        var progressReports = new List<TaskProgress>();
        var progress = new ImmediateProgress<TaskProgress>(progressReports.Add);

        var candidates = new List<DiscoveredActorCandidate>
        {
            DiscoveredActorCandidate.FromName("Actor One", "MOV-001"),
            DiscoveredActorCandidate.FromName("Actor Two", "MOV-002")
        };

        var result = await service.ImportCandidatesAsync(candidates, progress);

        Assert.Equal(2, result.ImportedCount);
        Assert.NotEmpty(progressReports);
        Assert.Contains(progressReports, p => p.Stage == "Importing actors");
        Assert.Contains(progressReports, p => p.Stage == "Importing headshots");
        Assert.Contains(progressReports, p => p.Stage == "Import complete");
    }

    [Fact]
    public async Task ImportCandidatesAsync_ThrowsWhenCancelled_AndPreservesPriorCommittedActors()
    {
        using var factory = new TestDbContextFactory();
        var localLibraryClient = Substitute.For<ITestLocalLibrary>();
        var imageCacheService = Substitute.For<IActorImageCacheService>();

        var service = TestServices.ActorDiscoveryService(factory, localLibraryClient, localLibraryClient, imageCacheService);

        using var cts = new CancellationTokenSource();

        var progressMock = Substitute.For<IProgress<TaskProgress>>();
        progressMock.When(p => p.Report(Arg.Is<TaskProgress>(tp => tp.Current == 2 && tp.Stage == "Importing actors")))
            .Do(_ => cts.Cancel());

        var candidates = new List<DiscoveredActorCandidate>
        {
            DiscoveredActorCandidate.FromName("First Actor", "MOV-001"),
            DiscoveredActorCandidate.FromName("Second Actor", "MOV-002")
        };

        await Assert.ThrowsAsync<OperationCanceledException>(() => service.ImportCandidatesAsync(candidates, progressMock, cts.Token));

        await using var verifyDb = await factory.CreateDbContextAsync();
        var actors = await verifyDb.Actors.ToListAsync();
        Assert.Single(actors);
        Assert.Equal("First Actor", actors[0].DisplayName);
    }

    /// <summary>One case per rule that links a candidate to a tracked actor: the scan and the import look actors up by name
    /// keys, so a rule without a key would add the actor a second time.</summary>
    public static TheoryData<string, Actor, string, string?> TrackedActorMatches => new()
    {
        { "display name, other case", new Actor { FirstName = "Noa", LastName = "Araki" }, "ARAKI noa", null },
        { "reversed name", new Actor { FirstName = "Noa", LastName = "Araki" }, "Noa Araki", null },
        { "actor stored as one name", new Actor { FirstName = "Noa Araki" }, "Araki Noa", null },
        { "alias", new Actor { FirstName = "Yua", LastName = "Mikami", Aliases = { new ActorAlias { Name = "stage name" } } }, "Stage Name", null },
        { "Japanese alias, spaced differently", new Actor { FirstName = "Yua", LastName = "Mikami", Aliases = { new ActorAlias { Name = "新木 希空" } } }, "新木希空", null },
        { "raw name as alias", new Actor { FirstName = "Yua", LastName = "Mikami", Aliases = { new ActorAlias { Name = "新木 希空" } } }, "新木 希空", "Someone Else" },
        { "kanji, spaced differently", new Actor { FirstName = "Noa", LastName = "Araki", JapaneseNameKanji = "新木\u3000希空" }, "新木希空", null },
        { "kana, spaced differently", new Actor { FirstName = "Noa", LastName = "Araki", JapaneseNameKana = "あらき のあ" }, "あらきのあ", null },
        { "R18.dev name of an actor with a Latin name", new Actor { FirstName = "Yua", LastName = "Mikami", R18DevName = "Araki Noa" }, "araki noa", null },
        { "R18.dev name", new Actor { FirstName = "希空", R18DevName = "Araki Noa" }, "araki noa", null },
    };

    [Theory]
    [MemberData(nameof(TrackedActorMatches))]
    public async Task ACandidateMatchingATrackedActor_IsNeitherOfferedNorImported(string rule, Actor actor, string name, string? altName)
    {
        // Without another actor before it, position 0 would do for any match.
        using var factory = new TestDbContextFactory();
        await using (var db = await factory.CreateDbContextAsync())
        {
            db.Actors.Add(new Actor { FirstName = "Unrelated", LastName = "Person" });
            await db.SaveChangesAsync();
            db.Actors.Add(actor);
            db.Movies.Add(new Movie { Code = "ABC-123" });
            await db.SaveChangesAsync();
        }
        var metadata = new LocalActorMetadata { Name = name, AltName = altName };
        var library = Substitute.For<ITestLocalLibrary>();
        library.GetMovieActorsAsync("ABC-123", Arg.Any<CancellationToken>()).Returns([metadata]);
        var service = TestServices.ActorDiscoveryService(factory, library, library, Substitute.For<IActorImageCacheService>());

        var imported = await service.ImportCandidatesAsync([DiscoveredActorCandidate.FromMetadata(metadata, "ABC-123")]);
        var scan = await service.ScanFromMoviesAsync();

        Assert.True(imported.ImportedCount == 0, rule);
        Assert.True(scan.AlreadyTracked == 1, rule);
        Assert.Empty(scan.Candidates);
    }

    [Fact]
    public async Task ScanFromMoviesAsync_WhenSeveralTrackedActorsMatch_TheFirstOneGetsTheNewName()
    {
        using var factory = new TestDbContextFactory();
        await using (var db = await factory.CreateDbContextAsync())
        {
            // The first matches by alias only, the second by its display name, which is looked up earlier.
            db.Actors.Add(new Actor { FirstName = "First", Aliases = { new ActorAlias { Name = "Araki Noa" } } });
            await db.SaveChangesAsync();
            db.Actors.Add(new Actor { FirstName = "Noa", LastName = "Araki" });
            db.Movies.Add(new Movie { Code = "ABC-123" });
            await db.SaveChangesAsync();
        }
        var library = Substitute.For<ITestLocalLibrary>();
        library.GetMovieActorsAsync("ABC-123", Arg.Any<CancellationToken>())
            .Returns([new LocalActorMetadata { Name = "Araki Noa", AltName = "新木希空" }]);
        var service = TestServices.ActorDiscoveryService(factory, library, library, Substitute.For<IActorImageCacheService>());

        await service.ScanFromMoviesAsync();

        await using var verify = await factory.CreateDbContextAsync();
        Assert.Equal(["新木希空", null], await verify.Actors.OrderBy(a => a.Id).Select(a => a.JapaneseNameKanji).ToListAsync());
    }

    [Fact]
    public async Task ScanFromMoviesAsync_AnActorGivenANewNameByOneCandidate_IsFoundByItForTheNext()
    {
        using var factory = new TestDbContextFactory();
        await factory.AddRangeAsync(
            new Actor { FirstName = "のあ", Aliases = { new ActorAlias { Name = "Araki Noa" } } },
            new Movie { Code = "ABC-123" });
        var library = Substitute.For<ITestLocalLibrary>();
        library.GetMovieActorsAsync("ABC-123", Arg.Any<CancellationToken>()).Returns([
            new LocalActorMetadata { Name = "Araki Noa", AltName = "新木希空" },
            // Another Latin name, so the two stay separate candidates; only the kanji links it to the actor.
            new LocalActorMetadata { Name = "Different Romaji", AltName = "新木希空" }
        ]);
        var service = TestServices.ActorDiscoveryService(factory, library, library, Substitute.For<IActorImageCacheService>());

        var scan = await service.ScanFromMoviesAsync();

        Assert.Equal(2, scan.AlreadyTracked);
        Assert.Empty(scan.Candidates);
    }

    private static ActorDiscoveryService ImportService(TestDbContextFactory factory) =>
        TestServices.ActorDiscoveryService(factory, Substitute.For<ITestLocalLibrary>(), Substitute.For<ITestLocalLibrary>(), Substitute.For<IActorImageCacheService>());

    [Fact]
    public async Task ImportCandidatesAsync_ChecksTheNamesOfManyCandidatesTogether()
    {
        var selects = new SelectCommandCounter("ActorAliases");
        using var factory = new TestDbContextFactory(selects);
        await factory.AddAsync(new Actor { FirstName = "Yua", LastName = "Mikami", Aliases = { new ActorAlias { Name = "Name7 Family7" } } });
        var candidates = Enumerable.Range(0, 120).Select(i => DiscoveredActorCandidate.FromName($"Family{i} Name{i}", null)).ToList();
        selects.Reset();

        var result = await ImportService(factory).ImportCandidatesAsync(candidates);

        Assert.Equal(119, result.ImportedCount);
        Assert.Equal("Family7 Name7", Assert.Single(result.Failures).ActorName);
        Assert.Equal(candidates.Select(c => c.DisplayName).Where(name => name != "Family7 Name7"), result.ImportedNames);
        // The actors tracked already, three batches of up to 50, and the linking of the movies' cast.
        Assert.Equal(5, selects.Count);
        await using var db = await factory.CreateDbContextAsync();
        Assert.Equal(result.ImportedNames, (await db.Actors.OrderBy(a => a.Id).Skip(1).ToListAsync()).Select(a => a.DisplayName));
    }

    /// <summary>The later candidate has a name of the earlier one that the unique index on the names doesn't refuse.</summary>
    [Theory]
    [InlineData("Araki Noa", null, "Noa Araki")]
    [InlineData("Araki Noa", "新木 希空", "新木希空")]
    public async Task ImportCandidatesAsync_TwoCandidatesThatClash_OnlyAddsTheFirst(string first, string? firstKanji, string second)
    {
        using var factory = new TestDbContextFactory();

        var result = await ImportService(factory).ImportCandidatesAsync([
            DiscoveredActorCandidate.FromName("Aoi, Sora", null),
            DiscoveredActorCandidate.FromMetadata(new LocalActorMetadata { Name = first, AltName = firstKanji }, null),
            DiscoveredActorCandidate.FromName(second, null),
            DiscoveredActorCandidate.FromName("Hoshi, Hana", null),
            DiscoveredActorCandidate.FromName("Mikami Yua", null)]);

        Assert.Equal([first, "Mikami Yua"], result.ImportedNames);
        // In the order of the candidates, whatever the reason.
        Assert.Equal(["Aoi, Sora", second, "Hoshi, Hana"], result.Failures.Select(f => f.ActorName));
        Assert.Equal($"\"{second}\" is already a name of actor \"{first}\".", result.Failures[1].Reason);
    }

    [Fact]
    public async Task ImportCandidatesAsync_AnActorAddedBySomebodyElseDuringTheImport_IsSeenByTheLaterCandidates()
    {
        var beforeSave = new BeforeNextSave();
        using var factory = TestDbContextFactory.WithConnectionPerContext(beforeSave);
        var candidates = Enumerable.Range(0, ActorDiscoveryService.ImportChunkSize + 1).Select(i => DiscoveredActorCandidate.FromName($"Family{i} Name{i}", null)).ToList();
        var last = candidates[^1];
        // The alias is no unique name, so only the check can find it.
        beforeSave.Do(() => factory.AddAsync(new Actor { FirstName = "Yua", LastName = "Mikami", Aliases = { new ActorAlias { Name = last.DisplayName } } }));

        var result = await ImportService(factory).ImportCandidatesAsync(candidates);

        Assert.True(beforeSave.Ran);
        Assert.Equal(ActorDiscoveryService.ImportChunkSize, result.ImportedCount);
        Assert.Contains("Mikami Yua", Assert.Single(result.Failures, f => f.ActorName == last.DisplayName).Reason);
    }

    [Fact]
    public async Task ImportCandidatesAsync_ANameTakenBetweenTheCheckAndTheSave_FailsOnlyThatCandidate()
    {
        var beforeSave = new BeforeNextSave();
        using var factory = TestDbContextFactory.WithConnectionPerContext(beforeSave);
        beforeSave.Do(() => factory.AddAsync(new Actor { FirstName = "Noa", LastName = "Araki" }));

        var result = await ImportService(factory).ImportCandidatesAsync([
            DiscoveredActorCandidate.FromName("Aoi Sora", null),
            DiscoveredActorCandidate.FromName("Araki Noa", null),
            DiscoveredActorCandidate.FromName("Mikami Yua", null)]);

        Assert.Equal(["Aoi Sora", "Mikami Yua"], result.ImportedNames);
        Assert.Equal("\"Araki Noa\" is already a name of actor \"Araki Noa\".", Assert.Single(result.Failures).Reason);
        await using var db = await factory.CreateDbContextAsync();
        Assert.Equal(3, await db.Actors.CountAsync());
    }
}
