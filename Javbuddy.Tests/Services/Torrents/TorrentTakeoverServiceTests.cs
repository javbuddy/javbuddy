using Javbuddy.Models;
using Javbuddy.Services.Movies;
using Javbuddy.Services.QBittorrent;
using Javbuddy.Services.Torrents;
using Javbuddy.Tests.Services.Movies;
using Javbuddy.Tests.TestSupport;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using NSubstitute;

namespace Javbuddy.Tests.Services.Torrents;

public class TorrentTakeoverServiceTests
{
    private sealed class Fixture : IDisposable
    {
        public TestDbContextFactory Factory { get; }
        public IQBittorrentClient Client { get; } = Substitute.For<IQBittorrentClient>();
        public TorrentChangeNotifier Notifier { get; } = TestServices.TorrentChangeNotifier();
        public int Notifications { get; private set; }

        public Fixture(params IInterceptor[] interceptors)
        {
            Factory = new(interceptors);
            Notifier.Changed += () => Notifications++;
        }

        public TorrentTakeoverLock TakeoverLock { get; } = new();

        public TorrentTakeoverService Service => ServiceWith(MovieAddServiceTests.CreateService(Factory));

        public TorrentTakeoverService ServiceWith(IMovieAddService adds) => new(Client, Factory, adds, TakeoverLock, Notifier);

        public void Live(params QBittorrentTorrentDto[] torrents) =>
            Client.GetTorrentsByHashAsync(Arg.Any<IReadOnlyCollection<string>>(), Arg.Any<CancellationToken>())
                .Returns(new QBittorrentTorrentsResult(true, [.. torrents]));

        public async Task<int> SeedMovieAsync(string code)
        {
            await using var db = await Factory.CreateDbContextAsync();
            var movie = new Movie { Code = code };
            db.Movies.Add(movie);
            await db.SaveChangesAsync();
            return movie.Id;
        }

        public async Task<int> SeedDownloadAsync(string hash, DateTime? removedAt = null)
        {
            var movieId = await SeedMovieAsync($"TRK-{Guid.NewGuid():N}"[..12]);
            await using var db = await Factory.CreateDbContextAsync();
            var row = new TorrentDownload { MovieId = movieId, MovieCode = "TRK-001", Hash = hash, RemovedFromClientAt = removedAt };
            db.TorrentDownloads.Add(row);
            await db.SaveChangesAsync();
            return row.Id;
        }

        public void Dispose() => Factory.Dispose();
    }

    private static QBittorrentTorrentDto Finished(string hash, string name) => new()
    {
        Hash = hash,
        Name = name,
        Size = 1234,
        Progress = 1,
        State = "stalledUP",
        SavePath = "/downloads",
        ContentPath = $"/downloads/{name}",
        CompletionOn = 1_700_000_000
    };

    [Fact]
    public async Task ListAsync_MarksTrackedTorrents_AndSuggestsACodeFromTheName()
    {
        using var f = new Fixture();
        var trackedId = await f.SeedDownloadAsync("AAA");
        await f.SeedDownloadAsync("BBB", removedAt: DateTime.UtcNow);
        f.Client.GetAllTorrentsAsync(Arg.Any<CancellationToken>()).Returns(new QBittorrentTorrentsResult(true,
        [
            new QBittorrentTorrentDto { Hash = "aaa", Name = "whatever", AddedOn = 2 },
            new QBittorrentTorrentDto { Hash = "bbb", Name = "[site] sivr-505 1080p", AddedOn = 1 }
        ]));

        var list = await f.Service.ListAsync();

        Assert.True(list.Success);
        Assert.Equal(["aaa", "bbb"], list.Torrents.Select(t => t.Torrent.Hash));
        Assert.Equal(trackedId, list.Torrents[0].TrackedDownloadId);
        Assert.Equal("TRK-001", list.Torrents[0].TrackedMovieCode);
        // A removed row no longer tracks its torrent.
        Assert.Null(list.Torrents[1].TrackedDownloadId);
        Assert.Equal("SIVR-505", list.Torrents[1].SuggestedCode);
    }

    [Theory]
    [InlineData("ABCD.FHD.Pack.701-800", null)]
    [InlineData("ABCD-701-800", "ABCD-701")]
    [InlineData("010120-001 1080p", "010120-001")]
    public async Task ListAsync_DoesntTakeAPacksRangeForACode(string name, string? expected)
    {
        using var f = new Fixture();
        f.Client.GetAllTorrentsAsync(Arg.Any<CancellationToken>()).Returns(new QBittorrentTorrentsResult(true, [new QBittorrentTorrentDto { Hash = "aaa", Name = name }]));

        Assert.Equal(expected, (await f.Service.ListAsync()).Torrents.Single().SuggestedCode);
    }

