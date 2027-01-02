using Javbuddy.Models;
using Javbuddy.Services.Common;
using Javbuddy.Services.Javinizer;
using Javbuddy.Services.LocalLibrary;
using Javbuddy.Services.MovieDiscovery;
using Javbuddy.Services.Movies;
using Javbuddy.Tests.Services.Movies;
using Javbuddy.Tests.TestSupport;
using Microsoft.EntityFrameworkCore;
using NSubstitute;

namespace Javbuddy.Tests.Services.MovieDiscovery;

public class MovieDiscoveryServiceTests
{
    private static DiscoveredMovieItem Item(
        string code,
        string title = "Title",
        IReadOnlyList<string>? galleryImageUrls = null,
        IReadOnlyList<string>? actressNames = null,
        bool isUpcoming = false,
        DateTime? releaseDate = null) =>
        new(code, title, "S1 NO.1 STYLE", "https://example.com/cover.jpg", galleryImageUrls ?? [], actressNames ?? [], releaseDate, isUpcoming);

    private static async Task EnableSourcesAsync(TestDbContextFactory factory, params string[] names)
    {
        await using var db = await factory.CreateDbContextAsync();
        db.DiscoverySourceSettings.AddRange(names.Select(n => new DiscoverySourceSetting { SourceName = n, Enabled = true }));
        await db.SaveChangesAsync();
    }

    [Fact]
    public async Task RunScanAsync_NoSourceEnabled_ScansNothing()
    {
        using var factory = new TestDbContextFactory();
        var source = Substitute.For<IStudioDiscoverySource>();
        source.SourceName.Returns("S1");
        var service = TestServices.MovieDiscoveryService([source], factory, Substitute.For<IMovieAddService>(), TimeProvider.System);

        var result = await service.RunScanAsync();

        Assert.Equal(0, result.TotalFound);
        await source.DidNotReceiveWithAnyArgs().ScanAsync(default);
    }

    [Fact]
    public async Task RunScanAsync_NewCode_InsertsCandidateAsNew()
    {
        using var factory = new TestDbContextFactory();
        await EnableSourcesAsync(factory, "S1");
        var source = Substitute.For<IStudioDiscoverySource>();
        source.SourceName.Returns("S1");
        source.ScanAsync(Arg.Any<CancellationToken>()).Returns([Item("SIVR-501", galleryImageUrls: ["https://example.com/one.jpg", "https://example.com/two.jpg"])]);

        var movieAddService = Substitute.For<IMovieAddService>();
        var service = TestServices.MovieDiscoveryService([source], factory, movieAddService, TimeProvider.System);

        var result = await service.RunScanAsync();

        Assert.Equal(1, result.TotalFound);
        Assert.Equal(1, result.NewCount);
        Assert.Equal(0, result.AlreadyTrackedCount);

        await using var db = await factory.CreateDbContextAsync();
        var candidate = await db.DiscoveredMovieCandidates.SingleAsync();
        Assert.Equal("SIVR-501", candidate.Code);
        Assert.Equal("S1", candidate.SourceName);
        Assert.Equal(DiscoveredMovieStatus.New, candidate.Status);
        Assert.Equal(["https://example.com/one.jpg", "https://example.com/two.jpg"], candidate.GalleryImageUrls);
    }

    [Fact]
    public async Task RunScanAsync_NewCodeListedMoreThanOnce_KeepsTheFirstListing()
    {
        using var factory = new TestDbContextFactory();
        await EnableSourcesAsync(factory, "S1", "Moodyz");
        var releaseDate = new DateTime(2026, 9, 14);
        var s1 = Substitute.For<IStudioDiscoverySource>();
        s1.SourceName.Returns("S1");
        s1.ScanAsync(Arg.Any<CancellationToken>()).Returns([Item("SIVR-501", "Released", releaseDate: releaseDate), Item("SIVR-501", "Pre-order", isUpcoming: true)]);
        var moodyz = Substitute.For<IStudioDiscoverySource>();
        moodyz.SourceName.Returns("Moodyz");
        moodyz.ScanAsync(Arg.Any<CancellationToken>()).Returns([Item("sivr-501", "Other site"), Item("MIDV-001")]);
        var service = TestServices.MovieDiscoveryService([s1, moodyz], factory, Substitute.For<IMovieAddService>(), TimeProvider.System);

        var result = await service.RunScanAsync();

        Assert.Equal(new MovieDiscoveryScanResult(TotalFound: 2, NewCount: 2, AlreadyTrackedCount: 0), result);
        await using var db = await factory.CreateDbContextAsync();
        var candidates = await db.DiscoveredMovieCandidates.OrderBy(c => c.Id).ToListAsync();
        Assert.Equal(["SIVR-501", "MIDV-001"], candidates.Select(c => c.Code));
        Assert.Equal(("Released", "S1", releaseDate, false), (candidates[0].Title, candidates[0].SourceName, candidates[0].ReleaseDate, candidates[0].IsUpcoming));
    }

