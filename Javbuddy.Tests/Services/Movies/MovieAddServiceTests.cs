using Javbuddy.Models;
using Javbuddy.Services.Common;
using Javbuddy.Services.Javinizer;
using Javbuddy.Services.Jellyfin;
using Javbuddy.Services.LocalLibrary;
using Javbuddy.Services.MediaInfo;
using Javbuddy.Services.MediaServer;
using Javbuddy.Services.Movies;
using Javbuddy.Services.R18Dev;
using Javbuddy.Tests.TestSupport;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;

namespace Javbuddy.Tests.Services.Movies;

public class MovieAddServiceTests
{
    /// <summary>No r18.dev dump is imported. A bare substitute would answer "" for the code.</summary>
    internal static IR18DevDumpStore NoDump() => DumpKnowing(null);

    private static IR18DevDumpStore DumpKnowing(string? code)
    {
        var dump = Substitute.For<IR18DevDumpStore>();
        dump.FindCodeAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(code);
        return dump;
    }

    internal static MovieAddService CreateService(
        TestDbContextFactory factory,
        IJellyfinClient? jellyfinClient = null,
        ITestLocalLibrary? localLibraryClient = null,
        IJavinizerClient? javinizerClient = null,
        MovieChangeNotifier? notifier = null,
        ILibraryCodeMatcher? matcher = null,
        IR18DevDumpStore? dump = null,
        MovieAddLock? addLock = null)
    {
        if (jellyfinClient is null)
        {
            jellyfinClient = Substitute.For<IJellyfinClient>();
            jellyfinClient.LookupMovieAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
                .Returns(new MediaServerLookupResult(true, [], null));
        }

        if (localLibraryClient is null)
        {
            localLibraryClient = StandIns.NoLocalLibrary();
            localLibraryClient.TryGetMetadataAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
                .Returns(new LocalLookupResult(false, null, null, null));
        }

        if (javinizerClient is null)
        {
            javinizerClient = Substitute.For<IJavinizerClient>();
            javinizerClient.ScrapeAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
                .Returns(new JavinizerScrapeResult(false, null, "not configured"));
        }

        notifier ??= TestServices.MovieChangeNotifier();
        matcher ??= new LibraryCodeMatcher(new R18DevLibrarySnapshotCache(factory, TimeProvider.System, notifier));
        return new MovieAddService(factory, jellyfinClient, localLibraryClient, localLibraryClient, localLibraryClient, javinizerClient, notifier, matcher,
            dump ?? NoDump(), addLock ?? new MovieAddLock(), NullLogger<MovieAddService>.Instance, TimeProvider.System);
    }

    [Fact]
    public async Task AddIfNotTrackedAsync_CreatesAMissingMovie_WithTheGivenCode()
    {
        using var factory = new TestDbContextFactory();

        var result = (await CreateService(factory).AddIfNotTrackedAsync("ABC-123")).Added!;

        Assert.Equal("ABC-123", result.Movie.Code);

        await using var db = await factory.CreateDbContextAsync();
        Assert.True(await db.Movies.AnyAsync(m => m.Code == "ABC-123"));
    }

    [Theory]
    [InlineData("carib-010120-001", MovieContentType.Uncensored)]
    [InlineData("SSNI-081", MovieContentType.Censored)]
    public async Task AddIfNotTrackedAsync_SetsTheContentTypeFromTheCode(string code, MovieContentType expected)
    {
        using var factory = new TestDbContextFactory();

        await CreateService(factory).AddIfNotTrackedAsync(code);

        await using var db = await factory.CreateDbContextAsync();
        Assert.Equal(expected, (await db.Movies.SingleAsync(m => m.Code == code)).ContentType);
    }

    [Fact]
    public async Task AddIfNotTrackedAsync_ClearsAllMatchingCanonicalHistoryOnly()
    {
        using var factory = new TestDbContextFactory();
        await using (var db = await factory.CreateDbContextAsync())
        {
            foreach (var code in new[] { "ABC-00123", "ABC-123", "XYZ-999" })
                await DeletedMovieHistory.RecordAsync(db, new Movie { Code = code }, DateTime.UtcNow);
            await db.SaveChangesAsync();
        }

        await CreateService(factory).AddIfNotTrackedAsync("abc123");

        await using var readDb = await factory.CreateDbContextAsync();
        Assert.Equal("XYZ-999", (await readDb.DeletedMovies.SingleAsync()).Code);
        Assert.Equal("ABC-123", (await readDb.Movies.SingleAsync()).Code);
    }

