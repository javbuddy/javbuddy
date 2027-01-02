using Javbuddy.Data;
using Javbuddy.Models;
using Javbuddy.Services.Common;
using Javbuddy.Services.Infrastructure;
using Javbuddy.Services.Javinizer;
using Javbuddy.Services.Jellyfin;
using Javbuddy.Services.LocalLibrary;
using Javbuddy.Services.MediaInfo;
using Javbuddy.Services.MediaServer;
using Javbuddy.Services.Movies;
using Javbuddy.Services.Nfo;
using Javbuddy.Services.R18Dev;
using Javbuddy.Services.Trickplay;
using Javbuddy.Tests.TestSupport;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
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
        MovieAddLock? addLock = null,
        INfoSyncService? nfoSync = null,
        MovieAddLookups? lookups = null,
        TimeProvider? timeProvider = null)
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
        return new MovieAddService(factory, jellyfinClient, localLibraryClient, localLibraryClient, localLibraryClient, nfoSync ?? Substitute.For<INfoSyncService>(), javinizerClient, notifier, matcher,
            dump ?? NoDump(), addLock ?? new MovieAddLock(), lookups ?? new MovieAddLookups(), NullLogger<MovieAddService>.Instance, timeProvider ?? TimeProvider.System);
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
            foreach (var (code, day) in new[] { ("ABC-00123", 2), ("ABC-0123", 5), ("ABC-123", 3), ("XYZ-999", 9) })
                await DeletedMovieHistory.RecordAsync(db, new Movie { Code = code }, new DateTime(2026, 1, day, 0, 0, 0, DateTimeKind.Utc));
            await db.SaveChangesAsync();
        }

        var added = (await CreateService(factory).AddIfNotTrackedAsync("abc123")).Added!;

        // The last of the three.
        Assert.Equal(new DateTime(2026, 1, 5), added.DeletedAt);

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
        Assert.Null(added.Added?.DeletedAt);
        Assert.NotNull(readded.Added?.DeletedAt);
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

        var lookups = new MovieAddLookups();
        var outcome = await CreateService(factory, notifier: notifier, matcher: matcher, lookups: lookups).AddIfNotTrackedAsync("abc-123");

        Assert.Null(outcome.Added);
        Assert.Equal(existingId, outcome.Existing?.Id);
        await using var readDb = await factory.CreateDbContextAsync();
        Assert.Single(await readDb.Movies.ToListAsync());
        Assert.Null(outcome.Warning);
        Assert.Null(lookups.Find("ABC-123"));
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

    /// <summary>The library over a temp folder, with a video prober that reads 90 minutes or nothing.</summary>
    private static TestLocalLibrary LibraryIn(TestDbContextFactory factory, TempDirectory root, bool videoReadable = true)
    {
        var prober = Substitute.For<IMediaInfoProber>();
        prober.ProbeAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(videoReadable ? new MediaProbeResult { Success = true, DurationSeconds = 5400 } : new MediaProbeResult { Success = false, ErrorMessage = "no video stream" });
        return TestLocalLibrary.Over(factory, root.Path, prober);
    }

    private static MovieRescanService Rescan(TestDbContextFactory factory, TestLocalLibrary library, INfoSyncService nfoSync) =>
        new(factory, library, library, library, library, StandIns.NoJavinizer(), Substitute.For<IJellyfinClient>(), nfoSync, Substitute.For<ITrickplayTrigger>(),
            TestServices.MovieChangeNotifier(), NullLogger<MovieRescanService>.Instance, TestServices.TaskActivityTracker(), TimeProvider.System);

    /// <summary>A rescan right after the add has to agree with it.</summary>
    [Theory]
    [InlineData("ABC-123.mp4", true, MovieStatus.Got)]
    [InlineData("ABC-123.mp4", false, MovieStatus.Got)] // a video that can't be read is still one
    [InlineData("ABC-123.nfo", true, MovieStatus.Missing)]
    [InlineData("ABC-123-trailer.mp4", true, MovieStatus.Missing)]
    [InlineData("ABC-123.repairing.mp4", true, MovieStatus.Missing)]
    [InlineData("extras/interview.mp4", true, MovieStatus.Missing)]
    public async Task AddIfNotTrackedAsync_TheMoviesFolderExists_IsGotOnlyWithAVideo_LikeARescan(string file, bool videoReadable, MovieStatus expected)
    {
        using var factory = new TestDbContextFactory();
        using var root = new TempDirectory();
        var path = Path.Combine(root.AddMovieFolder("ABC-123"), file);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        await File.WriteAllTextAsync(path, file.EndsWith(".nfo", StringComparison.Ordinal) ? "<movie><title>From the file</title></movie>" : "video");
        var library = LibraryIn(factory, root, videoReadable);

        var added = (await CreateService(factory, localLibraryClient: library).AddIfNotTrackedAsync("ABC-123")).Added!;

        Assert.Equal(expected, added.Movie.Status);
        await using (var db = await factory.CreateDbContextAsync()) Assert.Equal(expected, (await db.Movies.SingleAsync()).Status);
        Assert.True((await Rescan(factory, library, Substitute.For<INfoSyncService>()).RescanAsync(added.Movie.Id)).Success);
        await using (var db = await factory.CreateDbContextAsync()) Assert.Equal(expected, (await db.Movies.SingleAsync()).Status);
    }

    [Fact]
    public async Task AddIfNotTrackedAsync_AMovieThatIsGotAtOnce_IsAsARescanWouldLeaveIt()
    {
        using var factory = new TestDbContextFactory();
        using var root = new TempDirectory();
        var folder = root.AddMovieFolder("ABC-123");
        await File.WriteAllTextAsync(Path.Combine(folder, "ABC-123.mp4"), "video");
        await File.WriteAllTextAsync(Path.Combine(folder, "ABC-123.nfo"), "<movie><title>From the file</title><runtime>90</runtime><genre>Drama</genre><actor><name>Sample Actor</name></actor></movie>");
        await File.WriteAllTextAsync(Path.Combine(folder, "fanart.jpg"), "image");
        var library = LibraryIn(factory, root);
        var nfoSync = new NfoSyncService(factory, library, NullLogger<NfoSyncService>.Instance, new DatabaseMaintenanceGate(), TimeProvider.System, Substitute.For<INfoAutoResolveQueue>());
        async Task<object> StateAsync()
        {
            await using var db = await factory.CreateDbContextAsync();
            var m = await db.Movies.Include(m => m.MovieFiles).AsSingleQuery().SingleAsync();
            return (
                (m.Status, m.MetaTitle, m.MetaGenres, m.MetaRuntimeMinutes, m.MetaSourceName),
                (m.FileCount, m.LocalFileSizeBytes, m.MediaVideoFileName, m.FileAddedAt, m.LocalRootPath, Files: m.MovieFiles.Count),
                (m.MediaImagesSignature, m.MediaNfoLastWriteUtc, m.NfoImportedLastWriteUtc),
                (m.NfoDriftKind, m.NfoBaselineJson, m.NfoBaselineLastWriteUtc, m.NfoBaselineSize));
        }

        var added = (await CreateService(factory, localLibraryClient: library, nfoSync: nfoSync).AddIfNotTrackedAsync("ABC-123")).Added!;
        var afterAdd = await StateAsync();
        Assert.True((await Rescan(factory, library, nfoSync).RescanAsync(added.Movie.Id)).Success);

        Assert.Equal(await StateAsync(), afterAdd);
        await using var db = await factory.CreateDbContextAsync();
        var movie = await db.Movies.SingleAsync();
        Assert.Equal((MovieStatus.Got, NfoDriftKind.None), (movie.Status, movie.NfoDriftKind));
        Assert.NotNull(movie.NfoBaselineJson);
        Assert.NotNull(movie.MediaImagesSignature);
    }

    [Fact]
    public async Task AddIfNotTrackedAsync_TheStatusCantBeSaved_ReturnsTheMovieAsItIsStored()
    {
        using var factory = new TestDbContextFactory(new FailSavingGotInterceptor());
        using var root = new TempDirectory();
        await File.WriteAllTextAsync(Path.Combine(root.AddMovieFolder("ABC-123"), "ABC-123.mp4"), "video");

        var added = (await CreateService(factory, localLibraryClient: LibraryIn(factory, root)).AddIfNotTrackedAsync("ABC-123")).Added!;

        await using var db = await factory.CreateDbContextAsync();
        Assert.True(await db.MovieFiles.AnyAsync());
        Assert.Equal(MovieStatus.Missing, (await db.Movies.SingleAsync()).Status);
        Assert.Equal(MovieStatus.Missing, added.Movie.Status);
    }

    private sealed class FailSavingGotInterceptor : SaveChangesInterceptor
    {
        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default) =>
            eventData.Context!.ChangeTracker.Entries<Movie>().Any(e => e.Entity.Status == MovieStatus.Got)
                ? throw new IOException("The disk is full.")
                : ValueTask.FromResult(result);
    }

    /// <summary>The lookup stores the video's name and size before the sync, which mustn't pass for files that were synced.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AddIfNotTrackedAsync_TheFileSyncFails_StaysWanted(bool throws)
    {
        using var factory = new TestDbContextFactory();
        var library = Substitute.For<ITestLocalLibrary>();
        library.TryGetMetadataAsync("ABC-123", Arg.Any<CancellationToken>())
            .Returns(new LocalLookupResult(true, "/media/ABC-123", new LocalMovieMetadata { Title = "Local Title", VideoFileName = "ABC-123.mp4", VideoFileSizeBytes = 5 }, null));
        library.RefreshMediaInfoOnlyAsync(Arg.Any<int>(), Arg.Any<CancellationToken>())
            .Returns(_ => throws ? throw new IOException("The drive is gone.") : new OperationResult(false, "Could not read the video file."));

        var added = (await CreateService(factory, localLibraryClient: library).AddIfNotTrackedAsync("ABC-123")).Added!;

        Assert.Equal((true, MovieStatus.Missing), (added.MetadataFound, added.Movie.Status));
        await using var db = await factory.CreateDbContextAsync();
        Assert.Equal(MovieStatus.Missing, (await db.Movies.SingleAsync()).Status);
    }

    [Fact]
    public async Task AddIfNotTrackedAsync_TheFolderCantBeRead_StaysWanted()
    {
        using var factory = new TestDbContextFactory();
        var library = StandIns.NoLocalLibrary();
        library.TryGetMetadataAsync("ABC-123", Arg.Any<CancellationToken>())
            .Returns(new LocalLookupResult(false, null, null, "unreadable", FolderUnreadable: true));

        var added = (await CreateService(factory, localLibraryClient: library).AddIfNotTrackedAsync("ABC-123")).Added!;

        Assert.Equal(MovieStatus.Missing, added.Movie.Status);
        await library.DidNotReceiveWithAnyArgs().RefreshMediaInfoOnlyAsync(default, default);
    }

    /// <summary>The files and the status are there, so what fails afterwards doesn't undo them.</summary>
    [Fact]
    public async Task AddIfNotTrackedAsync_TheNfoCheckFails_TheMovieIsStillGot()
    {
        using var factory = new TestDbContextFactory();
        using var root = new TempDirectory();
        await File.WriteAllTextAsync(Path.Combine(root.AddMovieFolder("ABC-123"), "ABC-123.mp4"), "video");
        var nfoSync = Substitute.For<INfoSyncService>();
        nfoSync.CheckMovieNfoConflictAsync(Arg.Any<int>(), Arg.Any<CancellationToken>()).Returns<ActorNfoConflictCheckResult>(_ => throw new IOException("gone"));

        var added = (await CreateService(factory, localLibraryClient: LibraryIn(factory, root), nfoSync: nfoSync).AddIfNotTrackedAsync("ABC-123")).Added!;

        Assert.Equal(MovieStatus.Got, added.Movie.Status);
    }

    /// <summary>The page that added it and the next check of the code both go by the new status.</summary>
    [Fact]
    public async Task AddIfNotTrackedAsync_AMovieThatIsGotAtOnce_IsGotForTheCodeMatcherToo()
    {
        using var factory = new TestDbContextFactory();
        using var root = new TempDirectory();
        await File.WriteAllTextAsync(Path.Combine(root.AddMovieFolder("ABC-123"), "ABC-123.mp4"), "video");
        var notifier = TestServices.MovieChangeNotifier();
        var matcher = new LibraryCodeMatcher(new R18DevLibrarySnapshotCache(factory, TimeProvider.System, notifier));
        // Reads the library again at each change, as an open page does.
        var seen = new List<MovieStatus?>();
        notifier.Changed += () => seen.Add(matcher.MatchAsync("ABC-123").GetAwaiter().GetResult().Tracked?.Status);

        await CreateService(factory, localLibraryClient: LibraryIn(factory, root), notifier: notifier, matcher: matcher).AddIfNotTrackedAsync("abc123");

        Assert.Equal([MovieStatus.Missing, MovieStatus.Got], seen);
        Assert.Equal(MovieStatus.Got, (await matcher.MatchAsync("ABC-123")).Tracked?.Status);
    }

    /// <summary>What the calls of one app share, with a clock for the wait and a javinizer-go that answers when the test
    /// says so. Each call gets a service of its own, as each request does.</summary>
    private sealed class TwoAdds : IDisposable
    {
        private readonly TestDbContextFactory factory;
        private readonly MovieChangeNotifier notifier = TestServices.MovieChangeNotifier();
        private readonly LibraryCodeMatcher matcher;
        private readonly MovieAddLock addLock = new();
        private readonly ITestLocalLibrary? library;
        private readonly IJavinizerClient javinizer = Substitute.For<IJavinizerClient>();
        private readonly SemaphoreSlim asked = new(0);

        public TwoAdds(TestDbContextFactory factory, ITestLocalLibrary? library = null)
        {
            (this.factory, this.library) = (factory, library);
            matcher = new LibraryCodeMatcher(new R18DevLibrarySnapshotCache(factory, TimeProvider.System, notifier));
            javinizer.ScrapeAsync("ABC-123", Arg.Any<CancellationToken>()).Returns(call =>
            {
                asked.Release();
                return Answer.Task.WaitAsync(call.Arg<CancellationToken>());
            });
        }

        public MovieAddLookups Lookups { get; } = new();

        public SignalingFakeTimeProvider Clock { get; } = new();

        public TaskCompletionSource<JavinizerScrapeResult> Answer { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public static JavinizerScrapeResult Found => new(true, new MovieViewDto { Title = "Scraped Title" }, null);

        public static JavinizerScrapeResult Nothing => new(false, null, "nothing");

        public MovieAddService Service() =>
            CreateService(factory, localLibraryClient: library, javinizerClient: javinizer, notifier: notifier, matcher: matcher, addLock: addLock, lookups: Lookups, timeProvider: Clock);

        public Task<MovieAddOutcome> AddAsync(string code, CancellationToken ct = default) => Service().AddIfNotTrackedAsync(code, ct);

        /// <summary>Completes once one more add asks javinizer-go.</summary>
        public async Task LookingUpAsync() => Assert.True(await asked.WaitAsync(TimeSpan.FromSeconds(30)));

        /// <summary>The first add, once it is looking the movie up, and a second one, once it is waiting for that.</summary>
        public async Task<(Task<MovieAddOutcome> First, Task<MovieAddOutcome> Second)> StartAsync(CancellationToken first = default, CancellationToken second = default)
        {
            var adding = AddAsync("ABC-123", first);
            await LookingUpAsync();
            var waiting = AddAsync("abc00123", second);
            await Clock.WaitForTimerAsync();
            Assert.False(waiting.IsCompleted);
            return (adding, waiting);
        }

        public void Delete()
        {
            using (var db = factory.CreateDbContext())
            {
                db.Movies.Remove(db.Movies.Single());
                db.SaveChanges();
            }
            notifier.NotifyChanged();
        }

        public void Dispose() => factory.Dispose();
    }

    [Fact]
    public async Task AddIfNotTrackedAsync_AddedTwiceAtOnce_TheSecondWaitsForTheLookup()
    {
        var factory = TestDbContextFactory.WithConnectionPerContext();
        using var adds = new TwoAdds(factory);
        var (first, second) = await adds.StartAsync();

        adds.Answer.SetResult(TwoAdds.Found);

        var outcome = await second;
        // As soon as the second add answers, the metadata is there.
        await using (var db = await factory.CreateDbContextAsync()) Assert.Equal("Scraped Title", (await db.Movies.SingleAsync()).MetaTitle);
        Assert.Null(outcome.Added);
        Assert.Null(outcome.Warning);
        Assert.Equal((await first).Added!.Movie.Id, outcome.Existing!.Id);
        Assert.Null(adds.Lookups.Find("ABC-123"));
        // Nobody waits any more.
        Assert.NotNull((await adds.AddAsync("ABC-123")).Existing);
        Assert.False(await adds.Clock.TryWaitForTimerAsync(TimeSpan.Zero));
    }

    [Fact]
    public async Task AddIfNotTrackedAsync_TheLookupMadeTheMovieGot_TheSecondAddSaysSo()
    {
        var factory = TestDbContextFactory.WithConnectionPerContext();
        var found = new TaskCompletionSource<LocalLookupResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        var asked = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var library = Substitute.For<ITestLocalLibrary>();
        library.TryGetMetadataAsync("ABC-123", Arg.Any<CancellationToken>()).Returns(_ =>
        {
            asked.TrySetResult();
            return found.Task;
        });
        library.RefreshMediaInfoOnlyAsync(Arg.Any<int>(), Arg.Any<CancellationToken>()).Returns(async call =>
        {
            await factory.AddAsync(new MovieFile { MovieId = call.Arg<int>(), FileName = "ABC-123.mp4", IsPrimary = true });
            return new OperationResult(true, null);
        });
        using var adds = new TwoAdds(factory, library);
        var first = adds.AddAsync("ABC-123");
        await asked.Task.WaitAsync(TimeSpan.FromSeconds(30));
        var second = adds.AddAsync("ABC-123");
        await adds.Clock.WaitForTimerAsync();

        found.SetResult(new LocalLookupResult(true, "/media/ABC-123", new LocalMovieMetadata { Title = "Local Title", VideoFileName = "ABC-123.mp4", VideoFileSizeBytes = 5 }, null));

        Assert.Equal(MovieStatus.Got, (await second).Existing!.Status);
        Assert.Equal(MovieStatus.Got, (await first).Added!.Movie.Status);
    }

    [Theory]
    [InlineData("finds nothing")]
    [InlineData("throws")]
    [InlineData("is cancelled")]
    public async Task AddIfNotTrackedAsync_TheLookupFails_TheSecondAddReturnsTheMovie(string how)
    {
        using var adds = new TwoAdds(TestDbContextFactory.WithConnectionPerContext());
        using var cancel = new CancellationTokenSource();
        var (first, second) = await adds.StartAsync(first: cancel.Token);

        if (how == "is cancelled") await cancel.CancelAsync();
        else if (how == "throws") adds.Answer.SetException(new InvalidOperationException("lookup exploded"));
        else adds.Answer.SetResult(TwoAdds.Nothing);

        var outcome = await second;
        Assert.Equal(("ABC-123", MovieStatus.Missing), (outcome.Existing!.Code, outcome.Existing.Status));
        Assert.Null(outcome.Warning);
        Assert.Null(adds.Lookups.Find("ABC-123"));
        if (how == "is cancelled") await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first);
        else if (how == "throws") await Assert.ThrowsAsync<InvalidOperationException>(() => first);
        else Assert.False((await first).Added!.MetadataFound);
    }

    [Fact]
    public async Task AddIfNotTrackedAsync_TheWaitRunsOut_ReturnsTheMovieWithAWarning()
    {
        using var adds = new TwoAdds(TestDbContextFactory.WithConnectionPerContext());
        var (first, second) = await adds.StartAsync();

        adds.Clock.Advance(MovieAddService.LookupWait - TimeSpan.FromSeconds(1));
        Assert.False(second.IsCompleted);
        adds.Clock.Advance(TimeSpan.FromSeconds(1));

        var outcome = await second;
        Assert.Equal("ABC-123", outcome.Existing!.Code);
        Assert.Equal(MovieAddService.StillLookedUp, outcome.Warning);
        Assert.False(first.IsCompleted);
        adds.Answer.SetResult(TwoAdds.Found);
        Assert.True((await first).Added!.MetadataFound);
    }

    [Fact]
    public async Task AddIfNotTrackedAsync_CancellingTheSecondAdd_LeavesTheFirstAlone()
    {
        using var adds = new TwoAdds(TestDbContextFactory.WithConnectionPerContext());
        using var cancel = new CancellationTokenSource();
        var (first, second) = await adds.StartAsync(second: cancel.Token);

        await cancel.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => second);
        Assert.False(first.IsCompleted);
        adds.Answer.SetResult(TwoAdds.Found);
        Assert.True((await first).Added!.MetadataFound);
    }

    [Fact]
    public async Task AddIfNotTrackedAsync_DeletedDuringTheLookup_TheSecondAddAddsItAgain()
    {
        var factory = TestDbContextFactory.WithConnectionPerContext();
        using var adds = new TwoAdds(factory);
        var (first, second) = await adds.StartAsync();

        adds.Delete();
        adds.Answer.SetResult(TwoAdds.Found);

        var added = (await second).Added!;
        Assert.NotEqual((await first).Added!.Movie.Id, added.Movie.Id);
        await using var db = await factory.CreateDbContextAsync();
        var movie = await db.Movies.SingleAsync();
        Assert.Equal((added.Movie.Id, "Scraped Title"), (movie.Id, movie.MetaTitle));
    }

    /// <summary>The time the first wait took isn't there again for the second one.</summary>
    [Fact]
    public async Task AddIfNotTrackedAsync_DeletedAndAddedAgainDuringTheWait_DoesNotStartTheWaitOver()
    {
        using var adds = new TwoAdds(TestDbContextFactory.WithConnectionPerContext());
        var (first, second) = await adds.StartAsync();
        adds.Delete();
        var third = adds.AddAsync("ABC-123");
        await adds.LookingUpAsync();

        adds.Clock.Advance(MovieAddService.LookupWait);

        var outcome = await second.WaitAsync(TimeSpan.FromSeconds(30));
        Assert.Equal(MovieAddService.StillLookedUp, outcome.Warning);
        adds.Answer.SetResult(TwoAdds.Found);
        await first;
        Assert.Equal((await third).Added!.Movie.Id, outcome.Existing!.Id);
    }

    /// <summary>A release no metadata source has yet: the studio's details that Discover saves are there for the second add,
    /// whichever way it came.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AddWithFallbackAsync_DiscoverAddsAtOnce_TheSecondSeesTheStudiosDetails(bool secondIsDiscover)
    {
        // Holds back the save of the studio's details, as a busy database would.
        var nextSave = new BeforeNextSave();
        var factory = TestDbContextFactory.WithConnectionPerContext(nextSave);
        using var adds = new TwoAdds(factory);
        var candidate = await factory.AddAsync(new DiscoveredMovieCandidate { Code = "ABC-123", Title = "Studio Title", Studio = "S1", SourceName = "S1", Status = DiscoveredMovieStatus.New });
        var saving = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var save = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        nextSave.Do(
            () =>
            {
                saving.SetResult();
                return save.Task;
            },
            db => db.ChangeTracker.Entries<Movie>().Any(entry => entry.Entity.MetaTitle == "Studio Title"));
        Task<MovieAddOutcome> DiscoverAsync() => TestServices.MovieDiscoveryService([], factory, adds.Service(), adds.Clock).AddCandidateAsync(candidate.Id);
        var first = DiscoverAsync();
        await adds.LookingUpAsync();
        var second = secondIsDiscover ? DiscoverAsync() : adds.AddAsync("abc123");
        await adds.Clock.WaitForTimerAsync();

        adds.Answer.SetResult(TwoAdds.Nothing);
        await saving.Task.WaitAsync(TimeSpan.FromSeconds(30));
        Assert.NotNull(adds.Lookups.Find("ABC-123"));
        Assert.False(second.IsCompleted);
        save.SetResult();

        var existing = (await second).Existing!;
        await using (var db = await factory.CreateDbContextAsync()) Assert.Equal((existing.Id, "Studio Title"), await TitleAsync(db));
        Assert.Equal(existing.Id, (await first).Added!.Movie.Id);

        static async Task<(int, string?)> TitleAsync(AppDbContext db)
        {
            var movie = await db.Movies.SingleAsync();
            return (movie.Id, movie.MetaTitle);
        }
    }

    [Fact]
    public async Task AddWithFallbackAsync_TheFallbackFails_KeepsTheMovie_AndNobodyWaitsOn()
    {
        var factory = TestDbContextFactory.WithConnectionPerContext();
        using var adds = new TwoAdds(factory);
        var first = adds.Service().AddWithFallbackAsync("ABC-123", (_, _) => throw new IOException("The disk is full."));
        await adds.LookingUpAsync();
        var second = adds.AddAsync("ABC-123");
        await adds.Clock.WaitForTimerAsync();

        adds.Answer.SetResult(TwoAdds.Nothing);

        await Assert.ThrowsAsync<IOException>(() => first);
        Assert.Null((await second).Warning);
        await using var db = await factory.CreateDbContextAsync();
        Assert.Equal((await second).Existing!.Id, (await db.Movies.SingleAsync()).Id);
        Assert.Null(adds.Lookups.Find("ABC-123"));
    }

    [Fact]
    public async Task AddWithFallbackAsync_TheMovieExists_LeavesItAlone()
    {
        using var factory = new TestDbContextFactory();
        await factory.AddAsync(new Movie { Code = "ABC-123" });
        var ran = false;

        var outcome = await CreateService(factory).AddWithFallbackAsync("ABC-123", (_, _) =>
        {
            ran = true;
            return Task.CompletedTask;
        });

        Assert.NotNull(outcome.Existing);
        Assert.False(ran);
    }

    /// <summary>Whoever can see the movie can see that it is being looked up.</summary>
    [Fact]
    public async Task AddIfNotTrackedAsync_RegistersTheLookup_BeforeTheMovieIsSaved()
    {
        var nextSave = new BeforeNextSave();
        using var factory = new TestDbContextFactory(nextSave);
        var lookups = new MovieAddLookups();
        Task? running = null;
        nextSave.Do(
            () =>
            {
                running = lookups.Find("ABC-123");
                return Task.CompletedTask;
            },
            db => db.ChangeTracker.Entries<Movie>().Any(entry => entry.State == EntityState.Added));

        await CreateService(factory, lookups: lookups).AddIfNotTrackedAsync("abc123");

        Assert.NotNull(running);
        Assert.True(running.IsCompletedSuccessfully);
        Assert.Null(lookups.Find("ABC-123"));
    }

    [Fact]
    public async Task MovieAddLookups_AnEarlierLookupEnding_LeavesTheOneThatReplacedIt()
    {
        var lookups = new MovieAddLookups();
        var earlier = lookups.Start("ABC-123");
        var waiting = lookups.Find("ABC-123")!;
        var later = lookups.Start("ABC-123");

        earlier.Dispose();

        await waiting;
        Assert.False(lookups.Find("ABC-123")!.IsCompleted);
        later.Dispose();
        Assert.Null(lookups.Find("ABC-123"));
    }
}
