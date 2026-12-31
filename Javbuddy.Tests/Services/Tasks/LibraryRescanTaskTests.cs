using Javbuddy.Models;
using Javbuddy.Services.Common;
using Javbuddy.Services.Infrastructure;
using Javbuddy.Services.LocalLibrary;
using Javbuddy.Services.MediaInfo;
using Javbuddy.Services.Movies;
using Javbuddy.Services.Nfo;
using Javbuddy.Services.Tasks;
using Javbuddy.Tests.TestSupport;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using NSubstitute;

namespace Javbuddy.Tests.Services.Tasks;

// Import and promote read folders several at a time, each on its own context. On the default factory those
// contexts share one SQLite connection, and creating one while another has a statement running fails with
// "unable to delete/modify user-function due to active statements" — so these use a connection per context, as production does.
public class LibraryRescanTaskTests
{
    private static ITestLocalLibrary CreateLocalLibraryClient(
        bool anyRootReachable = true,
        List<string>? folderCodes = null,
        Func<string, LocalLookupResult>? metadataLookup = null)
    {
        var client = Substitute.For<ITestLocalLibrary>();
        client.AnyRootReachableAsync(Arg.Any<CancellationToken>()).Returns(anyRootReachable);
        client.SetUnreachableFolders();
        client.ListMovieFoldersAsync(Arg.Any<CancellationToken>()).Returns((folderCodes ?? []).Select(c => new LibraryMovieFolder(c, null)).ToList());
        // Import looks into a new folder before adding its movie; any folder that exists will do.
        client.ResolveMovieFolderPathAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(ci => folderCodes?.Contains(ci.ArgAt<string>(0)) == true ? Path.GetTempPath() : null);
        client.TryGetMetadataAsync(Arg.Any<string>(), Arg.Any<CancellationToken>(), Arg.Any<bool>())
            .Returns(ci => metadataLookup?.Invoke(ci.ArgAt<string>(0)) ?? new LocalLookupResult(false, null, null, null));
        client.RefreshMediaInfoOnlyAsync(Arg.Any<int>(), Arg.Any<CancellationToken>())
            .Returns(new OperationResult(true, null));
        client.RefreshFolderStateAsync(Arg.Any<int>(), Arg.Any<CancellationToken>())
            .Returns(new OperationResult(true, null));
        return client;
    }

    private static IProgress<TaskProgress> NoopProgress => new Progress<TaskProgress>();

    /// <summary>Adds a folder holding these files: an .nfo with a title, or a video.</summary>
    private static string AddFolder(TempDirectory library, string name, params string[] files)
    {
        var folder = library.AddMovieFolder(name);
        foreach (var (file, content) in files.Select(f => (f, f.EndsWith(".nfo", StringComparison.Ordinal) ? NfoWithTitle("From the folder") : "video")))
        {
            File.WriteAllText(Path.Combine(folder, file), content);
        }
        return folder;
    }

    private static string NfoWithTitle(string title) =>
        $"<?xml version=\"1.0\" encoding=\"utf-8\"?><movie><title>{title}</title></movie>";

    /// <summary>The real client on a temp directory: the folder listing and the folder lookup are where a
    /// code/folder-name mismatch would show, which a substitute would hide. Only the native probe is stubbed.</summary>
    private static TestLocalLibrary CreateRealClient(TestDbContextFactory factory, params TempDirectory[] libraries)
    {
        var prober = Substitute.For<IMediaInfoProber>();
        prober.ProbeAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(new MediaProbeResult { Success = true, DurationSeconds = 5400, Width = 1920, Height = 1080 });
        return TestLocalLibrary.Over(factory, [.. libraries.Select(l => l.Path)], prober);
    }

    private static async Task<int> AddMovieAsync(TestDbContextFactory factory, Movie movie)
    {
        await using var db = await factory.CreateDbContextAsync();
        db.Movies.Add(movie);
        await db.SaveChangesAsync();
        return movie.Id;
    }

    [Theory]
    [InlineData("ABC-123", "ABC-123")]
    [InlineData("ABC-123", "abc-123")]
    [InlineData("SAVR-1195", "SAVR-01195")]
    public async Task RunAsync_MissingMovieWhoseFolderHasAVideo_IsMarkedGotWithMediaInfo_AndNotImportedTwice(string code, string folderName)
    {
        using var factory = TestDbContextFactory.WithConnectionPerContext();
        using var library = new TempDirectory();
        AddFolder(library, folderName, folderName + ".mp4", folderName + ".nfo");
        var id = await AddMovieAsync(factory, new Movie { Code = code, Status = MovieStatus.Missing, MetaTitle = $"{code} Scraped guess", MetaRuntimeMinutes = 120 });
        var client = CreateRealClient(factory, library);
        var task = TestServices.LibraryRescanTask(factory, client, client, client, NullLogger<LibraryRescanTask>.Instance);

        var summary = await task.RunAsync(CancellationToken.None, NoopProgress);
        // A second run must neither revert it nor import its folder as another movie.
        await task.RunAsync(CancellationToken.None, NoopProgress);

        await using var db = await factory.CreateDbContextAsync();
        var movie = await db.Movies.SingleAsync();
        Assert.Equal(id, movie.Id);
        Assert.Equal(MovieStatus.Got, movie.Status);
        Assert.Equal(library.Path, movie.LocalRootPath);
        Assert.Equal(1920, movie.MediaWidth);
        Assert.Equal(1080, movie.MediaHeight);
        // The .nfo that came with the file replaces what was stored while the movie was Missing.
        Assert.Equal("From the folder", movie.MetaTitle);
        // Its .nfo has no runtime, so the one stored while Missing is replaced by the probed duration.
        Assert.Equal(90, movie.MetaRuntimeMinutes);
        Assert.Contains("1 Wanted movie(s) found and marked Got", summary);
        Assert.Contains("0 new movie(s) imported", summary);
        Assert.Contains("0 movie(s) reverted to Wanted", summary);
    }

    [Fact]
    public async Task RunAsync_FillingTheRuntimesOfMorePromotedMovies_TakesNoMoreQueries()
    {
        Assert.Equal(await CountSelectsAsync(2), await CountSelectsAsync(12));

        // The queries between the MediaInfo pass and the folder state pass, which is where the runtimes are filled in.
        static async Task<int> CountSelectsAsync(int movies)
        {
            var selects = new SelectCommandCounter();
            using var factory = TestDbContextFactory.WithConnectionPerContext(selects);
            var codes = Enumerable.Range(1, movies).Select(i => $"ABC-{i:000}").ToList();
            await factory.AddRangeAsync(codes.Select(c => new Movie { Code = c, Status = MovieStatus.Missing, MediaDurationSeconds = 5400 }));
            var client = CreateLocalLibraryClient(folderCodes: codes, metadataLookup: code => new LocalLookupResult(true, null,
                new LocalMovieMetadata { Title = code, VideoFiles = [new LocalVideoFileMetadata { FileName = code + ".mp4" }] }, null));
            var count = 0;
            client.When(c => c.RefreshMediaInfoOnlyAsync(Arg.Any<int>(), Arg.Any<CancellationToken>())).Do(_ => selects.Reset());
            client.When(c => c.RefreshFolderStateAsync(Arg.Any<int>(), Arg.Any<CancellationToken>())).Do(_ => count = selects.Count);

            await TestServices.LibraryRescanTask(factory, client, client, client, NullLogger<LibraryRescanTask>.Instance)
                .RunAsync(CancellationToken.None, NoopProgress);

            await using var verifyDb = await factory.CreateDbContextAsync();
            Assert.Equal(movies, await verifyDb.Movies.CountAsync(m => m.Status == MovieStatus.Got && m.MetaRuntimeMinutes == 90));
            return count;
        }
    }

    [Fact]
    public async Task RunAsync_MovieEditedWhileItsBatchIsSaved_IsRedone_AndTheOthersAreKept()
    {
        var before = new BeforeNextSave();
        using var factory = TestDbContextFactory.WithConnectionPerContext(before);
        using var library = new TempDirectory();
        AddFolder(library, "ABC-123", "ABC-123.mp4", "ABC-123.nfo");
        AddFolder(library, "DEF-456", "DEF-456.mp4", "DEF-456.nfo");
        var edited = await AddMovieAsync(factory, new Movie { Code = "ABC-123", Status = MovieStatus.Missing, MetaTitle = "Guess" });
        await AddMovieAsync(factory, new Movie { Code = "DEF-456", Status = MovieStatus.Missing, MetaTitle = "Guess" });
        before.Do(async () =>
        {
            await using var db = await factory.CreateDbContextAsync();
            var movie = await db.Movies.SingleAsync(m => m.Id == edited);
            movie.MetaTitle = "Typed by the user";
            movie.MetaLabel = "Label";
            await db.SaveChangesAsync();
        }, db => db.ChangeTracker.Entries<Movie>().Any(e => e.Property(m => m.Status).IsModified));

        var client = CreateRealClient(factory, library);
        var summary = await TestServices.LibraryRescanTask(factory, client, client, client, NullLogger<LibraryRescanTask>.Instance)
            .RunAsync(CancellationToken.None, NoopProgress);

        Assert.True(before.Ran);
        Assert.Contains("2 Wanted movie(s) found and marked Got", summary);
        await using var check = await factory.CreateDbContextAsync();
        Assert.All(await check.Movies.ToListAsync(), m => Assert.Equal((MovieStatus.Got, "From the folder"), (m.Status, m.MetaTitle)));
    }

    [Theory]
    [InlineData("ABC-123.nfo", "poster.jpg")]
    [InlineData("ABC-123-trailer.mp4")]
    [InlineData]
    public async Task RunAsync_MissingMovieWhoseFolderHasNoVideo_StaysMissing(params string[] files)
    {
        using var factory = TestDbContextFactory.WithConnectionPerContext();
        using var library = new TempDirectory();
        AddFolder(library, "ABC-123", files);
        await AddMovieAsync(factory, new Movie { Code = "ABC-123", Status = MovieStatus.Missing, MetaTitle = "Kept" });

        var client = CreateRealClient(factory, library);
        var summary = await TestServices.LibraryRescanTask(factory, client, client, client, NullLogger<LibraryRescanTask>.Instance)
            .RunAsync(CancellationToken.None, NoopProgress);

        await using var db = await factory.CreateDbContextAsync();
        var movie = await db.Movies.SingleAsync();
        Assert.Equal(MovieStatus.Missing, movie.Status);
        Assert.Equal("Kept", movie.MetaTitle);
        Assert.Contains("0 Wanted movie(s) found and marked Got", summary);
    }