    [Fact]
    public async Task AddIfNotTrackedAsync_JellyfinMatchFound_LinksTheMovieWithoutMarkingItGot()
    {
        using var factory = new TestDbContextFactory();
        var jellyfinClient = Substitute.For<IJellyfinClient>();
        jellyfinClient.LookupMovieAsync("ABC-123", Arg.Any<CancellationToken>())
            .Returns(new MediaServerLookupResult(true,
                [
                    new JellyfinItemDto { Id = "wrong", ServerId = "server-1", Name = "ABC-1234" },
                    new JellyfinItemDto { Id = "item-1", ServerId = "server-1", Name = "ABC-123" },
                ], null));

        await CreateService(factory, jellyfinClient: jellyfinClient).AddIfNotTrackedAsync("ABC-123");

        await using var db = await factory.CreateDbContextAsync();
        var movie = await db.Movies.SingleAsync();
        Assert.Equal(MovieStatus.Missing, movie.Status);
        Assert.Equal("item-1", movie.JellyfinItemId);
    }

    [Fact]
    public async Task AddIfNotTrackedAsync_LocalFolderFound_FileSyncThrows_StillSucceeds()
    {
        using var factory = new TestDbContextFactory();
        var localLibraryClient = Substitute.For<ITestLocalLibrary>();
        localLibraryClient.TryGetMetadataAsync("ABC-123", Arg.Any<CancellationToken>())
            .Returns(new LocalLookupResult(true, "/media/ABC-123", new LocalMovieMetadata { Title = "Local Title" }, null));
        localLibraryClient.RefreshMediaInfoOnlyAsync(Arg.Any<int>(), Arg.Any<CancellationToken>())
            .Returns<OperationResult>(_ => throw new UnauthorizedAccessException());

        var result = (await CreateService(factory, localLibraryClient: localLibraryClient).AddIfNotTrackedAsync("ABC-123")).Added!;

        Assert.True(result.MetadataFound);
    }

