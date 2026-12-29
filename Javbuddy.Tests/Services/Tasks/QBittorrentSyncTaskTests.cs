using Javbuddy.Models;
using Javbuddy.Services.QBittorrent;
using Javbuddy.Services.Tasks;
using Javbuddy.Services.Torrents;
using Javbuddy.Tests.TestSupport;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using NSubstitute;

namespace Javbuddy.Tests.Services.Tasks;

public class QBittorrentSyncTaskTests
{
    private sealed class Fixture : IDisposable
    {
        public TestDbContextFactory Factory { get; } = new();
        public TorrentChangeNotifier Notifier { get; } = TestServices.TorrentChangeNotifier();
        public IQBittorrentClient Client { get; } = Substitute.For<IQBittorrentClient>();
        public int Notifications { get; private set; }

        /// <summary>Kept between runs, as in the app.</summary>
        public TorrentSyncMemory Memory { get; } = new();

        /// <summary>What qBittorrent answers when asked by hash, whatever the category.</summary>
        public void SetByHash(params QBittorrentTorrentDto[] torrents) =>
            Client.GetTorrentsByHashAsync(Arg.Any<IReadOnlyCollection<string>>(), Arg.Any<CancellationToken>()).Returns(new QBittorrentTorrentsResult(true, [.. torrents]));

        public Fixture()
        {
            Notifier.Changed += () => Notifications++;
            // A hash missing from the category list is looked up directly; by default qBittorrent doesn't know it either.
            Client.GetTorrentsByHashAsync(Arg.Any<IReadOnlyCollection<string>>(), Arg.Any<CancellationToken>())
                .Returns(new QBittorrentTorrentsResult(true, []));
        }

        public async Task SeedAsync(Action<TorrentDownload> configure)
        {
            await using var db = await Factory.CreateDbContextAsync();
            var movie = new Movie { Code = "ABC-123" };
            db.Movies.Add(movie);
            var row = new TorrentDownload { Movie = movie, MovieCode = "ABC-123" };
            configure(row);
            db.TorrentDownloads.Add(row);
            await db.SaveChangesAsync();
        }

        /// <summary>A second grab of the seeded movie.</summary>
        public async Task AddRowAsync(Action<TorrentDownload> configure)
        {
            await using var db = await Factory.CreateDbContextAsync();
            var row = new TorrentDownload { MovieId = (await db.Movies.SingleAsync()).Id, MovieCode = "ABC-123" };
            configure(row);
            db.TorrentDownloads.Add(row);
            await db.SaveChangesAsync();
        }

        public async Task<List<TorrentDownload>> RunAllAsync(params QBittorrentTorrentDto[] live)
        {
            Client.GetTorrentsAsync(Arg.Any<CancellationToken>()).Returns(new QBittorrentTorrentsResult(true, [.. live]));
            var task = TestServices.QBittorrentSyncTask(Client, Factory, Notifier, memory: Memory);
            await task.RunAsync(CancellationToken.None, new Progress<TaskProgress>());
            await using var db = await Factory.CreateDbContextAsync();
            return await db.TorrentDownloads.OrderBy(d => d.Id).ToListAsync();
        }

        public async Task<TorrentDownload> RunAsync(params QBittorrentTorrentDto[] live)
        {
            Client.GetTorrentsAsync(Arg.Any<CancellationToken>()).Returns(new QBittorrentTorrentsResult(true, [.. live]));
            var task = TestServices.QBittorrentSyncTask(Client, Factory, Notifier, memory: Memory);
            await task.RunAsync(CancellationToken.None, new Progress<TaskProgress>());
            await using var db = await Factory.CreateDbContextAsync();
            return await db.TorrentDownloads.SingleAsync();
        }

        public QBittorrentReachability Reachability { get; } = new();
        public ListLogger<QBittorrentSyncTask> Logger { get; } = new();

        /// <summary>One run answered with <paramref name="result"/>, by a new task as in the app; its failure is returned.</summary>
        public Task<Exception?> RunWithAsync(QBittorrentTorrentsResult result)
        {
            Client.GetTorrentsAsync(Arg.Any<CancellationToken>()).Returns(result);
            var task = TestServices.QBittorrentSyncTask(Client, Factory, Notifier, reachability: Reachability, logger: Logger);
            return Record.ExceptionAsync(() => task.RunAsync(CancellationToken.None, new Progress<TaskProgress>()))!;
        }

