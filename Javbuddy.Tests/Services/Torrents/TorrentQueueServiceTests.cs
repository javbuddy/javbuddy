using Javbuddy.Data;
using Javbuddy.Models;
using Javbuddy.Services.Infrastructure;
using Javbuddy.Services.QBittorrent;
using Javbuddy.Services.Tasks;
using Javbuddy.Services.Torrents;
using Javbuddy.Services.Torrents.SortQueue;
using Javbuddy.Tests.TestSupport;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using NSubstitute;

namespace Javbuddy.Tests.Services.Torrents;

public class TorrentQueueServiceTests
{
    private sealed class FakeSyncTask(Func<Task<string?>> run) : IScheduledTask
    {
        public string Name => QBittorrentSyncTask.TaskName;
        public string Slug => Name.ToLowerInvariant().Replace(' ', '-');
        public string Description => "";
        public TimeSpan GetInterval() => TimeSpan.FromSeconds(30);
        public Task<string?> RunAsync(CancellationToken ct, IProgress<TaskProgress> progress) => run();
    }

    private static ScheduledTaskLauncher CreateLauncher(TestDbContextFactory factory, params IScheduledTask[] tasks)
    {
        var tracker = new ScheduledTaskRunTracker(TimeProvider.System);
        var services = new ServiceCollection();
        services.AddSingleton<IDbContextFactory<AppDbContext>>(factory);
        services.AddSingleton(TestServices.JavbuddyMetrics());
        services.AddSingleton(TestServices.ScheduledTaskChangeNotifier());
        services.AddSingleton(Substitute.For<ILogger<ScheduledTaskRunner>>());
        services.AddSingleton<ScheduledTaskCancellationRegistry>();
        services.AddSingleton(tracker);
        services.AddSingleton<DatabaseMaintenanceGate>();
        services.AddSingleton(TimeProvider.System);
        services.AddScoped<ScheduledTaskRunner>();
        foreach (var task in tasks) services.AddSingleton(task);
        var provider = services.BuildServiceProvider();
        var jobs = TestServices.BackgroundJobRunner(provider.GetRequiredService<IServiceScopeFactory>(), Substitute.For<ILogger<BackgroundJobRunner>>());
        return new ScheduledTaskLauncher(jobs, tracker);
    }

    private static async Task<int> SeedAsync(TestDbContextFactory factory, string title, string? hash = null,
        DateTime? grabbedAt = null, DateTime? sortedAt = null, DateTime? removedAt = null)
    {
        await using var db = await factory.CreateDbContextAsync();
        var movie = new Movie { Code = $"AAA-{title}", Status = MovieStatus.Missing };
        db.Movies.Add(movie);
        await db.SaveChangesAsync();

        var row = new TorrentDownload
        {
            MovieId = movie.Id,
            MovieCode = movie.Code,
            ReleaseTitle = title,
            Hash = hash,
            Status = TorrentDownloadStatus.Downloading,
            GrabbedAt = grabbedAt ?? DateTime.UtcNow,
            SortedAt = sortedAt,
            RemovedFromClientAt = removedAt
        };
        db.TorrentDownloads.Add(row);
        await db.SaveChangesAsync();
        return row.Id;
    }

    [Fact]
    public async Task GetActiveAsync_ReturnsUnsortedUnremovedNewestFirst()
    {
        using var factory = new TestDbContextFactory();
        var now = DateTime.UtcNow;
        await SeedAsync(factory, "old", grabbedAt: now.AddHours(-2));
        await SeedAsync(factory, "new", grabbedAt: now);
        await SeedAsync(factory, "sorted", sortedAt: now);
        await SeedAsync(factory, "removed", removedAt: now);
        var service = new TorrentQueueService(factory, Substitute.For<IQBittorrentClient>(), CreateLauncher(factory), TestServices.TorrentChangeNotifier(), new DatabaseMaintenanceGate(), new SortQueueSignal(), TimeProvider.System);

        var rows = await service.GetActiveAsync();

        Assert.Equal(["new", "old"], rows.Select(r => r.ReleaseTitle));
    }

