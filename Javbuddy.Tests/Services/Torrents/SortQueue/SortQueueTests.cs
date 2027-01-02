using System.Data.Common;
using Javbuddy.Data;
using Javbuddy.Models;
using Javbuddy.Services.Common;
using Javbuddy.Services.Ffmpeg;
using Javbuddy.Services.Infrastructure;
using Javbuddy.Services.Javinizer;
using Javbuddy.Services.Monitoring;
using Javbuddy.Services.Torrents;
using Javbuddy.Services.Torrents.SortQueue;
using Javbuddy.Services.VrMerge;
using Javbuddy.Tests.TestSupport;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using NSubstitute;

namespace Javbuddy.Tests.Services.Torrents.SortQueue;

/// <summary>The queue and its worker together, on a real database and real files; only javinizer-go and ffmpeg are fake.</summary>
public sealed class SortQueueTests : IDisposable
{
    private readonly string folder = Directory.CreateTempSubdirectory("javbuddy-sort-queue-").FullName;
    private readonly BeforeChoiceIsUsed beforeChoiceIsUsed = new();
    private readonly TestDbContextFactory factory;
    private readonly ITorrentSortService sortService = Substitute.For<ITorrentSortService>();
    private readonly IVrMergeService mergeService = Substitute.For<IVrMergeService>();
    private readonly SortQueueSignal signal = new();
    private readonly TorrentSyncMemory syncMemory = new();
    private readonly SignalingFakeTimeProvider clock = new();
    private readonly DatabaseMaintenanceGate gate = new();
    // Its clock stands still, so finished activities stay listed.
    private readonly TaskActivityTracker activities = TestServices.TaskActivityTracker(timeProvider: new FakeTimeProvider());
    private readonly ServiceProvider services;
    private readonly BackgroundJobRunner jobRunner;
    private readonly VrMergeJobTracker mergeJobs;
    private readonly SortQueueService queue;
    private readonly SortQueueWorker worker;
    private readonly SortQueueOverviewService overview;

