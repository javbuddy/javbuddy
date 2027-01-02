using System.Text;
using Javbuddy.Models;
using Javbuddy.Services.Infrastructure;
using Javbuddy.Services.Javinizer;
using Javbuddy.Services.Jellyfin;
using Javbuddy.Services.LocalLibrary;
using Javbuddy.Services.MediaInfo;
using Javbuddy.Services.MediaServer;
using Javbuddy.Services.Movies;
using Javbuddy.Services.Nfo;
using Javbuddy.Services.R18Dev;
using Javbuddy.Services.Tasks;
using Javbuddy.Services.Trickplay;
using Javbuddy.Tests.Services.Movies;
using Javbuddy.Tests.TestSupport;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;

namespace Javbuddy.Tests.Services.LocalLibrary;

/// <summary>MOVIES-2: an .nfo that can't be read is not an empty one. Everything that reads a movie's .nfo runs here on a
/// real folder with the real services.</summary>
public sealed class UnreadableNfoTests : IDisposable
{
    private readonly TestDbContextFactory factory = TestDbContextFactory.WithConnectionPerContext();
    private readonly string root = Directory.CreateTempSubdirectory("javbuddy-unreadable-nfo-").FullName;
    private readonly TestLocalLibrary library;
    private readonly NfoSyncService nfoSync;
    private readonly IJavinizerClient javinizer = Substitute.For<IJavinizerClient>();

    public UnreadableNfoTests()
    {
        var prober = Substitute.For<IMediaInfoProber>();
        prober.ProbeAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(new MediaProbeResult { Success = true, DurationSeconds = 5400 });
        library = TestLocalLibrary.Over(factory, root, prober);
        nfoSync = new NfoSyncService(factory, library, NullLogger<NfoSyncService>.Instance, new DatabaseMaintenanceGate(), TimeProvider.System, Substitute.For<INfoAutoResolveQueue>());
        javinizer.GetBaseUrlAsync(Arg.Any<CancellationToken>()).Returns("http://javinizer");
        javinizer.ScrapeAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(new JavinizerScrapeResult(true, new MovieViewDto { Title = "Scraped", Director = "Scraped", SourceName = "javinizer-go" }, null));
    }

    public void Dispose()
    {
        factory.Dispose();
        Directory.Delete(root, recursive: true);
    }

    public static TheoryData<string> Kinds => UnreadableNfo.Kinds;

    private string NfoPath => Path.Combine(root, "ABC-123", "ABC-123.nfo");

    private UnreadableNfo AddFolder(string kind)
    {
        var folder = Directory.CreateDirectory(Path.Combine(root, "ABC-123")).FullName;
        File.WriteAllText(Path.Combine(folder, "ABC-123.mp4"), "video");
        return UnreadableNfo.Create(NfoPath, kind);
    }

    private async Task<int> AddStoredMovieAsync(MovieStatus status)
    {
        await using var db = await factory.CreateDbContextAsync();
        var movie = new Movie
        {
            Code = "ABC-123",
            Status = status,
            MetaTitle = "Stored title",
            MetaDescription = "Stored plot",
            MetaStudio = "Stored studio",
            MetaActresses = "Stored Actress",
            MetaGenres = "Stored tag",
            MetaCoverUrl = "https://example.com/cover.jpg",
            MetaSourceName = "javinizer-go",
        };
        movie.MovieTags.Add(new MovieTag { Tag = new Tag { Name = "Stored tag" } });
        movie.MovieActors.Add(new MovieActor { Actor = new Actor { FirstName = "Actress", LastName = "Stored" } });
        db.Movies.Add(movie);
        await db.SaveChangesAsync();
        return movie.Id;
    }

    private async Task<Movie> LoadAsync()
    {
        await using var db = await factory.CreateDbContextAsync();
        return await db.Movies.Include(m => m.MovieTags).ThenInclude(t => t.Tag).Include(m => m.MovieActors).AsSingleQuery().SingleAsync();
    }

    private async Task<Movie> AssertStoredMetadataKeptAsync(MovieStatus status = MovieStatus.Got)
    {
        var movie = await LoadAsync();
        Assert.Equal(status, movie.Status);
        Assert.Equal(("Stored title", "Stored plot", "Stored studio"), (movie.MetaTitle, movie.MetaDescription, movie.MetaStudio));
        Assert.Equal(("Stored Actress", "Stored tag", "https://example.com/cover.jpg"), (movie.MetaActresses, movie.MetaGenres, movie.MetaCoverUrl));
        Assert.Equal("javinizer-go", movie.MetaSourceName);
        Assert.Null(movie.MetaRuntimeMinutes);
        Assert.Equal("Stored tag", Assert.Single(movie.MovieTags).Tag.Name);
        Assert.Single(movie.MovieActors);
        return movie;
    }

    private async Task<string?> RunLibraryRescanAsync() =>
        await TestServices.LibraryRescanTask(factory, library, library, library, NullLogger<LibraryRescanTask>.Instance, nfoSync)
            .RunAsync(CancellationToken.None, new Progress<TaskProgress>());