    [Theory]
    [InlineData("[site.com] ABCD-123 1080p", "ABCD-123")]
    [InlineData("kin8-1234 1080p", "KIN8-1234")]
    [InlineData("ABC2-123.mp4", "ABC2-123")]
    [InlineData("carib-010120-001 1080p", "CARIB-010120-001")]
    public async Task ListAsync_SuggestsACodeTheApiTakes(string name, string expected)
    {
        using var f = new Fixture();
        f.Client.GetAllTorrentsAsync(Arg.Any<CancellationToken>()).Returns(new QBittorrentTorrentsResult(true, [new QBittorrentTorrentDto { Hash = "aaa", Name = name }]));

        var suggested = (await f.Service.ListAsync()).Torrents.Single().SuggestedCode;

        Assert.Equal(expected, suggested);
        Assert.True(CodeNormalization.LooksLikeCode(suggested));
    }

    [Fact]
    public async Task SuggestCodeFromFilesAsync_TakesTheFirstFullSizeVideosCode()
    {
        using var f = new Fixture();
        static QBittorrentFileDto File(string name, long size) => new() { Name = $"Pack 701-800/{name}", Size = size };
        f.Client.GetTorrentFilesAsync("aaa", Arg.Any<CancellationToken>()).Returns(new QBittorrentFilesResult(true,
            [File("ABCD-702.mp4", 9000), File("abcd-701.mp4", 8000), File("AAAA-001.mp4", 50), File("ABCD-700.txt", 9000), File("ABCD-699-sample.mp4", 9000)]));
        f.Client.GetTorrentFilesAsync("bbb", Arg.Any<CancellationToken>()).Returns(QBittorrentFilesResult.Failure("down"));

        Assert.Equal("ABCD-701", await f.Service.SuggestCodeFromFilesAsync("aaa"));
        Assert.Null(await f.Service.SuggestCodeFromFilesAsync("bbb"));
    }

    [Fact]
    public async Task ListAsync_ListsEveryCategory()
    {
        using var f = new Fixture();
        f.Client.GetAllTorrentsAsync(Arg.Any<CancellationToken>()).Returns(new QBittorrentTorrentsResult(true, []));

        await f.Service.ListAsync();

        await f.Client.Received(1).GetAllTorrentsAsync(Arg.Any<CancellationToken>());
        await f.Client.DidNotReceiveWithAnyArgs().GetTorrentsAsync(default);
    }

    [Fact]
    public async Task ListAsync_ClientFailure_ReportsIt()
    {
        using var f = new Fixture();
        f.Client.GetAllTorrentsAsync(Arg.Any<CancellationToken>()).Returns(QBittorrentTorrentsResult.Failure("down"));

        var list = await f.Service.ListAsync();

        Assert.False(list.Success);
        Assert.Equal("down", list.ErrorMessage);
    }

    [Fact]
    public async Task TakeOverAsync_ExistingMovie_RecordsTheTorrentWithoutAddingTheMovie()
    {
        using var f = new Fixture();
        var movieId = await f.SeedMovieAsync("SIVR-505");
        f.Live(Finished("abc", "[site] SIVR-505 1080p"));

        var result = await f.Service.TakeOverAsync("abc", " sivr-505 ");

        Assert.True(result.Success);
        await using var db = await f.Factory.CreateDbContextAsync();
        Assert.Equal(1, await db.Movies.CountAsync());
        var row = await db.TorrentDownloads.SingleAsync();
        Assert.Equal(result.Download?.Id, row.Id);
        Assert.Equal((false, false), (result.MovieAdded, result.AlreadyFollowed));
        // As stored, also where the database keeps fewer digits.
        Assert.Equal(row.GrabbedAt, result.Download!.GrabbedAt);
        Assert.Equal(movieId, row.MovieId);
        Assert.Equal("SIVR-505", row.MovieCode);
        Assert.Equal("[site] SIVR-505 1080p", row.ReleaseTitle);
        Assert.Equal("abc", row.Hash);
        Assert.Equal(1234, row.Size);
        Assert.Equal("/downloads", row.SavePath);
        Assert.Equal("/downloads/[site] SIVR-505 1080p", row.ContentPath);
        Assert.Equal(TorrentDownloadStatus.Seeding, row.Status);
        Assert.NotNull(row.CompletedAt);
        Assert.True(row.AddedOutsideJavbuddy);
        Assert.Equal(1, f.Notifications);
    }