    [Fact]
    public async Task RunScanAsync_CodeAlreadyInLibrary_MarksExistingCandidateAddedAndDoesNotCreateNew()
    {
        using var factory = new TestDbContextFactory();
        await EnableSourcesAsync(factory, "S1");
        await factory.AddAsync(new Movie { Code = "SIVR-501" });

        var source = Substitute.For<IStudioDiscoverySource>();
        source.SourceName.Returns("S1");
        source.ScanAsync(Arg.Any<CancellationToken>()).Returns([Item("SIVR-501")]);

        var movieAddService = Substitute.For<IMovieAddService>();
        var service = TestServices.MovieDiscoveryService([source], factory, movieAddService, TimeProvider.System);

        var result = await service.RunScanAsync();

        Assert.Equal(1, result.TotalFound);
        Assert.Equal(0, result.NewCount);
        Assert.Equal(1, result.AlreadyTrackedCount);

        await using var db2 = await factory.CreateDbContextAsync();
        Assert.False(await db2.DiscoveredMovieCandidates.AnyAsync());
    }

    [Theory]
    [InlineData("DSVR-2035")]
    [InlineData("DSVR-02035")]
    public async Task RunScanAsync_LibraryHasAnotherFormOfTheCode_CountsAsTracked(string libraryCode)
    {
        using var factory = new TestDbContextFactory();
        await EnableSourcesAsync(factory, "SOD");
        await factory.AddAsync(new Movie { Code = libraryCode });
        var source = Substitute.For<IStudioDiscoverySource>();
        source.SourceName.Returns("SOD");
        source.ScanAsync(Arg.Any<CancellationToken>()).Returns([Item("3DSVR-2035"), Item("3DSVR-2036")]);
        var service = TestServices.MovieDiscoveryService([source], factory, Substitute.For<IMovieAddService>(), TimeProvider.System);

        var result = await service.RunScanAsync();

        Assert.Equal(new MovieDiscoveryScanResult(TotalFound: 2, NewCount: 1, AlreadyTrackedCount: 1), result);
        await using var db2 = await factory.CreateDbContextAsync();
        Assert.Equal("3DSVR-2036", (await db2.DiscoveredMovieCandidates.SingleAsync()).Code);
    }

    [Fact]
    public async Task RunScanAsync_SeenAgainAfterDismissed_DoesNotResetStatusToNew()
    {
        using var factory = new TestDbContextFactory();
        await EnableSourcesAsync(factory, "S1");
        await factory.AddAsync(new DiscoveredMovieCandidate
        {
            Code = "SIVR-501",
            Title = "Old title",
            Studio = "S1 NO.1 STYLE",
            SourceName = "S1",
            FirstSeenAt = DateTime.UtcNow.AddDays(-7),
            LastSeenAt = DateTime.UtcNow.AddDays(-7),
            Status = DiscoveredMovieStatus.Dismissed,
        });

        var source = Substitute.For<IStudioDiscoverySource>();
        source.SourceName.Returns("S1");
        source.ScanAsync(Arg.Any<CancellationToken>()).Returns([Item("SIVR-501", title: "New title")]);

        var movieAddService = Substitute.For<IMovieAddService>();
        var service = TestServices.MovieDiscoveryService([source], factory, movieAddService, TimeProvider.System);

        var result = await service.RunScanAsync();

        Assert.Equal(0, result.NewCount);

        await using var db2 = await factory.CreateDbContextAsync();
        var candidate = await db2.DiscoveredMovieCandidates.SingleAsync();
        Assert.Equal(DiscoveredMovieStatus.Dismissed, candidate.Status);
        Assert.Equal("New title", candidate.Title); // metadata still refreshed
    }

    [Fact]
    public async Task RunScanAsync_OneSourceThrows_StillReturnsResultsFromOtherSources()
    {
        using var factory = new TestDbContextFactory();
        await EnableSourcesAsync(factory, "Broken", "S1");

        var failingSource = Substitute.For<IStudioDiscoverySource>();
        failingSource.SourceName.Returns("Broken");
        failingSource.ScanAsync(Arg.Any<CancellationToken>()).Returns<IReadOnlyList<DiscoveredMovieItem>>(_ => throw new InvalidOperationException("boom"));

        var workingSource = Substitute.For<IStudioDiscoverySource>();
        workingSource.SourceName.Returns("S1");
        workingSource.ScanAsync(Arg.Any<CancellationToken>()).Returns([Item("SIVR-501")]);

        var movieAddService = Substitute.For<IMovieAddService>();
        var service = TestServices.MovieDiscoveryService([failingSource, workingSource], factory, movieAddService, TimeProvider.System);

        var result = await service.RunScanAsync();

        Assert.Equal(1, result.TotalFound);
        Assert.Equal(1, result.NewCount);
    }