    [Fact]
    public async Task RunAsync_MissingMovieWithoutAFolder_IsNotLookedUp()
    {
        using var factory = TestDbContextFactory.WithConnectionPerContext();
        await AddMovieAsync(factory, new Movie { Code = "ABC-123", Status = MovieStatus.Missing });
        var client = CreateLocalLibraryClient(folderCodes: ["XYZ-999"]);

        await TestServices.LibraryRescanTask(factory, client, client, client, NullLogger<LibraryRescanTask>.Instance).RunAsync(CancellationToken.None, NoopProgress);

        await client.DidNotReceive().TryGetMetadataAsync("ABC-123", Arg.Any<CancellationToken>(), Arg.Any<bool>());
    }

    [Theory]
    [InlineData("carib-010120-001", MovieContentType.Uncensored)]
    [InlineData("ABC-123", MovieContentType.Censored)]
    public async Task RunAsync_NewFolder_ImportsWithTheContentTypeItsCodeImplies(string code, MovieContentType expected)
    {
        using var factory = TestDbContextFactory.WithConnectionPerContext();
        var client = CreateLocalLibraryClient(
            folderCodes: [code],
            metadataLookup: c => new LocalLookupResult(true, "/media/" + c, new LocalMovieMetadata { Title = "T" }, null));

        await TestServices.LibraryRescanTask(factory, client, client, client, NullLogger<LibraryRescanTask>.Instance).RunAsync(CancellationToken.None, NoopProgress);

        await using var db = await factory.CreateDbContextAsync();
        Assert.Equal(expected, (await db.Movies.SingleAsync()).ContentType);
    }

    [Fact]
    public async Task RunAsync_NewFolder_MarksOnlyTheImportedMovieForArtwork_AndWakesTheWorker()
    {
        using var factory = TestDbContextFactory.WithConnectionPerContext();
        await factory.AddAsync(new Movie { Code = "OLD-001", Status = MovieStatus.Got });
        var client = CreateLocalLibraryClient(
            folderCodes: ["OLD-001", "ABC-123"],
            metadataLookup: code => new LocalLookupResult(true, "/media/" + code, new LocalMovieMetadata { Title = "T" }, null));
        var signal = new NewMovieArtworkSignal();

        await TestServices.LibraryRescanTask(factory, client, client, client, NullLogger<LibraryRescanTask>.Instance, newMovieArtworkSignal: signal)
            .RunAsync(CancellationToken.None, NoopProgress);

        await using var check = await factory.CreateDbContextAsync();
        Assert.True((await check.Movies.SingleAsync(m => m.Code == "ABC-123")).NewArtworkPending);
        Assert.False((await check.Movies.SingleAsync(m => m.Code == "OLD-001")).NewArtworkPending);
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await signal.WaitAsync(cts.Token);
    }

    [Fact]
    public async Task RunAsync_WakesTheArtworkWorker_OnlyAfterMediaInfoWasProbed()
    {
        using var factory = TestDbContextFactory.WithConnectionPerContext();
        await factory.AddAsync(new Movie { Code = "ABC-123", Status = MovieStatus.Got });
        var signal = new NewMovieArtworkSignal();
        var client = CreateLocalLibraryClient(folderCodes: ["ABC-123"]);
        var signalledBeforeProbe = false;
        client.RefreshMediaInfoOnlyAsync(Arg.Any<int>(), Arg.Any<CancellationToken>()).Returns(_ =>
        {
            using var probe = new CancellationTokenSource(TimeSpan.FromMilliseconds(50));
            try { signal.WaitAsync(probe.Token).GetAwaiter().GetResult(); signalledBeforeProbe = true; }
            catch (OperationCanceledException) { }
            return new OperationResult(true, null);
        });

        await TestServices.LibraryRescanTask(factory, client, client, client, NullLogger<LibraryRescanTask>.Instance, newMovieArtworkSignal: signal)
            .RunAsync(CancellationToken.None, NoopProgress);

        Assert.False(signalledBeforeProbe);
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await signal.WaitAsync(cts.Token);
    }

    private const string JavinizerDefaultFolder = "ABCD-123 [Studio] - Title (2024)";

    /// <summary>Runs two rescans of the real folders, so a movie the first one adds is judged by the second, and returns
    /// every movie as "code status", sorted.</summary>
    private static async Task<List<string>> RescanTwiceAsync(TestDbContextFactory factory, params TempDirectory[] libraries)
    {
        for (var run = 0; run < 2; run++)
        {
            var client = CreateRealClient(factory, libraries);
            await TestServices.LibraryRescanTask(factory, client, client, client, NullLogger<LibraryRescanTask>.Instance)
                .RunAsync(CancellationToken.None, NoopProgress);
        }

        await using var db = await factory.CreateDbContextAsync();
        var movies = await db.Movies.Select(m => new { m.Code, m.Status }).ToListAsync();
        return movies.Select(m => $"{m.Code} {m.Status}").Order(StringComparer.Ordinal).ToList();
    }

    [Theory]
    [InlineData("ABCD-123", "ABCD-123")]
    [InlineData(JavinizerDefaultFolder, "ABCD-123")]
    [InlineData("ABCD-123-F", "ABCD-123")]
    [InlineData("abcd-123 [1080p]", "abcd-123")]
    [InlineData("SAVR-01195 [VR]", "SAVR-01195")]
    [InlineData("Studio/" + JavinizerDefaultFolder, "ABCD-123")]
    [InlineData("Home Video", "Home Video")]
    [InlineData("hhd800.com@ABCD-123", "ABCD-123")]
    [InlineData("2024-01-05 ABCD-123", "ABCD-123")]
    [InlineData("heydouga-4017-123", "heydouga-4017-123")]
    [InlineData("012345_001-1pon", "012345_001")]
    [InlineData("FC2-PPV-1234567 Title", "FC2-PPV-1234567")]
    [InlineData("n1234", "n1234")]
    public async Task RunAsync_NewFolder_AddsOneMovie_WithTheCodeInItsName(string folder, string expectedCode)
    {
        using var factory = TestDbContextFactory.WithConnectionPerContext();
        using var library = new TempDirectory();
        AddFolder(library, folder, "video-pt1.mp4", "video-pt2.mp4", "movie.nfo");

        Assert.Equal([$"{expectedCode} Got"], await RescanTwiceAsync(factory, library));

        await using var db = await factory.CreateDbContextAsync();
        Assert.Equal("From the folder", (await db.Movies.SingleAsync()).MetaTitle);
    }

    [Theory]
    [InlineData("ABCD-123", JavinizerDefaultFolder)]
    [InlineData("abcd-123", "ABCD-123-F")]
    [InlineData("SAVR-1195", "SAVR-01195 [Studio]")]
    public async Task RunAsync_FolderNamingATrackedMovie_AddsNothing_AndMarksItGot(string code, string folder)
    {
        using var factory = TestDbContextFactory.WithConnectionPerContext();
        using var library = new TempDirectory();
        AddFolder(library, folder, "video.mp4");
        await AddMovieAsync(factory, new Movie { Code = code, Status = MovieStatus.Missing });

        Assert.Equal([$"{code} Got"], await RescanTwiceAsync(factory, library));
    }

    [Fact]
    public async Task RunAsync_FolderNamingAMissingMovieButWithoutAVideo_AddsNothing()
    {
        using var factory = TestDbContextFactory.WithConnectionPerContext();
        using var library = new TempDirectory();
        AddFolder(library, JavinizerDefaultFolder, "movie.nfo");
        await AddMovieAsync(factory, new Movie { Code = "ABCD-123", Status = MovieStatus.Missing });

        Assert.Equal(["ABCD-123 Missing"], await RescanTwiceAsync(factory, library));
    }

    [Theory]
    [InlineData("ABCD-123-F", "ABCD-123-F", MovieStatus.Got)]
    [InlineData("abcd-123-f", "ABCD-123-F", MovieStatus.Missing)]
    public async Task RunAsync_FolderOfATrackedMovieWithTheLongerCode_DoesNotAddTheShorterOne(string code, string folder, MovieStatus status)
    {
        using var factory = TestDbContextFactory.WithConnectionPerContext();
        using var library = new TempDirectory();
        AddFolder(library, folder, "video.mp4");
        await AddMovieAsync(factory, new Movie { Code = code, Status = status });

        Assert.Equal([$"{code} Got"], await RescanTwiceAsync(factory, library));
    }

    [Theory]
    [InlineData(MovieStatus.Got)]
    [InlineData(MovieStatus.Missing)]
    public async Task RunAsync_SecondRowFromAnEarlierVersion_IsKept_AndDoesNotTakeTheFolderFromTheMovie(MovieStatus status)
    {
        using var factory = TestDbContextFactory.WithConnectionPerContext();
        using var library = new TempDirectory();
        AddFolder(library, JavinizerDefaultFolder, "video.mp4");
        await AddMovieAsync(factory, new Movie { Code = "ABCD-123", Status = status });
        var extraId = await AddMovieAsync(factory, new Movie { Code = JavinizerDefaultFolder, Status = MovieStatus.Got });

        Assert.Equal([$"ABCD-123 Got", $"{JavinizerDefaultFolder} Got"], await RescanTwiceAsync(factory, library));

        // Deleting the second row (files kept) is the cleanup: it must not come back.
        await using (var db = await factory.CreateDbContextAsync())
        {
            await db.Movies.Where(m => m.Id == extraId).ExecuteDeleteAsync();
        }
        Assert.Equal(["ABCD-123 Got"], await RescanTwiceAsync(factory, library));
    }

    [Theory]
    [InlineData("ABCD-123", "ABCD-123-F")]
    [InlineData("Studio/ABCD-123", "Studio/ABCD-123-F")]
    [InlineData("Studio Z/ABCD-123", "Studio A/ABCD-123-F")]
    [InlineData("Studio A/ABCD-123", "Studio Z/ABCD-123-F")]
    public async Task RunAsync_TwoFoldersNamingOneCode_AreTwoMovies_EachReadingItsOwnFolder(string shorter, string longer)
    {
        using var factory = TestDbContextFactory.WithConnectionPerContext();
        using var library = new TempDirectory();
        AddFolder(library, shorter, "shorter.mp4");
        AddFolder(library, longer, "longer.mp4");

        Assert.Equal(["ABCD-123 Got", "ABCD-123-F Got"], await RescanTwiceAsync(factory, library));

        await using var db = await factory.CreateDbContextAsync();
        var files = await db.MovieFiles.Select(f => new { f.Movie.Code, f.FileName }).ToDictionaryAsync(f => f.Code, f => f.FileName);
        Assert.Equal("shorter.mp4", files["ABCD-123"]);
        Assert.Equal("longer.mp4", files["ABCD-123-F"]);
    }

    [Fact]
    public async Task RunAsync_TwoFoldersInDifferentRootsNamingOneCode_AreTwoMovies_EachReadingItsOwnFolder()
    {
        using var factory = TestDbContextFactory.WithConnectionPerContext();
        using var first = new TempDirectory();
        using var second = new TempDirectory();
        AddFolder(first, "ABCD-123-F", "longer.mp4");
        AddFolder(second, "Studio/ABCD-123", "shorter.mp4");

        Assert.Equal(["ABCD-123 Got", "ABCD-123-F Got"], await RescanTwiceAsync(factory, first, second));

        await using var db = await factory.CreateDbContextAsync();
        Assert.Equal("shorter.mp4", (await db.MovieFiles.SingleAsync(f => f.Movie.Code == "ABCD-123")).FileName);
    }

