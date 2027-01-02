using Javbuddy.Models;
using Javbuddy.Services.Api;
using Javbuddy.Services.Common;
using Javbuddy.Services.Infrastructure;
using Javbuddy.Services.Javinizer;
using Javbuddy.Services.QBittorrent;
using Javbuddy.Services.Torrents;
using Javbuddy.Services.Torrents.SortQueue;
using Javbuddy.Services.Torrents.SortWizard;
using Javbuddy.Services.VrMerge;
using Javbuddy.Tests.TestSupport;
using Microsoft.EntityFrameworkCore;
using NSubstitute;

namespace Javbuddy.Tests.Services.Api;

/// <summary>Looking up a download over MCP: the real checks on a real database. Only javinizer-go is fake.</summary>
public sealed class ApiSortLookupTests : IDisposable
{
    private const string Folder = "/nowhere/secret downloads/ABCD-123";

    private readonly TestDbContextFactory factory = TestDbContextFactory.WithConnectionPerContext();
    private readonly ITorrentSortService sortService = SortPageFixture.CreateSortService();
    private readonly ISortPlanService planService = SortPageFixture.CreatePlanService();
    private readonly SortReadinessTracker tracker = TestServices.SortReadinessTracker();
    private readonly TorrentQueueService queue;
    private readonly SortQueueService sorts;
    private readonly SortReadinessService readiness;
    private int lookups;

    public ApiSortLookupTests()
    {
        var qBittorrent = Substitute.For<IQBittorrentClient>();
        qBittorrent.GetTorrentsAsync(Arg.Any<CancellationToken>()).Returns(QBittorrentTorrentsResult.WithoutSettings());
        var signal = new SortQueueSignal();
        // Only a refresh uses the task launcher.
        queue = new TorrentQueueService(factory, qBittorrent, null!, TestServices.TorrentChangeNotifier(), new DatabaseMaintenanceGate(), signal, new TorrentSyncMemory(), TimeProvider.System);
        sorts = new SortQueueService(factory, Substitute.For<IVrMergeJobTracker>(), signal, TestServices.TorrentChangeNotifier(), TimeProvider.System);
        readiness = Create(SortPageFixture.Destinations);
        sortService.ScanAsync(default, default!, default, default).ReturnsForAnyArgs(new TorrentScanResult(true,
            [new FileInfoDto { Name = "ABCD-123.mp4", Path = $"{Folder}/ABCD-123.mp4", Size = 2_900_000_000, Matched = true, MovieId = "ABCD-123" }], null));
        // As the real one: the download gets the new job.
        planService.LookUpAsync(default, default!, default!, default).ReturnsForAnyArgs(async call =>
        {
            await SetJobAsync(call.ArgAt<int>(0), $"new-{Interlocked.Increment(ref lookups)}");
            return OperationResult.Ok();
        });
    }

    public void Dispose() => factory.Dispose();

    private SortReadinessService Create(Microsoft.Extensions.Configuration.IConfiguration configuration) =>
        new(factory, sortService, planService, sorts, SortPageFixture.CreatePathMapping(), tracker, TestServices.TorrentChangeNotifier(),
            new AutomaticSortSettingsService(factory, configuration, TestServices.TorrentChangeNotifier()));

    private async Task<int> SeedAsync(Action<TorrentDownload>? configure = null)
    {
        var download = new TorrentDownload { Movie = new Movie { Code = "ABCD-123" }, MovieCode = "ABCD-123", Status = TorrentDownloadStatus.Completed, ContentPath = Folder, AddedOutsideJavbuddy = true };
        configure?.Invoke(download);
        await factory.AddAsync(download);
        return download.Id;
    }

    private async Task SetJobAsync(int id, string jobId)
    {
        await using var db = await factory.CreateDbContextAsync();
        (await db.TorrentDownloads.SingleAsync(d => d.Id == id)).JavinizerBatchJobId = jobId;
        await db.SaveChangesAsync();
    }

    private async Task<string?> JobAsync(int id) => (await queue.FindAsync(id))!.JavinizerBatchJobId;

    private Task<ApiOutcome<DownloadLookup>> LookUpAsync(int id, SortReadinessService? service = null, CancellationToken ct = default) =>
        ApiSortOperations.LookUpAsync(id, queue, sorts, service ?? readiness, tracker, ct);

    private async Task<DownloadSortState?> StateAsync(int id) =>
        (await ApiDownloadOperations.GetQueueAsync(queue, sorts, tracker, CancellationToken.None)).Items.Single(i => i.Id == id).SortState;