    [Fact]
    public async Task RunScanAsync_CancelledDuringASourceScan_PropagatesInsteadOfBeingLoggedAsASourceFailure()
    {
        using var factory = new TestDbContextFactory();
        await EnableSourcesAsync(factory, "S1");
        using var cts = new CancellationTokenSource();

        var source = Substitute.For<IStudioDiscoverySource>();
        source.SourceName.Returns("S1");
        source.ScanAsync(Arg.Any<CancellationToken>()).Returns<IReadOnlyList<DiscoveredMovieItem>>(_ =>
        {
            cts.Cancel();
            throw new OperationCanceledException(cts.Token);
        });

        var service = TestServices.MovieDiscoveryService([source], factory, Substitute.For<IMovieAddService>(), TimeProvider.System);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => service.RunScanAsync(ct: cts.Token));
    }

    [Fact]
    public async Task GetCandidateSectionsAsync_OnlyReturnsNewOrderedByMostRecentReleaseDateFirstWithinSection()
    {
        using var factory = new TestDbContextFactory();
        await factory.AddRangeAsync(
            new DiscoveredMovieCandidate { Code = "A", Title = "A", Studio = "S1", SourceName = "S1", Status = DiscoveredMovieStatus.New, ReleaseDate = new DateTime(2026, 12, 1) },
            new DiscoveredMovieCandidate { Code = "B", Title = "B", Studio = "S1", SourceName = "S1", Status = DiscoveredMovieStatus.New, ReleaseDate = new DateTime(2026, 9, 1) },
            new DiscoveredMovieCandidate { Code = "C", Title = "C", Studio = "S1", SourceName = "S1", Status = DiscoveredMovieStatus.New, ReleaseDate = null },
            new DiscoveredMovieCandidate { Code = "D", Title = "D", Studio = "S1", SourceName = "S1", Status = DiscoveredMovieStatus.Dismissed, ReleaseDate = new DateTime(2026, 1, 1) },
            new DiscoveredMovieCandidate { Code = "E", Title = "E", Studio = "S1", SourceName = "S1", Status = DiscoveredMovieStatus.Added, ReleaseDate = new DateTime(2026, 1, 1) });

        var movieAddService = Substitute.For<IMovieAddService>();
        var service = TestServices.MovieDiscoveryService([], factory, movieAddService, TimeProvider.System);

        var sections = await service.GetCandidateSectionsAsync();

        var section = Assert.Single(sections);
        Assert.Equal("S1", section.SourceName);
        Assert.Equal(["A", "B", "C"], section.Candidates.Select(c => c.Candidate.Code));
    }

    [Fact]
    public async Task GetCandidateSectionsAsync_GroupsByStudioAndOrdersSectionsByFreshestReleaseFirst()
    {
        using var factory = new TestDbContextFactory();
        await factory.AddRangeAsync(
            new DiscoveredMovieCandidate { Code = "OLD-1", Title = "T", Studio = "Moodyz", SourceName = "Moodyz", Status = DiscoveredMovieStatus.New, ReleaseDate = new DateTime(2026, 1, 1) },
            new DiscoveredMovieCandidate { Code = "NEW-1", Title = "T", Studio = "S1 NO.1 STYLE", SourceName = "S1", Status = DiscoveredMovieStatus.New, ReleaseDate = new DateTime(2026, 9, 1) },
            new DiscoveredMovieCandidate { Code = "UPCOMING-1", Title = "T", Studio = "Undated Studio", SourceName = "Undated", Status = DiscoveredMovieStatus.New, ReleaseDate = null });

        var s1Source = Substitute.For<IStudioDiscoverySource>();
        s1Source.SourceName.Returns("S1");
        s1Source.Logo.Returns(new StudioLogo("/studio-logos/s1.png", 205, 161));

        var moodyzSource = Substitute.For<IStudioDiscoverySource>();
        moodyzSource.SourceName.Returns("Moodyz");
        moodyzSource.Logo.Returns((StudioLogo?)null);

        var movieAddService = Substitute.For<IMovieAddService>();
        var service = TestServices.MovieDiscoveryService([s1Source, moodyzSource], factory, movieAddService, TimeProvider.System);

        var sections = await service.GetCandidateSectionsAsync();

        // Freshest known release first (S1 Sept > Moodyz Jan); a studio with only undated
        // candidates has no known release date, so it sorts last.
        Assert.Equal(["S1", "Moodyz", "Undated"], sections.Select(s => s.SourceName));
        Assert.Equal("S1 NO.1 STYLE", sections[0].StudioDisplayName);
        Assert.Equal(new StudioLogo("/studio-logos/s1.png", 205, 161), sections[0].Logo);
        Assert.Null(sections[1].Logo); // registered source with no logo configured
        Assert.Null(sections[2].Logo); // "Undated" isn't a registered source at all
    }

    [Fact]
    public async Task GetCandidateSectionsAsync_ResolvesActressNamesAgainstTrackedActors()
    {
        using var factory = new TestDbContextFactory();
        await factory.AddRangeAsync(
            new Actor { FirstName = "Tou", LastName = "Shiraishi", JapaneseNameKanji = "白石透羽" },
            new DiscoveredMovieCandidate
            {
                Code = "SIVR-501",
                Title = "T",
                Studio = "S1",
                SourceName = "S1",
                Status = DiscoveredMovieStatus.New,
                ActressNames = ["白石透羽", "Someone Untracked"],
            });

        var movieAddService = Substitute.For<IMovieAddService>();
        var service = TestServices.MovieDiscoveryService([], factory, movieAddService, TimeProvider.System);

        var sections = await service.GetCandidateSectionsAsync();

        var actresses = Assert.Single(Assert.Single(sections).Candidates).Actresses;
        Assert.Equal(2, actresses.Count);

        var tracked = actresses.Single(a => a.Name == "白石透羽");
        Assert.NotNull(tracked.ActorId);
        Assert.Equal("Shiraishi Tou", tracked.ActorDisplayName);

        var untracked = actresses.Single(a => a.Name == "Someone Untracked");
        Assert.Null(untracked.ActorId);
        Assert.Null(untracked.ActorDisplayName);
    }

    [Fact]
    public async Task AddCandidateAsync_CallsMovieAddServiceAndMarksCandidateAdded()
    {
        using var factory = new TestDbContextFactory();
        var candidate = new DiscoveredMovieCandidate { Code = "SIVR-501", Title = "T", Studio = "S1", SourceName = "S1", Status = DiscoveredMovieStatus.New };
        await factory.AddAsync(candidate);
        var candidateId = candidate.Id;

        var movieAddService = Substitute.For<IMovieAddService>();
        movieAddService.AddWithFallbackAsync("SIVR-501", Arg.Any<Func<Movie, CancellationToken, Task>>(), Arg.Any<CancellationToken>())
            .Returns(Added(new Movie { Code = "SIVR-501" }, true, null));

        var service = TestServices.MovieDiscoveryService([], factory, movieAddService, TimeProvider.System);

        await service.AddCandidateAsync(candidateId);

        await movieAddService.Received(1).AddWithFallbackAsync("SIVR-501", Arg.Any<Func<Movie, CancellationToken, Task>>(), Arg.Any<CancellationToken>());

        await using var db2 = await factory.CreateDbContextAsync();
        var updated = await db2.DiscoveredMovieCandidates.SingleAsync(c => c.Id == candidateId);
        Assert.Equal(DiscoveredMovieStatus.Added, updated.Status);
    }

    [Fact]
    public async Task AddCandidateAsync_MetadataNotFound_BackfillsMovieFromCandidateData()
    {
        using var factory = new TestDbContextFactory();
        var candidate = new DiscoveredMovieCandidate
        {
            Code = "SIVR-501",
            Title = "Candidate Title",
            Studio = "S1 NO.1 STYLE",
            SourceName = "S1",
            CoverImageUrl = "https://example.com/cover.jpg",
            ReleaseDate = new DateTime(2026, 12, 1),
            ActressNames = ["Actress One", "Actress Two"],
            Status = DiscoveredMovieStatus.New,
        };

        await factory.AddAsync(candidate);

        // javinizer-go finds nothing.
        var service = TestServices.MovieDiscoveryService([], factory, MovieAddServiceTests.CreateService(factory), TimeProvider.System);

        Assert.False((await service.AddCandidateAsync(candidate.Id)).Added!.MetadataFound);

        await using var db2 = await factory.CreateDbContextAsync();
        var updated = await db2.Movies.SingleAsync();
        Assert.Equal("Candidate Title", updated.MetaTitle);
        Assert.Equal("S1 NO.1 STYLE", updated.MetaStudio);
        Assert.Equal(new DateTime(2026, 12, 1), updated.MetaReleaseDate);
        Assert.Equal("https://example.com/cover.jpg", updated.MetaCoverUrl);
        Assert.Equal("https://example.com/cover.jpg", updated.MetaBackdropUrl);
        Assert.Equal("Actress One, Actress Two", updated.MetaActresses);
        Assert.Equal("S1", updated.MetaSourceName);
        Assert.NotNull(updated.MetaFetchedAt);
    }

    [Fact]
    public async Task AddCandidateAsync_CandidateOnlyHasActresses_LinksTrackedActressesAndDoesNotLinkMaleActors()
    {
        using var factory = new TestDbContextFactory();
        int candidateId;
        int femaleActorId;
        int maleActorId;
        await using (var db = await factory.CreateDbContextAsync())
        {
            var female = new Actor { FirstName = "Tou", LastName = "Shiraishi", JapaneseNameKanji = "白石透羽" };
            var male = new Actor { FirstName = "Ken", LastName = "Shimizu", JapaneseNameKanji = "しみけん" };
            db.Actors.AddRange(female, male);
            await db.SaveChangesAsync();
            femaleActorId = female.Id;
            maleActorId = male.Id;

            var candidate = new DiscoveredMovieCandidate
            {
                Code = "SIVR-501",
                Title = "Candidate Title",
                Studio = "S1 NO.1 STYLE",
                SourceName = "S1",
                // Discovery scraper specifically extracted only female actresses and excluded male actors:
                ActressNames = ["白石透羽"],
                Status = DiscoveredMovieStatus.New,
            };
            db.DiscoveredMovieCandidates.Add(candidate);
            await db.SaveChangesAsync();

            candidateId = candidate.Id;
        }

        var service = TestServices.MovieDiscoveryService([], factory, MovieAddServiceTests.CreateService(factory), TimeProvider.System);

        var movieId = (await service.AddCandidateAsync(candidateId)).Added!.Movie.Id;

        await using var db2 = await factory.CreateDbContextAsync();
        var links = await db2.MovieActors.Where(ma => ma.MovieId == movieId).ToListAsync();
        var linkedActorId = Assert.Single(links).ActorId;
        Assert.Equal(femaleActorId, linkedActorId);
        Assert.DoesNotContain(links, l => l.ActorId == maleActorId);

        var movieResult = await db2.Movies.SingleAsync(m => m.Id == movieId);
        // The kanji credit resolves to a tracked actor, so it's stored under her main name.
        Assert.Equal("Shiraishi Tou", movieResult.MetaActresses);
        Assert.False(movieResult.HasUnmatchedActors);
    }

    [Fact]
    public async Task AddCandidateAsync_MetadataFound_DoesNotOverwriteRealMetadataWithCandidateData()
    {
        using var factory = new TestDbContextFactory();
        var candidate = new DiscoveredMovieCandidate
        {
            Code = "SIVR-501",
            Title = "Candidate Title",
            Studio = "S1",
            SourceName = "S1",
            Status = DiscoveredMovieStatus.New,
        };

        await factory.AddAsync(candidate);
        var javinizer = Substitute.For<IJavinizerClient>();
        javinizer.ScrapeAsync("SIVR-501", Arg.Any<CancellationToken>()).Returns(new JavinizerScrapeResult(true, new MovieViewDto { Title = "Real javinizer-go Title" }, null));

        var service = TestServices.MovieDiscoveryService([], factory, MovieAddServiceTests.CreateService(factory, javinizerClient: javinizer), TimeProvider.System);

        await service.AddCandidateAsync(candidate.Id);

        await using var db2 = await factory.CreateDbContextAsync();
        Assert.Equal("Real javinizer-go Title", (await db2.Movies.SingleAsync()).MetaTitle);
    }

    /// <summary>A folder whose .nfo can't be read counts as a lookup without metadata; one without an .nfo doesn't.</summary>
    [Theory]
    [InlineData("it isn't valid XML", "Candidate Title")]
    [InlineData(null, null)]
    public async Task AddCandidateAsync_ALibraryFolderWithoutMetadata_GetsTheCandidatesOnlyWhenItsNfoIsUnreadable(string? nfoReadError, string? title)
    {
        using var factory = new TestDbContextFactory();
        var candidate = new DiscoveredMovieCandidate { Code = "SIVR-501", Title = "Candidate Title", Studio = "S1", SourceName = "S1", Status = DiscoveredMovieStatus.New };
        await factory.AddAsync(candidate);
        var library = Substitute.For<ITestLocalLibrary>();
        library.TryGetMetadataAsync("SIVR-501", Arg.Any<CancellationToken>())
            .Returns(new LocalLookupResult(true, "/media/SIVR-501", new LocalMovieMetadata { IsGenerated = true, NfoReadError = nfoReadError }, null));
        library.RefreshMediaInfoOnlyAsync(Arg.Any<int>(), Arg.Any<CancellationToken>()).Returns(new OperationResult(true, null));

        await TestServices.MovieDiscoveryService([], factory, MovieAddServiceTests.CreateService(factory, localLibraryClient: library), TimeProvider.System).AddCandidateAsync(candidate.Id);

        await using var db = await factory.CreateDbContextAsync();
        Assert.Equal(title, (await db.Movies.SingleAsync()).MetaTitle);
    }

    [Fact]
    public async Task DismissCandidateAsync_MarksCandidateDismissed()
    {
        using var factory = new TestDbContextFactory();
        var candidate = new DiscoveredMovieCandidate { Code = "SIVR-501", Title = "T", Studio = "S1", SourceName = "S1", Status = DiscoveredMovieStatus.New };
        await factory.AddAsync(candidate);
        var candidateId = candidate.Id;

        var movieAddService = Substitute.For<IMovieAddService>();
        var service = TestServices.MovieDiscoveryService([], factory, movieAddService, TimeProvider.System);

        Assert.True(await service.IsUndecidedAsync(candidateId));
        await service.DismissCandidateAsync(candidateId);
        Assert.False(await service.IsUndecidedAsync(candidateId));

        await using var db2 = await factory.CreateDbContextAsync();
        var updated = await db2.DiscoveredMovieCandidates.SingleAsync(c => c.Id == candidateId);
        Assert.Equal(DiscoveredMovieStatus.Dismissed, updated.Status);
    }

    [Fact]
    public async Task AddCandidateAsync_FilesInTheLibrary_AddsItAsGot()
    {
        using var factory = new TestDbContextFactory();
        using var root = new TempDirectory();
        await File.WriteAllTextAsync(Path.Combine(root.AddMovieFolder("SIVR-501"), "SIVR-501.mp4"), "video");
        var candidate = new DiscoveredMovieCandidate { Code = "SIVR-501", Title = "Studio title", Studio = "S1", SourceName = "S1", Status = DiscoveredMovieStatus.New };
        await factory.AddAsync(candidate);
        var adds = MovieAddServiceTests.CreateService(factory, localLibraryClient: TestLocalLibrary.Over(factory, root.Path));

        var outcome = await TestServices.MovieDiscoveryService([], factory, adds, TimeProvider.System).AddCandidateAsync(candidate.Id);

        Assert.Equal(MovieStatus.Got, outcome.Added!.Movie.Status);
        await using var db = await factory.CreateDbContextAsync();
        Assert.Equal(MovieStatus.Got, (await db.Movies.SingleAsync()).Status);
        Assert.Equal(DiscoveredMovieStatus.Added, (await db.DiscoveredMovieCandidates.SingleAsync()).Status);
    }

    private static MovieAddOutcome Added(Movie movie, bool metadataFound, string? metadataError) =>
        new(new MovieAddResult(movie, metadataFound, metadataError), null);

    [Fact]
    public async Task AddCandidateAsync_CodeAlreadyTracked_AddsNothing_MarksItAdded_AndNamesTheMovie()
    {
        using var factory = new TestDbContextFactory();
        var candidate = new DiscoveredMovieCandidate { Code = "SIVR-777", Title = "Studio title", Studio = "S1", SourceName = "S1", Status = DiscoveredMovieStatus.New };
        await factory.AddAsync(candidate);
        var candidateId = candidate.Id;

        var existing = new Movie { Id = 42, Code = "SIVR-777", Status = MovieStatus.Got };
        var movieAddService = Substitute.For<IMovieAddService>();
        movieAddService.AddWithFallbackAsync("SIVR-777", Arg.Any<Func<Movie, CancellationToken, Task>>(), Arg.Any<CancellationToken>()).Returns(new MovieAddOutcome(null, existing));
        var service = TestServices.MovieDiscoveryService([], factory, movieAddService, TimeProvider.System);

        var outcome = await service.AddCandidateAsync(candidateId);

        Assert.Null(outcome.Added);
        Assert.Same(existing, outcome.Existing);
        await using var db2 = await factory.CreateDbContextAsync();
        Assert.Equal(DiscoveredMovieStatus.Added, (await db2.DiscoveredMovieCandidates.SingleAsync(c => c.Id == candidateId)).Status);
    }

    [Fact]
    public async Task GetCandidatesAsync_IsOneNewestFirstList_AcrossStudios_WithTiesInAStableOrder()
    {
        using var factory = new TestDbContextFactory();
        var seen = new DateTime(2026, 12, 2, 10, 0, 0);
        await using (var db = await factory.CreateDbContextAsync())
        {
            // One scan stamps the same FirstSeenAt on everything it finds; TIE-1 and TIE-2 also share a release date.
            db.DiscoveredMovieCandidates.AddRange(
                new DiscoveredMovieCandidate { Code = "TIE-1", Title = "T", Studio = "S1 NO.1 STYLE", SourceName = "S1", ReleaseDate = new DateTime(2026, 10, 1), FirstSeenAt = seen },
                new DiscoveredMovieCandidate { Code = "TIE-2", Title = "T", Studio = "S1 NO.1 STYLE", SourceName = "S1", ReleaseDate = new DateTime(2026, 10, 1), FirstSeenAt = seen },
                new DiscoveredMovieCandidate { Code = "UNDATED-1", Title = "T", Studio = "MOODYZ", SourceName = "Moodyz", FirstSeenAt = seen },
                new DiscoveredMovieCandidate { Code = "NEWEST-1", Title = "T", Studio = "MOODYZ", SourceName = "Moodyz", ReleaseDate = new DateTime(2026, 12, 1), FirstSeenAt = seen },
                new DiscoveredMovieCandidate { Code = "GONE-1", Title = "T", Studio = "MOODYZ", SourceName = "Moodyz", ReleaseDate = new DateTime(2026, 12, 5), Status = DiscoveredMovieStatus.Dismissed });
            db.Actors.Add(new Actor { FirstName = "Tou", LastName = "Shiraishi" });
            await db.SaveChangesAsync();
            var tie = await db.DiscoveredMovieCandidates.SingleAsync(c => c.Code == "TIE-1");
            tie.ActressNames = ["Shiraishi Tou"];
            await db.SaveChangesAsync();
        }
        var service = TestServices.MovieDiscoveryService([], factory, Substitute.For<IMovieAddService>(), TimeProvider.System);

        var candidates = await service.GetCandidatesAsync();

        Assert.Equal(["NEWEST-1", "TIE-1", "TIE-2", "UNDATED-1"], candidates.Select(c => c.Candidate.Code));
        Assert.NotNull(Assert.Single(candidates.Single(c => c.Candidate.Code == "TIE-1").Actresses).ActorId);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("  ")]
    [InlineData(" s1 no.1 style ")]
    [InlineData("MOODYZ")]
    [InlineData("Nobody's Studio")]
    public async Task GetCandidatePageAsync_PagesThroughTheSameListInTheSameOrder(string? studio)
    {
        using var factory = new TestDbContextFactory();
        var seen = new DateTime(2026, 12, 2, 10, 0, 0);
        // Few release dates and scans, so most of the order hangs on the ties; every seventh has been decided on.
        var candidates = Enumerable.Range(0, 40).Select(i => new DiscoveredMovieCandidate
        {
            Code = $"PAGE-{i:D3}",
            Title = "T",
            Studio = i % 3 == 0 ? "MOODYZ" : "S1 NO.1 STYLE",
            SourceName = i % 3 == 0 ? "Moodyz" : "S1",
            ReleaseDate = i % 4 == 0 ? null : new DateTime(2026, 10, 1 + (i % 5)),
            FirstSeenAt = seen.AddDays(-(i % 2)),
            ActressNames = i % 5 == 0 ? ["Shiraishi Tou", "Nobody Known"] : [],
            Status = i % 7 == 0 ? DiscoveredMovieStatus.Dismissed : DiscoveredMovieStatus.New,
        });
        await factory.AddRangeAsync([new Actor { FirstName = "Tou", LastName = "Shiraishi" }, .. candidates]);
        var service = TestServices.MovieDiscoveryService([], factory, Substitute.For<IMovieAddService>(), TimeProvider.System);
        var name = studio?.Trim();
        var expected = (await service.GetCandidatesAsync())
            .Where(v => string.IsNullOrEmpty(name)
                || v.Candidate.Studio.Equals(name, StringComparison.OrdinalIgnoreCase)
                || v.Candidate.SourceName.Equals(name, StringComparison.OrdinalIgnoreCase))
            .ToList();

        var paged = new List<DiscoveredMovieCandidateView>();
        for (var skip = 0; skip <= expected.Count; skip += 7)
        {
            var page = await service.GetCandidatePageAsync(studio, skip, 7);
            Assert.Equal(expected.Count, page.Total);
            Assert.Equal(Math.Min(7, expected.Count - skip), page.Items.Count);
            paged.AddRange(page.Items);
        }

        Assert.Equal(expected.Select(v => v.Candidate.Code), paged.Select(v => v.Candidate.Code));
        Assert.Equal(expected.SelectMany(v => v.Actresses), paged.SelectMany(v => v.Actresses));
        var beyond = await service.GetCandidatePageAsync(studio, 1000, 7);
        Assert.Empty(beyond.Items);
        Assert.Equal(expected.Count, beyond.Total);
    }

    [Fact]
    public async Task GetCandidateStudiosAsync_ListsWhatTheStudioFilterFinds()
    {
        using var factory = new TestDbContextFactory();
        static DiscoveredMovieCandidate Of(int number, string studio, string source, DiscoveredMovieStatus status = DiscoveredMovieStatus.New) =>
            new() { Code = $"STUDIO-{number}", Title = "T", Studio = studio, SourceName = source, Status = status };
        await factory.AddRangeAsync(
            Of(1, "Velvet Orbit", "Velvet"), Of(2, "Velvet Orbit", "Velvet"), Of(3, "NORTHLIGHT", "Northlight"), Of(4, "", "Sunfield"),
            Of(5, "Decided", "Decided", DiscoveredMovieStatus.Dismissed), Of(6, " Spaced", "Sunfield "));
        var service = TestServices.MovieDiscoveryService([], factory, Substitute.For<IMovieAddService>(), TimeProvider.System);

        var studios = await service.GetCandidateStudiosAsync();

        Assert.Equal(["Northlight", "Sunfield", "Velvet", "Velvet Orbit"], studios, StringComparer.OrdinalIgnoreCase);
        foreach (var studio in studios) Assert.NotEqual(0, (await service.GetCandidatePageAsync(studio, 0, 1)).Total);
    }

    [Fact]
    public async Task GetCandidatePageAsync_ReadsTheActorsOnlyForAPageThatNamesOne()
    {
        var selects = new SelectCommandCounter();
        using var factory = new TestDbContextFactory(selects);
        await factory.AddRangeAsync(
            new DiscoveredMovieCandidate { Code = "NAMED-1", Title = "T", Studio = "S1", SourceName = "S1", ReleaseDate = new DateTime(2026, 12, 1), ActressNames = ["Shiraishi Tou"] },
            new DiscoveredMovieCandidate { Code = "UNNAMED-1", Title = "T", Studio = "S1", SourceName = "S1", ReleaseDate = new DateTime(2026, 11, 1) });
        var service = TestServices.MovieDiscoveryService([], factory, Substitute.For<IMovieAddService>(), TimeProvider.System);

        selects.Reset();
        await service.GetCandidatePageAsync(null, 0, 1);
        Assert.Equal(3, selects.Count);

        selects.Reset();
        await service.GetCandidatePageAsync(null, 1, 1);
        Assert.Equal(2, selects.Count);
    }

    [Fact]
    public async Task GetCandidateViewAsync_ResolvesActresses_WhateverTheStatus_OrNull()
    {
        using var factory = new TestDbContextFactory();
        var dismissed = new DiscoveredMovieCandidate
        {
            Code = "SIVR-889",
            Title = "T",
            Studio = "S1",
            SourceName = "S1",
            Status = DiscoveredMovieStatus.Dismissed,
            ActressNames = ["Shiraishi Tou", "Nobody Known"],
        };
        await factory.AddRangeAsync(new Actor { FirstName = "Tou", LastName = "Shiraishi" }, dismissed);
        var dismissedId = dismissed.Id;
        var service = TestServices.MovieDiscoveryService([], factory, Substitute.For<IMovieAddService>(), TimeProvider.System);

        var view = await service.GetCandidateViewAsync(dismissedId);

        Assert.NotNull(view);
        Assert.Equal(DiscoveredMovieStatus.Dismissed, view.Candidate.Status);
        Assert.Equal("Shiraishi Tou", view.Actresses[0].ActorDisplayName);
        Assert.Null(view.Actresses[1].ActorId);
        Assert.Null(await service.GetCandidateViewAsync(dismissedId + 1000));
    }

    [Fact]
    public async Task GetCandidateAsync_ReturnsTheCandidateWhateverItsStatus_OrNull()
    {
        using var factory = new TestDbContextFactory();
        var dismissed = new DiscoveredMovieCandidate { Code = "SIVR-888", Title = "T", Studio = "S1", SourceName = "S1", Status = DiscoveredMovieStatus.Dismissed };
        await factory.AddAsync(dismissed);
        var dismissedId = dismissed.Id;
        var service = TestServices.MovieDiscoveryService([], factory, Substitute.For<IMovieAddService>(), TimeProvider.System);

        var found = await service.GetCandidateAsync(dismissedId);

        Assert.NotNull(found);
        Assert.Equal("SIVR-888", found.Code);
        Assert.Equal(DiscoveredMovieStatus.Dismissed, found.Status);
        Assert.Null(await service.GetCandidateAsync(dismissedId + 1000));
    }
}