    private Task<MovieRescanResult> RescanMovieAsync(int id)
    {
        var jellyfin = Substitute.For<IJellyfinClient>();
        return new MovieRescanService(factory, library, library, library, library, javinizer, jellyfin, nfoSync, Substitute.For<ITrickplayTrigger>(),
            TestServices.MovieChangeNotifier(), NullLogger<MovieRescanService>.Instance, TestServices.TaskActivityTracker(), TimeProvider.System).RescanAsync(id);
    }

    [Theory]
    [MemberData(nameof(Kinds))]
    public async Task Parser_ReportsAnError_WithoutThePath(string kind)
    {
        using var nfo = AddFolder(kind);

        var (metadata, error) = await LocalNfoParser.ParseAsync(NfoPath, CancellationToken.None);

        Assert.Null(metadata);
        Assert.False(string.IsNullOrWhiteSpace(error));
        Assert.DoesNotContain(root, error);
    }

    [Theory]
    [InlineData("<movie/>", null)]
    [InlineData("<movie><studio>S</studio></movie>", null)]
    [InlineData("<movie><title>T</title></movie>", "T")]
    public async Task Parser_AnNfoLackingElements_IsReadAsBefore(string xml, string? title)
    {
        AddFolder("empty").Dispose();
        await File.WriteAllTextAsync(NfoPath, xml);

        var (metadata, error) = await LocalNfoParser.ParseAsync(NfoPath, CancellationToken.None);

        Assert.Null(error);
        Assert.Equal(title, metadata!.Title);
        Assert.True(metadata.HasNfoMetadata);
    }

    [Theory]
    [InlineData("iso-8859-1")]
    [InlineData("utf-16")]
    public async Task Parser_ADeclaredEncodingOtherThanUtf8_IsStillRead(string encoding)
    {
        AddFolder("empty").Dispose();
        await File.WriteAllTextAsync(NfoPath, $"<?xml version=\"1.0\" encoding=\"{encoding}\"?><movie><title>Café</title></movie>", Encoding.GetEncoding(encoding));

        var (metadata, error) = await LocalNfoParser.ParseAsync(NfoPath, CancellationToken.None);

        Assert.Null(error);
        Assert.Equal("Café", metadata!.Title);
    }

    [Theory]
    [MemberData(nameof(Kinds))]
    public async Task LibraryRescan_WantedMovie_BecomesGot_KeepsItsMetadata_AndIsNamed(string kind)
    {
        await AddStoredMovieAsync(MovieStatus.Missing);
        using var nfo = AddFolder(kind);

        var summary = await RunLibraryRescanAsync();

        var movie = await AssertStoredMetadataKeptAsync();
        Assert.Equal(NfoDriftKind.Unreadable, movie.NfoDriftKind);
        Assert.Null(movie.NfoBaselineJson);
        Assert.Contains("1 Wanted movie(s) found and marked Got", summary);
        Assert.Contains("1 .nfo file(s) couldn't be read, so the stored metadata was kept (ABC-123)", summary);
    }

    [Fact]
    public async Task LibraryRescan_NfoFixedLater_ShowsTheDifferences_AndNamesNoMovie()
    {
        await AddStoredMovieAsync(MovieStatus.Missing);
        using (AddFolder("cut off")) await RunLibraryRescanAsync();
        await File.WriteAllTextAsync(NfoPath, UnreadableNfo.Valid);

        var summary = await RunLibraryRescanAsync();

        var movie = await AssertStoredMetadataKeptAsync();
        Assert.NotEqual(NfoDriftKind.None, movie.NfoDriftKind);
        Assert.NotEqual(NfoDriftKind.Unreadable, movie.NfoDriftKind);
        Assert.DoesNotContain("couldn't be read", summary);
    }

    // Also when the file itself doesn't change: a lock or a missing permission leaves its write time alone.
    [Theory]
    [MemberData(nameof(Kinds))]
    public async Task LibraryRescan_NewMovie_TakesTheNfoOnceItCanBeRead(string kind)
    {
        using (AddFolder(kind))
        {
            Assert.Contains("(ABC-123)", await RunLibraryRescanAsync());
            var imported = await LoadAsync();
            Assert.Equal((MovieStatus.Got, "Local", null), (imported.Status, imported.MetaSourceName, imported.MediaNfoLastWriteUtc));
            Assert.False(LocalLibraryMetadataMapper.HasExistingMetadata(imported));
        }
        if (kind is not ("locked" or "no permission")) await File.WriteAllTextAsync(NfoPath, UnreadableNfo.Valid);

        await RunLibraryRescanAsync();

        var movie = await LoadAsync();
        Assert.Equal(("From the file", "File Actress"), (movie.MetaTitle, movie.MetaActresses));
        Assert.Single(movie.MovieTags);
    }

