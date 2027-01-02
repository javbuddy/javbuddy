using Javbuddy.Data;
using Javbuddy.Models;
using Javbuddy.Services.Infrastructure;
using Javbuddy.Services.Javinizer;
using Javbuddy.Services.Jellyfin;
using Javbuddy.Services.MediaInfo;
using Javbuddy.Services.Movies;
using Javbuddy.Services.Nfo;
using Javbuddy.Services.Tasks;
using Javbuddy.Services.Trickplay;
using Javbuddy.Tests.TestSupport;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;

namespace Javbuddy.Tests.Services.Nfo;

/// <summary>What importing a movie's .nfo leaves different from the file, and writing that back without being asked.</summary>
public sealed class NfoAutoResolveTests : IDisposable
{
    private const string Code = "ABC-123";
    private const string Nfo = """
        <?xml version="1.0" encoding="utf-8"?>
        <movie>
          <title>A title</title>
          <genre>Drama</genre>
          <genre>Sale</genre>
          <actor>
            <name>Old Name</name>
            <thumb>https://example.org/a.jpg</thumb>
          </actor>
        </movie>
        """;

    private readonly TestDbContextFactory factory = TestDbContextFactory.WithConnectionPerContext();
    private readonly TempDirectory root = new();
    private readonly INfoAutoResolveQueue queue = Substitute.For<INfoAutoResolveQueue>();
    private readonly TestLocalLibrary library;
    private readonly NfoSyncService sync;
    private readonly string nfoPath;

    public NfoAutoResolveTests()
    {
        var prober = Substitute.For<IMediaInfoProber>();
        // No duration: a runtime is only filled where a test does so itself.
        prober.ProbeAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(new MediaProbeResult { Success = true });
        library = TestLocalLibrary.Over(factory, root.Path, prober);
        sync = new NfoSyncService(factory, library, NullLogger<NfoSyncService>.Instance, new DatabaseMaintenanceGate(), TimeProvider.System, queue);
        nfoPath = Path.Combine(root.AddMovieFolder(Code), $"{Code}.nfo");
        File.WriteAllText(nfoPath, Nfo);

        using var db = factory.CreateDbContext();
        var actor = new Actor { FirstName = "Yua", LastName = "Mikami" };
        actor.Aliases.Add(new ActorAlias { Name = "Old Name" });
        db.Actors.Add(actor);
        db.IgnoredTags.Add(new IgnoredTag { Value = "Sale" });
        db.SaveChanges();
    }

    public void Dispose()
    {
        factory.Dispose();
        root.Dispose();
    }

    private async Task<int> ImportAsync()
    {
        var id = (await factory.AddAsync(new Movie { Code = Code, Status = MovieStatus.Got })).Id;
        Assert.True((await library.RefreshLocalMetadataAsync(id)).Success);
        return id;
    }

    private async Task<Movie> MovieAsync()
    {
        await using var db = await factory.CreateDbContextAsync();
        return await db.Movies.AsNoTracking().SingleAsync();
    }

    private async Task SetAsync(Action<Movie> change)
    {
        await using var db = await factory.CreateDbContextAsync();
        change(await db.Movies.SingleAsync());
        await db.SaveChangesAsync();
    }

    private Task<NfoAutoResolveResult> ResolveAsync(int id, bool onlyImported = false) => sync.ResolveOwnDriftAsync(id, onlyImported);

    [Fact]
    public async Task ACheckAfterAnImport_ReadsWhatItNormalized_AsJavbuddysChange()
    {
        var id = await ImportAsync();

        await sync.CheckMovieNfoConflictAsync(id);

        var movie = await MovieAsync();
        Assert.Equal(NfoDriftKind.JavbuddyChanged, movie.NfoDriftKind);
        Assert.Equal(File.GetLastWriteTimeUtc(nfoPath), movie.NfoImportedLastWriteUtc);
        Assert.Equal(Nfo, await File.ReadAllTextAsync(nfoPath));
        queue.Received(1).Enqueue(Arg.Is<IReadOnlyCollection<int>>(ids => ids.Single() == id));
    }