    [Fact]
    public async Task GetActiveCountAsync_CountsUnsortedUnremovedDownloads()
    {
        using var factory = new TestDbContextFactory();
        await SeedAsync(factory, "one");
        await SeedAsync(factory, "two");
        await SeedAsync(factory, "sorted", sortedAt: DateTime.UtcNow);
        await SeedAsync(factory, "removed", removedAt: DateTime.UtcNow);
        var service = new TorrentQueueService(factory, Substitute.For<IQBittorrentClient>(), CreateLauncher(factory), TestServices.TorrentChangeNotifier(), new DatabaseMaintenanceGate(), new SortQueueSignal(), TimeProvider.System);

        Assert.Equal(2, await service.GetActiveCountAsync());
    }

    [Fact]
    public async Task GetStatusAsync_CountsTheQueueByStatus_LeavingOutSortedAndRemovedRows()
    {
        using var factory = new TestDbContextFactory();
        var statuses = new[]
        {
            TorrentDownloadStatus.Queued, TorrentDownloadStatus.Downloading, TorrentDownloadStatus.Downloading,
            TorrentDownloadStatus.Seeding, TorrentDownloadStatus.Completed, TorrentDownloadStatus.Error, TorrentDownloadStatus.Error,
            TorrentDownloadStatus.Error,
        };
        foreach (var (seeded, index) in statuses.Select((s, i) => (s, i)))
        {
            var id = await SeedAsync(factory, $"q{index}");
            await SetStatusAsync(factory, id, seeded);
        }
        var sorted = await SeedAsync(factory, "sorted", sortedAt: DateTime.UtcNow);
        await SetStatusAsync(factory, sorted, TorrentDownloadStatus.Seeding);
        var removed = await SeedAsync(factory, "removed", removedAt: DateTime.UtcNow);
        await SetStatusAsync(factory, removed, TorrentDownloadStatus.Removed);
        var service = new TorrentQueueService(factory, Substitute.For<IQBittorrentClient>(), CreateLauncher(factory), TestServices.TorrentChangeNotifier(), new DatabaseMaintenanceGate(), new SortQueueSignal(), TimeProvider.System);

        var status = await service.GetStatusAsync();

        Assert.Equal(new TorrentQueueStatus(Count: 8, Queued: 1, Downloading: 2, Seeding: 1, Completed: 1, Errors: 3), status);
        Assert.Equal(await service.GetActiveCountAsync(), status.Count);
    }

    [Fact]
    public async Task GetStatusAsync_EmptyQueue_IsAllZero()
    {
        using var factory = new TestDbContextFactory();
        var service = new TorrentQueueService(factory, Substitute.For<IQBittorrentClient>(), CreateLauncher(factory), TestServices.TorrentChangeNotifier(), new DatabaseMaintenanceGate(), new SortQueueSignal(), TimeProvider.System);

        Assert.Equal(new TorrentQueueStatus(0, 0, 0, 0, 0, 0), await service.GetStatusAsync());
    }

    private static async Task SetStatusAsync(TestDbContextFactory factory, int id, TorrentDownloadStatus status)
    {
        await using var db = await factory.CreateDbContextAsync();
        (await db.TorrentDownloads.SingleAsync(d => d.Id == id)).Status = status;
        await db.SaveChangesAsync();
    }

    [Fact]
    public async Task RemoveAsync_DeletesHashedTorrentsFromClientAndMarksSelectedRowsRemoved()
    {
        using var factory = new TestDbContextFactory();
        var hashed = await SeedAsync(factory, "hashed", hash: "abc");
        var unhashed = await SeedAsync(factory, "unhashed");
        var untouched = await SeedAsync(factory, "untouched", hash: "zzz");
        var client = Substitute.For<IQBittorrentClient>();
        client.DeleteTorrentAsync(Arg.Any<string>(), Arg.Any<bool>(), Arg.Any<CancellationToken>()).Returns(new QBittorrentDeleteResult(true));
        var notifier = TestServices.TorrentChangeNotifier();
        var notified = 0;
        notifier.Changed += () => notified++;
        var service = new TorrentQueueService(factory, client, CreateLauncher(factory), notifier, new DatabaseMaintenanceGate(), new SortQueueSignal(), TimeProvider.System);

        var result = await service.RemoveAsync([hashed, unhashed]);

        Assert.True(result.Success);

        await client.Received(1).DeleteTorrentAsync("abc", false, Arg.Any<CancellationToken>());
        await client.DidNotReceive().DeleteTorrentAsync("zzz", Arg.Any<bool>(), Arg.Any<CancellationToken>());
        await using var db = await factory.CreateDbContextAsync();
        var byId = await db.TorrentDownloads.ToDictionaryAsync(d => d.Id);
        Assert.Equal(TorrentDownloadStatus.Removed, byId[hashed].Status);
        Assert.NotNull(byId[hashed].RemovedFromClientAt);
        Assert.Equal(TorrentDownloadStatus.Removed, byId[unhashed].Status);
        Assert.Equal(TorrentDownloadStatus.Downloading, byId[untouched].Status);
        Assert.Null(byId[untouched].RemovedFromClientAt);
        Assert.Equal(1, notified);
    }