    /// <summary>The download keeps its job and its state, and the error is of this kind and has no server path.</summary>
    private async Task<string> RefusedAsync(int id, ApiErrorKind kind)
    {
        var before = (await JobAsync(id), tracker.Get(id, await JobAsync(id)));

        var error = (await LookUpAsync(id)).Error;

        Assert.Equal(kind, error?.Kind);
        Assert.DoesNotContain("secret", error!.Message);
        Assert.Equal(before, (await JobAsync(id), tracker.Get(id, await JobAsync(id))));
        await sortService.DidNotReceiveWithAnyArgs().ScanAsync(default, default!, default, default);
        Assert.Equal(0, lookups);
        return error.Message;
    }

    [Fact]
    public async Task ADownloadNobodyLookedUp_IsLookedUp_AsInTheQueue_AndFollowed()
    {
        var id = await SeedAsync();
        Assert.Equal(DownloadSortState.NotLookedUp, await StateAsync(id));

        var outcome = await LookUpAsync(id);

        Assert.Equal(new DownloadLookup(id, "ABCD-123"), outcome.Value);
        await planService.Received(1).LookUpAsync(id, Arg.Is<IReadOnlyList<SortPlanMovie>>(p => p.Single().Files.Single().Name == "ABCD-123.mp4"), "/media/jav", Arg.Any<CancellationToken>());
        Assert.Equal(DownloadSortState.LookingUp, await StateAsync(id));
        // The background worker takes over from here.
        Assert.Equal((id, false), await tracker.NextAsync(CancellationToken.None));
        await sortService.DidNotReceiveWithAnyArgs().OrganizeAsync(default, default!, default!, default);
        Assert.Empty(await sorts.GetUnfinishedAsync());
    }

    /// <summary>The last check found that javinizer-go has lost the job.</summary>
    [Fact]
    public async Task AJobJavinizerNoLongerHas_IsLookedUpAgain()
    {
        var id = await SeedAsync(d => d.JavinizerBatchJobId = "lost");
        tracker.Set(id, new SortReadiness("lost", SortReadinessState.NotLookedUp, []));

        Assert.True((await LookUpAsync(id)).IsSuccess);

        Assert.Equal("new-1", await JobAsync(id));
    }

    /// <summary>Once it has begun, it goes on without the caller. javinizer-go would otherwise work on a job nobody knows.</summary>
    [Fact]
    public async Task ACallerWhoLeavesAfterTheStart_DoesntStopIt()
    {
        var id = await SeedAsync();
        using var caller = new CancellationTokenSource();
        sortService.ScanAsync(default, default!, default, default).ReturnsForAnyArgs(async call =>
        {
            await caller.CancelAsync();
            call.Arg<CancellationToken>().ThrowIfCancellationRequested();
            return new TorrentScanResult(true, [new FileInfoDto { Name = "ABCD-123.mp4", Path = $"{Folder}/ABCD-123.mp4", Size = 2_900_000_000, Matched = true, MovieId = "ABCD-123" }], null);
        });

        Assert.True((await LookUpAsync(id, ct: caller.Token)).IsSuccess);

        Assert.Equal("new-1", await JobAsync(id));
    }

    // ---- every other state ----

    [Fact]
    public async Task AnUnknownId_IsNotFound()
    {
        var error = (await LookUpAsync(987654)).Error;

        Assert.Equal((ApiErrorKind.NotFound, "No download has the id 987654."), (error?.Kind, error?.Message));
    }

    [Theory]
    [InlineData(SortReadinessState.LookingUp, ApiErrorKind.Conflict, "is being looked up already (sortState lookingUp). Follow it with get_download_queue. No other lookup was started.")]
    [InlineData(SortReadinessState.Ready, ApiErrorKind.Conflict, "is looked up already and ready to be sorted (sortState ready). No lookup was started.")]
    [InlineData(SortReadinessState.NeedsYou, ApiErrorKind.Unprocessable, "needs the user (sortState needsYou): No room in … folder. The user can review it in the web UI, under Activity > Queue. No lookup was started.")]
    [InlineData(SortReadinessState.Unavailable, ApiErrorKind.Conflict, "was looked up before, but it isn't known whether it can be sorted (sortState unavailable). No room in … folder. sort_download checks it again, and sorts it if it is ready. No lookup was started.")]
    public async Task OneThatIsLookedUp_IsLeftAlone_WithItsState(SortReadinessState state, ApiErrorKind kind, string says)
    {
        var id = await SeedAsync(d => d.JavinizerBatchJobId = "job-1");
        tracker.Set(id, new SortReadiness("job-1", state, state is SortReadinessState.NeedsYou or SortReadinessState.Unavailable ? [$"No room in {Folder}/sub folder"] : []));

        Assert.Equal($"Download {id} (ABCD-123) {says}", await RefusedAsync(id, kind));
    }