    [Theory]
    [InlineData("SIVR-505", "sivr505")]
    [InlineData("Sivr-505", "sivr505")]
    [InlineData("SIVR-505", "SIVR-0505")]
    public async Task TakeOverAsync_AnotherFormOfTheCode_FindsTheTrackedMovie(string trackedCode, string code)
    {
        using var f = new Fixture();
        var movieId = await f.SeedMovieAsync(trackedCode);
        f.Live(Finished("abc", "SIVR505.mp4"));

        var result = await f.Service.TakeOverAsync("abc", code);

        Assert.True(result.Success);
        await using var db = await f.Factory.CreateDbContextAsync();
        Assert.Equal(1, await db.Movies.CountAsync());
        var row = await db.TorrentDownloads.SingleAsync();
        Assert.Equal(movieId, row.MovieId);
        Assert.Equal(trackedCode, row.MovieCode);
    }

    [Fact]
    public async Task TakeOverAsync_FinishedTorrentInATransientState_IsRecordedAsCompleted()
    {
        using var f = new Fixture();
        await f.SeedMovieAsync("ABP-123");
        var torrent = Finished("abc", "ABP-123");
        torrent.State = "checkingResumeData";
        f.Live(torrent);

        await f.Service.TakeOverAsync("abc", "ABP-123");

        await using var db = await f.Factory.CreateDbContextAsync();
        Assert.Equal(TorrentDownloadStatus.Completed, (await db.TorrentDownloads.SingleAsync()).Status);
    }

    [Fact]
    public async Task TakeOverAsync_TorrentBeingMoved_IsRefused()
    {
        using var f = new Fixture();
        var torrent = Finished("abc", "ABP-123");
        torrent.State = "moving";
        f.Live(torrent);

        var result = await f.Service.TakeOverAsync("abc", "ABP-123");

        Assert.False(result.Success);
        Assert.Equal(TorrentTakeoverFailure.NotFinished, result.FailureKind);
        Assert.Contains("still moving", result.ErrorMessage);
        await using var db = await f.Factory.CreateDbContextAsync();
        Assert.Empty(db.TorrentDownloads);
        Assert.Empty(db.Movies);
    }

    /// <summary>A torrent is paired with its download by the movie's code, so the download must have the stored form.</summary>
    [Fact]
    public async Task TakeOverAsync_UntrackedMovie_RecordsTheCodeAsStored()
    {
        using var f = new Fixture();
        f.Live(Finished("abc", "abp00123.mp4"));

        Assert.True((await f.Service.TakeOverAsync("abc", "abp00123")).Success);

        await using var db = await f.Factory.CreateDbContextAsync();
        var row = await db.TorrentDownloads.Include(d => d.Movie).SingleAsync();
        Assert.Equal(("ABP-123", "ABP-123"), (row.MovieCode, row.Movie!.Code));
    }

    [Fact]
    public async Task TakeOverAsync_UntrackedMovie_AddsItFirst()
    {
        using var f = new Fixture();
        f.Live(Finished("abc", "ABP-123"));

        var result = await f.Service.TakeOverAsync("abc", "ABP-123");

        Assert.True(result.Success);
        Assert.Equal((true, false, false), (result.MovieAdded, result.AddedAsGot, result.AlreadyFollowed));
        await using var db = await f.Factory.CreateDbContextAsync();
        var row = await db.TorrentDownloads.Include(d => d.Movie).SingleAsync();
        Assert.Equal("ABP-123", row.Movie!.Code);
    }