    [Fact]
    public async Task RemoveAsync_WhenTheClientDoesNotDeleteATorrent_FailsAndKeepsThatRowTracked_RemovingTheOthers()
    {
        using var factory = new TestDbContextFactory();
        var stuck = await SeedAsync(factory, "stuck", hash: "bad");
        var fine = await SeedAsync(factory, "fine", hash: "good");
        var client = Substitute.For<IQBittorrentClient>();
        client.DeleteTorrentAsync("good", Arg.Any<bool>(), Arg.Any<CancellationToken>()).Returns(new QBittorrentDeleteResult(true));
        client.DeleteTorrentAsync("bad", Arg.Any<bool>(), Arg.Any<CancellationToken>()).Returns(new QBittorrentDeleteResult(false, "Request to qBittorrent timed out."));
        var service = new TorrentQueueService(factory, client, CreateLauncher(factory), TestServices.TorrentChangeNotifier(), new DatabaseMaintenanceGate(), new SortQueueSignal(), TimeProvider.System);

        var result = await service.RemoveAsync([stuck, fine]);

        Assert.False(result.Success);
        Assert.Contains("1 of 2", result.ErrorMessage);
        Assert.Equal([fine], result.Removed);
        Assert.Equal([new TorrentQueueRemovalFailure(stuck, "Request to qBittorrent timed out.")], result.Failed);
        await client.DidNotReceive().DeleteTorrentAsync(Arg.Any<string>(), true, Arg.Any<CancellationToken>());
        await using var db = await factory.CreateDbContextAsync();
        var byId = await db.TorrentDownloads.ToDictionaryAsync(d => d.Id);
        Assert.Null(byId[stuck].RemovedFromClientAt);
        Assert.NotEqual(TorrentDownloadStatus.Removed, byId[stuck].Status);
        Assert.Equal(TorrentDownloadStatus.Removed, byId[fine].Status);
    }

    [Fact]
    public async Task RemoveAsync_WhenNoTorrentIsDeleted_TriesEachOne_AndListsThemAllAsFailed()
    {
        using var factory = new TestDbContextFactory();
        var first = await SeedAsync(factory, "first", hash: "one");
        var second = await SeedAsync(factory, "second", hash: "two");
        var client = Substitute.For<IQBittorrentClient>();
        client.DeleteTorrentAsync(Arg.Any<string>(), Arg.Any<bool>(), Arg.Any<CancellationToken>()).Returns(new QBittorrentDeleteResult(false));
        var service = new TorrentQueueService(factory, client, CreateLauncher(factory), TestServices.TorrentChangeNotifier(), new DatabaseMaintenanceGate(), new SortQueueSignal(), TimeProvider.System);

        var result = await service.RemoveAsync([second, first]);

        Assert.Empty(result.Removed);
        Assert.Equal([second, first], result.Failed.Select(f => f.Id));
        await client.Received(2).DeleteTorrentAsync(Arg.Any<string>(), false, Arg.Any<CancellationToken>());
        Assert.Equal(2, await service.GetActiveCountAsync());
    }