    [Theory]
    [MemberData(nameof(Kinds))]
    public async Task MovieRescan_WantedMovie_BecomesGot_KeepsItsMetadata_AndSaysWhy(string kind)
    {
        var id = await AddStoredMovieAsync(MovieStatus.Missing);
        using var nfo = AddFolder(kind);

        var result = await RescanMovieAsync(id);

        Assert.True(result.Success);
        Assert.True(result.NfoUnreadable);
        Assert.False(result.NfoApplied);
        Assert.Equal(MovieRescanService.SkippedForUnreadableNfo, result.MetadataSkipped);
        Assert.Contains("The .nfo of ABC-123 couldn't be read", result.Message);
        Assert.DoesNotContain(root, result.Message);
        var movie = await AssertStoredMetadataKeptAsync();
        Assert.Null(movie.MediaNfoLastWriteUtc);
        // The .nfo is what this movie's metadata would have come from.
        await javinizer.DidNotReceive().ScrapeAsync(Arg.Any<string>(), Arg.Any<CancellationToken>());
    }

    // A Got movie never takes its .nfo over stored metadata, so a broken one mustn't keep it from being filled in.
    [Fact]
    public async Task MovieRescan_GotMovie_IsStillFilledInFromJavinizer()
    {
        var id = await AddStoredMovieAsync(MovieStatus.Got);
        using var nfo = AddFolder("malformed");

        var result = await RescanMovieAsync(id);

        Assert.True(result.NfoUnreadable);
        Assert.True(result.ExternalMetadataApplied);
        Assert.Null(result.MetadataSkipped);
        Assert.Contains("The .nfo of ABC-123 couldn't be read", result.Message);
        Assert.DoesNotContain("metadata was kept", result.Message);
        var movie = await LoadAsync();
        Assert.Equal(("Stored title", "Scraped"), (movie.MetaTitle, movie.MetaDirector));
    }

    [Theory]
    [MemberData(nameof(Kinds))]
    public async Task RefreshLocalMetadata_AfterATorrentSort_Succeeds_AndKeepsTheMetadata(string kind)
    {
        var id = await AddStoredMovieAsync(MovieStatus.Missing);
        using var nfo = AddFolder(kind);

        var result = await library.RefreshLocalMetadataAsync(id);

        Assert.True(result.Success);
        Assert.Contains("couldn't be read", result.ErrorMessage);
        var movie = await AssertStoredMetadataKeptAsync(MovieStatus.Missing);
        Assert.Equal("ABC-123.mp4", movie.MediaVideoFileName);
    }

    [Fact]
    public async Task AddingAMovie_SaysTheNfoCouldntBeRead_AndTakesItAtTheNextRescan()
    {
        var jellyfin = Substitute.For<IJellyfinClient>();
        jellyfin.LookupMovieAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(new MediaServerLookupResult(true, [], null));
        var notifier = TestServices.MovieChangeNotifier();
        var matcher = new LibraryCodeMatcher(new R18DevLibrarySnapshotCache(factory, TimeProvider.System, notifier));
        var add = new MovieAddService(factory, jellyfin, library, library, library, nfoSync, javinizer, notifier, matcher, MovieAddServiceTests.NoDump(), new MovieAddLock(), new MovieAddLookups(), NullLogger<MovieAddService>.Instance, TimeProvider.System);

        using (AddFolder("malformed"))
        {
            var result = (await add.AddIfNotTrackedAsync("ABC-123")).Added!;
            Assert.Equal((false, true), (result.MetadataFound, result.NfoUnreadable));
            Assert.Contains("isn't valid XML", result.MetadataError);
            // The video is there, whatever the .nfo is like.
            var movie = await LoadAsync();
            Assert.Equal((MovieStatus.Got, NfoDriftKind.Unreadable), (movie.Status, movie.NfoDriftKind));
        }
        await File.WriteAllTextAsync(NfoPath, UnreadableNfo.Valid);
        await RunLibraryRescanAsync();

        Assert.Equal("From the file", (await LoadAsync()).MetaTitle);
    }

    [Theory]
    [MemberData(nameof(Kinds))]
    public async Task WritingToTheNfo_LeavesAnUnreadableFileAlone(string kind)
    {
        var id = await AddStoredMovieAsync(MovieStatus.Got);
        await using (var db = await factory.CreateDbContextAsync())
        {
            await db.Movies.ExecuteUpdateAsync(s => s.SetProperty(m => m.NfoDriftKind, NfoDriftKind.JavbuddyChanged));
        }
        using (AddFolder(kind))
        {
            var before = (new FileInfo(NfoPath).Length, File.GetLastWriteTimeUtc(NfoPath));

            Assert.Equal(new NfoDriftPushResult(0, 0, Failed: 1, 0), await nfoSync.PushNfoDriftAsync([id], includeExternal: true));
            Assert.Null(await nfoSync.GenerateProposedNfoAsync(id));
            Assert.False(await nfoSync.SyncMovieMetadataToNfoAsync(id));

            Assert.Equal(before, (new FileInfo(NfoPath).Length, File.GetLastWriteTimeUtc(NfoPath)));
        }
        var movie = await AssertStoredMetadataKeptAsync();
        Assert.Equal(NfoDriftKind.Unreadable, movie.NfoDriftKind);
    }

    [Theory]
    [MemberData(nameof(Kinds))]
    public async Task ReadingTheActorsOfAnUnreadableNfo_GivesNone(string kind)
    {
        using var nfo = AddFolder(kind);

        Assert.Empty(await library.GetMovieActorsAsync("ABC-123"));
    }
}