    /// <summary>Its library folder is there, so it is taken over like a torrent of a movie that was owned before.</summary>
    [Fact]
    public async Task TakeOverAsync_UntrackedMovieWithFilesInTheLibrary_IsAddedAsGot()
    {
        using var f = new Fixture();
        using var root = new TempDirectory();
        await File.WriteAllTextAsync(Path.Combine(root.AddMovieFolder("ABP-123"), "ABP-123.mp4"), "video");
        f.Live(Finished("abc", "ABP-123"));
        var adds = MovieAddServiceTests.CreateService(f.Factory, localLibraryClient: TestLocalLibrary.Over(f.Factory, root.Path));

        var result = await f.ServiceWith(adds).TakeOverAsync("abc", "ABP-123");

        Assert.Equal((true, true, true, false), (result.Success, result.MovieAdded, result.AddedAsGot, result.AlreadyFollowed));
        await using var db = await f.Factory.CreateDbContextAsync();
        var row = await db.TorrentDownloads.Include(d => d.Movie).SingleAsync();
        Assert.Equal((MovieStatus.Got, result.Download!.Status), (row.Movie!.Status, row.Status));
        Assert.Null(row.SortedAt);
    }

    private sealed class AfterDownloadSaved(Action action) : SaveChangesInterceptor
    {
        private bool saving;

        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            saving = eventData.Context!.ChangeTracker.Entries<TorrentDownload>().Any(e => e.State == EntityState.Added);
            return ValueTask.FromResult(result);
        }