    [Fact]
    public async Task RemoveAsync_OnceTheClientIsUnreachable_TriesNoFurtherTorrent_AndStillUntracksTheOthers()
    {
        using var factory = new TestDbContextFactory();
        var gone = await SeedAsync(factory, "gone", hash: "one");
        var down = await SeedAsync(factory, "down", hash: "two");
        var untried = await SeedAsync(factory, "untried", hash: "three");
        var unhashed = await SeedAsync(factory, "unhashed");
        var client = Substitute.For<IQBittorrentClient>();
        client.DeleteTorrentAsync("one", Arg.Any<bool>(), Arg.Any<CancellationToken>()).Returns(new QBittorrentDeleteResult(true));
        client.DeleteTorrentAsync("two", Arg.Any<bool>(), Arg.Any<CancellationToken>())
            .Returns(new QBittorrentDeleteResult(false, "Could not reach qBittorrent.", Unreachable: true));
        var service = new TorrentQueueService(factory, client, CreateLauncher(factory), TestServices.TorrentChangeNotifier(), new DatabaseMaintenanceGate(), new SortQueueSignal(), TimeProvider.System);

        var result = await service.RemoveAsync([gone, down, untried, unhashed]);

        Assert.Equal([gone, unhashed], result.Removed);
        Assert.Equal(
            [
                new TorrentQueueRemovalFailure(down, "Could not reach qBittorrent."),
                new TorrentQueueRemovalFailure(untried, "Not tried after an earlier failure: Could not reach qBittorrent.")
            ],
            result.Failed);
        await client.DidNotReceive().DeleteTorrentAsync("three", Arg.Any<bool>(), Arg.Any<CancellationToken>());
        Assert.Equal([untried, down], (await service.GetActiveAsync()).Select(r => r.Id).OrderDescending());
    }

    [Fact]
    public async Task RemoveAsync_CancelledMidway_RecordsWhatWasRemoved_AndTouchesNoFurtherTorrent()
    {
        using var factory = new TestDbContextFactory();
        var first = await SeedAsync(factory, "first", hash: "one");
        var second = await SeedAsync(factory, "second", hash: "two");
        using var cts = new CancellationTokenSource();
        var client = Substitute.For<IQBittorrentClient>();
        client.DeleteTorrentAsync("one", Arg.Any<bool>(), Arg.Any<CancellationToken>()).Returns(call =>
        {
            // The caller goes away while qBittorrent is deleting: the request itself must not be abandoned.
            cts.Cancel();
            call.Arg<CancellationToken>().ThrowIfCancellationRequested();
            return new QBittorrentDeleteResult(true);
        });
        var notifier = TestServices.TorrentChangeNotifier();
        var notified = 0;
        notifier.Changed += () => notified++;
        var service = new TorrentQueueService(factory, client, CreateLauncher(factory), notifier, new DatabaseMaintenanceGate(), new SortQueueSignal(), TimeProvider.System);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => service.RemoveAsync([first, second], cts.Token));