    [Theory]
    [InlineData(SamePersonAnswer.Alias, "Ask the user whether Sample B and Sample A are the same person. Only once they have confirmed it, add_actor_alias settles that")]
    [InlineData(SamePersonAnswer.Merge, "Ask the user whether the actors Sample B and Sample A are the same person. Only once they have confirmed it, merge_actors settles that")]
    [InlineData(SamePersonAnswer.InWebUi, "Only the user can answer whether Sample B and Sample A are the same person. The user can review it in the web UI, under Activity > Queue.")]
    public async Task OneThatWaitsOnAName_SaysHowThatIsSettled(SamePersonAnswer answer, string says)
    {
        var id = await SeedAsync(d => d.JavinizerBatchJobId = "job-1");
        tracker.Set(id, SortReadiness.NeedsYou("job-1", "Is Sample B the same person as Sample A?") with
        {
            ActorConflicts = [new SortActorConflict(1, "abcd-123", "ABCD-123", false, "Sample B", "Sample A", [JavinizerConflictResolution.AddAlias]) { Answer = answer }],
        });

        Assert.Contains(says, await RefusedAsync(id, ApiErrorKind.Unprocessable));
    }

    /// <summary>After a restart. Something may have been chosen on its sort page before.</summary>
    [Fact]
    public async Task OneNotCheckedSinceTheStart_IsLeftAlone()
    {
        var id = await SeedAsync(d => d.JavinizerBatchJobId = "job-1");

        Assert.Contains($"(sortState unavailable). {ApiMappers.SortNotChecked} sort_download checks it again, and sorts it if it is ready.", await RefusedAsync(id, ApiErrorKind.Conflict));
    }

    /// <summary>Its state is unavailable too, and the user can try it again.</summary>
    [Fact]
    public async Task OneWhoseLookupNeverStarted_IsLeftToTheUser()
    {
        var id = await SeedAsync();
        tracker.Set(id, new SortReadiness(null, SortReadinessState.Unavailable, ["refused"]));

        Assert.Equal($"The last try to look up download {id} (ABCD-123) failed (sortState unavailable). refused. {ApiMappers.SortLookupFailed} No lookup was started.", await RefusedAsync(id, ApiErrorKind.Conflict));
    }

    [Theory]
    [InlineData(SortStage.Waiting, ApiErrorKind.Conflict, "is in the sort queue, waiting for its turn (sortState queued)")]
    [InlineData(SortStage.Merging, ApiErrorKind.Conflict, "is being sorted right now (sortState sorting)")]
    [InlineData(SortStage.Organizing, ApiErrorKind.Conflict, "is being sorted right now (sortState sorting)")]
    [InlineData(SortStage.Deleting, ApiErrorKind.Conflict, "is being sorted right now (sortState sorting)")]
    [InlineData(SortStage.Failed, ApiErrorKind.Unprocessable, "needs the user (sortState needsYou): disk full.")]
    public async Task OneInTheSortQueue_IsLeftAlone(SortStage stage, ApiErrorKind kind, string says)
    {
        var id = await SeedAsync(d => d.JavinizerBatchJobId = "job-1");
        await factory.AddAsync(new QueuedSort { TorrentDownloadId = id, JavinizerJobId = "job-1", Destination = "/media/jav", Stage = stage, Error = stage == SortStage.Failed ? "disk full" : null });

        Assert.Contains(says, await RefusedAsync(id, kind));
    }

    [Theory]
    [InlineData(TorrentDownloadStatus.Queued, ApiErrorKind.Conflict, "hasn't finished downloading, so its movie can't be looked up yet.")]
    [InlineData(TorrentDownloadStatus.Downloading, ApiErrorKind.Conflict, "hasn't finished downloading, so its movie can't be looked up yet.")]
    [InlineData(TorrentDownloadStatus.Error, ApiErrorKind.Unprocessable, "has an error, so its movie can't be looked up: missing files.")]
    public async Task OneThatIsNotFinished_IsLeftAlone(TorrentDownloadStatus status, ApiErrorKind kind, string says)
    {
        var id = await SeedAsync(d => (d.Status, d.ErrorMessage) = (status, status == TorrentDownloadStatus.Error ? "missing files" : null));

        Assert.Contains(says, await RefusedAsync(id, kind));
    }

    [Fact]
    public async Task OneThatLeftTheQueue_SaysSo()
    {
        var sorted = await SeedAsync(d => d.SortedAt = DateTime.UtcNow);
        Assert.Contains("was already sorted and is in the download history", await RefusedAsync(sorted, ApiErrorKind.Conflict));

        await using (var db = await factory.CreateDbContextAsync())
        {
            var download = await db.TorrentDownloads.SingleAsync();
            (download.SortedAt, download.Status, download.RemovedFromClientAt) = (null, TorrentDownloadStatus.Removed, DateTime.UtcNow);
            await db.SaveChangesAsync();
        }

        Assert.Contains("was removed from the queue", await RefusedAsync(sorted, ApiErrorKind.Conflict));
    }