        public override ValueTask<int> SavedChangesAsync(SaveChangesCompletedEventData eventData, int result, CancellationToken cancellationToken = default)
        {
            if (saving) action();
            return ValueTask.FromResult(result);
        }
    }

    /// <summary>The download is there, so the takeover worked, and its time is the one the queue shows.</summary>
    [Fact]
    public async Task TakeOverAsync_TheCallerCancelsOnceItIsSaved_StillAnswersAndNotifies()
    {
        using var caller = new CancellationTokenSource();
        using var f = new Fixture(new AfterDownloadSaved(caller.Cancel));
        await f.SeedMovieAsync("ABP-123");
        f.Live(Finished("abc", "ABP-123"));

        var result = await f.Service.TakeOverAsync("abc", "ABP-123", caller.Token);

        Assert.True(caller.IsCancellationRequested);
        Assert.Equal((true, 1), (result.Success, f.Notifications));
        await using var db = await f.Factory.CreateDbContextAsync();
        var row = await db.TorrentDownloads.AsNoTracking().SingleAsync();
        Assert.Equal((row.Id, row.GrabbedAt, row.CompletedAt), (result.Download!.Id, result.Download.GrabbedAt, result.Download.CompletedAt));
    }

    [Fact]
    public async Task TakeOverAsync_AlreadyTracked_ReturnsItsMoviesOnly()
    {
        using var f = new Fixture();
        var id = await f.SeedDownloadAsync("abc");
        var otherId = await f.SeedDownloadAsync("def");
        await using (var db = await f.Factory.CreateDbContextAsync())
        {
            db.TorrentDownloadMovies.AddRange(
                new TorrentDownloadMovie { TorrentDownloadId = id, MovieCode = "LUMW-202" },
                new TorrentDownloadMovie { TorrentDownloadId = id, MovieCode = "LUMW-203", LeftOut = true },
                new TorrentDownloadMovie { TorrentDownloadId = otherId, MovieCode = "LUMW-204" });
            await db.SaveChangesAsync();
        }
        f.Live(Finished("abc", "pack"));

        var result = await f.Service.TakeOverAsync("abc", "LUMW-202");

        Assert.Equal([("LUMW-202", false), ("LUMW-203", true)], result.Movies.Select(m => (m.MovieCode, m.LeftOut)));
    }

    [Fact]
    public async Task TakeOverAsync_AlreadySorted_ReturnsTheSortedDownload_UntilItsMovieIsDeleted()
    {
        using var f = new Fixture();
        var existingId = await f.SeedDownloadAsync("abc");
        await using (var db = await f.Factory.CreateDbContextAsync())
        {
            await db.TorrentDownloads.ExecuteUpdateAsync(d => d.SetProperty(x => x.SortedAt, new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc)));
        }
        f.Live(Finished("abc", "ABP-123"));

        var sorted = await f.Service.TakeOverAsync("abc", "ABP-123");
        await using (var db = await f.Factory.CreateDbContextAsync())
        {
            // Its downloads go with it, so nothing follows the torrent any more.
            db.Movies.Remove(await db.Movies.SingleAsync());
            await db.SaveChangesAsync();
        }
        var again = await f.Service.TakeOverAsync("abc", "ABP-123");

        Assert.Equal((existingId, true), (sorted.Download?.Id, sorted.AlreadyFollowed));
        Assert.NotNull(sorted.Download!.SortedAt);
        Assert.Equal(("ABP-123", true, false), (again.Download?.MovieCode, again.MovieAdded, again.AlreadyFollowed));
        Assert.Null(again.Download!.SortedAt);
    }

    [Theory]
    [InlineData("ABC", "abc")]
    [InlineData("abc", "ABC")]
    public async Task TakeOverAsync_AlreadyTracked_ReturnsTheExistingDownload(string trackedHash, string hash)
    {
        using var f = new Fixture();
        var existingId = await f.SeedDownloadAsync(trackedHash);
        f.Live(Finished("abc", "ABP-123"));

        var result = await f.Service.TakeOverAsync(hash, "ABP-123");

        Assert.True(result.Success);
        Assert.Equal(existingId, result.Download?.Id);
        Assert.Equal((false, true), (result.MovieAdded, result.AlreadyFollowed));
        await using var db = await f.Factory.CreateDbContextAsync();
        Assert.Equal(1, await db.TorrentDownloads.CountAsync());
        Assert.False(await db.Movies.AnyAsync(m => m.Code == "ABP-123"));
        Assert.Equal(0, f.Notifications);
    }

    /// <summary>Runs an action once, in the first takeover that is about to add its movie: it has found no download yet and
    /// saved none. On SQLite a call started there goes on until it waits or ends before the action gets it back.</summary>
    private sealed class BeforeFirstAdd(TestDbContextFactory factory, Func<Task> action) : IMovieAddService
    {
        private readonly MovieAddService adds = MovieAddServiceTests.CreateService(factory);
        private int calls;

        public async Task<MovieAddOutcome> AddIfNotTrackedAsync(string code, CancellationToken ct = default)
        {
            if (Interlocked.Increment(ref calls) == 1) await action();
            return await adds.AddIfNotTrackedAsync(code, ct);
        }

        public Task<MovieAddOutcome> AddWithFallbackAsync(string code, Func<Movie, CancellationToken, Task> withoutMetadata, CancellationToken ct = default) =>
            throw new NotSupportedException();
    }

    [Fact]
    public async Task TakeOverAsync_SeveralTimesAtOnce_TakesItOverOnce()
    {
        using var f = new Fixture();
        f.Live(Finished("abc", "ABP-123"));
        Task<TorrentTakeoverResult>[] others = [];
        var othersWaited = false;
        IMovieAddService adds = null!;
        adds = new BeforeFirstAdd(f.Factory, () =>
        {
            others =
            [
                f.ServiceWith(adds).TakeOverAsync("abc", "ABP-123"),
                f.ServiceWith(adds).TakeOverAsync("ABC", "abp123"),
                f.ServiceWith(adds).TakeOverAsync("abc", "XYZ-999"),
            ];
            othersWaited = others.All(other => !other.IsCompleted);
            return Task.CompletedTask;
        });

        var first = await f.ServiceWith(adds).TakeOverAsync("abc", "ABP-123");
        var later = await Task.WhenAll(others);

        Assert.True(othersWaited);
        Assert.Equal((true, true, false), (first.Success, first.MovieAdded, first.AlreadyFollowed));
        Assert.Equal(3, later.Length);
        Assert.All(later, result => Assert.Equal(
            (true, first.Download!.Id, false, true), (result.Success, result.Download!.Id, result.MovieAdded, result.AlreadyFollowed)));
        Assert.Equal(1, f.Notifications);
        await using var db = await f.Factory.CreateDbContextAsync();
        Assert.Equal(first.Download!.Id, (await db.TorrentDownloads.SingleAsync()).Id);
        // Nobody gets the movie of the call that came too late.
        Assert.Equal("ABP-123", (await db.Movies.SingleAsync()).Code);
    }

    [Fact]
    public async Task TakeOverAsync_AnotherTorrent_DoesntWait()
    {
        using var f = new Fixture();
        f.Live(Finished("abc", "ABP-123"), Finished("def", "XYZ-999"));
        TorrentTakeoverResult? other = null;
        IMovieAddService adds = null!;
        adds = new BeforeFirstAdd(f.Factory, async () =>
            other = await f.ServiceWith(adds).TakeOverAsync("def", "XYZ-999").WaitAsync(TimeSpan.FromSeconds(30)));

        var first = await f.ServiceWith(adds).TakeOverAsync("abc", "ABP-123");

        Assert.Equal(("ABP-123", false), (first.Download!.MovieCode, first.AlreadyFollowed));
        Assert.Equal(("XYZ-999", false), (other!.Download!.MovieCode, other.AlreadyFollowed));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TakeOverAsync_TheFirstCallFailsOrIsCancelled_TheNextOneTakesItOver(bool cancelled)
    {
        using var f = new Fixture();
        f.Live(Finished("abc", "ABP-123"));
        Exception failure = cancelled ? new OperationCanceledException() : new InvalidOperationException("The add failed.");
        Task<TorrentTakeoverResult>? next = null;
        var nextWaited = false;
        IMovieAddService adds = null!;
        adds = new BeforeFirstAdd(f.Factory, () =>
        {
            next = f.ServiceWith(adds).TakeOverAsync("abc", "XYZ-999");
            nextWaited = !next.IsCompleted;
            throw failure;
        });

        var thrown = await Record.ExceptionAsync(() => f.ServiceWith(adds).TakeOverAsync("abc", "ABP-123"));
        var result = await next!;

        Assert.Same(failure, thrown);
        Assert.True(nextWaited);
        Assert.Equal((true, true, false), (result.Success, result.MovieAdded, result.AlreadyFollowed));
        await using var db = await f.Factory.CreateDbContextAsync();
        Assert.Equal("XYZ-999", (await db.TorrentDownloads.SingleAsync()).MovieCode);
    }

    [Fact]
    public async Task TakeOverAsync_AWaitingCallIsCancelled_LeavesTheOthersAlone()
    {
        using var caller = new CancellationTokenSource();
        using var f = new Fixture();
        f.Live(Finished("abc", "ABP-123"));
        Task<TorrentTakeoverResult>? dropped = null, last = null;
        IMovieAddService adds = null!;
        adds = new BeforeFirstAdd(f.Factory, async () =>
        {
            dropped = f.ServiceWith(adds).TakeOverAsync("abc", "ABP-123", caller.Token);
            last = f.ServiceWith(adds).TakeOverAsync("abc", "ABP-123");
            await caller.CancelAsync();
        });

        var first = await f.ServiceWith(adds).TakeOverAsync("abc", "ABP-123");

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => dropped!);
        Assert.Equal((first.Download!.Id, true), ((await last!).Download!.Id, (await last!).AlreadyFollowed));
        await using var db = await f.Factory.CreateDbContextAsync();
        Assert.Equal(1, await db.TorrentDownloads.CountAsync());
    }

    [Fact]
    public async Task TakeOverAsync_StillDownloading_IsRefused()
    {
        using var f = new Fixture();
        var torrent = Finished("abc", "ABP-123");
        torrent.Progress = 0.4;
        torrent.State = "downloading";
        f.Live(torrent);

        var result = await f.Service.TakeOverAsync("abc", "ABP-123");

        Assert.False(result.Success);
        Assert.Equal(TorrentTakeoverFailure.NotFinished, result.FailureKind);
        await using var db = await f.Factory.CreateDbContextAsync();
        Assert.Empty(await db.Movies.ToListAsync());
    }

    [Fact]
    public async Task TakeOverAsync_TorrentGone_IsRefused()
    {
        using var f = new Fixture();
        f.Live();

        var result = await f.Service.TakeOverAsync("abc", "ABP-123");

        Assert.False(result.Success);
        Assert.Equal("qBittorrent no longer has this torrent.", result.ErrorMessage);
        Assert.Equal(TorrentTakeoverFailure.NotFound, result.FailureKind);
    }

    [Fact]
    public async Task TakeOverAsync_QBittorrentUnreachable_IsAnUnreachableFailure()
    {
        using var f = new Fixture();
        f.Client.GetTorrentsByHashAsync(Arg.Any<IReadOnlyCollection<string>>(), Arg.Any<CancellationToken>())
            .Returns(QBittorrentTorrentsResult.Failure("down"));

        var result = await f.Service.TakeOverAsync("abc", "ABP-123");

        Assert.False(result.Success);
        Assert.Equal("down", result.ErrorMessage);
        Assert.Equal(TorrentTakeoverFailure.Unreachable, result.FailureKind);
    }

    [Fact]
    public async Task TakeOverAsync_NoCode_IsRefusedWithoutCallingQBittorrent()
    {
        using var f = new Fixture();

        var result = await f.Service.TakeOverAsync("abc", "  ");

        Assert.False(result.Success);
        Assert.Equal(TorrentTakeoverFailure.Invalid, result.FailureKind);
        await f.Client.DidNotReceiveWithAnyArgs().GetTorrentsByHashAsync(default!, default);
    }
}