        public void Dispose() => Factory.Dispose();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RunAsync_MarksOrganizedTorrentsSorted_WithoutDependingOnIt(bool fails)
    {
        using var f = new Fixture();
        var sortService = Substitute.For<ITorrentSortService>();
        if (fails) sortService.MarkOrganizedTorrentsSortedAsync(Arg.Any<CancellationToken>()).Returns(Task.FromException(new IOException("unreadable")));
        f.Client.GetTorrentsAsync(Arg.Any<CancellationToken>()).Returns(QBittorrentTorrentsResult.Failure("down"));

        var failure = await Assert.ThrowsAsync<ScheduledTaskFailureLoggedException>(() =>
            TestServices.QBittorrentSyncTask(f.Client, f.Factory, f.Notifier, torrentSortService: sortService)
                .RunAsync(CancellationToken.None, new Progress<TaskProgress>()));

        Assert.Equal("down", failure.Message);
        await sortService.Received(1).MarkOrganizedTorrentsSortedAsync(Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task RunAsync_SlowJavinizer_DoesNotDelayTheSync()
    {
        using var f = new Fixture();
        var javinizerAnswers = new TaskCompletionSource();
        var synced = new TaskCompletionSource();
        var sortService = Substitute.For<ITorrentSortService>();
        sortService.MarkOrganizedTorrentsSortedAsync(Arg.Any<CancellationToken>()).Returns(javinizerAnswers.Task);
        f.Client.GetTorrentsAsync(Arg.Any<CancellationToken>()).Returns(_ =>
        {
            synced.SetResult();
            return QBittorrentTorrentsResult.Failure("down");
        });

        var run = TestServices.QBittorrentSyncTask(f.Client, f.Factory, f.Notifier, torrentSortService: sortService)
            .RunAsync(CancellationToken.None, new Progress<TaskProgress>());

        await synced.Task.WaitAsync(TimeSpan.FromSeconds(30));
        javinizerAnswers.SetResult();
        await Assert.ThrowsAsync<ScheduledTaskFailureLoggedException>(() => run);
    }

    [Fact]
    public async Task RunAsync_ClientFailure_SkipsReconciliation()
    {
        using var f = new Fixture();
        await f.SeedAsync(r => { r.Hash = "h1"; r.Status = TorrentDownloadStatus.Downloading; });

        Assert.IsType<ScheduledTaskFailureLoggedException>(await f.RunWithAsync(QBittorrentTorrentsResult.Failure("down")));
        await using var db = await f.Factory.CreateDbContextAsync();
        Assert.Null((await db.TorrentDownloads.SingleAsync()).RemovedFromClientAt);
        Assert.Equal(0, f.Notifications);
    }

    [Fact]
    public async Task RunAsync_Unreachable_FailsEveryRunButLogsOnlyTheChanges()
    {
        using var f = new Fixture();
        var works = new QBittorrentTorrentsResult(true, []);
        var down = QBittorrentTorrentsResult.Failure("Request to qBittorrent timed out.");

        Assert.Null(await f.RunWithAsync(works));
        Assert.Empty(f.Logger.Entries);

        for (var run = 0; run < 3; run++) Assert.NotNull(await f.RunWithAsync(down));
        var warning = Assert.Single(f.Logger.Entries);
        Assert.Equal(LogLevel.Warning, warning.Level);
        Assert.Contains("(Request to qBittorrent timed out)", warning.Message);

        for (var run = 0; run < 2; run++) Assert.Null(await f.RunWithAsync(works));
        Assert.Equal([LogLevel.Warning, LogLevel.Information], f.Logger.Entries.Select(e => e.Level));

        Assert.NotNull(await f.RunWithAsync(down));
        Assert.Equal(3, f.Logger.Entries.Count);
    }

    [Fact]
    public async Task RunAsync_NotConfigured_IsNoFailure()
    {
        using var f = new Fixture();

        Assert.Null(await f.RunWithAsync(QBittorrentTorrentsResult.WithoutSettings()));

        Assert.Empty(f.Logger.Entries);
    }

    [Fact]
    public async Task RunAsync_StatusChanged_NotifiesAndSaves()
    {
        using var f = new Fixture();
        await f.SeedAsync(r => { r.Hash = "h1"; r.Status = TorrentDownloadStatus.Downloading; });

        var row = await f.RunAsync(new QBittorrentTorrentDto { Hash = "h1", State = "uploading", Progress = 1 });

        Assert.Equal(TorrentDownloadStatus.Seeding, row.Status);
        Assert.Equal(1, f.Notifications);
    }

    [Fact]
    public async Task RunAsync_HashCorrelated_Notifies()
    {
        using var f = new Fixture();
        await f.SeedAsync(r => r.Status = TorrentDownloadStatus.Queued);

        var row = await f.RunAsync(new QBittorrentTorrentDto { Hash = "h1", State = "downloading", Tags = "ABC-123" });

        Assert.Equal("h1", row.Hash);
        Assert.Equal(1, f.Notifications);
    }

    private static QBittorrentTorrentDto Tagged(string hash, long addedOn) =>
        new() { Hash = hash, State = "downloading", Tags = "ABC-123", AddedOn = addedOn };

    [Fact]
    public async Task RunAsync_SecondGrabOfAMovie_DoesNotTakeTheFirstOnesTorrent()
    {
        using var f = new Fixture();
        await f.SeedAsync(r => { r.Hash = "OLD"; r.Status = TorrentDownloadStatus.Downloading; });
        await f.AddRowAsync(_ => { });

        var rows = await f.RunAllAsync(Tagged("old", 1), Tagged("new", 2));

        Assert.Equal(["OLD", "new"], rows.Select(r => r.Hash));
    }

    [Fact]
    public async Task RunAsync_OnlyAnotherRowsTorrentTagged_LeavesTheNewRowWaiting()
    {
        using var f = new Fixture();
        await f.SeedAsync(r => { r.Hash = "old"; r.Status = TorrentDownloadStatus.Downloading; });
        await f.AddRowAsync(_ => { });

        var rows = await f.RunAllAsync(Tagged("old", 1));

        Assert.Null(rows[1].Hash);
        Assert.Null(rows[1].RemovedFromClientAt);
    }

    [Fact]
    public async Task RunAsync_TwoWaitingRows_PairNewestGrabWithNewestTorrent()
    {
        using var f = new Fixture();
        await f.SeedAsync(r => r.GrabbedAt = DateTime.UtcNow.AddMinutes(-2));
        await f.AddRowAsync(_ => { });

        var rows = await f.RunAllAsync(Tagged("first", 1), Tagged("second", 2));

        Assert.Equal(["first", "second"], rows.Select(r => r.Hash));
    }

    [Fact]
    public async Task RunAsync_GrabbedWhileTheListWasFetched_DoesNotTakeTheEarlierGrabsTorrent()
    {
        using var f = new Fixture();
        await f.SeedAsync(r => r.GrabbedAt = DateTime.UtcNow.AddSeconds(-30));
        f.Client.GetTorrentsAsync(Arg.Any<CancellationToken>()).Returns(async _ =>
        {
            // The second grab lands after qBittorrent built its answer, before the rows are read.
            await f.AddRowAsync(r => r.GrabbedAt = DateTime.UtcNow.AddSeconds(1));
            return new QBittorrentTorrentsResult(true, [Tagged("first", 1)]);
        });

        await TestServices.QBittorrentSyncTask(f.Client, f.Factory, f.Notifier).RunAsync(CancellationToken.None, new Progress<TaskProgress>());

        await using var db = await f.Factory.CreateDbContextAsync();
        var rows = await db.TorrentDownloads.OrderBy(d => d.Id).ToListAsync();
        Assert.Equal(["first", null], rows.Select(r => r.Hash));
        Assert.Null(rows[1].RemovedFromClientAt);
    }

    [Fact]
    public async Task RunAsync_NeverCorrelated_IsGivenUpOnAfterTheTimeout()
    {
        using var f = new Fixture();
        await f.SeedAsync(r => r.GrabbedAt = DateTime.UtcNow - QBittorrentSyncTask.CorrelationTimeout - TimeSpan.FromMinutes(1));

        var row = await f.RunAsync();

        Assert.NotNull(row.RemovedFromClientAt);
        Assert.Equal(TorrentDownloadStatus.Error, row.Status);
        Assert.Contains("ABC-123", row.ErrorMessage);
        Assert.Equal(1, f.Notifications);
    }

    [Fact]
    public async Task RunAsync_OldUncorrelatedRowWhoseTorrentIsThere_IsCorrelatedNotGivenUpOn()
    {
        using var f = new Fixture();
        await f.SeedAsync(r => r.GrabbedAt = DateTime.UtcNow.AddDays(-1));

        var row = await f.RunAsync(Tagged("h1", 1));

        Assert.Equal("h1", row.Hash);
        Assert.Null(row.RemovedFromClientAt);
    }

    [Fact]
    public async Task RunAsync_RemovedFromClient_Notifies()
    {
        using var f = new Fixture();
        await f.SeedAsync(r => { r.Hash = "h1"; r.Status = TorrentDownloadStatus.Downloading; });

        var row = await f.RunAsync();

        Assert.NotNull(row.RemovedFromClientAt);
        Assert.Equal(1, f.Notifications);
    }

    [Fact]
    public async Task RunAsync_OnlyProgressChanged_DoesNotNotify()
    {
        using var f = new Fixture();
        await f.SeedAsync(r => { r.Hash = "h1"; r.Status = TorrentDownloadStatus.Downloading; r.Progress = 0.1; });

        var row = await f.RunAsync(new QBittorrentTorrentDto { Hash = "h1", State = "downloading", Progress = 0.5, DlSpeed = 1000, Eta = 60 });

        Assert.Equal(0.5, row.Progress);
        Assert.Equal(0, f.Notifications);
    }

    [Fact]
    public async Task RunAsync_NothingMatches_DoesNotNotify()
    {
        using var f = new Fixture();
        await f.SeedAsync(r => r.Status = TorrentDownloadStatus.Queued);

        var row = await f.RunAsync();

        Assert.Null(row.RemovedFromClientAt);
        Assert.Equal(0, f.Notifications);
    }

    [Fact]
    public async Task RunAsync_TakenOverTorrentGone_LooksTheHashUpOutsideTheCategoryFirst()
    {
        using var f = new Fixture();
        await f.SeedAsync(r => { r.Hash = "h1"; r.Status = TorrentDownloadStatus.Downloading; r.AddedOutsideJavbuddy = true; });

        await f.RunAsync();

        await f.Client.Received(1).GetTorrentsByHashAsync(
            Arg.Is<IReadOnlyCollection<string>>(h => h.SequenceEqual(new[] { "h1" })), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task RunAsync_TrackedTorrentOutsideTheCategory_IsUpdatedNotRemoved()
    {
        using var f = new Fixture();
        await f.SeedAsync(r => { r.Hash = "h1"; r.Status = TorrentDownloadStatus.Downloading; r.AddedOutsideJavbuddy = true; });
        f.Client.GetTorrentsByHashAsync(Arg.Any<IReadOnlyCollection<string>>(), Arg.Any<CancellationToken>())
            .Returns(new QBittorrentTorrentsResult(true, [new QBittorrentTorrentDto { Hash = "H1", State = "stalledUP", Progress = 1, ContentPath = "/dl/x" }]));

        var row = await f.RunAsync();

        Assert.Null(row.RemovedFromClientAt);
        Assert.Equal(TorrentDownloadStatus.Seeding, row.Status);
        Assert.Equal("/dl/x", row.ContentPath);
    }

    [Fact]
    public async Task RunAsync_HashLookupFails_SkipsReconciliation()
    {
        using var f = new Fixture();
        await f.SeedAsync(r => { r.Hash = "h1"; r.Status = TorrentDownloadStatus.Downloading; r.AddedOutsideJavbuddy = true; });
        f.Client.GetTorrentsByHashAsync(Arg.Any<IReadOnlyCollection<string>>(), Arg.Any<CancellationToken>())
            .Returns(QBittorrentTorrentsResult.Failure("down"));

        Assert.IsType<ScheduledTaskFailureLoggedException>(await f.RunWithAsync(new QBittorrentTorrentsResult(true, [])));

        await using var db = await f.Factory.CreateDbContextAsync();
        var row = await db.TorrentDownloads.SingleAsync();
        Assert.Null(row.RemovedFromClientAt);
        Assert.Equal(0, f.Notifications);
    }

    [Fact]
    public async Task RunAsync_EveryTrackedHashInTheList_SkipsTheHashLookup()
    {
        using var f = new Fixture();
        await f.SeedAsync(r => { r.Hash = "h1"; r.Status = TorrentDownloadStatus.Downloading; });

        await f.RunAsync(new QBittorrentTorrentDto { Hash = "h1", State = "downloading" });

        await f.Client.DidNotReceiveWithAnyArgs().GetTorrentsByHashAsync(default!, default);
    }

    private static QBittorrentTorrentDto InCategory(string category, string hash = "h1") =>
        new() { Hash = hash, State = "stalledUP", Progress = 1, Category = category };

    [Fact]
    public async Task RunAsync_CategorySettingChanged_KeepsFollowingTheTorrentWhereItIs()
    {
        using var f = new Fixture();
        await f.SeedAsync(r => { r.Hash = "h1"; r.Status = TorrentDownloadStatus.Downloading; });
        await f.RunAsync(InCategory("old"));

        // The new category's list doesn't have it, now or later.
        f.SetByHash(InCategory("old", "H1"));
        Assert.Null((await f.RunAsync()).RemovedFromClientAt);
        Assert.Null((await f.RunAsync()).RemovedFromClientAt);

        // Moved by the user after that.
        f.SetByHash(InCategory("elsewhere"));
        Assert.NotNull((await f.RunAsync()).RemovedFromClientAt);
    }

    [Fact]
    public async Task RunAsync_CategorySettingChangedWithARestart_KeepsFollowingTheTorrent()
    {
        using var f = new Fixture();
        await f.SeedAsync(r => { r.Hash = "h1"; r.Status = TorrentDownloadStatus.Downloading; });
        f.SetByHash(InCategory("old"));

        var row = await f.RunAsync();

        Assert.Null(row.RemovedFromClientAt);
        Assert.Equal(TorrentDownloadStatus.Seeding, row.Status);
    }

    [Theory]
    [InlineData("elsewhere")]
    [InlineData("")]
    [InlineData(null)]
    public async Task RunAsync_GrabbedTorrentMovedOutOfTheCategory_IsRemoved(string? category)
    {
        using var f = new Fixture();
        await f.SeedAsync(r => { r.Hash = "h1"; r.Status = TorrentDownloadStatus.Downloading; });
        await f.RunAsync(InCategory("jav"));

        f.SetByHash(new QBittorrentTorrentDto { Hash = "h1", State = "stalledUP", Progress = 1, Category = category });

        Assert.NotNull((await f.RunAsync()).RemovedFromClientAt);
    }

    [Fact]
    public async Task RunAsync_ManyTorrentsMissingFromTheCategory_AsksForAllInsteadOfALongAddress()
    {
        using var f = new Fixture();
        await f.SeedAsync(r => r.Hash = "h0");
        for (var i = 1; i <= 100; i++)
        {
            var hash = $"h{i}";
            await f.AddRowAsync(r => r.Hash = hash);
        }
        f.Client.GetAllTorrentsAsync(Arg.Any<CancellationToken>())
            .Returns(new QBittorrentTorrentsResult(true, [.. Enumerable.Range(0, 100).Select(i => InCategory("old", $"h{i}"))]));

        var rows = await f.RunAllAsync();

        Assert.Equal(["h100"], rows.Where(r => r.RemovedFromClientAt is not null).Select(r => r.Hash!));
        await f.Client.DidNotReceiveWithAnyArgs().GetTorrentsByHashAsync(default!, default);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RunAsync_DeletesSeededDownloads_OnlyAfterASync(bool synced)
    {
        using var f = new Fixture();
        var sortService = Substitute.For<ITorrentSortService>();
        f.Client.GetTorrentsAsync(Arg.Any<CancellationToken>())
            .Returns(synced ? new QBittorrentTorrentsResult(true, []) : QBittorrentTorrentsResult.Failure("down"));

        // Whether a skipped sync is a failed run doesn't matter here.
        await Record.ExceptionAsync(() => TestServices.QBittorrentSyncTask(f.Client, f.Factory, f.Notifier, torrentSortService: sortService)
            .RunAsync(CancellationToken.None, new Progress<TaskProgress>()));

        await sortService.Received(synced ? 1 : 0).DeleteSeededTorrentsAsync(Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task RunAsync_FinishedTorrentBeingMoved_IsNotCompletedUntilTheMoveIsDone()
    {
        using var f = new Fixture();
        await f.SeedAsync(r => { r.Hash = "h1"; r.Status = TorrentDownloadStatus.Downloading; });

        var row = await f.RunAsync(new QBittorrentTorrentDto { Hash = "h1", State = "moving", Progress = 1 });
        Assert.Equal(TorrentDownloadStatus.Downloading, row.Status);

        row = await f.RunAsync(new QBittorrentTorrentDto { Hash = "h1", State = "stoppedUP", Progress = 1 });
        Assert.Equal(TorrentDownloadStatus.Completed, row.Status);
    }
}