    [Fact]
    public async Task AddIfNotTrackedAsync_LocalFolderFound_SyncsTheMovieFiles()
    {
        using var factory = new TestDbContextFactory();
        var localLibraryClient = Substitute.For<ITestLocalLibrary>();
        localLibraryClient.TryGetMetadataAsync("ABC-123", Arg.Any<CancellationToken>())
            .Returns(new LocalLookupResult(true, "/media/ABC-123", new LocalMovieMetadata { Title = "Local Title" }, null));

        var result = (await CreateService(factory, localLibraryClient: localLibraryClient).AddIfNotTrackedAsync("ABC-123")).Added!;

        await localLibraryClient.Received(1).RefreshMediaInfoOnlyAsync(result.Movie.Id, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task AddIfNotTrackedAsync_NoJellyfinMatch_LocalMetadataFound_AppliesLocalMetadata()
    {
        using var factory = new TestDbContextFactory();
        var localLibraryClient = Substitute.For<ITestLocalLibrary>();
        localLibraryClient.TryGetMetadataAsync("ABC-123", Arg.Any<CancellationToken>())
            .Returns(new LocalLookupResult(true, "/media/ABC-123", new LocalMovieMetadata { Title = "Local Title" }, null));

        var result = (await CreateService(factory, localLibraryClient: localLibraryClient).AddIfNotTrackedAsync("ABC-123")).Added!;

        Assert.True(result.MetadataFound);
        Assert.Equal(MovieMetadataSource.Library, result.MetadataSource);

        await using var db = await factory.CreateDbContextAsync();
        var movie = await db.Movies.SingleAsync();
        Assert.Equal("Local Title", movie.MetaTitle);
        Assert.Equal("Local", movie.MetaSourceName);
    }

    [Theory]
    [InlineData(false, 90)]
    [InlineData(true, null)]
    public async Task AddIfNotTrackedAsync_LocalMetadataWithoutRuntime_FillsRuntimeFromVideoDurationOnlyWhenAnNfoExists(bool isGenerated, int? expectedRuntime)
    {
        using var factory = new TestDbContextFactory();
        var localLibraryClient = Substitute.For<ITestLocalLibrary>();
        var metadata = new LocalMovieMetadata
        {
            Title = isGenerated ? null : "Local Title",
            IsGenerated = isGenerated,
            MediaProbe = new MediaProbeResult { Success = true, DurationSeconds = 5400 },
        };
        localLibraryClient.TryGetMetadataAsync("ABC-123", Arg.Any<CancellationToken>())
            .Returns(new LocalLookupResult(true, "/media/ABC-123", metadata, null));

        var result = (await CreateService(factory, localLibraryClient: localLibraryClient).AddIfNotTrackedAsync("ABC-123")).Added!;

        // A folder without an .nfo gives no metadata.
        Assert.Equal(isGenerated ? null : MovieMetadataSource.Library, result.MetadataSource);
        await using var db = await factory.CreateDbContextAsync();
        var movie = await db.Movies.SingleAsync();
        Assert.Equal(expectedRuntime, movie.MetaRuntimeMinutes);
    }

    [Fact]
    public async Task AddIfNotTrackedAsync_NoLocalMetadata_FallsBackToJavinizerScrape()
    {
        using var factory = new TestDbContextFactory();
        var localLibraryClient = Substitute.For<ITestLocalLibrary>();
        localLibraryClient.TryGetMetadataAsync("ABC-123", Arg.Any<CancellationToken>())
            .Returns(new LocalLookupResult(false, null, null, null));

        var javinizerClient = Substitute.For<IJavinizerClient>();
        javinizerClient.ScrapeAsync("ABC-123", Arg.Any<CancellationToken>())
            .Returns(new JavinizerScrapeResult(true, new MovieViewDto { Title = "Scraped Title", Runtime = 120, SourceName = "javinizer-go" }, null));

        var result = (await CreateService(factory, localLibraryClient: localLibraryClient, javinizerClient: javinizerClient)
            .AddIfNotTrackedAsync("ABC-123")).Added!;

        Assert.True(result.MetadataFound);
        Assert.Equal(MovieMetadataSource.Javinizer, result.MetadataSource);

        await using var db = await factory.CreateDbContextAsync();
        var movie = await db.Movies.SingleAsync();
        Assert.Equal("Scraped Title", movie.MetaTitle);
        Assert.Equal(120, movie.MetaRuntimeMinutes);
        Assert.Equal("javinizer-go", movie.MetaSourceName);
    }

    [Fact]
    public async Task AddIfNotTrackedAsync_NoLocalMetadataAndScrapeFails_ReturnsMetadataNotFoundWithError()
    {
        using var factory = new TestDbContextFactory();
        var localLibraryClient = Substitute.For<ITestLocalLibrary>();
        localLibraryClient.TryGetMetadataAsync("ABC-123", Arg.Any<CancellationToken>())
            .Returns(new LocalLookupResult(false, null, null, null));

        var javinizerClient = Substitute.For<IJavinizerClient>();
        javinizerClient.ScrapeAsync("ABC-123", Arg.Any<CancellationToken>())
            .Returns(new JavinizerScrapeResult(false, null, "javinizer-go is not configured."));

        var result = (await CreateService(factory, localLibraryClient: localLibraryClient, javinizerClient: javinizerClient)
            .AddIfNotTrackedAsync("ABC-123")).Added!;

        Assert.False(result.MetadataFound);
        Assert.Null(result.MetadataSource);
        Assert.Equal("javinizer-go is not configured.", result.MetadataError);
    }

    [Theory]
    [InlineData("ABC-123")]
    [InlineData("abc123")]
    [InlineData("ABC-00123")]
    public async Task AddIfNotTrackedAsync_CodeMatchingATrackedMovie_AddsNothingAndReturnsIt(string code)
    {
        using var factory = new TestDbContextFactory();
        var existingId = (await factory.AddAsync(new Movie { Code = "ABC-123", Status = MovieStatus.Got })).Id;

        var outcome = await CreateService(factory).AddIfNotTrackedAsync(code);

        Assert.Null(outcome.Added);
        Assert.Equal(existingId, outcome.Existing?.Id);
        Assert.Equal("ABC-123", outcome.Existing?.Code);
        await using var readDb = await factory.CreateDbContextAsync();
        Assert.Single(await readDb.Movies.ToListAsync());
    }

    [Fact]
    public async Task AddIfNotTrackedAsync_UntrackedOrOnlyDeletedCode_AddsIt()
    {
        using var factory = new TestDbContextFactory();
        await using (var db = await factory.CreateDbContextAsync())
        {
            await DeletedMovieHistory.RecordAsync(db, new Movie { Code = "XYZ-999" }, DateTime.UtcNow);
            await db.SaveChangesAsync();
        }
        var service = CreateService(factory);

        var added = await service.AddIfNotTrackedAsync("ABC-123");
        var readded = await service.AddIfNotTrackedAsync("XYZ-999");

        Assert.Null(added.Existing);
        Assert.Equal("ABC-123", added.Added?.Movie.Code);
        Assert.Null(readded.Existing);
        Assert.Equal("XYZ-999", readded.Added?.Movie.Code);
        // The first add's notification dropped the matcher's snapshot, so adding again is caught.
        Assert.Equal(added.Added!.Movie.Id, (await service.AddIfNotTrackedAsync("ABC-123")).Existing?.Id);
    }

    [Fact]
    public async Task AddIfNotTrackedAsync_AddedSinceTheSnapshot_ReturnsTheExistingMovieInsteadOfThrowing()
    {
        using var factory = new TestDbContextFactory();
        var notifier = TestServices.MovieChangeNotifier();
        var matcher = new LibraryCodeMatcher(new R18DevLibrarySnapshotCache(factory, TimeProvider.System, notifier));
        Assert.Null((await matcher.MatchAsync("ABC-123")).Tracked);
        var existingId = (await factory.AddAsync(new Movie { Code = "ABC-123" })).Id;
        await using (var db = await factory.CreateDbContextAsync())
        {
            await DeletedMovieHistory.RecordAsync(db, new Movie { Code = "ABC-123" }, DateTime.UtcNow);
            await db.SaveChangesAsync();
        }

        var outcome = await CreateService(factory, notifier: notifier, matcher: matcher).AddIfNotTrackedAsync("abc-123");

        Assert.Null(outcome.Added);
        Assert.Equal(existingId, outcome.Existing?.Id);
        await using var readDb = await factory.CreateDbContextAsync();
        Assert.Single(await readDb.Movies.ToListAsync());
        // The refused add leaves the delete history alone.
        Assert.Single(await readDb.DeletedMovies.ToListAsync());
    }

    [Fact]
    public async Task AddIfNotTrackedAsync_GivesTheMovieTheWatchHistoryOfTheDeletedOne()
    {
        using var factory = new TestDbContextFactory();
        await factory.AddAsync(new MoviePlayback { MovieCode = "ABC-123", SecondsPlayed = 400 });

        var result = (await CreateService(factory).AddIfNotTrackedAsync("abc-123")).Added!;

        await using var db = await factory.CreateDbContextAsync();
        Assert.Equal(result.Movie.Id, (await db.MoviePlaybacks.SingleAsync()).MovieId);
    }

    /// <summary>The second add starts while the first has looked for the code and is about to save it.</summary>
    [Theory]
    [InlineData("HRBP-511", "hrbp511")]
    [InlineData("hrbp00511", "HRBP-511")]
    [InlineData("carib-010120-001", "CARIB_010120_001")]
    public async Task AddIfNotTrackedAsync_TwoSpellingsAtOnce_GiveOneMovie(string first, string second)
    {
        var nextSave = new BeforeNextSave();
        using var factory = TestDbContextFactory.WithConnectionPerContext(nextSave);
        var notifier = TestServices.MovieChangeNotifier();
        var matcher = new LibraryCodeMatcher(new R18DevLibrarySnapshotCache(factory, TimeProvider.System, notifier));
        var addLock = new MovieAddLock();
        MovieAddService Service() => CreateService(factory, notifier: notifier, matcher: matcher, addLock: addLock);
        Task<MovieAddOutcome>? other = null;
        nextSave.Do(
            () => Task.WhenAny(other = Task.Run(() => Service().AddIfNotTrackedAsync(second)), Task.Delay(700)),
            db => db.ChangeTracker.Entries<Movie>().Any(entry => entry.State == EntityState.Added));

        var added = (await Service().AddIfNotTrackedAsync(first)).Added!;
        var outcome = await other!;

        Assert.Null(outcome.Added);
        Assert.Equal((added.Movie.Id, added.Movie.Code), (outcome.Existing!.Id, outcome.Existing.Code));
        await using var readDb = await factory.CreateDbContextAsync();
        Assert.Equal(1, await readDb.Movies.CountAsync());
    }

    [Fact]
    public async Task AddIfNotTrackedAsync_AnotherMovieIsAdded_WhileOneIsLookedUp()
    {
        using var factory = TestDbContextFactory.WithConnectionPerContext();
        var addLock = new MovieAddLock();
        var lookup = new TaskCompletionSource<JavinizerScrapeResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        var lookupStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var slow = Substitute.For<IJavinizerClient>();
        slow.ScrapeAsync("ABC-123", Arg.Any<CancellationToken>()).Returns(_ =>
        {
            lookupStarted.SetResult();
            return lookup.Task;
        });

        var first = CreateService(factory, javinizerClient: slow, addLock: addLock).AddIfNotTrackedAsync("ABC-123");
        await lookupStarted.Task.WaitAsync(TimeSpan.FromSeconds(30));
        var second = await CreateService(factory, addLock: addLock).AddIfNotTrackedAsync("XYZ-999").WaitAsync(TimeSpan.FromSeconds(30));
        lookup.SetResult(new JavinizerScrapeResult(false, null, "nothing"));

        Assert.NotNull(second.Added);
        Assert.NotNull((await first).Added);
    }

    [Theory]
    [InlineData("hrbp511", "HRBP-511")]
    [InlineData("hrbp00511", "HRBP-511")]
    [InlineData("118abw-001", "118ABW-001")]
    [InlineData("carib-010120-001", "carib-010120-001")]
    [InlineData("h4610-ori1234", "h4610-ori1234")]
    [InlineData("fc2-ppv-1234567", "FC2-PPV-1234567")]
    public async Task AddIfNotTrackedAsync_StoresTheStandardForm_AndLooksThatUp(string code, string stored)
    {
        using var factory = new TestDbContextFactory();
        var javinizer = Substitute.For<IJavinizerClient>();
        javinizer.ScrapeAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(new JavinizerScrapeResult(false, null, "nothing"));

        var added = (await CreateService(factory, javinizerClient: javinizer).AddIfNotTrackedAsync(code)).Added!;

        Assert.Equal(stored, added.Movie.Code);
        await javinizer.Received(1).ScrapeAsync(stored, Arg.Any<CancellationToken>());
        await using var db = await factory.CreateDbContextAsync();
        Assert.Equal(stored, (await db.Movies.SingleAsync()).Code);
    }

    [Theory]
    [InlineData("savr1195", "SAVR-01195", "SAVR-01195")]
    [InlineData("118abw00001", "ABW-001", "ABW-001")]
    // Not a DMM code, so the dump isn't asked.
    [InlineData("carib-010120-001", "OTHER-001", "carib-010120-001")]
    public async Task AddIfNotTrackedAsync_UsesTheDumpsSpelling(string code, string known, string stored)
    {
        using var factory = new TestDbContextFactory();

        var added = (await CreateService(factory, dump: DumpKnowing(known)).AddIfNotTrackedAsync(code)).Added!;

        Assert.Equal(stored, added.Movie.Code);
    }

    [Fact]
    public async Task AddIfNotTrackedAsync_KeepsThePrefix_WhenTheLibraryFolderHasIt()
    {
        using var factory = new TestDbContextFactory();
        var library = StandIns.NoLocalLibrary();
        library.TryGetMetadataAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(new LocalLookupResult(false, null, null, null));
        library.ResolveMovieFolderPathAsync("118ABW-001", Arg.Any<CancellationToken>()).Returns("/media/118ABW-001");

        var added = (await CreateService(factory, localLibraryClient: library, dump: DumpKnowing("ABW-001")).AddIfNotTrackedAsync("118abw-001")).Added!;

        Assert.Equal("118ABW-001", added.Movie.Code);
    }

    [Fact]
    public async Task AddIfNotTrackedAsync_ADumpThatCantBeRead_DoesNotFailTheAdd()
    {
        using var factory = new TestDbContextFactory();
        var dump = Substitute.For<IR18DevDumpStore>();
        dump.FindCodeAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns<string?>(_ => throw new InvalidOperationException("malformed"));

        var added = (await CreateService(factory, dump: dump).AddIfNotTrackedAsync("hrbp511")).Added!;

        Assert.Equal("HRBP-511", added.Movie.Code);
    }
}