    [Fact]
    public async Task RunAsync_FolderNamedAfterTheCodeAddedLater_KeepsBothFoldersTracked()
    {
        using var factory = TestDbContextFactory.WithConnectionPerContext();
        using var library = new TempDirectory();
        AddFolder(library, "ABCD-123-F", "longer.mp4");
        Assert.Equal(["ABCD-123 Got"], await RescanTwiceAsync(factory, library));

        AddFolder(library, "ABCD-123", "shorter.mp4");

        Assert.Equal(["ABCD-123 Got", "ABCD-123-F Got"], await RescanTwiceAsync(factory, library));
    }

    [Fact]
    public async Task RunAsync_TwoLongerFoldersNamingOneCode_AreTwoMovies()
    {
        using var factory = TestDbContextFactory.WithConnectionPerContext();
        using var library = new TempDirectory();
        AddFolder(library, "ABCD-123-cd1", "one.mp4");
        AddFolder(library, "ABCD-123-cd2", "two.mp4");

        Assert.Equal(["ABCD-123 Got", "ABCD-123-cd2 Got"], await RescanTwiceAsync(factory, library));
    }

    [Theory]
    [InlineData("SAVR-1195", "SAVR-01195 [Studio]", "SAVR-01195 [Studio]")]
    [InlineData("SAVR-1195 [B]", "SAVR-01195 [A]", "SAVR-01195 [A]")]
    [InlineData("SAVR-001195 [B]", "SAVR-01195 [A]", "SAVR-01195 [A]")]
    [InlineData("Studio Z/SAVR-01195", "Studio A/SAVR-001195-F", "SAVR-001195-F")]
    public async Task RunAsync_AnotherFolderWithTheTrackedCodeZeroPadded_IsAddedUnderItsWholeName(string own, string other, string added)
    {
        using var factory = TestDbContextFactory.WithConnectionPerContext();
        using var library = new TempDirectory();
        AddFolder(library, own, "own.mp4");
        AddFolder(library, other, "other.mp4");
        await AddMovieAsync(factory, new Movie { Code = "SAVR-1195", Status = MovieStatus.Got });

        Assert.Equal([$"{added} Got", "SAVR-1195 Got"], await RescanTwiceAsync(factory, library));

        await using var db = await factory.CreateDbContextAsync();
        Assert.Equal("own.mp4", (await db.MovieFiles.SingleAsync(f => f.Movie.Code == "SAVR-1195")).FileName);
        Assert.Equal("other.mp4", (await db.MovieFiles.SingleAsync(f => f.Movie.Code == added)).FileName);
    }

    [Fact]
    public async Task RunAsync_ZeroPaddedFoldersInTwoRoots_TheOneNamedAfterTheCodeIsTheMovies()
    {
        using var factory = TestDbContextFactory.WithConnectionPerContext();
        using var first = new TempDirectory();
        using var second = new TempDirectory();
        AddFolder(first, "SAVR-01195 [Studio]", "other.mp4");
        AddFolder(second, "SAVR-001195", "own.mp4");
        await AddMovieAsync(factory, new Movie { Code = "SAVR-1195", Status = MovieStatus.Got });

        Assert.Equal(["SAVR-01195 [Studio] Got", "SAVR-1195 Got"], await RescanTwiceAsync(factory, first, second));

        await using var db = await factory.CreateDbContextAsync();
        Assert.Equal("own.mp4", (await db.MovieFiles.SingleAsync(f => f.Movie.Code == "SAVR-1195")).FileName);
    }

    [Fact]
    public async Task RunAsync_LongerFolderGone_RevertsTheMovieFoundByItsShorterCode()
    {
        using var factory = TestDbContextFactory.WithConnectionPerContext();
        using var library = new TempDirectory();
        var folder = AddFolder(library, JavinizerDefaultFolder, "video.mp4");
        // Without any folder left, the library would count as an unmounted drive.
        AddFolder(library, "XYZ-999", "video.mp4");
        Assert.Equal(["ABCD-123 Got", "XYZ-999 Got"], await RescanTwiceAsync(factory, library));

        Directory.Delete(folder, recursive: true);

        Assert.Equal(["ABCD-123 Missing", "XYZ-999 Got"], await RescanTwiceAsync(factory, library));
    }

    [Fact]
    public async Task RunAsync_NewFolderNotTracked_ImportsAsGotAndAppliesLocalMetadata()
    {
        using var factory = TestDbContextFactory.WithConnectionPerContext();
        var client = CreateLocalLibraryClient(
            folderCodes: ["ABC-123"],
            metadataLookup: code => new LocalLookupResult(true, "/media/" + code, new LocalMovieMetadata { Title = "Discovered Title" }, null));

        var task = TestServices.LibraryRescanTask(factory, client, client, client, NullLogger<LibraryRescanTask>.Instance);
        var summary = await task.RunAsync(CancellationToken.None, NoopProgress);

        await using var db = await factory.CreateDbContextAsync();
        var movie = await db.Movies.SingleAsync();
        Assert.Equal("ABC-123", movie.Code);
        Assert.Equal(MovieStatus.Got, movie.Status);
        Assert.Equal("Discovered Title", movie.MetaTitle);
        Assert.Contains("1 new movie(s) imported", summary);
    }

    [Fact]
    public async Task RunAsync_NewFolderPreviouslyDeleted_ClearsDeletionHistory()
    {
        using var factory = TestDbContextFactory.WithConnectionPerContext();
        await using (var db = await factory.CreateDbContextAsync())
        {
            await DeletedMovieHistory.RecordAsync(db, new Movie { Code = "ABC-123", Status = MovieStatus.Got }, DateTime.UtcNow);
            await DeletedMovieHistory.RecordAsync(db, new Movie { Code = "XYZ-999", Status = MovieStatus.Got }, DateTime.UtcNow);
            await db.SaveChangesAsync();
        }

        var client = CreateLocalLibraryClient(folderCodes: ["abc123"]);
        var task = TestServices.LibraryRescanTask(factory, client, client, client, NullLogger<LibraryRescanTask>.Instance);
        await task.RunAsync(CancellationToken.None, NoopProgress);

        await using var verifyDb = await factory.CreateDbContextAsync();
        Assert.Equal("abc123", (await verifyDb.Movies.SingleAsync()).Code);
        Assert.Equal("XYZ-999", (await verifyDb.DeletedMovies.SingleAsync()).Code);
    }

    [Fact]
    public async Task RunAsync_NewFolderPreviouslyDeleted_GetsItsWatchHistoryBack()
    {
        using var factory = TestDbContextFactory.WithConnectionPerContext();
        await factory.AddRangeAsync(
            new MoviePlayback { MovieCode = "ABC-123", SecondsPlayed = 400 },
            new MoviePlayback { MovieCode = "XYZ-999", SecondsPlayed = 5 });

        var client = CreateLocalLibraryClient(folderCodes: ["abc123"]);
        await TestServices.LibraryRescanTask(factory, client, client, client, NullLogger<LibraryRescanTask>.Instance).RunAsync(CancellationToken.None, NoopProgress);

        await using var db = await factory.CreateDbContextAsync();
        var movieId = (await db.Movies.SingleAsync()).Id;
        Assert.Equal(
            [("abc123", movieId), ("XYZ-999", null)],
            (await db.MoviePlaybacks.OrderByDescending(p => p.SecondsPlayed).ToListAsync()).Select(p => (p.MovieCode, p.MovieId)));
    }

    [Fact]
    public async Task RunAsync_FolderAlreadyTracked_IsNotReimported()
    {
        using var factory = TestDbContextFactory.WithConnectionPerContext();
        await factory.AddAsync(new Movie { Code = "ABC-123", Status = MovieStatus.Missing });

        var client = CreateLocalLibraryClient(folderCodes: ["ABC-123"]);
        var task = TestServices.LibraryRescanTask(factory, client, client, client, NullLogger<LibraryRescanTask>.Instance);
        var summary = await task.RunAsync(CancellationToken.None, NoopProgress);

        await using var verifyDb = await factory.CreateDbContextAsync();
        Assert.Equal(1, await verifyDb.Movies.CountAsync());
        Assert.Equal(MovieStatus.Missing, (await verifyDb.Movies.SingleAsync()).Status);
        Assert.Contains("0 new movie(s) imported", summary);
    }

    [Fact]
    public async Task RunAsync_GotMovieFolderNoLongerFound_RevertsToMissingAndClearsLocalFields()
    {
        using var factory = TestDbContextFactory.WithConnectionPerContext();
        await factory.AddAsync(new Movie
        {
            Code = "ABC-123",
            Status = MovieStatus.Got,
            MetaTitle = "Still here, descriptively",
            LocalFileSizeBytes = 5_000_000_000,
            MediaWidth = 1920,
            MediaHeight = 1080,
            MediaHasSubtitleFile = true,
            MediaScannedAt = DateTime.UtcNow,
        });

        // The movie's folder no longer shows up in the current listing.
        var client = CreateLocalLibraryClient(folderCodes: []);
        var task = TestServices.LibraryRescanTask(factory, client, client, client, NullLogger<LibraryRescanTask>.Instance);
        var summary = await task.RunAsync(CancellationToken.None, NoopProgress);

        await using var verifyDb = await factory.CreateDbContextAsync();
        var movie = await verifyDb.Movies.SingleAsync();
        Assert.Equal(MovieStatus.Missing, movie.Status);
        Assert.Null(movie.LocalFileSizeBytes);
        Assert.Null(movie.MediaWidth);
        Assert.Null(movie.MediaHeight);
        Assert.False(movie.MediaHasSubtitleFile);
        Assert.Null(movie.MediaScannedAt);
        // Descriptive metadata isn't tied to the file's presence — left alone.
        Assert.Equal("Still here, descriptively", movie.MetaTitle);
        Assert.Contains("1 movie(s) reverted to Wanted", summary);
    }

    [Fact]
    public async Task RunAsync_GotMovieFolderStillPresent_IsNotReverted()
    {
        using var factory = TestDbContextFactory.WithConnectionPerContext();
        await factory.AddAsync(new Movie { Code = "ABC-123", Status = MovieStatus.Got });

        var client = CreateLocalLibraryClient(folderCodes: ["ABC-123"]);
        var task = TestServices.LibraryRescanTask(factory, client, client, client, NullLogger<LibraryRescanTask>.Instance);
        await task.RunAsync(CancellationToken.None, NoopProgress);

        await using var verifyDb = await factory.CreateDbContextAsync();
        Assert.Equal(MovieStatus.Got, (await verifyDb.Movies.SingleAsync()).Status);
    }

