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
using Microsoft.Extensions.Time.Testing;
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
        var service = new TorrentQueueService(factory, Substitute.For<IQBittorrentClient>(), CreateLauncher(factory), TestServices.TorrentChangeNotifier(), new DatabaseMaintenanceGate(), new SortQueueSignal(), new TorrentSyncMemory(), TimeProvider.System);

        var rows = await service.GetActiveAsync();

        Assert.Equal(["new", "old"], rows.Select(r => r.ReleaseTitle));
    }

    /// <summary>The same downloads that give a movie its Downloading badge.</summary>
    [Fact]
    public async Task GetDownloadingIdsAsync_ReturnsTheMoviesActiveDownloadsWithoutAnError_NewestFirst()
    {
        using var factory = new TestDbContextFactory();
        var now = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        await SeedAsync(factory, "other");
        var movie = new Movie { Code = "AAA-1" };
        await factory.AddAsync(movie);
        async Task<int> AddAsync(TorrentDownloadStatus status, int day, Action<TorrentDownload>? configure = null)
        {
            var row = new TorrentDownload { MovieId = movie.Id, MovieCode = movie.Code, Status = status, GrabbedAt = now.AddDays(day) };
            configure?.Invoke(row);
            await factory.AddAsync(row);
            return row.Id;
        }
        var completed = await AddAsync(TorrentDownloadStatus.Completed, 4);
        var queued = await AddAsync(TorrentDownloadStatus.Queued, 1);
        var seeding = await AddAsync(TorrentDownloadStatus.Seeding, 2);
        var downloading = await AddAsync(TorrentDownloadStatus.Downloading, 2);
        await AddAsync(TorrentDownloadStatus.Error, 5);
        await AddAsync(TorrentDownloadStatus.Completed, 5, d => d.SortedAt = now);
        await AddAsync(TorrentDownloadStatus.Removed, 5, d => d.RemovedFromClientAt = now);
        var service = new TorrentQueueService(factory, Substitute.For<IQBittorrentClient>(), CreateLauncher(factory), TestServices.TorrentChangeNotifier(), new DatabaseMaintenanceGate(), new SortQueueSignal(), new TorrentSyncMemory(), TimeProvider.System);

        Assert.Equal([completed, downloading, seeding, queued], await service.GetDownloadingIdsAsync(movie.Id));
        Assert.Empty(await service.GetDownloadingIdsAsync(movie.Id + 1000));
    }

    [Fact]
    public async Task GetActiveCountAsync_CountsUnsortedUnremovedDownloads()
    {
        using var factory = new TestDbContextFactory();
        await SeedAsync(factory, "one");
        await SeedAsync(factory, "two");
        await SeedAsync(factory, "sorted", sortedAt: DateTime.UtcNow);
        await SeedAsync(factory, "removed", removedAt: DateTime.UtcNow);
        var service = new TorrentQueueService(factory, Substitute.For<IQBittorrentClient>(), CreateLauncher(factory), TestServices.TorrentChangeNotifier(), new DatabaseMaintenanceGate(), new SortQueueSignal(), new TorrentSyncMemory(), TimeProvider.System);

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
        var service = new TorrentQueueService(factory, Substitute.For<IQBittorrentClient>(), CreateLauncher(factory), TestServices.TorrentChangeNotifier(), new DatabaseMaintenanceGate(), new SortQueueSignal(), new TorrentSyncMemory(), TimeProvider.System);

        var status = await service.GetStatusAsync();

        Assert.Equal(new TorrentQueueStatus(Count: 8, Queued: 1, Downloading: 2, Seeding: 1, Completed: 1, Errors: 3), status);
        Assert.Equal(await service.GetActiveCountAsync(), status.Count);
    }

    [Fact]
    public async Task GetStatusAsync_EmptyQueue_IsAllZero()
    {
        using var factory = new TestDbContextFactory();
        var service = new TorrentQueueService(factory, Substitute.For<IQBittorrentClient>(), CreateLauncher(factory), TestServices.TorrentChangeNotifier(), new DatabaseMaintenanceGate(), new SortQueueSignal(), new TorrentSyncMemory(), TimeProvider.System);

        Assert.Equal(new TorrentQueueStatus(0, 0, 0, 0, 0, 0), await service.GetStatusAsync());
    }

    private static Task SetStatusAsync(TestDbContextFactory factory, int id, TorrentDownloadStatus status) =>
        ChangeAsync(factory, id, d => d.Status = status);

    private static async Task ChangeAsync(TestDbContextFactory factory, int id, Action<TorrentDownload> change)
    {
        await using var db = await factory.CreateDbContextAsync();
        change(await db.TorrentDownloads.SingleAsync(d => d.Id == id));
        await db.SaveChangesAsync();
    }

    [Fact]
    public async Task RemoveAsync_DeletesHashedTorrentsFromClientAndMarksSelectedRowsRemoved()
    {
        using var factory = new TestDbContextFactory();
        var hashed = await SeedAsync(factory, "hashed", hash: "abc");
        var untouched = await SeedAsync(factory, "untouched", hash: "zzz");
        var client = Substitute.For<IQBittorrentClient>();
        client.DeleteTorrentAsync(Arg.Any<string>(), Arg.Any<bool>(), Arg.Any<CancellationToken>()).Returns(new QBittorrentDeleteResult(true));
        var notifier = TestServices.TorrentChangeNotifier();
        var notified = 0;
        notifier.Changed += () => notified++;
        var service = new TorrentQueueService(factory, client, CreateLauncher(factory), notifier, new DatabaseMaintenanceGate(), new SortQueueSignal(), new TorrentSyncMemory(), TimeProvider.System);

        var result = await service.RemoveAsync([hashed]);

        Assert.True(result.Success);
        Assert.Equal([hashed], result.Removed);
        Assert.Empty(result.Unfollowed);
        await client.DidNotReceiveWithAnyArgs().GetTorrentsAsync(default);

        await client.Received(1).DeleteTorrentAsync("abc", false, Arg.Any<CancellationToken>());
        await client.DidNotReceive().DeleteTorrentAsync("zzz", Arg.Any<bool>(), Arg.Any<CancellationToken>());
        await using var db = await factory.CreateDbContextAsync();
        var byId = await db.TorrentDownloads.ToDictionaryAsync(d => d.Id);
        Assert.Equal(TorrentDownloadStatus.Removed, byId[hashed].Status);
        Assert.NotNull(byId[hashed].RemovedFromClientAt);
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
        var service = new TorrentQueueService(factory, client, CreateLauncher(factory), TestServices.TorrentChangeNotifier(), new DatabaseMaintenanceGate(), new SortQueueSignal(), new TorrentSyncMemory(), TimeProvider.System);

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
        var service = new TorrentQueueService(factory, client, CreateLauncher(factory), TestServices.TorrentChangeNotifier(), new DatabaseMaintenanceGate(), new SortQueueSignal(), new TorrentSyncMemory(), TimeProvider.System);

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
        var takenOver = await SeedAsync(factory, "taken-over", hash: "four");
        await ChangeAsync(factory, takenOver, d => d.AddedOutsideJavbuddy = true);
        var client = Substitute.For<IQBittorrentClient>();
        client.DeleteTorrentAsync("one", Arg.Any<bool>(), Arg.Any<CancellationToken>()).Returns(new QBittorrentDeleteResult(true));
        client.DeleteTorrentAsync("two", Arg.Any<bool>(), Arg.Any<CancellationToken>())
            .Returns(new QBittorrentDeleteResult(false, "Could not reach qBittorrent.", Unreachable: true));
        var service = new TorrentQueueService(factory, client, CreateLauncher(factory), TestServices.TorrentChangeNotifier(), new DatabaseMaintenanceGate(), new SortQueueSignal(), new TorrentSyncMemory(), TimeProvider.System);

        var result = await service.RemoveAsync([gone, down, untried, takenOver]);

        Assert.Equal([gone, takenOver], result.Removed);
        Assert.Equal([takenOver], result.Unfollowed);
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
        var service = new TorrentQueueService(factory, client, CreateLauncher(factory), notifier, new DatabaseMaintenanceGate(), new SortQueueSignal(), new TorrentSyncMemory(), TimeProvider.System);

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
        await ChangeAsync(factory, id, d => d.AddedOutsideJavbuddy = true);
        var client = Substitute.For<IQBittorrentClient>();
        var service = new TorrentQueueService(factory, client, CreateLauncher(factory), TestServices.TorrentChangeNotifier(), new DatabaseMaintenanceGate(), new SortQueueSignal(), new TorrentSyncMemory(), TimeProvider.System);

        var result = await service.RemoveAsync([id]);

        Assert.Equal([id], result.Removed);
        Assert.Equal([id], result.Unfollowed);
        await client.DidNotReceiveWithAnyArgs().DeleteTorrentAsync(default!, default, default);
        await using var verify = await factory.CreateDbContextAsync();
        var row = await verify.TorrentDownloads.SingleAsync();
        Assert.Equal(TorrentDownloadStatus.Removed, row.Status);
        Assert.NotNull(row.RemovedFromClientAt);
    }

    /// <summary>A removal of downloads grabbed moments ago, whose torrents the sync hasn't found yet.</summary>
    private sealed class FreshGrabs : IDisposable
    {
        // Not a whole number of microseconds, which is all that PostgreSQL stores.
        private static readonly DateTime Now = new(DateTime.UtcNow.Ticks / 10 * 10 + 7, DateTimeKind.Utc);

        /// <summary>Stands still, so a removal has the same time as the list it overlaps with.</summary>
        public FakeTimeProvider Clock { get; } = new(new DateTimeOffset(Now));

        public TestDbContextFactory Factory { get; } = new();
        public IQBittorrentClient Client { get; } = Substitute.For<IQBittorrentClient>();
        public TorrentSyncMemory Memory { get; } = new();
        public TorrentQueueService Service { get; }

        public FreshGrabs()
        {
            Client.DeleteTorrentAsync(default!, default, default).ReturnsForAnyArgs(new QBittorrentDeleteResult(true));
            Service = new TorrentQueueService(Factory, Client, CreateLauncher(Factory), TestServices.TorrentChangeNotifier(), new DatabaseMaintenanceGate(), new SortQueueSignal(), Memory, Clock);
        }

        public static QBittorrentTorrentDto Torrent(string hash, int secondsAgo) =>
            new() { Hash = hash, Tags = "ABC-123", State = "downloading", AddedOn = new DateTimeOffset(Now.AddSeconds(-secondsAgo)).ToUnixTimeSeconds() };

        public void InClient(params QBittorrentTorrentDto[] torrents) =>
            Client.GetTorrentsAsync(Arg.Any<CancellationToken>()).Returns(new QBittorrentTorrentsResult(true, [.. torrents]));

        public async Task<int> GrabAsync(int secondsAgo, Action<TorrentDownload>? configure = null)
        {
            await using var db = await Factory.CreateDbContextAsync();
            var movie = await db.Movies.SingleOrDefaultAsync() ?? new Movie { Code = "ABC-123", Status = MovieStatus.Missing };
            var row = new TorrentDownload { Movie = movie, MovieCode = "ABC-123", Status = TorrentDownloadStatus.Queued, GrabbedAt = Now.AddSeconds(-secondsAgo) };
            configure?.Invoke(row);
            db.TorrentDownloads.Add(row);
            await db.SaveChangesAsync();
            return row.Id;
        }

        public async Task<TorrentDownload> ReadAsync(int id)
        {
            await using var db = await Factory.CreateDbContextAsync();
            return await db.TorrentDownloads.SingleAsync(d => d.Id == id);
        }

        public IEnumerable<string> Deleted =>
            Client.ReceivedCalls().Where(c => c.GetMethodInfo().Name == nameof(IQBittorrentClient.DeleteTorrentAsync)).Select(c => (string)c.GetArguments()[0]!);

        public void Dispose() => Factory.Dispose();
    }

    [Fact]
    public async Task RemoveAsync_RightAfterTheGrab_DeletesItsTorrent_KeepingTheFiles()
    {
        using var f = new FreshGrabs();
        var id = await f.GrabAsync(5);
        f.InClient(FreshGrabs.Torrent("own", 5));

        var result = await f.Service.RemoveAsync([id]);

        Assert.True(result.Success);
        Assert.Equal([id], result.Removed);
        Assert.Empty(result.Unfollowed);
        await f.Client.Received(1).DeleteTorrentAsync("own", false, Arg.Any<CancellationToken>());
        var row = await f.ReadAsync(id);
        Assert.Equal((TorrentDownloadStatus.Removed, "own"), (row.Status, row.Hash));
        Assert.NotNull(row.RemovedFromClientAt);
    }

    [Theory]
    [InlineData(true, TorrentQueueService.TorrentNotFoundMessage)]
    [InlineData(false, TorrentQueueService.TorrentNotAskedForMessage)]
    public async Task RemoveAsync_WhenTheTorrentOfAFreshGrabIsNotFound_KeepsItInTheQueue_RemovingTheOthers(bool reachable, string reason)
    {
        using var f = new FreshGrabs();
        var id = await f.GrabAsync(5);
        var other = await SeedAsync(f.Factory, "other", hash: "abc");
        f.Client.GetTorrentsAsync(Arg.Any<CancellationToken>()).Returns(
            reachable ? new QBittorrentTorrentsResult(true, []) : QBittorrentTorrentsResult.Failure("Could not reach qBittorrent: qbittorrent.test:8080"));

        var result = await f.Service.RemoveAsync([id, other]);

        Assert.Equal([other], result.Removed);
        Assert.Equal([new TorrentQueueRemovalFailure(id, reason)], result.Failed);
        Assert.Contains("hasn't shown up", reason);
        Assert.Contains("Try again in a minute.", reason);
        Assert.Equal(["abc"], f.Deleted);
        var row = await f.ReadAsync(id);
        Assert.Equal((TorrentDownloadStatus.Queued, null, null), (row.Status, row.Hash, row.RemovedFromClientAt));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RemoveAsync_AnErrorWhoseTorrentNeverShowedUp_IsRemovedWithoutOne(bool reachable)
    {
        using var f = new FreshGrabs();
        var id = await f.GrabAsync(7200, d => d.Status = TorrentDownloadStatus.Error);
        var givenUp = await f.GrabAsync(7200, d =>
        {
            d.Status = TorrentDownloadStatus.Error;
            d.RemovedFromClientAt = DateTime.UtcNow;
        });
        f.Client.GetTorrentsAsync(Arg.Any<CancellationToken>()).Returns(new QBittorrentTorrentsResult(reachable, []));

        var result = await f.Service.RemoveAsync([id, givenUp]);

        Assert.True(result.Success);
        Assert.Equal([id, givenUp], result.Removed);
        Assert.Empty(f.Deleted);
        Assert.NotNull((await f.ReadAsync(id)).RemovedFromClientAt);
    }

    [Theory]
    [InlineData(true, "first")]
    [InlineData(false, "second")]
    public async Task RemoveAsync_OneOfTwoFreshGrabsOfAMovie_DeletesOnlyItsOwnTorrent(bool removeFirst, string deleted)
    {
        using var f = new FreshGrabs();
        var first = await f.GrabAsync(20);
        var second = await f.GrabAsync(5);
        f.InClient(FreshGrabs.Torrent("first", 20), FreshGrabs.Torrent("second", 5));

        Assert.True((await f.Service.RemoveAsync([removeFirst ? first : second])).Success);

        Assert.Equal([deleted], f.Deleted);
        var other = await f.ReadAsync(removeFirst ? second : first);
        Assert.Equal((TorrentDownloadStatus.Queued, null), (other.Status, other.RemovedFromClientAt));
    }

    [Fact]
    public async Task RemoveAsync_OneOfTwoFreshGrabs_WhenOnlyOneTorrentShowedUp_DeletesNothing()
    {
        using var f = new FreshGrabs();
        await f.GrabAsync(20);
        var second = await f.GrabAsync(5);
        f.InClient(FreshGrabs.Torrent("first", 20));

        var result = await f.Service.RemoveAsync([second]);

        Assert.Equal([second], result.Failed.Select(r => r.Id));
        Assert.Empty(f.Deleted);
        Assert.Null((await f.ReadAsync(second)).Hash);
    }

    [Fact]
    public async Task RemoveAsync_BothFreshGrabsOfAMovie_DeletesBothTorrents()
    {
        using var f = new FreshGrabs();
        var first = await f.GrabAsync(20);
        var second = await f.GrabAsync(5);
        f.InClient(FreshGrabs.Torrent("first", 20), FreshGrabs.Torrent("second", 5));

        Assert.Equal([first, second], (await f.Service.RemoveAsync([first, second])).Removed);

        Assert.Equal(["first", "second"], f.Deleted.Order());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RemoveAsync_AFreshGrab_NeverTakesATakenOverTorrentOfTheMovie(bool removedBefore)
    {
        using var f = new FreshGrabs();
        var takenOver = await f.GrabAsync(20, d =>
        {
            d.Hash = "mine";
            d.AddedOutsideJavbuddy = true;
            if (removedBefore) d.RemovedFromClientAt = DateTime.UtcNow;
        });
        var fresh = await f.GrabAsync(5);
        f.InClient(FreshGrabs.Torrent("mine", 20));

        var result = await f.Service.RemoveAsync(removedBefore ? [fresh] : [takenOver, fresh]);

        Assert.Equal([fresh], result.Failed.Select(r => r.Id));
        Assert.Equal(removedBefore ? [] : [takenOver], result.Unfollowed);
        Assert.Empty(f.Deleted);
    }

    [Fact]
    public async Task RemoveAsync_WhileTheSyncRuns_WaitsForTheHashItFinds()
    {
        using var f = new FreshGrabs();
        var first = await f.GrabAsync(20);
        var second = await f.GrabAsync(5);
        var listing = new TaskCompletionSource();
        var answer = new TaskCompletionSource<QBittorrentTorrentsResult>();
        var both = new QBittorrentTorrentsResult(true, [FreshGrabs.Torrent("first", 20), FreshGrabs.Torrent("second", 5)]);
        f.Client.GetTorrentsAsync(Arg.Any<CancellationToken>()).Returns(_ =>
        {
            listing.TrySetResult();
            return answer.Task;
        });
        var sync = TestServices.QBittorrentSyncTask(f.Client, f.Factory, TestServices.TorrentChangeNotifier(), memory: f.Memory)
            .RunAsync(CancellationToken.None, new Progress<TaskProgress>());
        await listing.Task.WaitAsync(TimeSpan.FromSeconds(30));

        var removal = f.Service.RemoveAsync([first]);
        // Time enough for it to ask qBittorrent itself, if it didn't wait.
        await Task.Delay(200);
        await f.Client.Received(1).GetTorrentsAsync(Arg.Any<CancellationToken>());
        Assert.Empty(f.Deleted);
        answer.SetResult(both);

        Assert.True((await removal).Success);
        await sync;
        Assert.Equal(["first"], f.Deleted);
        Assert.Equal(TorrentDownloadStatus.Removed, (await f.ReadAsync(first)).Status);
        var other = await f.ReadAsync(second);
        Assert.Equal(("second", null), (other.Hash, other.RemovedFromClientAt));
    }

    /// <summary>Two grabs of a movie, the newer one of which has its hash and is removed while qBittorrent's torrents are being
    /// listed for something else: its torrent is still in that list.</summary>
    private static async Task<int> RemoveTheNewerWhileListingAsync(FreshGrabs f, params QBittorrentTorrentDto[] listed)
    {
        var older = await f.GrabAsync(20);
        var newer = await f.GrabAsync(5, d => d.Hash = "newer");
        f.Client.GetTorrentsAsync(Arg.Any<CancellationToken>()).Returns(async _ =>
        {
            Assert.True((await f.Service.RemoveAsync([newer])).Success);
            return new QBittorrentTorrentsResult(true, [.. listed]);
        });
        return older;
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RemoveAsync_WhileTheSyncHasItsList_DoesNotLeaveTheRemovedTorrentToTheOtherGrab(bool otherListed)
    {
        using var f = new FreshGrabs();
        var own = FreshGrabs.Torrent("older", 20);
        var removed = FreshGrabs.Torrent("newer", 5);
        var older = await RemoveTheNewerWhileListingAsync(f, otherListed ? [removed, own] : [removed]);
        Task SyncAsync() => TestServices.QBittorrentSyncTask(f.Client, f.Factory, TestServices.TorrentChangeNotifier(), f.Clock, memory: f.Memory)
            .RunAsync(CancellationToken.None, new Progress<TaskProgress>());

        await SyncAsync();

        Assert.Equal(["newer"], f.Deleted);
        Assert.Equal(otherListed ? "older" : null, (await f.ReadAsync(older)).Hash);

        f.InClient(own);
        await SyncAsync();

        var row = await f.ReadAsync(older);
        Assert.Equal(("older", null), (row.Hash, row.RemovedFromClientAt));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RemoveAsync_WhileAnotherRemovalHasItsList_DoesNotLeaveTheRemovedTorrentToTheOtherGrab(bool otherListed)
    {
        using var f = new FreshGrabs();
        var own = FreshGrabs.Torrent("older", 20);
        var removed = FreshGrabs.Torrent("newer", 5);
        var older = await RemoveTheNewerWhileListingAsync(f, otherListed ? [removed, own] : [removed]);

        var result = await f.Service.RemoveAsync([older]);

        Assert.Equal(otherListed, result.Success);
        Assert.Equal(otherListed ? ["newer", "older"] : ["newer"], f.Deleted);
        Assert.Equal(otherListed ? "older" : null, (await f.ReadAsync(older)).Hash);
    }

    [Fact]
    public async Task RemoveAsync_IgnoresMissingIds()
    {
        using var factory = new TestDbContextFactory();
        var id = await SeedAsync(factory, "one", hash: "abc");
        var client = Substitute.For<IQBittorrentClient>();
        client.DeleteTorrentAsync(Arg.Any<string>(), Arg.Any<bool>(), Arg.Any<CancellationToken>()).Returns(new QBittorrentDeleteResult(true));
        var service = new TorrentQueueService(factory, client, CreateLauncher(factory), TestServices.TorrentChangeNotifier(), new DatabaseMaintenanceGate(), new SortQueueSignal(), new TorrentSyncMemory(), TimeProvider.System);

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
        var service = new TorrentQueueService(factory, client, CreateLauncher(factory), notifier, new DatabaseMaintenanceGate(), new SortQueueSignal(), new TorrentSyncMemory(), TimeProvider.System);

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
        var service = new TorrentQueueService(factory, client, CreateLauncher(factory), notifier, new DatabaseMaintenanceGate(), new SortQueueSignal(), new TorrentSyncMemory(), TimeProvider.System);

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
        var service = new TorrentQueueService(factory, Substitute.For<IQBittorrentClient>(), launcher, TestServices.TorrentChangeNotifier(), new DatabaseMaintenanceGate(), new SortQueueSignal(), new TorrentSyncMemory(), TimeProvider.System);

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
        var service = new TorrentQueueService(factory, client, CreateLauncher(factory), TestServices.TorrentChangeNotifier(), new DatabaseMaintenanceGate(), new SortQueueSignal(), new TorrentSyncMemory(), TimeProvider.System);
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
        var service = new TorrentQueueService(factory, client, CreateLauncher(factory), TestServices.TorrentChangeNotifier(), new DatabaseMaintenanceGate(), new SortQueueSignal(), new TorrentSyncMemory(), TimeProvider.System);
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
        var service = new TorrentQueueService(factory, client, CreateLauncher(factory), TestServices.TorrentChangeNotifier(), gate, new SortQueueSignal(), new TorrentSyncMemory(), TimeProvider.System);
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
        var service = new TorrentQueueService(factory, client, CreateLauncher(factory), TestServices.TorrentChangeNotifier(), new DatabaseMaintenanceGate(), signal, new TorrentSyncMemory(), TimeProvider.System);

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