    public SortQueueTests()
    {
        factory = new TestDbContextFactory(beforeChoiceIsUsed);
        services = new ServiceCollection().AddSingleton(sortService).AddSingleton(mergeService).BuildServiceProvider();
        jobRunner = new BackgroundJobRunner(services.GetRequiredService<IServiceScopeFactory>(), NullLogger<BackgroundJobRunner>.Instance, gate);
        mergeJobs = new VrMergeJobTracker(TestServices.JavbuddyMetrics(), TestServices.TaskActivityTracker(), jobRunner, NullLogger<VrMergeJobTracker>.Instance);
        queue = new SortQueueService(factory, mergeJobs, signal, TestServices.TorrentChangeNotifier(), clock);
        overview = new SortQueueOverviewService(factory, syncMemory, clock);
        worker = CreateWorker(factory);

        sortService.PollJobAsync(Arg.Any<int>(), Arg.Any<bool>(), Arg.Any<CancellationToken>()).Returns(new JavinizerBatchJobResult(true, new BatchJobResponseDto(), null));
        sortService.OrganizeAsync(Arg.Any<int>(), Arg.Any<string>(), "job-1", Arg.Any<CancellationToken>()).Returns(OperationResult.Ok());
        sortService.CleanupSourceAsync(Arg.Any<int>(), Arg.Any<TorrentCleanupWarning?>(), Arg.Any<CancellationToken>()).Returns(new TorrentCleanupResult(true));
        mergeService.ProbeAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<IReadOnlyList<VrFileEntry>>(), Arg.Any<CancellationToken>())
            .Returns(call => new VrMergeCandidate { FolderPath = call.ArgAt<string>(0), CodeBase = call.ArgAt<string>(1), Parts = [] });
        mergeService.MergeAsync(Arg.Any<VrMergeRequest>(), Arg.Any<IProgress<FfmpegProgress>?>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                var request = call.Arg<VrMergeRequest>();
                var path = Path.Combine(request.FolderPath, request.OutputFileName!);
                File.WriteAllBytes(path, new byte[30]);
                return VrMergeResult.Ok(path);
            });
    }

    private SortQueueWorker CreateWorker(IDbContextFactory<AppDbContext> dbFactory, TimeProvider? timeProvider = null) =>
        new(services.GetRequiredService<IServiceScopeFactory>(), dbFactory, mergeJobs, signal, activities,
            TestServices.TorrentChangeNotifier(), syncMemory, gate, NullLogger<SortQueueWorker>.Instance, timeProvider ?? clock);

    private async Task AssertWaitsOnTheClockAsync() =>
        Assert.True(await clock.TryWaitForTimerAsync(TimeSpan.FromSeconds(30)), "The worker didn't start waiting on the clock.");

    /// <summary>Counts the waits that are over. The fake clock ends them while it is being advanced, so the count is right
    /// as soon as that returns, whatever the worker's own thread is doing.</summary>
    private sealed class CountingClock(TimeProvider inner) : TimeProvider
    {
        private int waitsOver;

        public int WaitsOver => Volatile.Read(ref waitsOver);

        public override long TimestampFrequency => inner.TimestampFrequency;

        public override DateTimeOffset GetUtcNow() => inner.GetUtcNow();

        public override long GetTimestamp() => inner.GetTimestamp();

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period) =>
            inner.CreateTimer(s =>
            {
                Interlocked.Increment(ref waitsOver);
                callback(s);
            }, state, dueTime, period);
    }

    public void Dispose()
    {
        services.Dispose();
        factory.Dispose();
        Directory.Delete(folder, recursive: true);
    }

    [Fact]
    public async Task RunsWaitingSortsInOrder_AfterMoving()
    {
        int[] ids = [await DownloadAsync("ABCD-001"), await DownloadAsync("ABCD-002"), await DownloadAsync("ABCD-003")];
        foreach (var id in ids) Assert.True((await queue.AddAsync(Request(id))).Success);

        Assert.True((await queue.MoveAsync(ids[2], -2)).Success);
        Assert.Equal([ids[2], ids[0], ids[1]], (await overview.GetAsync()).Select(r => r.Id));

        var organized = new List<int>();
        sortService.OrganizeAsync(Arg.Do<int>(organized.Add), "/media", "job-1", Arg.Any<CancellationToken>()).Returns(OperationResult.Ok());
        while (await worker.RunNextAsync(CancellationToken.None))
        {
        }

        Assert.Equal([ids[2], ids[0], ids[1]], organized);
        Assert.All(await overview.GetAsync(), r => Assert.Equal(SortStage.Sorted, r.Sort!.Stage));
    }

    [Fact]
    public async Task FailedSort_IsSetAside_AndTheNextOneRuns_ThenRetryGoesToTheEnd()
    {
        int first = await DownloadAsync("ABCD-001"), second = await DownloadAsync("ABCD-002");
        await queue.AddAsync(Request(first));
        await queue.AddAsync(Request(second));
        sortService.OrganizeAsync(first, Arg.Any<string>(), "job-1", Arg.Any<CancellationToken>()).Returns(OperationResult.Fail("disk full"));

        await worker.RunNextAsync(CancellationToken.None);
        await worker.RunNextAsync(CancellationToken.None);

        var failed = await queue.FindAsync(first);
        Assert.Equal((SortStage.Failed, "disk full"), (failed!.Stage, failed.Error));
        Assert.Equal(SortStage.Sorted, (await queue.FindAsync(second))!.Stage);
        Assert.False(await worker.RunNextAsync(CancellationToken.None));

        Assert.True((await queue.RetryAsync(first)).Success);
        var retried = await queue.FindAsync(first);
        Assert.Equal((SortStage.Waiting, null), (retried!.Stage, retried.Error));
        Assert.False((await queue.RetryAsync(second)).Success);
    }

    [Fact]
    public async Task OrganizeThrows_FailsThatSort_AndTheNextOneRuns()
    {
        int first = await DownloadAsync("ABCD-001"), second = await DownloadAsync("ABCD-002");
        await queue.AddAsync(Request(first, delete: true));
        await queue.AddAsync(Request(second));
        sortService.OrganizeAsync(first, Arg.Any<string>(), "job-1", Arg.Any<CancellationToken>()).Returns<OperationResult>(_ => throw new IOException("unreadable"));

        Assert.True(await worker.RunNextAsync(CancellationToken.None));
        Assert.True(await worker.RunNextAsync(CancellationToken.None));

        var failed = await queue.FindAsync(first);
        Assert.Equal((SortStage.Failed, "unreadable"), (failed!.Stage, failed.Error));
        await sortService.DidNotReceiveWithAnyArgs().CleanupSourceAsync(default, default, default);
        Assert.Equal(SortStage.Sorted, (await queue.FindAsync(second))!.Stage);
        Assert.Equal([true, false], activities.GetAll().OrderBy(a => a.Activity.Name).Select(a => a.Activity.Failed));
        Assert.Equal(["ABCD-001", "ABCD-002"], activities.GetAll().Select(a => a.Activity.MovieCode));
    }

    /// <summary>After a restart both may come up together.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task JavinizerIsDown_WaitsFiveMinutesForIt(bool comesBack)
    {
        var id = await DownloadAsync("ABCD-001");
        await queue.AddAsync(Request(id));
        var up = false;
        sortService.PollJobAsync(id, Arg.Any<bool>(), Arg.Any<CancellationToken>()).Returns(_ => up
            ? new JavinizerBatchJobResult(true, new BatchJobResponseDto(), null)
            : new JavinizerBatchJobResult(false, null, "Could not reach javinizer-go.", Unreachable: true));

        var run = worker.RunNextAsync(CancellationToken.None);
        for (var i = 0; i < 29; i++)
        {
            await AssertWaitsOnTheClockAsync();
            clock.Advance(TimeSpan.FromSeconds(10));
        }

        await AssertWaitsOnTheClockAsync();
        Assert.Equal(SortStage.Organizing, (await queue.FindAsync(id))!.Stage);
        await sortService.DidNotReceiveWithAnyArgs().OrganizeAsync(default, default!, default!, default);

        up = comesBack;
        clock.Advance(TimeSpan.FromSeconds(10));
        await run.WaitAsync(TimeSpan.FromSeconds(30));

        var sort = (await queue.FindAsync(id))!;
        Assert.Equal(comesBack ? (SortStage.Sorted, null) : (SortStage.Failed, "Could not reach javinizer-go."), (sort.Stage, sort.Error));
        await sortService.Received(comesBack ? 1 : 0).OrganizeAsync(id, "/media", "job-1", Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task JavinizerNoLongerHasTheJob_FailsAtOnce()
    {
        var id = await DownloadAsync("ABCD-001");
        await queue.AddAsync(Request(id));
        sortService.PollJobAsync(id, Arg.Any<bool>(), Arg.Any<CancellationToken>()).Returns(new JavinizerBatchJobResult(false, null, "javinizer-go returned 404: Job not found", NotFound: true));

        await worker.RunNextAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(30));

        var sort = (await queue.FindAsync(id))!;
        Assert.Equal((SortStage.Failed, "javinizer-go no longer has this sorting job. Look up the movie again."), (sort.Stage, sort.Error));
        await sortService.DidNotReceiveWithAnyArgs().OrganizeAsync(default, default!, default!, default);
    }

    [Fact]
    public async Task TheDatabaseFails_TheQueueGoesOnAfterHalfAMinute()
    {
        var id = await DownloadAsync("ABCD-001");
        await queue.AddAsync(Request(id));
        var broken = true;
        var database = Substitute.For<IDbContextFactory<AppDbContext>>();
        database.CreateDbContextAsync(Arg.Any<CancellationToken>()).Returns(_ => broken ? throw new IOException("disk I/O error") : factory.CreateDbContextAsync());
        // Not read from the database, whose one connection the worker is using by then.
        var organizing = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        sortService.OrganizeAsync(id, Arg.Any<string>(), "job-1", Arg.Any<CancellationToken>()).Returns(_ =>
        {
            organizing.TrySetResult();
            return OperationResult.Ok();
        });
        var counting = new CountingClock(clock);
        using var looping = CreateWorker(database, counting);

        await looping.StartAsync(CancellationToken.None);
        await AssertWaitsOnTheClockAsync();
        clock.Advance(TimeSpan.FromSeconds(29));
        Assert.Equal(0, counting.WaitsOver);
        Assert.Single(database.ReceivedCalls());

        broken = false;
        clock.Advance(TimeSpan.FromSeconds(1));

        await organizing.Task.WaitAsync(TimeSpan.FromSeconds(30));
        await looping.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task Add_RefusesTwice_AndWithoutALookup()
    {
        var id = await DownloadAsync("ABCD-001");
        Assert.True((await queue.AddAsync(Request(id))).Success);
        Assert.False((await queue.AddAsync(Request(id))).Success);
        Assert.False((await queue.AddAsync(Request(await DownloadAsync("ABCD-002", jobId: null)))).Success);

        await worker.RunNextAsync(CancellationToken.None);
        Assert.True((await queue.AddAsync(Request(id))).Success); // sorted before: may be sorted again
    }

    /// <summary>Its sort page asks for it on purpose. Something that only checked it doesn't know what happened since.</summary>
    [Theory]
    [InlineData("sorted", "This download has already been sorted.")]
    [InlineData("removed", "This download is no longer in the queue.")]
    [InlineData("failed", "Sorting this download failed before. Look at the reason before you try again.")]
    public async Task Add_Unseen_RefusesWhatChangedSinceTheCheck(string change, string refusal)
    {
        var id = await DownloadAsync("ABCD-001");
        await using (var db = await factory.CreateDbContextAsync())
        {
            var download = await db.TorrentDownloads.SingleAsync();
            if (change == "sorted") download.SortedAt = DateTime.UtcNow;
            if (change == "removed") download.RemovedFromClientAt = DateTime.UtcNow;
            if (change == "failed") db.QueuedSorts.Add(new QueuedSort { TorrentDownloadId = id, JavinizerJobId = "job-1", Destination = "/media", Stage = SortStage.Failed, Error = "disk full" });
            await db.SaveChangesAsync();
        }

        Assert.Equal(OperationResult.Fail(refusal), await queue.AddAsync(Request(id) with { Unseen = true }));
        Assert.Equal(change == "failed" ? "disk full" : null, (await queue.FindAsync(id))?.Error);

        Assert.True((await queue.AddAsync(Request(id))).Success);
    }

    [Fact]
    public async Task GetUnfinished_LeavesOutTheSortedOnes()
    {
        foreach (var stage in Enum.GetValues<SortStage>())
        {
            var id = await DownloadAsync($"ABCD-00{(int)stage}");
            await factory.AddAsync(new QueuedSort { TorrentDownloadId = id, JavinizerJobId = "job-1", Destination = "/media", Stage = stage });
        }

        Assert.Equal(Enum.GetValues<SortStage>().Where(s => s != SortStage.Sorted), (await queue.GetUnfinishedAsync()).Select(s => s.Stage).Order());
    }

    [Fact]
    public async Task TakenOutByTheUser_IsLeftToThem_UntilTheyAddItAgain()
    {
        async Task<bool> SortByHandAsync(int id)
        {
            await using var db = factory.CreateDbContext();
            return await db.TorrentDownloads.Where(d => d.Id == id).Select(d => d.SortByHand).SingleAsync();
        }

        var id = await DownloadAsync("ABCD-001");
        await queue.AddAsync(Request(id));
        Assert.True((await queue.RemoveAsync(id)).Success);
        Assert.True(await SortByHandAsync(id));

        await queue.AddAsync(Request(id));
        Assert.False(await SortByHandAsync(id));

        // Being sorted, or not in the queue at all: nothing was taken out.
        await using (var db = await factory.CreateDbContextAsync())
        {
            await db.QueuedSorts.ExecuteUpdateAsync(s => s.SetProperty(q => q.Stage, SortStage.Organizing));
        }
        Assert.False((await queue.RemoveAsync(id)).Success);
        var other = await DownloadAsync("ABCD-002");
        Assert.False((await queue.RemoveAsync(other)).Success);
        Assert.False(await SortByHandAsync(id) || await SortByHandAsync(other));
    }

    [Fact]
    public async Task LookedUpAgainWhileWaiting_IsNotSortedUnseen()
    {
        var id = await DownloadAsync("ABCD-001");
        await queue.AddAsync(Request(id));
        await using (var db = await factory.CreateDbContextAsync())
        {
            await db.TorrentDownloads.ExecuteUpdateAsync(s => s.SetProperty(d => d.JavinizerBatchJobId, "job-2"));
        }

        await worker.RunNextAsync(CancellationToken.None);

        Assert.Equal(SortStage.Failed, (await queue.FindAsync(id))!.Stage);
        await sortService.DidNotReceiveWithAnyArgs().OrganizeAsync(default, default!, default!, default);
    }

    /// <summary>Only a sort that left the queue was taken care of. One that is still there wasn't sorted.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task LookedUpAgainWhileOrganizing_FailsUnlessTheSortLeftTheQueue(bool leftTheQueue)
    {
        var id = await DownloadAsync("ABCD-001");
        await queue.AddAsync(Request(id, delete: true));
        sortService.OrganizeAsync(id, "/media", "job-1", Arg.Any<CancellationToken>()).Returns(_ =>
        {
            using var db = factory.CreateDbContext();
            if (leftTheQueue) db.QueuedSorts.ExecuteDelete();
            return OperationResult.ChangedElsewhere("looked up again");
        });

        await worker.RunNextAsync(CancellationToken.None);

        var sort = await queue.FindAsync(id);
        Assert.Equal((leftTheQueue ? null : SortStage.Failed, leftTheQueue ? null : "looked up again"), (sort?.Stage, sort?.Error));
        Assert.Equal(!leftTheQueue, Assert.Single(activities.GetAll()).Activity.Failed);
        await sortService.DidNotReceiveWithAnyArgs().CleanupSourceAsync(default, default, default);
    }

    /// <summary>The other movies couldn't be looked up, so the download has no job to wait for.</summary>
    [Fact]
    public async Task LeftTheQueueWhileWaitingForJavinizer_StopsAtOnce()
    {
        var id = await DownloadAsync("ABCD-001");
        await queue.AddAsync(Request(id));
        sortService.PollJobAsync(id, Arg.Any<bool>(), Arg.Any<CancellationToken>()).Returns(_ =>
        {
            using var db = factory.CreateDbContext();
            db.QueuedSorts.ExecuteDelete();
            return new JavinizerBatchJobResult(false, null, "no job");
        });

        await worker.RunNextAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(5));

        Assert.False(Assert.Single(activities.GetAll()).Activity.Failed);
        await sortService.DidNotReceiveWithAnyArgs().OrganizeAsync(default, default!, default!, default);
    }

    [Fact]
    public async Task LookedUpAgainSinceTheReview_IsNotQueued()
    {
        var id = await DownloadAsync("ABCD-001", "job-2");

        Assert.False((await queue.AddAsync(Request(id))).Success);

        Assert.Null(await queue.FindAsync(id));
    }

    [Fact]
    public async Task Merge_RunsFirst_AndIsRecorded()
    {
        var id = await DownloadAsync("ABCD-001");
        await queue.AddAsync(Request(id, merge: true));
        sortService.OrganizeAsync(id, Arg.Any<string>(), "job-1", Arg.Any<CancellationToken>())
            .Returns(_ => File.Exists(MergedPath) ? OperationResult.Ok() : OperationResult.Fail("organized before the merge"));

        await worker.RunNextAsync(CancellationToken.None);

        Assert.Equal(SortStage.Sorted, (await queue.FindAsync(id))!.Stage);
        var merge = Assert.Single(await MergesAsync());
        Assert.Equal(30, merge.MergedSize);
        Assert.NotNull(merge.MergedAt);
        await mergeService.Received(1).MergeAsync(Arg.Is<VrMergeRequest>(r => r.CodeBase == "DEMO-1" && r.OutputFileName == "ABCD-001.mp4"), Arg.Any<IProgress<FfmpegProgress>?>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task MergedBeforeAFailedOrganize_IsNotMergedAgain()
    {
        var id = await DownloadAsync("ABCD-001");
        await queue.AddAsync(Request(id, merge: true));
        sortService.OrganizeAsync(id, Arg.Any<string>(), "job-1", Arg.Any<CancellationToken>()).Returns(OperationResult.Fail("no"), OperationResult.Ok(), OperationResult.Ok());
        await worker.RunNextAsync(CancellationToken.None);

        await queue.RetryAsync(id);
        await worker.RunNextAsync(CancellationToken.None);
        await queue.AddAsync(Request(id, merge: true));
        await worker.RunNextAsync(CancellationToken.None);

        Assert.Equal(SortStage.Sorted, (await queue.FindAsync(id))!.Stage);
        await mergeService.ReceivedWithAnyArgs(1).MergeAsync(default!, default, default);
    }

    [Fact]
    public async Task Merge_WhenTheNameIsTaken_OrAPartChanged_Fails()
    {
        var id = await DownloadAsync("ABCD-001");
        await queue.AddAsync(Request(id, merge: true));
        await File.WriteAllBytesAsync(MergedPath, new byte[5]);
        await worker.RunNextAsync(CancellationToken.None);
        Assert.Contains("already exists", (await queue.FindAsync(id))!.Error);

        File.Delete(MergedPath);
        await File.WriteAllBytesAsync(Path.Combine(folder, "p_1.mp4"), new byte[11]);
        await queue.RetryAsync(id);
        await worker.RunNextAsync(CancellationToken.None);
        Assert.Contains("changed", (await queue.FindAsync(id))!.Error);
        await sortService.DidNotReceiveWithAnyArgs().OrganizeAsync(default, default!, default!, default);
    }

    [Fact]
    public async Task CancelMerge_TakesTheSortOutOfTheQueue()
    {
        var id = await DownloadAsync("ABCD-001");
        await queue.AddAsync(Request(id, merge: true));
        var merging = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        mergeService.MergeAsync(Arg.Any<VrMergeRequest>(), Arg.Any<IProgress<FfmpegProgress>?>(), Arg.Any<CancellationToken>()).Returns(async call =>
        {
            merging.SetResult();
            await Task.Delay(Timeout.Infinite, call.Arg<CancellationToken>());
            return VrMergeResult.Failed("unreachable");
        });

        var run = worker.RunNextAsync(CancellationToken.None);
        await merging.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.False((await queue.RemoveAsync(id)).Success);
        Assert.True(queue.CancelMerge(id).Success);
        await run.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Null(await queue.FindAsync(id));
        // The plan stays, so that the sort can be added again.
        Assert.Null(Assert.Single(await MergesAsync()).MergedAt);
        Assert.False(queue.CancelMerge(id).Success);
    }

    [Fact]
    public async Task ShutdownDuringAMerge_StartsItOver()
    {
        var id = await DownloadAsync("ABCD-001");
        await queue.AddAsync(Request(id, merge: true));
        using var stopping = new CancellationTokenSource();
        var attempts = 0;
        mergeService.MergeAsync(Arg.Any<VrMergeRequest>(), Arg.Any<IProgress<FfmpegProgress>?>(), Arg.Any<CancellationToken>()).Returns(async call =>
        {
            if (++attempts > 1)
            {
                await File.WriteAllBytesAsync(MergedPath, new byte[30]);
                return VrMergeResult.Ok(MergedPath);
            }

            // The job runner is stopped before the worker is.
            stopping.CancelAfter(200);
            throw new OperationCanceledException();
        });

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => worker.RunNextAsync(stopping.Token));
        Assert.Equal(SortStage.Merging, (await queue.FindAsync(id))!.Stage);

        await worker.RunNextAsync(CancellationToken.None);
        Assert.Equal(SortStage.Sorted, (await queue.FindAsync(id))!.Stage);
        Assert.Equal(2, attempts);
    }

    [Theory]
    [InlineData(SortStage.Organizing, 1)]
    [InlineData(SortStage.Deleting, 0)]
    public async Task InterruptedSort_GoesOnBeforeTheWaitingOnes(SortStage stage, int organizeCalls)
    {
        int waiting = await DownloadAsync("ABCD-001"), interrupted = await DownloadAsync("ABCD-002");
        await queue.AddAsync(Request(waiting));
        await queue.AddAsync(Request(interrupted, delete: true));
        await using (var db = await factory.CreateDbContextAsync())
        {
            await db.QueuedSorts.Where(s => s.TorrentDownloadId == interrupted).ExecuteUpdateAsync(s => s.SetProperty(q => q.Stage, stage));
        }

        await worker.RunNextAsync(CancellationToken.None);

        Assert.Equal(SortStage.Sorted, (await queue.FindAsync(interrupted))!.Stage);
        Assert.Equal(SortStage.Waiting, (await queue.FindAsync(waiting))!.Stage);
        await sortService.Received(organizeCalls).OrganizeAsync(interrupted, "/media", "job-1", Arg.Any<CancellationToken>());
        await sortService.Received(1).CleanupSourceAsync(interrupted, null, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Delete_OnlyWhenChosen_AndSaysWhyItKeptTheDownload()
    {
        int kept = await DownloadAsync("ABCD-001"), refused = await DownloadAsync("ABCD-002");
        await queue.AddAsync(Request(kept, delete: true));
        await queue.SetDeleteAfterwardsAsync(kept, false);
        await queue.AddAsync(Request(refused, delete: true));
        sortService.CleanupSourceAsync(refused, Arg.Any<TorrentCleanupWarning?>(), Arg.Any<CancellationToken>()).Returns(new TorrentCleanupResult(false, "may be the only copy"));

        await worker.RunNextAsync(CancellationToken.None);
        await worker.RunNextAsync(CancellationToken.None);

        await sortService.DidNotReceive().CleanupSourceAsync(kept, Arg.Any<TorrentCleanupWarning?>(), Arg.Any<CancellationToken>());
        Assert.Null((await queue.FindAsync(kept))!.KeptReason);
        var sort = await queue.FindAsync(refused);
        Assert.Equal((SortStage.Sorted, "may be the only copy"), (sort!.Stage, sort.KeptReason));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Delete_CouldNotCheckRightNow_IsHandedToTheSync_AndCanStillBeUndone(bool throws)
    {
        var id = await DownloadAsync("ABCD-001");
        await using (var db = await factory.CreateDbContextAsync())
        {
            // OrganizeAsync does this, which is faked here. Long ago, so that the row isn't one sorted today.
            await db.TorrentDownloads.ExecuteUpdateAsync(s => s.SetProperty(d => d.SortedAt, DateTime.UtcNow.AddDays(-3)));
        }

        await queue.AddAsync(Request(id, delete: true));
        sortService.CleanupSourceAsync(id, Arg.Any<TorrentCleanupWarning?>(), Arg.Any<CancellationToken>()).Returns(_ =>
            throws ? throw new IOException("Input/output error") : TorrentCleanupResult.NotNow("qBittorrent timed out."));

        await worker.RunNextAsync(CancellationToken.None);

        var sort = (await queue.FindAsync(id))!;
        Assert.Equal((SortStage.Sorted, null), (sort.Stage, sort.KeptReason));
        await using (var db = await factory.CreateDbContextAsync())
        {
            await db.QueuedSorts.ExecuteUpdateAsync(s => s.SetProperty(q => q.FinishedAt, DateTime.UtcNow.AddDays(-3)));
        }

        // Still listed after midnight, although it has no seeding goal.
        var row = Assert.Single(await overview.GetAsync());
        Assert.Equal((SortQueueGroup.Seeding, true), (row.GroupFor(null), row.Download.DeleteWhenSeeded));
        Assert.Contains(throws ? "server log" : "qBittorrent timed out.", row.DeletionProblem);
        Assert.True(syncMemory.GetPostponedDeletion(id)!.NextAttempt > DateTime.UtcNow);

        Assert.True((await queue.SetDeleteAfterwardsAsync(id, false)).Success);
        Assert.Empty(await overview.GetAsync());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Delete_TurnedOffAtTheLastMoment_KeepsTheDownload(bool seeding)
    {
        var id = await DownloadAsync("ABCD-001");
        await queue.AddAsync(Request(id, delete: true) with { KeepSeeding = seeding ? new SeedRule { Tracker = "a.example", Days = 30 } : null });
        sortService.OrganizeAsync(id, Arg.Any<string>(), "job-1", Arg.Any<CancellationToken>()).Returns(_ =>
        {
            // By then the worker has read the choice.
            beforeChoiceIsUsed.Action = () => queue.SetDeleteAfterwardsAsync(id, false);
            return OperationResult.Ok();
        });

        await worker.RunNextAsync(CancellationToken.None);

        await sortService.DidNotReceiveWithAnyArgs().CleanupSourceAsync(default, default, default);
        var sort = (await queue.FindAsync(id))!;
        Assert.Equal((SortStage.Sorted, false, null), (sort.Stage, sort.DeleteAfterwards, sort.KeptReason));
        await using var db = await factory.CreateDbContextAsync();
        Assert.False((await db.TorrentDownloads.SingleAsync()).DeleteWhenSeeded);
    }

    [Fact]
    public async Task Delete_TurnedOffAfterItWasPassedOnForSeeding_KeepsTheDownload()
    {
        var id = await DownloadAsync("ABCD-001");
        await queue.AddAsync(Request(id, delete: true) with { KeepSeeding = new SeedRule { Tracker = "a.example", Days = 30 } });
        beforeChoiceIsUsed.Column = "KeptReason";
        sortService.OrganizeAsync(id, Arg.Any<string>(), "job-1", Arg.Any<CancellationToken>()).Returns(_ =>
        {
            // By then the download is marked, and only the end of the sort is left to save.
            beforeChoiceIsUsed.Action = async () =>
            {
                await using var marked = await factory.CreateDbContextAsync();
                Assert.True((await marked.TorrentDownloads.SingleAsync()).DeleteWhenSeeded);
                Assert.True((await queue.SetDeleteAfterwardsAsync(id, false)).Success);
            };
            return OperationResult.Ok();
        });

        await worker.RunNextAsync(CancellationToken.None);

        Assert.Null(beforeChoiceIsUsed.Action);
        await using var db = await factory.CreateDbContextAsync();
        Assert.False((await db.TorrentDownloads.SingleAsync()).DeleteWhenSeeded);
        Assert.Equal((SortStage.Sorted, null), ((await queue.FindAsync(id))!.Stage, (await queue.FindAsync(id))!.Error));
    }

    /// <summary>Runs <see cref="Action"/> once, right before an update that names <see cref="Column"/>: normally one that depends
    /// on whether the download is to be deleted.</summary>
    private sealed class BeforeChoiceIsUsed : DbCommandInterceptor
    {
        public Func<Task>? Action { get; set; }
        public string Column { get; set; } = "DeleteAfterwards";

        public override async ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command, CommandEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (Action is { } action && command.CommandText.Contains($"\"{Column}\"", StringComparison.Ordinal))
            {
                Action = null;
                await action();
            }

            return result;
        }
    }

    [Fact]
    public async Task Delete_WaitsForTheSeedingGoal_AndCanBeChangedUntilThen()
    {
        int seeding = await DownloadAsync("ABCD-001"), seeded = await DownloadAsync("ABCD-002");
        await using (var db = await factory.CreateDbContextAsync())
        {
            await db.TorrentDownloads.Where(d => d.Id == seeded).ExecuteUpdateAsync(s => s.SetProperty(d => d.Ratio, 6));
            // OrganizeAsync does this, which is faked here.
            await db.TorrentDownloads.ExecuteUpdateAsync(s => s.SetProperty(d => d.SortedAt, DateTime.UtcNow));
        }

        foreach (var id in new[] { seeding, seeded })
        {
            await queue.AddAsync(Request(id, delete: true) with { KeepSeeding = new SeedRule { Tracker = "A", Ratio = 5 } });
            await worker.RunNextAsync(CancellationToken.None);
        }

        await sortService.DidNotReceive().CleanupSourceAsync(seeding, Arg.Any<TorrentCleanupWarning?>(), Arg.Any<CancellationToken>());
        await sortService.Received(1).CleanupSourceAsync(seeded, Arg.Any<TorrentCleanupWarning?>(), Arg.Any<CancellationToken>());
        Assert.Equal(SortStage.Sorted, (await queue.FindAsync(seeding))!.Stage);
        Assert.Equal((5, true), await GoalAsync());
        Assert.True((await queue.SetDeleteAfterwardsAsync(seeding, false)).Success);
        Assert.Equal((5, false), await GoalAsync());

        async Task<(double?, bool)> GoalAsync()
        {
            await using var db = await factory.CreateDbContextAsync();
            var download = await db.TorrentDownloads.SingleAsync(d => d.Id == seeding);
            return (download.SeedRatio, download.DeleteWhenSeeded);
        }
    }

    [Fact]
    public async Task Add_KeepsTheMoviesAndTheLaterMerges_AndTakingItOutForgetsTheWaitingOnes()
    {
        var id = await DownloadAsync("ABCD-001");
        await factory.AddAsync(new TorrentDownloadMovie { TorrentDownloadId = id, MovieCode = "SMPL-001", SortedAt = DateTime.UtcNow });
        var merge = Request(id, merge: true).Merges[0];
        var request = new SortRequest(id, "job-1", "/media", false, [])
        {
            Movies = [new("ABCD-001", ["/dl/a.mp4"])],
            LeftOut = [new(null, ["/dl/ad.mp4"])],
            LaterMerges = [merge]
        };

        Assert.True((await queue.AddAsync(request)).Success);
        Assert.Equal([("ABCD-001", false), ("SMPL-001", false), ("", true)], await MoviesAsync());
        await worker.RunNextAsync(CancellationToken.None);

        Assert.True(Assert.Single(await MergesAsync()).Later);
        await mergeService.DidNotReceiveWithAnyArgs().MergeAsync(default!, default, default);

        var other = await DownloadAsync("ABCD-002");
        await queue.AddAsync(new SortRequest(other, "job-1", "/media", false, []) { Movies = [new("ABCD-002", ["/dl/b.mp4"])] });
        Assert.True((await queue.RemoveAsync(other)).Success);
        Assert.DoesNotContain(("ABCD-002", false), await MoviesAsync());
    }

    private async Task<List<(string, bool)>> MoviesAsync()
    {
        await using var db = await factory.CreateDbContextAsync();
        return [.. (await db.TorrentDownloadMovies.ToListAsync()).OrderBy(m => m.LeftOut).ThenBy(m => m.MovieCode, StringComparer.Ordinal).Select(m => (m.MovieCode, m.LeftOut))];
    }

    private string MergedPath => Path.Combine(folder, "ABCD-001.mp4");

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    // The goal chosen with the movies that are sorted.
    [InlineData(true, true)]
    public async Task Finish_CallsAPackSortedWithoutWhatIsLeftOut_AndDeletesItOnlyWhenAsked(bool delete, bool seeding)
    {
        var id = await DownloadAsync("ABCD-001");
        await using (var db = await factory.CreateDbContextAsync())
        {
            var download = await db.TorrentDownloads.SingleAsync();
            download.DeleteWhenSorted = true;
            if (seeding) download.SeedDays = 30;
            db.TorrentDownloadMovies.AddRange(
                new TorrentDownloadMovie { TorrentDownloadId = id, MovieCode = "ABCD-001", Files = ["/dl/a.mp4"], SortedAt = DateTime.UtcNow },
                new TorrentDownloadMovie { TorrentDownloadId = id, MovieCode = "WXYZ-001", Files = ["/dl/b.mp4"] });
            await db.SaveChangesAsync();
        }

        Assert.True((await queue.FinishAsync(Request(id, delete: delete) with { LeftOut = [new SortMovieRequest("WXYZ-001", ["/dl/b.mp4"])] })).Success);
        Assert.Equal(delete, await worker.RunNextAsync(CancellationToken.None));

        await sortService.DidNotReceiveWithAnyArgs().OrganizeAsync(default, default!, default!, default);
        await sortService.Received(delete && !seeding ? 1 : 0).CleanupSourceAsync(id, null, Arg.Any<CancellationToken>());
        await using var after = await factory.CreateDbContextAsync();
        var finished = await after.TorrentDownloads.SingleAsync();
        Assert.NotNull(finished.SortedAt);
        Assert.Equal((null, seeding), (finished.DeleteWhenSorted, finished.DeleteWhenSeeded));
        Assert.Equal(SortStage.Sorted, (await queue.FindAsync(id))!.Stage);
        Assert.Equal([("ABCD-001", false), ("WXYZ-001", true)], after.TorrentDownloadMovies.OrderBy(m => m.MovieCode).AsEnumerable().Select(m => (m.MovieCode, m.LeftOut)));
    }

    [Fact]
    public async Task Finish_IsRefused_WhenNothingWasSorted_OrTheJobChanged()
    {
        var id = await DownloadAsync("ABCD-001");

        Assert.False((await queue.FinishAsync(Request(id))).Success);
        await factory.AddAsync(new TorrentDownloadMovie { TorrentDownloadId = id, MovieCode = "ABCD-001", SortedAt = DateTime.UtcNow });
        Assert.False((await queue.FinishAsync(Request(id) with { JobId = "job-0" })).Success);

        await using var db = await factory.CreateDbContextAsync();
        Assert.Null((await db.TorrentDownloads.SingleAsync()).SortedAt);
        Assert.Empty(db.QueuedSorts);
    }

    private SortRequest Request(int id, bool merge = false, bool delete = false)
    {
        if (!merge) return new SortRequest(id, "job-1", "/media", delete, []);
        var parts = Enumerable.Range(1, 2).Select(i => Path.Combine(folder, $"p_{i}.mp4")).ToList();
        foreach (var part in parts) File.WriteAllBytes(part, new byte[10]);
        return new SortRequest(id, "job-1", "/media", delete, [new SortMergeRequest(MergedPath, "DEMO-1", [.. parts.Select(p => new VrFileEntry(p, Path.GetFileName(p), 10))])]);
    }

    private async Task<List<TorrentMerge>> MergesAsync()
    {
        await using var db = await factory.CreateDbContextAsync();
        return await db.TorrentMerges.Include(m => m.Parts).ToListAsync();
    }

    private async Task<int> DownloadAsync(string code, string? jobId = "job-1")
    {
        await using var db = await factory.CreateDbContextAsync();
        var download = new TorrentDownload { Movie = new Movie { Code = code }, MovieCode = code, JavinizerBatchJobId = jobId };
        db.TorrentDownloads.Add(download);
        await db.SaveChangesAsync();
        return download.Id;
    }
}