    // ---- a lookup that can't start ----

    [Fact]
    public async Task WhenJavinizerIsDown_ItSaysSo_AndTheQueueDoesToo()
    {
        var id = await SeedAsync();
        sortService.ScanAsync(default, default!, default, default).ReturnsForAnyArgs(new TorrentScanResult(false, null, $"refused, see '{Folder}/log'"));
        sortService.GetScrapersAsync(default).ReturnsForAnyArgs(new JavinizerScrapersResult(false, null, "refused"));

        var error = (await LookUpAsync(id)).Error!;

        Assert.Equal(ApiErrorKind.BadGateway, error.Kind);
        Assert.Equal($"Download {id} (ABCD-123) couldn't be looked up (sortState unavailable). refused, see '…'. {ApiMappers.SortLookupFailed} No lookup was started.", error.Message);
        Assert.Equal(DownloadSortState.Unavailable, await StateAsync(id));
    }

    [Fact]
    public async Task WhenTheFilesAreUnclear_OrThereIsNoDestination_TheUserHasToHelp()
    {
        var id = await SeedAsync();
        var noDestination = (await LookUpAsync(id, Create(TestConfig.Empty))).Error!;
        Assert.Equal(ApiErrorKind.Unprocessable, noDestination.Kind);
        // That is an environment variable, which the web UI can't set.
        Assert.Equal($"Download {id} (ABCD-123) needs the user (sortState needsYou): Javbuddy doesn't know where to sort to. Set the Javinizer__DestinationAliases environment variables first. No lookup was started.", noDestination.Message);

        var unclear = await SeedAsync(d => (d.MovieCode, d.Movie) = ("ABCD-002", new Movie { Code = "ABCD-002" }));
        sortService.ScanAsync(default, default!, default, default).ReturnsForAnyArgs(new TorrentScanResult(true, [], null));
        var error = (await LookUpAsync(unclear)).Error!;
        Assert.Equal(ApiErrorKind.Unprocessable, error.Kind);
        Assert.Contains("needs the user (sortState needsYou): No video found in this download. The user can review it in the web UI", error.Message);
        Assert.Equal(DownloadSortState.NeedsYou, await StateAsync(unclear));
        Assert.Equal(0, lookups);
    }

    // ---- races ----

    /// <summary>Holds the first scan until <paramref name="meanwhile"/> is done.</summary>
    private void HoldScan(Func<Task> meanwhile, TaskCompletionSource scanning)
    {
        sortService.ScanAsync(default, default!, default, default).ReturnsForAnyArgs(async _ =>
        {
            scanning.TrySetResult();
            await meanwhile();
            return new TorrentScanResult(true, [new FileInfoDto { Name = "ABCD-123.mp4", Path = $"{Folder}/ABCD-123.mp4", Size = 2_900_000_000, Matched = true, MovieId = "ABCD-123" }], null);
        });
    }

    /// <param name="inTheQueue">The second one is Look up in the web UI, otherwise another call of the tool.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TwoAtOnce_StartOneLookup(bool inTheQueue)
    {
        var id = await SeedAsync();
        var scanning = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        HoldScan(() => release.Task, scanning);

        var first = Task.Run(() => LookUpAsync(id));
        await scanning.Task.WaitAsync(TimeSpan.FromSeconds(30));
        // Runs up to where it waits for the first one, or close to it: either way only one may start.
        var page = inTheQueue ? readiness.PrepareAsync(id) : null;
        var second = inTheQueue ? null : LookUpAsync(id);
        await Task.Delay(200);
        release.SetResult();

        Assert.True((await first).IsSuccess);
        if (page is not null) Assert.Equal(("new-1", SortReadinessState.LookingUp), ((await page).JobId, (await page).State));
        if (second is not null)
        {
            var refused = (await second).Error!;
            Assert.Equal(ApiErrorKind.Conflict, refused.Kind);
            Assert.Contains("is being looked up already (sortState lookingUp)", refused.Message);
        }
        Assert.Equal(1, lookups);
        Assert.Equal("new-1", await JobAsync(id));
    }

    /// <summary>The user started it on the sort page with the files they chose, while the tool was still looking for files.</summary>
    [Fact]
    public async Task ALookupStartedOnTheSortPageMeanwhile_Stays()
    {
        var id = await SeedAsync();
        HoldScan(() => SetJobAsync(id, "the user's"), new TaskCompletionSource());

        Assert.Equal(new DownloadLookup(id, "ABCD-123"), (await LookUpAsync(id)).Value);

        Assert.Equal("the user's", await JobAsync(id));
        Assert.Equal(0, lookups);
        Assert.Equal(DownloadSortState.LookingUp, await StateAsync(id));
        Assert.Equal((id, false), await tracker.NextAsync(CancellationToken.None));
    }
}