    [Fact]
    public async Task RunAsync_GotMovieOrganizedAfterTheFolderListingWasTaken_IsNotReverted()
    {
        using var factory = TestDbContextFactory.WithConnectionPerContext();
        await factory.AddRangeAsync(
            new Movie { Code = "NEW-001", Status = MovieStatus.Got, MetaTitle = "Organized mid-run", LocalFileSizeBytes = 1_000 },
            new Movie { Code = "GONE-001", Status = MovieStatus.Got, LocalFileSizeBytes = 1_000 });

        // The listing is taken first and lacks NEW-001, whose folder the torrent sorter creates while the
        // run is still importing; the lookup at revert time does find it. GONE-001's folder is gone for real.
        var client = CreateLocalLibraryClient(folderCodes: []);
        client.ResolveMovieFolderPathAsync("NEW-001", Arg.Any<CancellationToken>()).Returns("/library/NEW-001");
        client.ResolveMovieFolderPathAsync("GONE-001", Arg.Any<CancellationToken>()).Returns((string?)null);
        var task = TestServices.LibraryRescanTask(factory, client, client, client, NullLogger<LibraryRescanTask>.Instance);

        var summary = await task.RunAsync(CancellationToken.None, NoopProgress);

        await using var verifyDb = await factory.CreateDbContextAsync();
        var movies = await verifyDb.Movies.ToDictionaryAsync(m => m.Code);
        Assert.Equal(MovieStatus.Got, movies["NEW-001"].Status);
        Assert.Equal(1_000, movies["NEW-001"].LocalFileSizeBytes);
        Assert.Equal(MovieStatus.Missing, movies["GONE-001"].Status);
        Assert.Contains("1 movie(s) reverted to Wanted", summary);
    }

    [Fact]
    public async Task RunAsync_RevertOnlyTouchesTheMoviesItReverts_AndRemovesTheirVersionRows()
    {
        using var factory = TestDbContextFactory.WithConnectionPerContext();
        var gone = new Movie { Code = "GONE-002", Status = MovieStatus.Got };
        gone.MovieFiles.Add(new MovieFile { FileName = "a.mp4" });
        var kept = new Movie { Code = "KEEP-002", Status = MovieStatus.Got };
        kept.MovieFiles.Add(new MovieFile { FileName = "b.mp4" });
        await factory.AddRangeAsync(gone, kept);

        var client = CreateLocalLibraryClient(folderCodes: ["KEEP-002"]);
        await TestServices.LibraryRescanTask(factory, client, client, client, NullLogger<LibraryRescanTask>.Instance).RunAsync(CancellationToken.None, NoopProgress);

        await using var verifyDb = await factory.CreateDbContextAsync();
        Assert.Equal(["b.mp4"], await verifyDb.MovieFiles.Select(f => f.FileName).ToListAsync());
        Assert.Equal(MovieStatus.Missing, (await verifyDb.Movies.SingleAsync(m => m.Code == "GONE-002")).Status);
    }

    [Fact]
    public async Task RunAsync_ImportsAndPromotesMoreMoviesThanOneChunk_WithTheSameActorsAndTagsAsOneByOne()
    {
        using var factory = TestDbContextFactory.WithConnectionPerContext();
        using var library = new TempDirectory();
        const int newFolders = 130;   // More than one chunk of 100.
        const int missingMovies = 120;
        await using (var db = await factory.CreateDbContextAsync())
        {
            var actor = new Actor { FirstName = "Aoi", LastName = "Sora" };
            actor.Aliases.Add(new ActorAlias { Name = "Sora Aoi Alias" });
            db.Actors.Add(actor);
            db.Tags.Add(new Tag { Name = "Known" });
            db.Movies.AddRange(Enumerable.Range(0, missingMovies).Select(i => new Movie { Code = $"MIS-{i:000}", Status = MovieStatus.Missing }));
            await db.SaveChangesAsync();
        }

        foreach (var code in Enumerable.Range(0, newFolders).Select(i => $"IMP-{i:000}").Concat(Enumerable.Range(0, missingMovies).Select(i => $"MIS-{i:000}")))
        {
            var folder = AddFolder(library, code, code + ".mp4");
            var cast = code.EndsWith('0') ? "<actor><name>Sora Aoi Alias</name></actor><actor><name>Unknown Person</name></actor>" : "<actor><name>Aoi Sora</name></actor>";
            File.WriteAllText(Path.Combine(folder, code + ".nfo"),
                $"<?xml version=\"1.0\" encoding=\"utf-8\"?><movie><title>{code}</title><genre>Known</genre><genre>Fresh</genre><genre>Junk</genre>{cast}</movie>");
        }
        await factory.AddAsync(new IgnoredTag { Value = "Junk", MatchMode = TagMatchMode.CaseInsensitive });

        var client = CreateRealClient(factory, library);
        var summary = await TestServices.LibraryRescanTask(factory, client, client, client, NullLogger<LibraryRescanTask>.Instance)
            .RunAsync(CancellationToken.None, NoopProgress);

        await using var verifyDb = await factory.CreateDbContextAsync();
        Assert.Contains($"{missingMovies} Wanted movie(s) found and marked Got, {newFolders} new movie(s) imported", summary);
        var movies = await verifyDb.Movies.ToListAsync();
        Assert.Equal(newFolders + missingMovies, movies.Count);
        Assert.All(movies, m => Assert.Equal(MovieStatus.Got, m.Status));
        // Each new tag is created once however many movies of the batch carry it; the ignored one never.
        Assert.Equal(["Fresh", "Known"], await verifyDb.Tags.OrderBy(t => t.Name).Select(t => t.Name).ToListAsync());
        Assert.All(movies, m => Assert.Equal("Fresh, Known", m.MetaGenres));
        Assert.Equal(movies.Count * 2, await verifyDb.MovieTags.CountAsync());
        // The alias and the reversed name resolve to the tracked actor and are worded as their main name; the stranger stays unmatched.
        var actorId = await verifyDb.Actors.Select(a => a.Id).SingleAsync();
        Assert.Equal(movies.Count, await verifyDb.MovieActors.Where(link => link.ActorId == actorId).CountAsync());
        Assert.Equal(movies.Count, await verifyDb.MovieActors.CountAsync());
        foreach (var movie in movies)
        {
            if (movie.Code.EndsWith('0'))
            {
                Assert.Equal("Sora Aoi, Unknown Person", movie.MetaActresses);
                Assert.True(movie.HasUnmatchedActors);
                Assert.Equal("Unknown Person", movie.UnmatchedActorNames);
            }
            else
            {
                Assert.Equal("Sora Aoi", movie.MetaActresses);
                Assert.False(movie.HasUnmatchedActors);
            }
        }
    }

    [Theory]
    [InlineData("/offline", MovieStatus.Got)]     // on the offline root: left alone
    [InlineData("/online", MovieStatus.Missing)]  // on the reachable root: genuinely gone
    [InlineData("/offline/", MovieStatus.Got)]    // stored with a trailing slash the config lacks
    [InlineData(null, MovieStatus.Got)]           // root unknown: can't be judged while any root is offline
    public async Task RunAsync_OneRootOffline_OnlyRevertsMoviesItCouldHaveSeen(string? localRootPath, MovieStatus expected)
    {
        using var factory = TestDbContextFactory.WithConnectionPerContext();
        await factory.AddAsync(new Movie { Code = "ABC-123", Status = MovieStatus.Got, LocalRootPath = localRootPath });

        var client = CreateLocalLibraryClient(folderCodes: []);
        client.SetUnreachableFolders("/offline");
        await TestServices.LibraryRescanTask(factory, client, client, client, NullLogger<LibraryRescanTask>.Instance).RunAsync(CancellationToken.None, NoopProgress);

        await using var verifyDb = await factory.CreateDbContextAsync();
        Assert.Equal(expected, (await verifyDb.Movies.SingleAsync()).Status);
    }

    // The drive is there when the run starts, and gone by the time its folders are listed and looked up.
    [Fact]
    public async Task RunAsync_RootGoesOfflineDuringTheRun_LeavesItsMoviesAlone()
    {
        using var factory = TestDbContextFactory.WithConnectionPerContext();
        var away = await AddMovieAsync(factory, new Movie { Code = "ABC-123", Status = MovieStatus.Got, LocalRootPath = "/offline" });
        var deleted = await AddMovieAsync(factory, new Movie { Code = "ABC-456", Status = MovieStatus.Got, LocalRootPath = "/online" });
        var client = CreateLocalLibraryClient(folderCodes: []);
        client.GetUnreachableFoldersAsync(Arg.Any<IReadOnlyCollection<MovieLocation>>(), Arg.Any<CancellationToken>()).Returns(["/offline"]);

        await TestServices.LibraryRescanTask(factory, client, client, client, NullLogger<LibraryRescanTask>.Instance).RunAsync(CancellationToken.None, NoopProgress);

        await using var db = await factory.CreateDbContextAsync();
        Assert.Equal(MovieStatus.Got, (await db.Movies.SingleAsync(m => m.Id == away)).Status);
        Assert.Equal(MovieStatus.Missing, (await db.Movies.SingleAsync(m => m.Id == deleted)).Status);
    }

    // MOVIES-1: an unmounted drive's mount folder usually stays behind, empty.
    [Fact]
    public async Task RunAsync_OnlyRootIsAnEmptyMountFolder_LeavesItsMoviesAlone_AndFindsThemWhenTheDriveIsBack()
    {
        using var factory = TestDbContextFactory.WithConnectionPerContext();
        using var library = new TempDirectory();
        var id = await AddMovieAsync(factory, new Movie { Code = "ABC-123", Status = MovieStatus.Got, LocalRootPath = library.Path, LocalFileSizeBytes = 5, MetaTitle = "Edited in Javbuddy" });
        var client = CreateRealClient(factory, library);
        // A poster request while the drive is away reads the root into the folder index.
        Assert.Null(await client.ResolveMovieFolderPathAsync("ABC-123"));
        var task = TestServices.LibraryRescanTask(factory, client, client, client, NullLogger<LibraryRescanTask>.Instance);

        var summary = await task.RunAsync(CancellationToken.None, NoopProgress);

        Assert.Contains($"\"{library.Path}\" is missing, or empty although Javbuddy has movies in it", summary);
        await AssertUntouchedAsync();

        AddFolder(library, "ABC-123 [Studio]", "ABC-123.mp4", "ABC-123.nfo");
        summary = await task.RunAsync(CancellationToken.None, NoopProgress);

        Assert.DoesNotContain("unreachable", summary);
        await AssertUntouchedAsync();

        async Task AssertUntouchedAsync()
        {
            await using var db = await factory.CreateDbContextAsync();
            var movie = await db.Movies.SingleAsync(m => m.Id == id);
            Assert.Equal((MovieStatus.Got, "Edited in Javbuddy", library.Path), (movie.Status, movie.MetaTitle, movie.LocalRootPath));
        }
    }