    /// <summary>The import turns a line break in a genre into a space; the file keeps it. With the tag from before the import
    /// did that, the movie has the name with the line break.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AGenreWithALineBreak_IsNoDriftAfterTheImport_AndIsNotRewritten(bool tagHasTheLineBreak)
    {
        const string nfo = "<movie>\n  <title>A title</title>\n  <genre>Big\n    Hats</genre>\n  <genre>Play</genre>\n  <genre>Play##Radio\n    Silk</genre>\n</movie>";
        await File.WriteAllTextAsync(nfoPath, nfo);
        await factory.AddAsync(new Tag { Name = "Play" });
        if (tagHasTheLineBreak) await factory.AddAsync(new Tag { Name = "Big\n    Hats" });
        var id = await ImportAsync();

        await sync.CheckMovieNfoConflictAsync(id);

        var movie = await MovieAsync();
        Assert.Equal((NfoDriftKind.None, null), (movie.NfoDriftKind, movie.NfoConflictDetails));
        Assert.Equal($"{(tagHasTheLineBreak ? "Big\n    Hats" : "Big Hats")}, Play##Radio Silk", movie.MetaGenres);
        Assert.NotEqual(NfoAutoResolveResult.Written, await ResolveAsync(id));
        Assert.Equal(nfo, await DiskAsync());

        // Another field's change is written without touching the genres.
        await SetAsync(m => m.MetaTitle = "Another title");
        Assert.Equal(NfoAutoResolveResult.Written, await ResolveAsync(id));
        Assert.Equal(nfo.Replace("A title", "Another title", StringComparison.Ordinal), await DiskAsync());
    }

    /// <summary>The limits on what somebody types (MovieTexts) don't hold for a file, and one imported over them doesn't
    /// keep the other fields from being edited.</summary>
    [Fact]
    public async Task ATextLongerThanCanBeTyped_IsImportedWhole_AndIsNoDrift()
    {
        var (title, studio, plot) = (new string('t', 1_500), new string('s', 300), $"One\n{new string('p', 30_000)}");
        await File.WriteAllTextAsync(nfoPath, $"<movie><title>{title}</title><originaltitle>One\nTwo</originaltitle><studio>{studio}</studio><plot>{plot}</plot></movie>");

        var id = await ImportAsync();
        await sync.CheckMovieNfoConflictAsync(id);

        var movie = await MovieAsync();
        Assert.Equal((title, "One\nTwo", studio, plot), (movie.MetaTitle, movie.MetaOriginalTitle, movie.MetaStudio, movie.MetaDescription));
        Assert.Equal(NfoDriftKind.None, movie.NfoDriftKind);
        var form = new MovieMetadataUpdate(movie.Title, movie.MetaTitle, movie.MetaOriginalTitle, null, movie.MetaStudio, null, null, null, movie.MetaDescription);
        var edited = await TestServices.MovieService(factory).UpdateMetadataAsync(id, form with { MetaSeries = "A series" }, loaded: form);
        Assert.True(edited.Success, edited.ErrorMessage);
        Assert.Equal((title, "A series"), ((await MovieAsync()).MetaTitle, (await MovieAsync()).MetaSeries));
    }

