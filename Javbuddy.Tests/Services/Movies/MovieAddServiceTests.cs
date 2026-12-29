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
    internal static MovieAddService CreateService(
        TestDbContextFactory factory,
        IJellyfinClient? jellyfinClient = null,
        ITestLocalLibrary? localLibraryClient = null,
        IJavinizerClient? javinizerClient = null,
        MovieChangeNotifier? notifier = null,
        ILibraryCodeMatcher? matcher = null)
    {
        if (jellyfinClient is null)
        {
            jellyfinClient = Substitute.For<IJellyfinClient>();
            jellyfinClient.LookupMovieAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
                .Returns(new MediaServerLookupResult(true, [], null));
        }

        if (localLibraryClient is null)
        {
            localLibraryClient = Substitute.For<ITestLocalLibrary>();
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
        return new MovieAddService(factory, jellyfinClient, localLibraryClient, localLibraryClient, javinizerClient, notifier, matcher, NullLogger<MovieAddService>.Instance, TimeProvider.System);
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
        Assert.Equal("abc123", (await readDb.Movies.SingleAsync()).Code);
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

        await CreateService(factory, localLibraryClient: localLibraryClient).AddIfNotTrackedAsync("ABC-123");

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
}