    [Fact]
    public async Task RunAsync_OneOfTwoRootsIsAnEmptyMountFolder_OnlyRevertsTheOtherRootsDeletedMovies()
    {
        using var factory = TestDbContextFactory.WithConnectionPerContext();
        using var unmounted = new TempDirectory();
        using var mounted = new TempDirectory();
        AddFolder(mounted, "ABC-001", "ABC-001.mp4");
        var away = await AddMovieAsync(factory, new Movie { Code = "ABC-123", Status = MovieStatus.Got, LocalRootPath = unmounted.Path });
        var deleted = await AddMovieAsync(factory, new Movie { Code = "ABC-456", Status = MovieStatus.Got, LocalRootPath = mounted.Path });
        var client = CreateRealClient(factory, unmounted, mounted);

        var summary = await TestServices.LibraryRescanTask(factory, client, client, client, NullLogger<LibraryRescanTask>.Instance).RunAsync(CancellationToken.None, NoopProgress);

        await using var db = await factory.CreateDbContextAsync();
        Assert.Equal(MovieStatus.Got, (await db.Movies.SingleAsync(m => m.Id == away)).Status);
        Assert.Equal(MovieStatus.Missing, (await db.Movies.SingleAsync(m => m.Id == deleted)).Status);
        Assert.Equal(MovieStatus.Got, (await db.Movies.SingleAsync(m => m.Code == "ABC-001")).Status);
        Assert.Contains($"movies in an unreachable library folder left as they are (\"{unmounted.Path}\" is", summary);
        Assert.DoesNotContain(mounted.Path, summary);
    }

    // MOVIES-1: one root, with a drive mounted at "vr". recorded: whether a rescan ran since the group folder is stored.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RunAsync_DriveMountedInAGroupFolder_KeepsItsMoviesWhileItIsAway(bool recorded)
    {
        using var factory = TestDbContextFactory.WithConnectionPerContext();
        using var library = new TempDirectory();
        AddFolder(library, "flat/ABC-001", "ABC-001.mp4");
        var deletedFolder = AddFolder(library, "flat/ABC-002", "ABC-002.mp4");
        AddFolder(library, "vr/ABC-003", "ABC-003.mp4");
        AddFolder(library, "vr/Studio/ABC-004 [Studio]", "ABC-004.mp4", "ABC-004.nfo");
        var client = CreateRealClient(factory, library);
        var task = TestServices.LibraryRescanTask(factory, client, client, client, NullLogger<LibraryRescanTask>.Instance);
        await task.RunAsync(CancellationToken.None, NoopProgress);
        await using (var db = await factory.CreateDbContextAsync())
        {
            foreach (var movie in await db.Movies.ToListAsync())
            {
                movie.MetaTitle = "Edited in Javbuddy";
                if (!recorded) movie.LocalGroupFolder = null;
            }
            await db.SaveChangesAsync();
        }
        var drive = Path.Combine(library.Path, "vr");
        var elsewhere = library.Path + "-drive";
        Directory.Move(drive, elsewhere);
        Directory.CreateDirectory(drive);
        try
        {
            if (recorded) Directory.Delete(deletedFolder, recursive: true);
            client.ForgetFolderIndexes();

            var summary = await task.RunAsync(CancellationToken.None, NoopProgress);

            Assert.Contains($"\"{drive}\" is missing, or empty although Javbuddy has movies in it", summary);
            Assert.Equal(["ABC-001 Got 1", recorded ? "ABC-002 Missing 0" : "ABC-002 Got 1", "ABC-003 Got 1", "ABC-004 Got 1"], await StatesAsync());
        }
        finally
        {
            Directory.Delete(drive);
            Directory.Move(elsewhere, drive);
        }

        // At once: the folder listing kept from the run above doesn't have the drive's movies.
        var back = await task.RunAsync(CancellationToken.None, NoopProgress);

        Assert.DoesNotContain("unreachable", back);
        Assert.Equal(["ABC-001 Got 1", recorded ? "ABC-002 Missing 0" : "ABC-002 Got 1", "ABC-003 Got 1", "ABC-004 Got 1"], await StatesAsync());

        async Task<List<string>> StatesAsync()
        {
            await using var db = await factory.CreateDbContextAsync();
            var movies = await db.Movies.Include(m => m.MovieFiles).OrderBy(m => m.Code).ToListAsync();
            Assert.All(movies, m => Assert.Equal("Edited in Javbuddy", m.MetaTitle));
            return movies.Select(m => $"{m.Code} {m.Status} {m.MovieFiles.Count}").ToList();
        }
    }

    [Fact]
    public async Task RunAsync_MovieMovedFromAnEmptiedGroupFolder_IsFoundInItsNewOne()
    {
        using var factory = TestDbContextFactory.WithConnectionPerContext();
        using var library = new TempDirectory();
        var folder = AddFolder(library, "old/ABC-001", "ABC-001.mp4");
        await RescanTwiceAsync(factory, library);
        Directory.CreateDirectory(Path.Combine(library.Path, "new"));
        Directory.Move(folder, Path.Combine(library.Path, "new", "ABC-001"));

        Assert.Equal(["ABC-001 Got"], await RescanTwiceAsync(factory, library));

        await using var db = await factory.CreateDbContextAsync();
        Assert.Equal("new", (await db.Movies.SingleAsync()).LocalGroupFolder);
        Assert.Empty(await CreateRealClient(factory, library).GetUnreachableFoldersAsync());
    }

    [Theory]
    [InlineData(false, 0)]  // every root reachable: the movie is reverted and its versions go
    [InlineData(true, 1)]   // a root is offline: its versions stay
    public async Task RunAsync_GotMovieWhoseFolderIsGone_RemovesItsVersionRowsOnlyWhenJudgeable(bool anyRootOffline, int expectedRows)
    {
        using var factory = TestDbContextFactory.WithConnectionPerContext();
        var movie = new Movie { Code = "ABC-123", Status = MovieStatus.Got };
        movie.MovieFiles.Add(new MovieFile { FileName = "ABC-123.mkv" });
        await factory.AddAsync(movie);

        var client = CreateLocalLibraryClient(folderCodes: []);
        client.SetUnreachableFolders(anyRootOffline ? ["/offline"] : []);
        await TestServices.LibraryRescanTask(factory, client, client, client, NullLogger<LibraryRescanTask>.Instance).RunAsync(CancellationToken.None, NoopProgress);

        await using var verifyDb = await factory.CreateDbContextAsync();
        Assert.Equal(expectedRows, await verifyDb.MovieFiles.CountAsync());
    }

    [Fact]
    public async Task RunAsync_MissingMovieWithNoRootButStaleVersionRows_RemovesThem()
    {
        using var factory = TestDbContextFactory.WithConnectionPerContext();
        var movie = new Movie { Code = "ABC-123", Status = MovieStatus.Missing };
        movie.MovieFiles.Add(new MovieFile { FileName = "ABC-123.mkv" });
        await factory.AddAsync(movie);

        var client = CreateLocalLibraryClient(folderCodes: []);
        await TestServices.LibraryRescanTask(factory, client, client, client, NullLogger<LibraryRescanTask>.Instance).RunAsync(CancellationToken.None, NoopProgress);

        await using var verifyDb = await factory.CreateDbContextAsync();
        Assert.Equal(0, await verifyDb.MovieFiles.CountAsync());
    }

    // A movie can be deleted between the rescan finding its stale rows and removing them.
    [Fact]
    public async Task RunAsync_StaleVersionRowDeletedMeanwhile_StillRemovesTheOthers()
    {
        var beforeDelete = new BeforeDeleteInterceptor("MovieFiles");
        using var factory = TestDbContextFactory.WithConnectionPerContext(beforeDelete);
        await using (var db = await factory.CreateDbContextAsync())
        {
            foreach (var code in new[] { "ABC-123", "ABC-124" })
            {
                var movie = new Movie { Code = code, Status = MovieStatus.Missing };
                movie.MovieFiles.Add(new MovieFile { FileName = code + ".mkv" });
                db.Movies.Add(movie);
            }
            await db.SaveChangesAsync();
        }
        beforeDelete.Action = () =>
        {
            using var db = factory.CreateDbContext();
            db.Movies.Where(m => m.Code == "ABC-123").ExecuteDelete();
        };

        var client = CreateLocalLibraryClient(folderCodes: []);
        await TestServices.LibraryRescanTask(factory, client, client, client, NullLogger<LibraryRescanTask>.Instance).RunAsync(CancellationToken.None, NoopProgress);

        Assert.Null(beforeDelete.Action);
        await using var verifyDb = await factory.CreateDbContextAsync();
        Assert.Equal(0, await verifyDb.MovieFiles.CountAsync());
    }