        await client.DidNotReceive().DeleteTorrentAsync("two", Arg.Any<bool>(), Arg.Any<CancellationToken>());
        await using var db = await factory.CreateDbContextAsync();
        var byId = await db.TorrentDownloads.ToDictionaryAsync(d => d.Id);
        Assert.Equal(TorrentDownloadStatus.Removed, byId[first].Status);
        Assert.NotNull(byId[first].RemovedFromClientAt);
        Assert.Null(byId[second].RemovedFromClientAt);
        Assert.Equal(1, notified);
    }

    [Fact]
    public async Task RemoveAsync_TorrentAddedOutsideJavbuddy_OnlyUntracksIt()
    {
        using var factory = new TestDbContextFactory();
        var id = await SeedAsync(factory, "external", hash: "ext");
        await using (var db = await factory.CreateDbContextAsync())
        {
            (await db.TorrentDownloads.SingleAsync()).AddedOutsideJavbuddy = true;
            await db.SaveChangesAsync();
        }
        var client = Substitute.For<IQBittorrentClient>();
        var service = new TorrentQueueService(factory, client, CreateLauncher(factory), TestServices.TorrentChangeNotifier(), new DatabaseMaintenanceGate(), new SortQueueSignal(), TimeProvider.System);

        await service.RemoveAsync([id]);

        await client.DidNotReceiveWithAnyArgs().DeleteTorrentAsync(default!, default, default);
        await using var verify = await factory.CreateDbContextAsync();
        var row = await verify.TorrentDownloads.SingleAsync();
        Assert.Equal(TorrentDownloadStatus.Removed, row.Status);
        Assert.NotNull(row.RemovedFromClientAt);
    }

    [Fact]
    public async Task RemoveAsync_IgnoresMissingIds()
    {
        using var factory = new TestDbContextFactory();
        var id = await SeedAsync(factory, "one", hash: "abc");
        var client = Substitute.For<IQBittorrentClient>();
        client.DeleteTorrentAsync(Arg.Any<string>(), Arg.Any<bool>(), Arg.Any<CancellationToken>()).Returns(new QBittorrentDeleteResult(true));
        var service = new TorrentQueueService(factory, client, CreateLauncher(factory), TestServices.TorrentChangeNotifier(), new DatabaseMaintenanceGate(), new SortQueueSignal(), TimeProvider.System);

        await service.RemoveAsync([id, 9999]);

        await using var db = await factory.CreateDbContextAsync();
        Assert.Equal(TorrentDownloadStatus.Removed, (await db.TorrentDownloads.SingleAsync()).Status);
    }

    [Fact]
    public async Task RemoveAsync_EmptySelection_DoesNothingAndDoesNotNotify()
    {
        using var factory = new TestDbContextFactory();
        var client = Substitute.For<IQBittorrentClient>();
        var notifier = TestServices.TorrentChangeNotifier();
        var notified = 0;
        notifier.Changed += () => notified++;
        var service = new TorrentQueueService(factory, client, CreateLauncher(factory), notifier, new DatabaseMaintenanceGate(), new SortQueueSignal(), TimeProvider.System);

        await service.RemoveAsync([]);

        await client.DidNotReceiveWithAnyArgs().DeleteTorrentAsync(default!, default, default);
        Assert.Equal(0, notified);
    }

    [Fact]
    public async Task RemoveAsync_ClientFailure_PropagatesAndLeavesRowsAndListenersUntouched()
    {
        using var factory = new TestDbContextFactory();
        var id = await SeedAsync(factory, "one", hash: "abc");
        var client = Substitute.For<IQBittorrentClient>();
        client.DeleteTorrentAsync("abc", Arg.Any<bool>(), Arg.Any<CancellationToken>())
            .Returns<Task<QBittorrentDeleteResult>>(_ => throw new HttpRequestException("qBittorrent down"));
        var notifier = TestServices.TorrentChangeNotifier();
        var notified = 0;
        notifier.Changed += () => notified++;
        var service = new TorrentQueueService(factory, client, CreateLauncher(factory), notifier, new DatabaseMaintenanceGate(), new SortQueueSignal(), TimeProvider.System);

        await Assert.ThrowsAsync<HttpRequestException>(() => service.RemoveAsync([id]));

        await using var db = await factory.CreateDbContextAsync();
        var row = await db.TorrentDownloads.SingleAsync();
        Assert.Equal(TorrentDownloadStatus.Downloading, row.Status);
        Assert.Null(row.RemovedFromClientAt);
        Assert.Equal(0, notified);
    }

    [Fact]
    public async Task RefreshAsync_RunsTheSyncTaskThroughTheLauncherAndWaitsForIt()
    {
        using var factory = new TestDbContextFactory();
        var ran = false;
        var launcher = CreateLauncher(factory, new FakeSyncTask(async () =>
        {
            await Task.Delay(50);
            ran = true;
            return "ok";
        }));
        var service = new TorrentQueueService(factory, Substitute.For<IQBittorrentClient>(), launcher, TestServices.TorrentChangeNotifier(), new DatabaseMaintenanceGate(), new SortQueueSignal(), TimeProvider.System);

        await service.RefreshAsync().WaitAsync(TimeSpan.FromSeconds(30));

        Assert.True(ran);
        await using var db = await factory.CreateDbContextAsync();
        Assert.Equal(QBittorrentSyncTask.TaskName, (await db.ScheduledTaskRuns.SingleAsync()).TaskName);
    }

    [Fact]
    public async Task ApplyLiveProgressAsync_CopiesLiveStateOntoMatchingRows()
    {
        using var factory = new TestDbContextFactory();
        var client = Substitute.For<IQBittorrentClient>();
        client.GetTorrentsAsync(Arg.Any<CancellationToken>()).Returns(new QBittorrentTorrentsResult(true,
            [new QBittorrentTorrentDto { Hash = "ABC", Progress = 0.5, DlSpeed = 100, Eta = 60 }]));
        var service = new TorrentQueueService(factory, client, CreateLauncher(factory), TestServices.TorrentChangeNotifier(), new DatabaseMaintenanceGate(), new SortQueueSignal(), TimeProvider.System);
        var row = new TorrentDownload { Hash = "abc" };

        Assert.True(await service.ApplyLiveProgressAsync([row]));

        Assert.Equal(0.5, row.Progress);
        Assert.Equal(100, row.DownloadSpeedBytesPerSec);
    }

    [Fact]
    public async Task ApplyLiveProgressAsync_UnreachableClient_LeavesRowsAlone()
    {
        using var factory = new TestDbContextFactory();
        var client = Substitute.For<IQBittorrentClient>();
        client.GetTorrentsAsync(Arg.Any<CancellationToken>()).Returns(new QBittorrentTorrentsResult(false, []));
        var service = new TorrentQueueService(factory, client, CreateLauncher(factory), TestServices.TorrentChangeNotifier(), new DatabaseMaintenanceGate(), new SortQueueSignal(), TimeProvider.System);
        var row = new TorrentDownload { Hash = "abc", Progress = 0.1 };

        Assert.False(await service.ApplyLiveProgressAsync([row]));

        Assert.Equal(0.1, row.Progress);
    }

    [Fact]
    public async Task RemoveAsync_DuringDatabaseMaintenance_IsRefusedBeforeQBittorrentDropsTheTorrent()
    {
        using var factory = new TestDbContextFactory();
        var id = await SeedAsync(factory, "hashed", hash: "abc");
        var client = Substitute.For<IQBittorrentClient>();
        var gate = new DatabaseMaintenanceGate();
        var service = new TorrentQueueService(factory, client, CreateLauncher(factory), TestServices.TorrentChangeNotifier(), gate, new SortQueueSignal(), TimeProvider.System);
        using var vacuum = await gate.EnterExclusiveAsync();

        await Assert.ThrowsAsync<DatabaseMaintenanceException>(() => service.RemoveAsync([id]));

        Assert.Empty(client.ReceivedCalls());
    }

    [Theory]
    [InlineData(SortStage.Waiting, true, true)]
    [InlineData(SortStage.Failed, true, true)]
    [InlineData(SortStage.Waiting, false, false)]
    [InlineData(SortStage.Merging, true, false)]
    public async Task RemoveAsync_TakesADownloadOutOfTheSortQueue_OnlyWhenItIsRemoved(SortStage stage, bool clientDeletes, bool removed)
    {
        using var factory = new TestDbContextFactory();
        var id = await SeedAsync(factory, "queued", hash: "abc");
        await factory.AddAsync(new QueuedSort { TorrentDownloadId = id, JavinizerJobId = "job", Destination = "/media", Position = 4, Stage = stage, DeleteAfterwards = true });
        var client = Substitute.For<IQBittorrentClient>();
        var queuedDuringDeletion = true;
        client.DeleteTorrentAsync("abc", false, Arg.Any<CancellationToken>()).Returns(_ =>
        {
            // Otherwise the worker could start on it.
            using var db = factory.CreateDbContext();
            queuedDuringDeletion = db.QueuedSorts.Any();
            return new QBittorrentDeleteResult(clientDeletes, "refused");
        });
        var signal = new SortQueueSignal();
        var service = new TorrentQueueService(factory, client, CreateLauncher(factory), TestServices.TorrentChangeNotifier(), new DatabaseMaintenanceGate(), signal, TimeProvider.System);

        Assert.Equal(removed, (await service.RemoveAsync([id])).Success);

        await using var read = await factory.CreateDbContextAsync();
        if (removed)
        {
            Assert.Empty(read.QueuedSorts);
            return;
        }

        var kept = Assert.Single(read.QueuedSorts);
        Assert.Equal((stage, 4, "/media", "job", true), (kept.Stage, kept.Position, kept.Destination, kept.JavinizerJobId, kept.DeleteAfterwards));
        if (stage != SortStage.Waiting) return;
        Assert.False(queuedDuringDeletion);
        await signal.WaitAsync(new CancellationTokenSource(TimeSpan.FromSeconds(10)).Token);
    }
}