    [Fact]
    public async Task AFileEditedBetweenItsImportAndTheCheck_IsAnOutsideEdit_AndLeftAlone()
    {
        var id = await ImportAsync();
        var edited = Nfo.Replace("<genre>Sale</genre>", "<genre>Added by hand</genre>", StringComparison.Ordinal);
        await File.WriteAllTextAsync(nfoPath, edited);

        await sync.CheckMovieNfoConflictAsync(id);

        Assert.Equal((NfoDriftKind.ExternalEdit, null), ((await MovieAsync()).NfoDriftKind, (await MovieAsync()).NfoImportedLastWriteUtc));
        Assert.Equal(NfoAutoResolveResult.NothingToDo, await ResolveAsync(id));
        Assert.Equal(edited, await File.ReadAllTextAsync(nfoPath));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ResolveOwnDriftAsync_AfterAnImport_WritesTheFile_AndKeepsTheReplacedOne(bool checkedBefore)
    {
        var id = await ImportAsync();
        if (checkedBefore) await sync.CheckMovieNfoConflictAsync(id);

        Assert.Equal(NfoAutoResolveResult.Written, await ResolveAsync(id, onlyImported: true));

        var written = await File.ReadAllTextAsync(nfoPath);
        Assert.Contains("<name>Mikami Yua</name>", written, StringComparison.Ordinal);
        Assert.Contains("https://example.org/a.jpg", written, StringComparison.Ordinal);
        Assert.Contains("<genre>Drama</genre>", written, StringComparison.Ordinal);
        Assert.DoesNotContain("Sale", written, StringComparison.Ordinal);
        var movie = await MovieAsync();
        Assert.Equal((NfoDriftKind.None, null, null), (movie.NfoDriftKind, movie.NfoImportedLastWriteUtc, movie.NfoImportedSize));
        await using var db = await factory.CreateDbContextAsync();
        var kept = Assert.Single(db.NfoGenerations);
        Assert.Equal((NfoWriteTrigger.AutoResolve, Nfo), (kept.Trigger, kept.Content));
        Assert.Equal(NfoAutoResolveResult.NothingToDo, await ResolveAsync(id));
    }

    [Fact]
    public async Task OnlyImported_LeavesALaterChangeAlone()
    {
        var id = await ImportAsync();
        await ResolveAsync(id, onlyImported: true);
        await SetAsync(m => m.MetaTitle = "Changed here");

        Assert.Equal(NfoAutoResolveResult.NothingToDo, await ResolveAsync(id, onlyImported: true));
        Assert.Equal(NfoAutoResolveResult.Written, await ResolveAsync(id));
    }

    [Fact]
    public async Task ForgetImportsAsync_SettlesACheckedImport_AndKeepsItsDrift()
    {
        var id = await ImportAsync();
        await sync.ForgetImportsAsync([id]);
        Assert.NotNull((await MovieAsync()).NfoImportedLastWriteUtc);

        await sync.CheckMovieNfoConflictAsync(id);
        await sync.ForgetImportsAsync([id]);

        Assert.Null((await MovieAsync()).NfoImportedLastWriteUtc);
        Assert.Equal(NfoAutoResolveResult.NothingToDo, await ResolveAsync(id, onlyImported: true));
        await sync.CheckMovieNfoConflictAsync(id);
        Assert.Equal(NfoDriftKind.JavbuddyChanged, (await MovieAsync()).NfoDriftKind);
    }

    [Fact]
    public async Task ResolveOwnDriftAsync_AFileEditedSinceTheDriftWasRecorded_IsLeftAlone()
    {
        var id = await ImportAsync();
        await sync.CheckMovieNfoConflictAsync(id);
        var edited = Nfo.Replace("A title", "A better title", StringComparison.Ordinal);
        await File.WriteAllTextAsync(nfoPath, edited);

        Assert.Equal(NfoAutoResolveResult.NothingToDo, await ResolveAsync(id));

        Assert.Equal(edited, await File.ReadAllTextAsync(nfoPath));
        Assert.Equal(NfoDriftKind.ExternalEdit, (await MovieAsync()).NfoDriftKind);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AnEditThatKeptTheFilesTimeAndSize_IsSeenBeforeWriting(bool stillImported)
    {
        var id = await ImportAsync();
        await sync.CheckMovieNfoConflictAsync(id);
        if (!stillImported) await sync.ForgetImportsAsync([id]);
        var writeTime = File.GetLastWriteTimeUtc(nfoPath);
        var edited = Nfo.Replace("A title", "B title", StringComparison.Ordinal);
        await File.WriteAllTextAsync(nfoPath, edited);
        File.SetLastWriteTimeUtc(nfoPath, writeTime);

        Assert.Equal(NfoAutoResolveResult.NothingToDo, await ResolveAsync(id));

        Assert.Equal(edited, await File.ReadAllTextAsync(nfoPath));
        Assert.Equal(NfoDriftKind.ExternalEdit, (await MovieAsync()).NfoDriftKind);
    }

    [Theory]
    [InlineData("<title>Written in the review</title>")]
    [InlineData("<title></title>")]
    public async Task WhatAConflictReviewLeftDifferent_IsNotOverwritten(string reviewedTitle)
    {
        const string original = "<movie><title>A title</title></movie>";
        await File.WriteAllTextAsync(nfoPath, original);
        var id = await ImportAsync();
        await sync.CheckMovieNfoConflictAsync(id);
        await SetAsync(m => m.MetaTitle = "Changed here");
        await sync.CheckMovieNfoConflictAsync(id);
        var reviewed = original.Replace("<title>A title</title>", reviewedTitle, StringComparison.Ordinal);

        Assert.True((await sync.ResolveMovieNfoConflictAsync(id, original, reviewed)).Success);

        Assert.Equal(NfoDriftKind.ExternalEdit, (await MovieAsync()).NfoDriftKind);
        Assert.Equal(NfoAutoResolveResult.NothingToDo, await ResolveAsync(id));
        // Nor after the next change of the same field in Javbuddy.
        await SetAsync(m => m.MetaTitle = "Changed again");
        Assert.Equal(NfoAutoResolveResult.NothingToDo, await ResolveAsync(id));
        Assert.Equal(reviewed, await File.ReadAllTextAsync(nfoPath));
    }

    [Fact]
    public async Task WhenTheReplacedVersionCantBeStored_TheFileIsPutBack()
    {
        var id = await ImportAsync();
        await sync.CheckMovieNfoConflictAsync(id);
        var failing = new NfoSyncService(new FailingHistoryFactory(factory), library, NullLogger<NfoSyncService>.Instance, new DatabaseMaintenanceGate(), TimeProvider.System, queue);

        Assert.Equal(NfoAutoResolveResult.NotWritten, await failing.ResolveOwnDriftAsync(id, onlyImported: false));

        Assert.Equal(Nfo, await File.ReadAllTextAsync(nfoPath));
        await using var db = await factory.CreateDbContextAsync();
        Assert.Empty(db.NfoGenerations);
    }

    [Fact]
    public async Task StoppingRightAfterTheFileWasWritten_StillKeepsTheReplacedVersion()
    {
        var id = await ImportAsync();
        await sync.CheckMovieNfoConflictAsync(id);
        using var stop = new CancellationTokenSource();
        // The time is asked for when the replaced version is stored.
        var clock = Substitute.For<TimeProvider>();
        clock.GetUtcNow().Returns(_ =>
        {
            stop.Cancel();
            return DateTimeOffset.UtcNow;
        });
        var stopping = new NfoSyncService(factory, library, NullLogger<NfoSyncService>.Instance, new DatabaseMaintenanceGate(), clock, queue);

        Assert.Equal(NfoAutoResolveResult.Written, await stopping.ResolveOwnDriftAsync(id, onlyImported: false, stop.Token));

        Assert.True(stop.IsCancellationRequested);
        await using var db = await factory.CreateDbContextAsync();
        Assert.Equal(Nfo, Assert.Single(db.NfoGenerations).Content);
    }

    [Fact]
    public async Task AFileSortedAgain_IsNotAVersionMadeAutomatically()
    {
        var id = await ImportAsync();
        await ResolveAsync(id);
        await File.WriteAllTextAsync(nfoPath, Nfo.Replace("A title", "A newer title", StringComparison.Ordinal));
        Assert.True((await library.RefreshLocalMetadataAsync(id)).Success);
        await ResolveAsync(id);
        await SetAsync(m => m.MetaTitle = "Changed here");
        await ResolveAsync(id);

        await using var db = await factory.CreateDbContextAsync();
        Assert.Equal([false, false, true], db.NfoGenerations.OrderBy(g => g.Id).Select(g => g.MadeAutomatically));
    }

    [Fact]
    public async Task AWantedMovie_GetsNoDrift()
    {
        var id = await ImportAsync();
        await SetAsync(m => m.Status = MovieStatus.Missing);

        await sync.CheckMovieNfoConflictAsync(id);

        Assert.Equal(NfoDriftKind.None, (await MovieAsync()).NfoDriftKind);
        Assert.Equal(NfoAutoResolveResult.NothingToDo, await ResolveAsync(id));
        Assert.Equal(Nfo, await File.ReadAllTextAsync(nfoPath));
    }

    [Fact]
    public async Task AnActorSync_LeavesTheRestOfAnImportToBeWritten()
    {
        var id = await ImportAsync();
        await sync.CheckMovieNfoConflictAsync(id);
        int actorId;
        await using (var db = await factory.CreateDbContextAsync()) actorId = (await db.Actors.SingleAsync()).Id;

        await sync.SyncActorAsync(actorId);

        Assert.Contains("Sale", await File.ReadAllTextAsync(nfoPath), StringComparison.Ordinal);
        Assert.Equal(NfoAutoResolveResult.Written, await ResolveAsync(id, onlyImported: true));
        Assert.DoesNotContain("Sale", await File.ReadAllTextAsync(nfoPath), StringComparison.Ordinal);
    }

    [Fact]
    public async Task ARuntimeFilledFromTheVideo_IsJavbuddysChange_AlsoOverAnOlderBaseline()
    {
        await File.WriteAllTextAsync(nfoPath, "<movie><title>A title</title><runtime>120</runtime></movie>");
        var id = await ImportAsync();
        await sync.CheckMovieNfoConflictAsync(id);
        // Sorted again: the new file has no runtime, so it comes from the new video.
        await File.WriteAllTextAsync(nfoPath, "<movie><title>A title</title></movie>");
        Assert.True((await library.RefreshLocalMetadataAsync(id)).Success);
        await SetAsync(m => m.MetaRuntimeMinutes = 95);

        await sync.CheckMovieNfoConflictAsync(id);

        Assert.Equal(NfoDriftKind.JavbuddyChanged, (await MovieAsync()).NfoDriftKind);
        Assert.Equal(NfoAutoResolveResult.Written, await ResolveAsync(id, onlyImported: true));
        Assert.Contains("<runtime>95</runtime>", await File.ReadAllTextAsync(nfoPath), StringComparison.Ordinal);
    }

    [Fact]
    public async Task AChangeMadeInJavbuddy_IsQueued_ButNotAnOutsideEdit_NorACheckThatRecordsNothing()
    {
        await File.WriteAllTextAsync(nfoPath, "<movie><title>A title</title></movie>");
        var id = await ImportAsync();
        await sync.CheckMovieNfoConflictAsync(id);
        await SetAsync(m => m.MetaTitle = "Changed here");

        await sync.CheckMovieNfoDriftAsync(id, record: false);
        queue.DidNotReceive().Enqueue(Arg.Any<IReadOnlyCollection<int>>());
        await sync.CheckMovieNfoConflictAsync(id);
        queue.Received(1).Enqueue(Arg.Is<IReadOnlyCollection<int>>(ids => ids.Single() == id));
        // As a library rescan does for the whole library.
        await sync.DetectAllMovieConflictsAsync();
        queue.Received(2).Enqueue(Arg.Is<IReadOnlyCollection<int>>(ids => ids.Single() == id));

        queue.ClearReceivedCalls();
        await File.WriteAllTextAsync(nfoPath, "<movie><title>Edited outside</title></movie>");
        await sync.CheckMovieNfoConflictAsync(id);
        queue.DidNotReceive().Enqueue(Arg.Any<IReadOnlyCollection<int>>());
    }

    [Theory]
    [InlineData(null)]
    [InlineData(MovieStatus.Missing)]
    [InlineData(MovieStatus.Got)]
    public async Task ALibraryRescan_LeavesItsImportsToBeWritten_UntilTheyAre(MovieStatus? tracked)
    {
        await File.WriteAllTextAsync(Path.Combine(root.Path, Code, $"{Code}.mp4"), "video");
        // New, Wanted, or a movie added from a folder that had no .nfo yet.
        if (tracked is { } status) await factory.AddAsync(new Movie { Code = Code, Status = status });
        var task = TestServices.LibraryRescanTask(factory, library, library, library, NullLogger<LibraryRescanTask>.Instance, sync);

        // The second run is the one after a stop before the first one's was written.
        for (var run = 0; run < 2; run++)
        {
            queue.ClearReceivedCalls();
            await task.RunAsync(CancellationToken.None, new Progress<TaskProgress>());

            var movie = await MovieAsync();
            Assert.Equal(NfoDriftKind.JavbuddyChanged, movie.NfoDriftKind);
            Assert.NotNull(movie.NfoImportedLastWriteUtc);
            queue.Received(1).Enqueue(Arg.Is<IReadOnlyCollection<int>>(ids => ids.Single() == movie.Id));
        }

        Assert.Equal(NfoAutoResolveResult.Written, await ResolveAsync((await MovieAsync()).Id, onlyImported: true));
        queue.ClearReceivedCalls();
        await task.RunAsync(CancellationToken.None, new Progress<TaskProgress>());
        queue.DidNotReceive().Enqueue(Arg.Is<IReadOnlyCollection<int>>(ids => ids.Count > 0));
    }

    [Fact]
    public async Task AMoviesOwnRescan_LeavesItsImportToBeWritten()
    {
        var id = (await factory.AddAsync(new Movie { Code = Code, Status = MovieStatus.Got })).Id;
        var rescan = new MovieRescanService(factory, library, library, library, library, Substitute.For<IJavinizerClient>(), Substitute.For<IJellyfinClient>(), sync,
            Substitute.For<ITrickplayTrigger>(), TestServices.MovieChangeNotifier(), NullLogger<MovieRescanService>.Instance, TestServices.TaskActivityTracker(), TimeProvider.System);

        Assert.True((await rescan.RescanAsync(id)).Success);

        Assert.Equal(NfoDriftKind.JavbuddyChanged, (await MovieAsync()).NfoDriftKind);
        queue.Received().Enqueue(Arg.Is<IReadOnlyCollection<int>>(ids => ids.Single() == id));
        Assert.Equal(NfoAutoResolveResult.Written, await ResolveAsync(id, onlyImported: true));
    }

    private async Task Tag(int id, string name)
    {
        await using var db = await factory.CreateDbContextAsync();
        var tag = await db.Tags.FirstOrDefaultAsync(t => t.Name == name) ?? new Tag { Name = name };
        db.MovieTags.Add(new MovieTag { MovieId = id, Tag = tag });
        await db.SaveChangesAsync();
    }
    private Task<string> DiskAsync() => File.ReadAllTextAsync(nfoPath);

    [Fact]
    public async Task GenresAddedOutside_WhereJavbuddyHasNone_SurviveALaterTag()
    {
        await File.WriteAllTextAsync(nfoPath, "<movie><title>A title</title></movie>");
        var id = await ImportAsync();
        await sync.CheckMovieNfoConflictAsync(id);
        await File.WriteAllTextAsync(nfoPath, "<movie><title>A title</title><genre>Hand one</genre><genre>Hand two</genre></movie>");
        await sync.CheckMovieNfoConflictAsync(id);
        await Tag(id, "Mine");
        await ResolveAsync(id);
        Assert.Contains("Hand one", await DiskAsync(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task APlotAddedOutside_WhereJavbuddyHasNone_SurvivesALaterOne()
    {
        await File.WriteAllTextAsync(nfoPath, "<movie><title>A title</title></movie>");
        var id = await ImportAsync();
        await sync.CheckMovieNfoConflictAsync(id);
        await File.WriteAllTextAsync(nfoPath, "<movie><title>A title</title><plot>Hand written</plot></movie>");
        await sync.CheckMovieNfoConflictAsync(id);
        await SetAsync(m => m.MetaDescription = "Scraped");
        await ResolveAsync(id);
        Assert.Contains("Hand written", await DiskAsync(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task ActorsRemovedOutside_StayRemoved_WhenSomethingElseChanges()
    {
        var id = await ImportAsync();
        await ResolveAsync(id);
        await File.WriteAllTextAsync(nfoPath, "<movie><title>A title</title><genre>Drama</genre></movie>");
        await sync.CheckMovieNfoConflictAsync(id);
        await SetAsync(m => m.MetaTitle = "Changed here");
        await ResolveAsync(id);
        Assert.DoesNotContain("<actor>", await DiskAsync(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task AnElementRemovedBetweenItsImportAndTheCheck_StaysRemoved()
    {
        await File.WriteAllTextAsync(nfoPath, "<movie><title>A title</title><plot>Spoiler</plot></movie>");
        var id = await ImportAsync();
        await File.WriteAllTextAsync(nfoPath, "<movie><title>A title</title></movie>");
        await sync.CheckMovieNfoConflictAsync(id);
        await ResolveAsync(id);
        Assert.DoesNotContain("Spoiler", await DiskAsync(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task AVersionMadeOutside_AndImported_StaysInTheHistory()
    {
        var id = await ImportAsync();
        await ResolveAsync(id);
        const string hand = "<movie><title>Hand made</title><genre>Drama</genre><actor><name>Mikami Yua</name></actor></movie>";
        await File.WriteAllTextAsync(nfoPath, hand);
        await sync.CheckMovieNfoConflictAsync(id);
        Assert.True((await sync.ImportMovieNfoAsync(id, hand)).Success);
        for (var i = 0; i < 7; i++)
        {
            await SetAsync(m => m.MetaTitle = $"Change {i}");
            Assert.Equal(NfoAutoResolveResult.Written, await ResolveAsync(id));
        }
        await using var db = await factory.CreateDbContextAsync();
        Assert.Contains(hand, db.NfoGenerations.Select(g => g.Content).ToList());
    }

    [Fact]
    public async Task ActorsRemovedInAConflictReview_StayRemoved()
    {
        var id = await ImportAsync();
        await sync.CheckMovieNfoConflictAsync(id);
        Assert.True((await sync.ResolveMovieNfoConflictAsync(id, Nfo, "<movie><title>A title</title><genre>Drama</genre></movie>")).Success);
        await SetAsync(m => m.MetaTitle = "Changed here");
        await ResolveAsync(id);
        Assert.DoesNotContain("<actor>", await DiskAsync(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task ASetWithOnlyAnOverview_GetsNoName()
    {
        await File.WriteAllTextAsync(nfoPath, "<movie><title>A title</title><set><overview>About the series</overview></set></movie>");
        var id = await ImportAsync();
        await ResolveAsync(id, onlyImported: true);
        Assert.DoesNotContain("<name>About", await DiskAsync(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AnOutsideValueJavbuddyHasNoneFor_HoldsBackOtherWrites_UntilTheUserPushes(bool push)
    {
        await File.WriteAllTextAsync(nfoPath, "<movie><title>A title</title></movie>");
        var id = await ImportAsync();
        await sync.CheckMovieNfoConflictAsync(id);
        await File.WriteAllTextAsync(nfoPath, "<movie><title>A title</title><plot>Hand written</plot></movie>");
        await SetAsync(m => m.MetaTitle = "Changed here");
        Assert.Equal(NfoAutoResolveResult.NothingToDo, await ResolveAsync(id));
        Assert.Equal(NfoDriftKind.JavbuddyChanged, (await MovieAsync()).NfoDriftKind);

        if (push) Assert.Equal(1, (await sync.PushNfoDriftAsync([id], includeExternal: false)).Written);
        await SetAsync(m => m.MetaTitle = "Changed again");

        Assert.Equal(push ? NfoAutoResolveResult.Written : NfoAutoResolveResult.NothingToDo, await ResolveAsync(id));
        // The user's plot still isn't replaced unasked.
        await SetAsync(m => m.MetaDescription = "Scraped");
        Assert.Equal(NfoAutoResolveResult.NothingToDo, await ResolveAsync(id));
        Assert.Contains("Hand written", await DiskAsync(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task AValueClearedInJavbuddy_CanBeSetAgain()
    {
        var id = await ImportAsync();
        await ResolveAsync(id);
        await SetAsync(m => m.MetaTitle = null);
        await sync.CheckMovieNfoConflictAsync(id);
        await SetAsync(m => m.MetaTitle = "A new title");

        Assert.Equal(NfoAutoResolveResult.Written, await ResolveAsync(id));
    }

    [Fact]
    public async Task OnlyImported_WritesWhatTheImportNormalized_NotAnEditMadeMeanwhile()
    {
        var id = await ImportAsync();
        await sync.CheckMovieNfoConflictAsync(id);
        await SetAsync(m => m.MetaTitle = "Edited in Javbuddy");

        Assert.Equal(NfoAutoResolveResult.Written, await ResolveAsync(id, onlyImported: true));

        Assert.Contains("<title>A title</title>", await DiskAsync(), StringComparison.Ordinal);
        Assert.DoesNotContain("Sale", await DiskAsync(), StringComparison.Ordinal);
        Assert.Equal(NfoDriftKind.JavbuddyChanged, (await MovieAsync()).NfoDriftKind);
    }

    [Fact]
    public async Task ARatingLeftDifferentByAReview_DoesNotHoldBackLaterWrites()
    {
        const string original = "<movie><title>A title</title><rating>7</rating></movie>";
        await File.WriteAllTextAsync(nfoPath, original);
        var id = await ImportAsync();
        await sync.CheckMovieNfoConflictAsync(id);
        await SetAsync(m => (m.MetaTitle, m.MetaRatingScore) = ("Changed here", 8));

        Assert.True((await sync.ResolveMovieNfoConflictAsync(id, original, (await sync.GenerateProposedNfoAsync(id))!)).Success);

        Assert.Equal(NfoDriftKind.JavbuddyChanged, (await MovieAsync()).NfoDriftKind);
        await SetAsync(m => m.MetaTitle = "Changed again");
        Assert.Equal(NfoAutoResolveResult.Written, await ResolveAsync(id));
        // Only the rating is left, which is never written.
        Assert.Equal(NfoAutoResolveResult.NothingToDo, await ResolveAsync(id));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ActorsWhoseNamesDifferByANumber_KeepTheirOwnEntries(bool actorSync)
    {
        int rin;
        await using (var db = await factory.CreateDbContextAsync())
        {
            var actor = new Actor { FirstName = "Rin" };
            actor.Aliases.Add(new ActorAlias { Name = "Rin Old" });
            db.Actors.Add(actor);
            db.Actors.Add(new Actor { FirstName = "Rin2" });
            await db.SaveChangesAsync();
            rin = actor.Id;
        }
        await File.WriteAllTextAsync(nfoPath, """
            <movie><title>A title</title>
            <actor><name>Rin Old</name><altname>x</altname></actor>
            <actor><name>Rin2</name><altname>y</altname><thumb>https://example.org/2.jpg</thumb></actor>
            </movie>
            """);
        var id = await ImportAsync();

        if (actorSync) Assert.Equal(1, (await sync.SyncActorAsync(rin)).UpdatedCount);
        else Assert.Equal(NfoAutoResolveResult.Written, await ResolveAsync(id));

        var written = await DiskAsync();
        Assert.Contains("<actor><name>Rin</name><altname>x</altname></actor>", written, StringComparison.Ordinal);
        Assert.Contains("<actor><name>Rin2</name><altname>y</altname><thumb>https://example.org/2.jpg</thumb></actor>", written, StringComparison.Ordinal);
        await sync.CheckMovieNfoConflictAsync(id);
        var movie = await MovieAsync();
        Assert.Equal((NfoDriftKind.None, "Rin, Rin2"), (movie.NfoDriftKind, movie.MetaActresses));
    }

    /// <summary>Contexts that can't store an .nfo version, as with a full disk.</summary>
    private sealed class FailingHistoryFactory(IDbContextFactory<AppDbContext> inner) : IDbContextFactory<AppDbContext>
    {
        public AppDbContext CreateDbContext()
        {
            var db = inner.CreateDbContext();
            db.SavingChanges += (_, _) =>
            {
                if (db.ChangeTracker.Entries<NfoGeneration>().Any()) throw new InvalidOperationException("disk full");
            };
            return db;
        }
    }
}