    [Fact]
    public async Task RunAsync_NoRootReachable_SkipsImportRevertAndEveryPerMoviePass()
    {
        using var factory = TestDbContextFactory.WithConnectionPerContext();
        await factory.AddAsync(new Movie { Code = "ABC-123", Status = MovieStatus.Got });

        // If this were treated as "an empty library", the Got movie above would be wrongly reverted.
        var client = CreateLocalLibraryClient(anyRootReachable: false, folderCodes: []);
        var task = TestServices.LibraryRescanTask(factory, client, client, client, NullLogger<LibraryRescanTask>.Instance);
        var summary = await task.RunAsync(CancellationToken.None, NoopProgress);

        await using var verifyDb = await factory.CreateDbContextAsync();
        Assert.Equal(MovieStatus.Got, (await verifyDb.Movies.SingleAsync()).Status);
        Assert.Contains("no configured local library root is currently reachable", summary);
        await client.DidNotReceive().ListMovieFoldersAsync(Arg.Any<CancellationToken>());
        await client.DidNotReceive().RefreshMediaInfoOnlyAsync(Arg.Any<int>(), Arg.Any<CancellationToken>());
        await client.DidNotReceive().RefreshFolderStateAsync(Arg.Any<int>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task RunAsync_CallsMediaInfoAndFolderStateSyncForEveryGotMovie_NotMissing()
    {
        // The retry/change-eligibility decisions (has the video/nfo/images actually changed since
        // last time?) now live inside TestLocalLibrary's own methods — see LocalLibraryClientTests
        // — not as a query-level filter here. The task's only job is: call these for every Got
        // movie, regardless of prior scan state, and never for a Missing movie (no local file to
        // check at all).
        using var factory = TestDbContextFactory.WithConnectionPerContext();
        var got = new Movie { Code = "AAA-001", Status = MovieStatus.Got, MediaScannedAt = DateTime.UtcNow };
        var missing = new Movie { Code = "AAA-002", Status = MovieStatus.Missing };
        await factory.AddRangeAsync(got, missing);
        var gotId = got.Id;
        var missingId = missing.Id;

        var client = CreateLocalLibraryClient(folderCodes: ["AAA-001", "AAA-002"]);
        var task = TestServices.LibraryRescanTask(factory, client, client, client, NullLogger<LibraryRescanTask>.Instance);
        await task.RunAsync(CancellationToken.None, NoopProgress);

        await client.Received(1).RefreshMediaInfoOnlyAsync(gotId, Arg.Any<CancellationToken>());
        await client.Received(1).RefreshFolderStateAsync(gotId, Arg.Any<CancellationToken>());
        await client.DidNotReceive().RefreshMediaInfoOnlyAsync(missingId, Arg.Any<CancellationToken>());
        await client.DidNotReceive().RefreshFolderStateAsync(missingId, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task RunAsync_SyncsFolderStateForEveryGotMovie_EvenOneAlreadySuccessfullyScanned()
    {
        // The bug this test guards against: a movie whose MediaInfo probe already succeeded before
        // subtitle detection existed (MediaScannedAt set, no error) was never getting its subtitle
        // flag rechecked, because that only ran inside RefreshMediaInfoOnlyAsync — which is gated to
        // movies still eligible for a MediaInfo retry. Subtitle syncing must not share that gate.
        using var factory = TestDbContextFactory.WithConnectionPerContext();
        var alreadyScanned = new Movie { Code = "AAA-001", Status = MovieStatus.Got, MediaScannedAt = DateTime.UtcNow };
        var missing = new Movie { Code = "AAA-002", Status = MovieStatus.Missing };
        await factory.AddRangeAsync(alreadyScanned, missing);
        var alreadyScannedId = alreadyScanned.Id;
        var missingId = missing.Id;

        var client = CreateLocalLibraryClient(folderCodes: ["AAA-001", "AAA-002"]);
        var task = TestServices.LibraryRescanTask(factory, client, client, client, NullLogger<LibraryRescanTask>.Instance);
        var summary = await task.RunAsync(CancellationToken.None, NoopProgress);

        await client.Received(1).RefreshFolderStateAsync(alreadyScannedId, Arg.Any<CancellationToken>());
        await client.DidNotReceive().RefreshFolderStateAsync(missingId, Arg.Any<CancellationToken>());
        Assert.Contains("checked folder contents for 1/1 Got movies", summary);
    }

    [Fact]
    public async Task RunAsync_OneMovieProbeThrowsUnauthorizedAccess_OthersStillGetProbed()
    {
        // A folder that exists but is unreadable (a
        // permission-denied entry) throws UnauthorizedAccessException
        // out of RefreshMediaInfoOnlyAsync. That must not abort probing for the rest of the batch.
        using var factory = TestDbContextFactory.WithConnectionPerContext();
        var broken = new Movie { Code = "AAA-001", Status = MovieStatus.Got };
        var healthy = new Movie { Code = "AAA-002", Status = MovieStatus.Got };
        await factory.AddRangeAsync(broken, healthy);
        var brokenId = broken.Id;
        var healthyId = healthy.Id;

        var client = CreateLocalLibraryClient(folderCodes: ["AAA-001", "AAA-002"]);
        client.RefreshMediaInfoOnlyAsync(brokenId, Arg.Any<CancellationToken>())
            .Returns<Task<OperationResult>>(_ => throw new UnauthorizedAccessException("Access to the path is denied."));
        client.RefreshMediaInfoOnlyAsync(healthyId, Arg.Any<CancellationToken>())
            .Returns(new OperationResult(true, null));

        var task = TestServices.LibraryRescanTask(factory, client, client, client, NullLogger<LibraryRescanTask>.Instance);
        var summary = await task.RunAsync(CancellationToken.None, NoopProgress);

        Assert.Contains("probed MediaInfo for 1/2 Got movies", summary);
    }

    [Fact]
    public async Task RunAsync_WhenNfoSyncServiceProvided_DetectsConflicts()
    {
        using var factory = TestDbContextFactory.WithConnectionPerContext();
        var client = CreateLocalLibraryClient(folderCodes: []);
        var nfoSync = Substitute.For<INfoSyncService>();
        nfoSync.DetectAllMovieConflictsAsync(Arg.Any<IProgress<TaskProgress>>(), Arg.Any<CancellationToken>())
            .Returns(new ActorNfoConflictBatchResult(5, 2, []));

        var task = TestServices.LibraryRescanTask(factory, client, client, client, NullLogger<LibraryRescanTask>.Instance, nfoSync);
        var summary = await task.RunAsync(CancellationToken.None, NoopProgress);

        await nfoSync.Received(1).DetectAllMovieConflictsAsync(Arg.Any<IProgress<TaskProgress>>(), Arg.Any<CancellationToken>());
        Assert.Contains("2 .nfo conflict(s) detected", summary);
    }

    [Fact]
    public async Task RunAsync_WhenNewMoviesImported_NotifiesMovieChangeNotifier()
    {
        using var factory = TestDbContextFactory.WithConnectionPerContext();
        var client = CreateLocalLibraryClient(
            folderCodes: ["NEW-001"],
            metadataLookup: code => new LocalLookupResult(true, "/media/" + code, new LocalMovieMetadata { Title = "Discovered Title" }, null));

        var notifier = TestServices.MovieChangeNotifier();
        var notifiedCount = 0;
        notifier.Changed += () => notifiedCount++;

        var task = TestServices.LibraryRescanTask(factory, client, client, client, NullLogger<LibraryRescanTask>.Instance, movieChangeNotifier: notifier);
        await task.RunAsync(CancellationToken.None, NoopProgress);

        Assert.True(notifiedCount >= 1);
    }

    [Fact]
    public async Task RunAsync_WhenMoviesReverted_NotifiesMovieChangeNotifier()
    {
        using var factory = TestDbContextFactory.WithConnectionPerContext();
        await factory.AddAsync(new Movie { Code = "GONE-001", Status = MovieStatus.Got });

        var client = CreateLocalLibraryClient(folderCodes: []);
        var notifier = TestServices.MovieChangeNotifier();
        var notifiedCount = 0;
        notifier.Changed += () => notifiedCount++;

        var task = TestServices.LibraryRescanTask(factory, client, client, client, NullLogger<LibraryRescanTask>.Instance, movieChangeNotifier: notifier);
        await task.RunAsync(CancellationToken.None, NoopProgress);

        Assert.True(notifiedCount >= 1);
    }

    [Fact]
    public async Task RunAsync_ThrottlesNotificationsDuringBatchImport()
    {
        using var factory = TestDbContextFactory.WithConnectionPerContext();
        var codes = Enumerable.Range(1, 10).Select(i => $"CODE-{i:D3}").ToList();
        var client = CreateLocalLibraryClient(folderCodes: codes);

        var notifier = TestServices.MovieChangeNotifier();
        var notifiedCount = 0;
        notifier.Changed += () => notifiedCount++;

        var task = TestServices.LibraryRescanTask(
            factory,
            client,
            client,
            client,
            NullLogger<LibraryRescanTask>.Instance,
            movieChangeNotifier: notifier,
            movieChangeNotifyInterval: TimeSpan.Zero);

        await task.RunAsync(CancellationToken.None, NoopProgress);

        Assert.True(notifiedCount > 1);
    }

    [Fact]
    public async Task RunAsync_OnCompletion_NotifiesMovieChangeNotifier()
    {
        using var factory = TestDbContextFactory.WithConnectionPerContext();
        var client = CreateLocalLibraryClient(folderCodes: []);

        var notifier = TestServices.MovieChangeNotifier();
        var notified = false;
        notifier.Changed += () => notified = true;

        var task = TestServices.LibraryRescanTask(factory, client, client, client, NullLogger<LibraryRescanTask>.Instance, movieChangeNotifier: notifier);
        await task.RunAsync(CancellationToken.None, NoopProgress);

        Assert.True(notified);
    }

    private static async Task<(string? Summary, List<string> Warnings)> RescanAsync(TestDbContextFactory factory, params TempDirectory[] libraries)
    {
        var client = CreateRealClient(factory, libraries);
        var logger = new ListLogger<LibraryRescanTask>();
        var nfoSync = new NfoSyncService(factory, client, NullLogger<NfoSyncService>.Instance, new DatabaseMaintenanceGate(), TimeProvider.System, Substitute.For<INfoAutoResolveQueue>());
        var summary = await TestServices.LibraryRescanTask(factory, client, client, client, logger, nfoSync).RunAsync(CancellationToken.None, NoopProgress);
        return (summary, [.. logger.Entries.Where(e => e.Level == LogLevel.Warning).Select(e => e.Message)]);
    }

    /// <summary>CONV-3: with wrong permissions the run said "0 new movies imported" without a hint, or added a movie without files.</summary>
    [Fact]
    public async Task RunAsync_FoldersThatCannotBeRead_AreCountedAndLogged_AndNotImported()
    {
        if (!RestrictedFolder.Applies) return;
        using var factory = TestDbContextFactory.WithConnectionPerContext();
        using var library = new TempDirectory();
        AddFolder(library, "GHI-789", "GHI-789.mp4");
        var movie = AddFolder(library, "ABC-123", "ABC-123.mp4");
        var studio = library.AddMovieFolder("Studio");
        AddFolder(library, "Studio/DEF-456", "DEF-456.mp4");
        library.AddMovieFolder("Listed only");
        var listedOnly = AddFolder(library, "Listed only/JKL-012", "JKL-012.mp4");
        // Not worth a word: every ext4 drive has one that only root can read.
        var lostAndFound = library.AddMovieFolder("lost+found");

        using (new RestrictedFolder(movie, UnixFileMode.None))
        using (new RestrictedFolder(studio, UnixFileMode.None))
        using (new RestrictedFolder(Path.GetDirectoryName(listedOnly)!, UnixFileMode.UserRead))
        using (new RestrictedFolder(lostAndFound, UnixFileMode.None))
        {
            var (summary, warnings) = await RescanAsync(factory, library);

            Assert.Contains("1 new movie(s) imported", summary);
            Assert.Contains("3 folders couldn't be read", summary);
            Assert.Equal(3, warnings.Count);
            Assert.Single(warnings, w => w.Contains($"{movie} couldn't be read", StringComparison.Ordinal));
            Assert.Single(warnings, w => w.Contains($"{studio} couldn't be read", StringComparison.Ordinal));
            Assert.Single(warnings, w => w.Contains($"{Path.GetDirectoryName(listedOnly)} couldn't be read", StringComparison.Ordinal));
            await using var db = await factory.CreateDbContextAsync();
            Assert.Equal(["GHI-789"], await db.Movies.Select(m => m.Code).ToListAsync());
        }

        var (after, none) = await RescanAsync(factory, library);

        Assert.Contains("3 new movie(s) imported", after);
        Assert.DoesNotContain("couldn't be read", after);
        Assert.Empty(none);
    }

    /// <summary>Every step used to take the folder for an empty one.</summary>
    [Theory]
    [InlineData(UnixFileMode.None)]
    [InlineData(UnixFileMode.UserRead)]
    public async Task RunAsync_TrackedMoviesFolderCannotBeRead_ChangesNothingOfIt_AndSaysSo(UnixFileMode mode)
    {
        if (!RestrictedFolder.Applies) return;
        using var factory = TestDbContextFactory.WithConnectionPerContext();
        using var library = new TempDirectory();
        var got = AddFolder(library, "ABC-123", "ABC-123.mp4", "ABC-123-trailer.mp4", "ABC-123.srt", "ABC-123.nfo", "poster.jpg");
        await RescanAsync(factory, library);
        await using (var db = await factory.CreateDbContextAsync())
        {
            var movie = await db.Movies.SingleAsync();
            movie.MetaTitle = "Edited in Javbuddy";
            await db.SaveChangesAsync();
        }
        await RescanAsync(factory, library);
        var before = await ReadAsync();
        Assert.True(before.MediaHasSubtitleFile && before.MediaHasTrailerFile);
        Assert.NotNull(before.MediaNfoLastWriteUtc);
        Assert.NotEqual(NfoDriftKind.None, before.NfoDriftKind);
        Assert.StartsWith("poster:5:", before.MediaImagesSignature);
        var wanted = AddFolder(library, "DEF-456", "DEF-456.mp4");
        await AddMovieAsync(factory, new Movie { Code = "DEF-456", Status = MovieStatus.Missing });

        using (new RestrictedFolder(got, mode))
        using (new RestrictedFolder(wanted, mode))
        {
            var (summary, warnings) = await RescanAsync(factory, library);

            var movie = await ReadAsync();
            Assert.Equal(MovieStatus.Got, movie.Status);
            Assert.Equal(before.MovieFiles.Select(f => (f.Id, f.FileName)), movie.MovieFiles.Select(f => (f.Id, f.FileName)));
            Assert.Equal(
                (before.MediaHasSubtitleFile, before.MediaHasTrailerFile, before.MediaNfoLastWriteUtc, before.MediaImagesSignature),
                (movie.MediaHasSubtitleFile, movie.MediaHasTrailerFile, movie.MediaNfoLastWriteUtc, movie.MediaImagesSignature));
            Assert.Equal((before.NfoDriftKind, before.NfoConflictDetails, before.MetaTitle), (movie.NfoDriftKind, movie.NfoConflictDetails, movie.MetaTitle));
            await using var db = await factory.CreateDbContextAsync();
            Assert.Equal(MovieStatus.Missing, (await db.Movies.SingleAsync(m => m.Code == "DEF-456")).Status);
            Assert.Contains("MediaInfo for 0/1 Got movies", summary);
            Assert.Contains("folder contents for 0/1 Got movies", summary);
            Assert.Contains("1 .nfo conflict(s) detected", summary);
            Assert.Contains("2 folders couldn't be read", summary);
            Assert.Equal(2, warnings.Count);
        }

        async Task<Movie> ReadAsync()
        {
            await using var db = await factory.CreateDbContextAsync();
            return await db.Movies.AsNoTracking().Include(m => m.MovieFiles).SingleAsync(m => m.Code == "ABC-123");
        }
    }

    /// <summary>A movie that isn't found may have been moved into the folder the scan can't look into.</summary>
    [Fact]
    public async Task RunAsync_MovieMovedIntoAFolderThatCannotBeRead_IsNotReverted()
    {
        if (!RestrictedFolder.Applies) return;
        using var factory = TestDbContextFactory.WithConnectionPerContext();
        using var library = new TempDirectory();
        AddFolder(library, "GHI-789", "GHI-789.mp4");
        var movie = AddFolder(library, "ABC-123", "ABC-123.mp4");
        await RescanAsync(factory, library);
        var studio = library.AddMovieFolder("Studio");
        Directory.Move(movie, Path.Combine(studio, "ABC-123"));
        // Never counts: every ext4 drive has one that only root can read.
        var lostAndFound = library.AddMovieFolder("lost+found");

        using var noAccess = new RestrictedFolder(lostAndFound, UnixFileMode.None);
        using (new RestrictedFolder(studio, UnixFileMode.None))
        {
            var (summary, warnings) = await RescanAsync(factory, library);

            Assert.Contains("0 movie(s) reverted to Wanted", summary);
            Assert.Contains("1 movie(s) not found but left as they are, since a folder that couldn't be read may hold them", summary);
            Assert.Contains($"{studio} couldn't be read", Assert.Single(warnings));
            Assert.Equal((MovieStatus.Got, 1), await ReadAsync());
        }

        Directory.Delete(studio, recursive: true);
        var (after, _) = await RescanAsync(factory, library);

        Assert.Contains("1 movie(s) reverted to Wanted", after);
        Assert.DoesNotContain("left as they are", after);
        Assert.Equal((MovieStatus.Missing, 0), await ReadAsync());

        async Task<(MovieStatus, int)> ReadAsync()
        {
            await using var db = await factory.CreateDbContextAsync();
            var read = await db.Movies.Include(m => m.MovieFiles).SingleAsync(m => m.Code == "ABC-123");
            return (read.Status, read.MovieFiles.Count);
        }
    }

    /// <summary>The library folder itself or one inside it: called "missing, or empty" before, which sent people looking for an
    /// unmounted drive.</summary>
    [Theory]
    [InlineData("")]
    [InlineData("Studio")]
    public async Task RunAsync_FolderWithTrackedMoviesCannotBeRead_IsReportedAsUnreadable(string group)
    {
        if (!RestrictedFolder.Applies) return;
        using var factory = TestDbContextFactory.WithConnectionPerContext();
        using var library = new TempDirectory();
        library.AddMovieFolder("Studio");
        AddFolder(library, "Studio/ABC-123", "ABC-123.mp4");
        await RescanAsync(factory, library);
        await using (var db = await factory.CreateDbContextAsync())
        {
            (await db.Movies.SingleAsync()).NfoDriftKind = NfoDriftKind.ExternalEdit;
            await db.SaveChangesAsync();
        }
        var folder = Path.Combine(library.Path, group).TrimEnd('/');

        using (new RestrictedFolder(folder, UnixFileMode.None))
        {
            var (summary, warnings) = await RescanAsync(factory, library);

            Assert.Contains("1 folder couldn't be read (the log names it)", summary);
            Assert.DoesNotContain("missing, or empty", summary);
            Assert.StartsWith($"Library folder {folder} couldn't be read", Assert.Single(warnings));
            await using var db = await factory.CreateDbContextAsync();
            var movie = await db.Movies.Include(m => m.MovieFiles).SingleAsync();
            Assert.Equal((MovieStatus.Got, 1, NfoDriftKind.ExternalEdit), (movie.Status, movie.MovieFiles.Count, movie.NfoDriftKind));
        }
    }

    /// <summary>An unmounted drive takes the .nfo files along; what the last look at them found still stands.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RunAsync_OneRootIsOffline_KeepsItsMoviesNfoConflicts(bool mountFolderStays)
    {
        using var factory = TestDbContextFactory.WithConnectionPerContext();
        using var mounted = new TempDirectory();
        using var unmounted = new TempDirectory();
        AddFolder(mounted, "ABC-001", "ABC-001.mp4");
        AddFolder(unmounted, "ABC-123", "ABC-123.mp4", "ABC-123.nfo");
        await RescanAsync(factory, mounted, unmounted);
        await using (var db = await factory.CreateDbContextAsync())
        {
            await foreach (var movie in db.Movies.AsAsyncEnumerable()) (movie.NfoDriftKind, movie.NfoConflictDetails) = (NfoDriftKind.ExternalEdit, "Title");
            await db.SaveChangesAsync();
        }
        Directory.Delete(unmounted.Path, recursive: true);
        if (mountFolderStays) Directory.CreateDirectory(unmounted.Path);

        var (summary, _) = await RescanAsync(factory, mounted, unmounted);

        Assert.Contains("1 .nfo conflict(s) detected", summary);
        Assert.Contains("movies in an unreachable library folder left as they are", summary);
        await using var verifyDb = await factory.CreateDbContextAsync();
        var movies = await verifyDb.Movies.OrderBy(m => m.Code).ToListAsync();
        // ABC-001's folder is there and has no .nfo.
        Assert.Equal(
            [("ABC-001", NfoDriftKind.None, null), ("ABC-123", NfoDriftKind.ExternalEdit, "Title")],
            movies.Select(m => (m.Code, m.NfoDriftKind, m.NfoConflictDetails)));
    }

    /// <summary>The folder can be read again, and the kept folder listing has expired, between looking for the movie and asking
    /// which folders couldn't be read.</summary>
    [Fact]
    public async Task RunAsync_FolderCannotBeReadOnlyWhileItsMovieIsLookedFor_DoesNotRevertIt()
    {
        if (!RestrictedFolder.Applies) return;
        using var factory = TestDbContextFactory.WithConnectionPerContext();
        using var library = new TempDirectory();
        AddFolder(library, "GHI-789", "GHI-789.mp4");
        AddFolder(library, "Studio/ABC-123", "ABC-123.mp4");
        await AddMovieAsync(factory, new Movie { Code = "ABC-123", Status = MovieStatus.Got, LocalRootPath = library.Path, LocalGroupFolder = "" });
        var time = new FakeTimeProvider();
        var roots = TestConfig.Of(("LocalLibrary:RootPaths:0", library.Path));
        var real = new TestLocalLibrary(factory, roots, TestServices.LibraryFolderIndexCache(time), Substitute.For<IMediaInfoProber>());
        using var noAccess = new RestrictedFolder(Path.Combine(library.Path, "Studio"), UnixFileMode.None);
        var folders = Substitute.For<ILibraryFolderResolver>();
        folders.AnyRootReachableAsync(default).ReturnsForAnyArgs(_ => real.AnyRootReachableAsync());
        folders.GetUnreachableFoldersAsync(Arg.Any<CancellationToken>()).Returns(_ => real.GetUnreachableFoldersAsync());
        folders.GetUnreachableFoldersAsync(Arg.Any<IReadOnlyCollection<MovieLocation>>(), Arg.Any<CancellationToken>())
            .Returns(ci => real.GetUnreachableFoldersAsync(ci.Arg<IReadOnlyCollection<MovieLocation>>()));
        folders.ListMovieFoldersAsync(default).ReturnsForAnyArgs(_ => real.ListMovieFoldersAsync());
        folders.ListUnreadableFoldersAsync(default).ReturnsForAnyArgs(_ => real.ListUnreadableFoldersAsync());
        folders.HoldFolderIndexes().Returns(_ => real.HoldFolderIndexes());
        folders.When(f => f.ForgetFolderIndexes()).Do(_ => real.ForgetFolderIndexes());
        folders.ResolveMovieFolderPathAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(async ci =>
        {
            var found = await real.ResolveMovieFolderPathAsync(ci.Arg<string>());
            if (ci.Arg<string>() == "ABC-123")
            {
                noAccess.Dispose();
                time.Advance(LibraryFolderIndexCache.Lifetime);
            }
            return found;
        });

        var summary = await TestServices.LibraryRescanTask(factory, folders, real, real, NullLogger<LibraryRescanTask>.Instance).RunAsync(CancellationToken.None, NoopProgress);

        Assert.Contains("1 movie(s) not found but left as they are", summary);
        await using var db = await factory.CreateDbContextAsync();
        Assert.Equal(MovieStatus.Got, (await db.Movies.SingleAsync(m => m.Code == "ABC-123")).Status);
    }

    /// <summary>SF-2: a deleted movie was imported again from the recycle bin.</summary>
    [Theory]
    [InlineData("#recycle")]
    [InlineData("@eaDir")]
    [InlineData("$Recycle.Bin")]
    [InlineData("System Volume Information")]
    [InlineData("lost+found")]
    [InlineData("@Recycle")]
    [InlineData("@Recently-Snapshot")]
    [InlineData("#snapshot")]
    [InlineData("recycler")]
    [InlineData("Network Trash Folder")]
    [InlineData("Temporary Items")]
    public async Task RunAsync_MoviesInASystemFolder_AreNeitherImportedNorKeptGot(string name)
    {
        using var factory = TestDbContextFactory.WithConnectionPerContext();
        using var library = new TempDirectory();
        AddFolder(library, "GHI-789", "GHI-789.mp4");
        AddFolder(library, name, "Loose video.mp4");
        AddFolder(library, $"{name}/ABC-123", "ABC-123.mp4");
        AddFolder(library, $"{name}/ABC-124", "ABC-124.mp4");
        AddFolder(library, $"Studio/{name}/Old/ABC-125", "ABC-125.mp4");
        AddFolder(library, "Studio/GHI-790", "GHI-790.mp4");
        await AddMovieAsync(factory, new Movie { Code = "ABC-123", MetaTitle = "Kept", Status = MovieStatus.Got, LocalRootPath = library.Path, LocalGroupFolder = name });
        // Imported by an earlier version, which took the folder itself for a movie.
        await AddMovieAsync(factory, new Movie { Code = name, Status = MovieStatus.Got, LocalRootPath = library.Path, LocalGroupFolder = "" });

        var (summary, _) = await RescanAsync(factory, library);

        Assert.Contains("2 folders scanned", summary);
        Assert.Contains("2 new movie(s) imported", summary);
        Assert.Contains("2 movie(s) reverted to Wanted", summary);
        await using var db = await factory.CreateDbContextAsync();
        var reverted = await db.Movies.SingleAsync(m => m.Code == "ABC-123");
        Assert.Equal((MovieStatus.Missing, "Kept"), (reverted.Status, reverted.MetaTitle));
        Assert.Equal(["GHI-789", "GHI-790"], await db.Movies.Where(m => m.Status == MovieStatus.Got).OrderBy(m => m.Code).Select(m => m.Code).ToListAsync());
    }

    /// <summary>Its other copy is on a drive that isn't mounted. Reverted, it would be imported from its .nfo again later,
    /// over the edited title.</summary>
    [Fact]
    public async Task RunAsync_AMovieRecordedInTheRecycleBin_StaysGotWhileAGroupFolderIsOffline()
    {
        using var factory = TestDbContextFactory.WithConnectionPerContext();
        using var library = new TempDirectory();
        AddFolder(library, "GHI-789", "GHI-789.mp4");
        AddFolder(library, "#recycle/ABC-123", "ABC-123.mp4");
        AddFolder(library, "vr");
        await AddMovieAsync(factory, new Movie { Code = "ABC-123", MetaTitle = "Edited", Status = MovieStatus.Got, LocalRootPath = library.Path, LocalGroupFolder = "#recycle" });

        await RescanAsync(factory, library);

        await using (var db = await factory.CreateDbContextAsync())
        {
            Assert.Equal(MovieStatus.Got, (await db.Movies.SingleAsync(m => m.Code == "ABC-123")).Status);
        }

        var folder = AddFolder(library, "vr/ABC-123", "ABC-123.mp4");
        await File.WriteAllTextAsync(Path.Combine(folder, "ABC-123.nfo"), "<movie><title>From the file</title></movie>");
        await RescanAsync(factory, library);

        await using var after = await factory.CreateDbContextAsync();
        var movie = await after.Movies.SingleAsync(m => m.Code == "ABC-123");
        Assert.Equal((MovieStatus.Got, "Edited", "vr"), (movie.Status, movie.MetaTitle, movie.LocalGroupFolder));
    }

    /// <summary>SF-2: "#recycle" was searched first, being the first in order.</summary>
    [Fact]
    public async Task RunAsync_AMovieInTheRecycleBinAndInAGroupFolder_ReadsTheGroupFolder()
    {
        using var factory = TestDbContextFactory.WithConnectionPerContext();
        using var library = new TempDirectory();
        AddFolder(library, "#recycle/ABC-123", "ABC-123.mp4");
        var kept = AddFolder(library, "Studio/ABC-123", "ABC-123.mp4");

        await RescanAsync(factory, library);

        await using var db = await factory.CreateDbContextAsync();
        Assert.Equal("Studio", (await db.Movies.SingleAsync()).LocalGroupFolder);
        Assert.Equal(kept, await CreateRealClient(factory, library).ResolveMovieFolderPathAsync("ABC-123"));
    }

    /// <summary>Made by a NAS or a Mac, and often not readable for anyone else: they would keep every deleted movie Got.</summary>
    [Theory]
    [InlineData("@Recycle")]
    [InlineData("@Recently-Snapshot")]
    [InlineData("#snapshot")]
    [InlineData("Network Trash Folder")]
    [InlineData("Temporary Items")]
    public async Task RunAsync_SystemFolderCannotBeRead_StillRevertsADeletedMovie(string name)
    {
        if (!RestrictedFolder.Applies) return;
        using var factory = TestDbContextFactory.WithConnectionPerContext();
        using var library = new TempDirectory();
        AddFolder(library, "GHI-789", "GHI-789.mp4");
        await AddMovieAsync(factory, new Movie { Code = "ABC-123", Status = MovieStatus.Got, LocalRootPath = library.Path, LocalGroupFolder = "" });

        using (new RestrictedFolder(library.AddMovieFolder(name), UnixFileMode.None))
        {
            var (summary, warnings) = await RescanAsync(factory, library);

            Assert.Contains("1 movie(s) reverted to Wanted", summary);
            Assert.Empty(warnings);
        }
    }

    private static async Task<int> AddPlaybackOfADeletedMovieAsync(TestDbContextFactory factory, string code)
    {
        var playback = await factory.AddAsync(new MoviePlayback { MovieCode = code, StartedAt = DateTime.UtcNow, SecondsPlayed = 60 });
        return playback.Id;
    }

    [Fact]
    public async Task RunAsync_NewMovies_GetThePlaysOfDeletedOnes_ReadingThemOncePerChunk()
    {
        var reads = new SelectCommandCounter("MoviePlaybacks");
        using var factory = TestDbContextFactory.WithConnectionPerContext(reads);
        await AddPlaybackOfADeletedMovieAsync(factory, "IMP-005");
        await AddPlaybackOfADeletedMovieAsync(factory, "IMP-00005");
        await AddPlaybackOfADeletedMovieAsync(factory, "imp-105");
        await AddPlaybackOfADeletedMovieAsync(factory, "OTHER-001");
        var client = CreateLocalLibraryClient(folderCodes: [.. Enumerable.Range(0, 130).Select(i => $"IMP-{i:000}")]);   // Two chunks.
        reads.Reset();

        await TestServices.LibraryRescanTask(factory, client, client, client, NullLogger<LibraryRescanTask>.Instance).RunAsync(CancellationToken.None, NoopProgress);

        // Before the first chunk and after each.
        Assert.Equal(3, reads.Count);
        await using var db = await factory.CreateDbContextAsync();
        var plays = await db.MoviePlaybacks.Include(p => p.Movie).OrderBy(p => p.Id).ToListAsync();
        Assert.Equal(["IMP-005", "IMP-005", "IMP-105"], plays.Where(p => p.Movie is not null).Select(p => p.Movie!.Code));
        Assert.Equal(["IMP-005", "IMP-005", "IMP-105", "OTHER-001"], plays.Select(p => p.MovieCode));
    }

    [Fact]
    public async Task RunAsync_AMovieDeletedWhileItsChunkIsImported_HandsItsPlaysOver()
    {
        using var factory = TestDbContextFactory.WithConnectionPerContext();
        var client = CreateLocalLibraryClient(folderCodes: ["ABC-123", "ABC-124"]);
        // The plays were read by the time the first folder is looked into.
        client.ResolveMovieFolderPathAsync("ABC-123", Arg.Any<CancellationToken>()).Returns(async Task<string?> (_) =>
        {
            await AddPlaybackOfADeletedMovieAsync(factory, "ABC-00123");
            return Path.GetTempPath();
        });

        await TestServices.LibraryRescanTask(factory, client, client, client, NullLogger<LibraryRescanTask>.Instance).RunAsync(CancellationToken.None, NoopProgress);

        await using var db = await factory.CreateDbContextAsync();
        Assert.Equal("ABC-123", await db.MoviePlaybacks.Select(p => p.Movie!.Code).SingleAsync());
    }

    [Fact]
    public async Task RunAsync_PlaysAnotherMovieGotWhileTheChunkIsImported_StayWithIt()
    {
        using var factory = TestDbContextFactory.WithConnectionPerContext();
        var playbackId = await AddPlaybackOfADeletedMovieAsync(factory, "ABC-123");
        var otherId = 0;
        var client = CreateLocalLibraryClient(folderCodes: ["ABC-123"]);
        client.ResolveMovieFolderPathAsync("ABC-123", Arg.Any<CancellationToken>()).Returns(async Task<string?> (_) =>
        {
            otherId = await AddMovieAsync(factory, new Movie { Code = "ABC-00123" });
            await using var otherDb = await factory.CreateDbContextAsync();
            await otherDb.MoviePlaybacks.Where(p => p.Id == playbackId).ExecuteUpdateAsync(u => u.SetProperty(p => p.MovieId, otherId));
            return Path.GetTempPath();
        });

        await TestServices.LibraryRescanTask(factory, client, client, client, NullLogger<LibraryRescanTask>.Instance).RunAsync(CancellationToken.None, NoopProgress);

        await using var db = await factory.CreateDbContextAsync();
        Assert.Equal(2, await db.Movies.CountAsync());
        Assert.Equal(otherId, (await db.MoviePlaybacks.SingleAsync()).MovieId);
    }
}
