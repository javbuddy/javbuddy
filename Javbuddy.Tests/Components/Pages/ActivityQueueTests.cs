using Bunit;
using Javbuddy.Components.Pages;
using Javbuddy.Data;
using Javbuddy.Models;
using Javbuddy.Services.Common;
using Javbuddy.Services.Infrastructure;
using Javbuddy.Services.Javinizer;
using Javbuddy.Services.QBittorrent;
using Javbuddy.Services.Tasks;
using Javbuddy.Services.Torrents;
using Javbuddy.Services.Torrents.SortQueue;
using Javbuddy.Services.VrMerge;
using Javbuddy.Tests.TestSupport;
using Microsoft.AspNetCore.Components;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;
using NSubstitute;

namespace Javbuddy.Tests.Components.Pages;

/// <summary>Activity &gt; Queue: which group a download is in, what its row offers, and the bulk actions.</summary>
public class ActivityQueueTests : InteractiveBunitContext
{
    private readonly FakeTimeProvider clock = new(DateTimeOffset.UtcNow);
    private readonly IQBittorrentClient qbittorrent = Substitute.For<IQBittorrentClient>();
    private readonly ISortQueueService sortQueue = Substitute.For<ISortQueueService>();
    private readonly ISortReadinessService readiness = Substitute.For<ISortReadinessService>();
    private readonly SortReadinessTracker tracker = TestServices.SortReadinessTracker();
    private readonly TorrentSyncMemory syncMemory = new();

    private TestDbContextFactory SetUpServices(ITorrentQueueService? queue = null)
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        var factory = TestDbContextFactory.ForComponents();
        Services.AddSingleton<IDbContextFactory<AppDbContext>>(factory);
        Services.AddSingleton(TestServices.TorrentChangeNotifier());
        Services.AddSingleton<TimeProvider>(clock);
        Services.AddSingleton(qbittorrent);
        Services.AddSingleton<ScheduledTaskRunTracker>();
        Services.AddSingleton(Substitute.For<ILogger<BackgroundJobRunner>>());
        Services.AddSingleton<DatabaseMaintenanceGate>();
        Services.AddSingleton<BackgroundJobRunner>();
        Services.AddSingleton<ScheduledTaskLauncher>();
        Services.AddSingleton(sortQueue);
        Services.AddSingleton(readiness);
        Services.AddSingleton(tracker);
        Services.AddSingleton(Substitute.For<IVrMergeJobTracker>());
        Services.AddSingleton<SortQueueSignal>();
        Services.AddScoped<ISortQueueOverviewService, SortQueueOverviewService>();
        Services.AddSingleton(syncMemory);
        if (queue is null) Services.AddScoped<ITorrentQueueService, TorrentQueueService>();
        else Services.AddSingleton(queue);
        return factory;
    }

    // Deliberately no Hash by default: the live-poll loop skips qBittorrent entirely when no row has one.
    private static TorrentDownload SeedTorrent(TestDbContextFactory factory, TorrentDownloadStatus status, string? hash = null, string? code = null, string? jobId = null, SortStage? stage = null, Action<QueuedSort>? configure = null)
    {
        using var db = factory.CreateDbContext();
        code ??= $"AAA-{status}";
        var download = new TorrentDownload
        {
            Movie = new Movie { Code = code, Status = MovieStatus.Missing },
            MovieCode = code,
            ReleaseTitle = $"{status} Release",
            Status = status,
            Hash = hash,
            JavinizerBatchJobId = jobId,
        };
        db.TorrentDownloads.Add(download);
        if (stage is not null)
        {
            var sort = new QueuedSort { TorrentDownload = download, Stage = stage.Value, JavinizerJobId = jobId ?? "job", Destination = "/media" };
            configure?.Invoke(sort);
            db.QueuedSorts.Add(sort);
        }

        db.SaveChanges();
        return download;
    }

    private static AngleSharp.Dom.IElement Group(IRenderedComponent<ActivityQueue> cut, SortQueueGroup group) =>
        cut.Find($".queue-group-{group.ToString().ToLowerInvariant()}");

    private static AngleSharp.Dom.IElement Button(IRenderedComponent<ActivityQueue> cut, string text) =>
        cut.FindAll("button").First(b => b.TextContent.Trim() == text);

    [Fact]
    public void UntilTheQueueLoads_RowsStandAsSlots_NotQueueIsEmpty()
    {
        using var factory = SetUpServices();
        var pending = new TaskCompletionSource<List<SortQueueRow>>();
        var overview = Substitute.For<ISortQueueOverviewService>();
        overview.GetAsync(Arg.Any<CancellationToken>()).Returns(pending.Task);
        Services.AddSingleton(overview);

        var cut = Render<ActivityQueue>();

        Assert.NotEmpty(cut.FindAll(".queue-groups[aria-busy] .skeleton"));
        Assert.True(Button(cut, "Refresh").HasAttribute("disabled"));
        Assert.DoesNotContain("Queue is empty", cut.Markup);

        pending.SetResult([]);

        cut.WaitForAssertion(() => Assert.Contains("Queue is empty", cut.Markup));
        Assert.Empty(cut.FindAll(".skeleton"));
        Assert.False(Button(cut, "Refresh").HasAttribute("disabled"));
    }

    [Fact]
    public void APackSortedInPart_SaysWhatIsLeft()
    {
        using var factory = SetUpServices();
        var pack = SeedTorrent(factory, TorrentDownloadStatus.Completed, jobId: "job-1");
        using (var db = factory.CreateDbContext())
        {
            db.TorrentDownloadMovies.Add(new TorrentDownloadMovie { TorrentDownloadId = pack.Id, MovieCode = "SMPL-001", SortedAt = DateTime.UtcNow });
            db.SaveChanges();
        }
        Services.GetRequiredService<SortReadinessTracker>().Set(pack.Id, new SortReadiness("job-1", SortReadinessState.Ready, []) { Movies = [new SortMovieRequest("SMPL-002", ["/dl/2.mp4"])] });

        var cut = Render<ActivityQueue>();

        Assert.Contains("1 movie of this download is sorted. Left: SMPL-002", Group(cut, SortQueueGroup.Ready).TextContent);
    }

    [Fact]
    public void ThePrerender_HandsOverTheRows_WithOnlyWhatThePageAndLivePollUse()
    {
        Interactive = false;
        using var factory = SetUpServices();
        qbittorrent.GetExternalUrlAsync(Arg.Any<CancellationToken>()).Returns("http://qbit.local:8080");
        var seeded = SeedTorrent(factory, TorrentDownloadStatus.Downloading, hash: "abc");
        using (var db = factory.CreateDbContext())
        {
            var stored = db.TorrentDownloads.Single(d => d.Id == seeded.Id);
            stored.ErrorMessage = "stalled";
            db.SaveChanges();
        }

        var cut = Render<ActivityQueue>();

        var handedOver = CompressedJson.FromBytes<ActivityQueue.QueueFirstScreen>(cut.Instance.PrerenderedFirstScreen!)!;
        Assert.Equal("http://qbit.local:8080", handedOver.QBittorrentUrl);
        var row = Assert.Single(handedOver.Rows).Download;
        Assert.Equal(("abc", TorrentDownloadStatus.Downloading, "Downloading Release"), (row.Hash, row.Status, row.ReleaseTitle));
        Assert.Null(row.ErrorMessage);
    }

    /// <summary>A queue that isn't handed over is replaced by loading slots for a moment each time the page opens.</summary>
    [Fact]
    public void ALongQueueOfJapaneseTitles_IsHandedOver_AndShownWithoutLoadingItAgain()
    {
        const int count = 100;
        // As varied as real titles, so that they don't compress better than those do.
        var random = new Random(1);
        List<SortQueueRow> rows = [.. Enumerable.Range(1, count).Select(id => new SortQueueRow(
            new TorrentDownload { Id = id, MovieCode = $"ABCD-{id:000}", ReleaseTitle = $"ABCD-{id:000} 1080p", Hash = Guid.NewGuid().ToString("N"), Status = TorrentDownloadStatus.Seeding },
            string.Concat(Enumerable.Range(0, 60).Select(_ => (char)random.Next(0x4E00, 0x6000))), null, null))];
        using var factory = SetUpServices();
        var overview = Substitute.For<ISortQueueOverviewService>();
        overview.GetAsync(Arg.Any<CancellationToken>()).Returns(rows);
        Services.AddSingleton(overview);
        Interactive = false;
        var handedOver = Render<ActivityQueue>().Instance.PrerenderedFirstScreen;
        Assert.NotNull(handedOver);
        overview.ClearReceivedCalls();

        Interactive = true;
        ComponentFactories.Add(() => new ActivityQueue { PrerenderedFirstScreen = handedOver });
        var cut = Render<ActivityQueue>();

        Assert.Equal(count, cut.FindAll(".queue-row").Count);
        overview.DidNotReceiveWithAnyArgs().GetAsync(default);
    }

    [Fact]
    public void EachDownload_IsInTheGroupOfWhatHasToHappenNext()
    {
        using var factory = SetUpServices();
        SeedTorrent(factory, TorrentDownloadStatus.Completed, code: "ABCD-001", jobId: "j1", stage: SortStage.Organizing, configure: s => s.Position = 1);
        SeedTorrent(factory, TorrentDownloadStatus.Completed, code: "ABCD-002", jobId: "j2", stage: SortStage.Waiting, configure: s => s.Position = 2);
        SeedTorrent(factory, TorrentDownloadStatus.Completed, code: "ABCD-003", jobId: "j3", stage: SortStage.Failed, configure: s => s.Error = "disk full");
        var unclear = SeedTorrent(factory, TorrentDownloadStatus.Seeding, code: "ABCD-004", jobId: "j4");
        var ready = SeedTorrent(factory, TorrentDownloadStatus.Completed, code: "ABCD-005", jobId: "j5");
        SeedTorrent(factory, TorrentDownloadStatus.Downloading, code: "ABCD-006");
        SeedTorrent(factory, TorrentDownloadStatus.Completed, code: "ABCD-007");
        SeedTorrent(factory, TorrentDownloadStatus.Completed, code: "ABCD-008", jobId: "j8", stage: SortStage.Sorted, configure: s =>
        {
            s.FinishedAt = clock.GetUtcNow().UtcDateTime;
            s.KeptReason = "bonus.mp4 isn't in your library";
        });
        tracker.Set(unclear.Id, SortReadiness.NeedsYou("j4", "No actresses.", "No maker / studio."));
        tracker.Set(ready.Id, new SortReadiness("j5", SortReadinessState.Ready, []));

        var cut = Render<ActivityQueue>();

        var sorting = Group(cut, SortQueueGroup.Sorting).TextContent;
        Assert.True(sorting.IndexOf("ABCD-001", StringComparison.Ordinal) < sorting.IndexOf("ABCD-002", StringComparison.Ordinal));
        Assert.Contains("Moving the files", sorting);
        Assert.Contains("Next", sorting);
        var needsYou = Group(cut, SortQueueGroup.NeedsYou).TextContent;
        Assert.Contains("disk full", needsYou);
        Assert.Contains("No actresses.", needsYou);
        Assert.Contains("and 1 more", needsYou);
        Assert.Contains("ABCD-005", Group(cut, SortQueueGroup.Ready).TextContent);
        Assert.Contains("Add to queue", Group(cut, SortQueueGroup.Ready).TextContent);
        var notReady = Group(cut, SortQueueGroup.NotReady);
        Assert.Contains("ABCD-006", notReady.TextContent);
        // Only the finished one can be looked up or opened.
        Assert.Single(notReady.QuerySelectorAll("button"), b => b.TextContent == "Look up");
        Assert.Single(notReady.QuerySelectorAll("a.btn"));
        Assert.Contains("Download kept: bonus.mp4 isn't in your library", Group(cut, SortQueueGroup.SortedToday).TextContent);
    }

    [Fact]
    public async Task OpeningThePage_ChecksTheLookedUpDownloads_AndShowsTheResultAsItArrives()
    {
        using var factory = SetUpServices();
        SeedTorrent(factory, TorrentDownloadStatus.Completed, code: "ABCD-001");
        var lookedUp = SeedTorrent(factory, TorrentDownloadStatus.Completed, code: "ABCD-002", jobId: "j2");

        var cut = Render<ActivityQueue>();

        Assert.Contains("Checking…", Group(cut, SortQueueGroup.NotReady).TextContent);
        Assert.Equal(lookedUp.Id, await tracker.NextAsync(new CancellationTokenSource(TimeSpan.FromSeconds(5)).Token));
        tracker.Set(lookedUp.Id, new SortReadiness("j2", SortReadinessState.Ready, []));
        cut.WaitForAssertion(() => Assert.Contains("ABCD-002", Group(cut, SortQueueGroup.Ready).TextContent));
        Assert.Contains("Quick sort", Group(cut, SortQueueGroup.Ready).TextContent);
    }

    [Fact]
    public async Task SortSelected_QueuesOnlyTheReadyOnes_AndSaysWhyOneWasRefused()
    {
        using var factory = SetUpServices();
        var first = SeedTorrent(factory, TorrentDownloadStatus.Completed, code: "ABCD-001", jobId: "j1");
        var second = SeedTorrent(factory, TorrentDownloadStatus.Completed, code: "ABCD-002", jobId: "j2");
        var downloading = SeedTorrent(factory, TorrentDownloadStatus.Downloading, code: "ABCD-003");
        foreach (var (id, job) in new[] { (first.Id, "j1"), (second.Id, "j2") }) tracker.Set(id, new SortReadiness(job, SortReadinessState.Ready, []));
        readiness.SortAsync(first.Id, Arg.Any<CancellationToken>()).Returns(OperationResult.Ok());
        readiness.SortAsync(second.Id, Arg.Any<CancellationToken>()).Returns(OperationResult.Fail("No actresses."));
        var cut = Render<ActivityQueue>();
        Assert.True(Button(cut, "Sort selected").HasAttribute("disabled"));

        await cut.Find("input[aria-label='Select all: Ready to sort']").ChangeAsync(new ChangeEventArgs { Value = true });
        await cut.Find("input[aria-label='Select ABCD-003']").ChangeAsync(new ChangeEventArgs { Value = true });
        await Button(cut, "Sort 2 selected").ClickAsync();

        await readiness.Received(1).SortAsync(first.Id, Arg.Any<CancellationToken>());
        await readiness.DidNotReceive().SortAsync(downloading.Id, Arg.Any<CancellationToken>());
        Assert.Contains("ABCD-002: No actresses.", cut.Find("div.alert-danger").TextContent);
    }

    [Fact]
    public async Task AnActorConflictThatIsTheOnlyQuestion_IsAnsweredInTheRow()
    {
        using var factory = SetUpServices();
        var download = SeedTorrent(factory, TorrentDownloadStatus.Completed, jobId: "j1");
        var conflict = new SortActorConflict(7, "abcd00123", "ABCD-123", false, "B. Example", "B. Sample", [JavinizerConflictResolution.AddAlias]);
        tracker.Set(download.Id, SortReadiness.NeedsYou("j1", "Is B. Example the same person as B. Sample?") with { ActorConflict = conflict });
        readiness.ConfirmSamePersonAsync(download.Id, conflict, Arg.Any<CancellationToken>()).Returns(OperationResult.Ok());
        var cut = Render<ActivityQueue>();

        await Button(cut, "Same person").ClickAsync();

        await readiness.Received(1).ConfirmSamePersonAsync(download.Id, conflict, Arg.Any<CancellationToken>());
        Assert.Empty(cut.FindAll("div.alert-danger"));
    }

    [Fact]
    public async Task QueuedSorts_CanBeReordered_TakenOut_AndSetToDelete()
    {
        using var factory = SetUpServices();
        SeedTorrent(factory, TorrentDownloadStatus.Completed, code: "ABCD-001", jobId: "j1", stage: SortStage.Merging, configure: s => s.Position = 1);
        SeedTorrent(factory, TorrentDownloadStatus.Completed, code: "ABCD-002", jobId: "j2", stage: SortStage.Waiting, configure: s => s.Position = 2);
        var last = SeedTorrent(factory, TorrentDownloadStatus.Completed, code: "ABCD-003", jobId: "j3", stage: SortStage.Waiting, configure: s => s.Position = 3);
        sortQueue.MoveAsync(default, default).ReturnsForAnyArgs(OperationResult.Ok());
        sortQueue.RemoveAsync(default).ReturnsForAnyArgs(OperationResult.Fail("This download is being sorted right now."));
        sortQueue.SetDeleteAfterwardsAsync(default, default).ReturnsForAnyArgs(OperationResult.Ok());
        var cut = Render<ActivityQueue>();

        // The running sort stays first.
        Assert.True(cut.Find("button[aria-label='Move ABCD-002 up']").HasAttribute("disabled"));
        Assert.True(cut.Find("button[aria-label='Move ABCD-003 down']").HasAttribute("disabled"));
        await cut.Find("button[aria-label='Move ABCD-003 up']").ClickAsync();
        await cut.FindAll(".queue-row-delete input")[2].ChangeAsync(new ChangeEventArgs { Value = true });
        await cut.FindAll("button").Last(b => b.TextContent == "Remove from queue").ClickAsync();

        await sortQueue.Received(1).MoveAsync(last.Id, -1, Arg.Any<CancellationToken>());
        await sortQueue.Received(1).SetDeleteAfterwardsAsync(last.Id, true, Arg.Any<CancellationToken>());
        Assert.Contains("being sorted right now", cut.Find("div.alert-danger").TextContent);
    }

    [Theory]
    [InlineData(TorrentDownloadStatus.Downloading, true)]
    [InlineData(TorrentDownloadStatus.Queued, true)]
    [InlineData(TorrentDownloadStatus.Seeding, false)]
    [InlineData(TorrentDownloadStatus.Completed, false)]
    [InlineData(TorrentDownloadStatus.Error, false)]
    public void NeedsLivePoll_OnlyForRowsStillDownloading(TorrentDownloadStatus status, bool expected)
    {
        var row = new TorrentDownload { Status = status, Hash = "abc" };

        Assert.Equal(expected, ActivityQueue.NeedsLivePoll([row]));
    }

    [Fact]
    public void NeedsLivePoll_FalseWithoutHashOrOnceFullyDownloaded()
    {
        Assert.False(ActivityQueue.NeedsLivePoll([new TorrentDownload { Status = TorrentDownloadStatus.Downloading }]));
        Assert.False(ActivityQueue.NeedsLivePoll([new TorrentDownload { Status = TorrentDownloadStatus.Downloading, Hash = "abc", Progress = 1 }]));
        Assert.True(ActivityQueue.NeedsLivePoll([new TorrentDownload { Status = TorrentDownloadStatus.Downloading, Hash = "abc", Progress = 0.4 }]));
    }

    [Fact]
    public async Task SeedingOnlyQueue_DoesNotPollQBittorrent()
    {
        using var factory = SetUpServices();
        SeedTorrent(factory, TorrentDownloadStatus.Seeding, hash: "abc");

        var cut = Render<ActivityQueue>();
        clock.Advance(TimeSpan.FromSeconds(4));
        await cut.InvokeAsync(() => { });
        clock.Advance(TimeSpan.FromSeconds(4));
        await cut.InvokeAsync(() => { });

        await qbittorrent.DidNotReceiveWithAnyArgs().GetTorrentsAsync(default);
    }

    [Fact]
    public async Task DownloadingRow_IsPolledEveryTick()
    {
        using var factory = SetUpServices();
        SeedTorrent(factory, TorrentDownloadStatus.Downloading, hash: "abc");
        qbittorrent.GetTorrentsAsync(Arg.Any<CancellationToken>()).Returns(new QBittorrentTorrentsResult(true, []));

        var cut = Render<ActivityQueue>();
        clock.Advance(TimeSpan.FromSeconds(4));

        await cut.WaitForAssertionAsync(() => qbittorrent.Received(1).GetTorrentsAsync(Arg.Any<CancellationToken>()));
    }

    private static ITorrentQueueService FailingQueue()
    {
        var queue = Substitute.For<ITorrentQueueService>();
        queue.RefreshAsync(Arg.Any<CancellationToken>()).Returns(Task.FromException<bool>(new InvalidOperationException("reload failed")));
        queue.RemoveAsync(Arg.Any<IReadOnlyCollection<int>>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromException<TorrentQueueRemovalResult>(new InvalidOperationException("remove failed")));
        return queue;
    }

    [Fact]
    public async Task Refresh_ThatThrows_ReleasesTheButton()
    {
        using var factory = SetUpServices(FailingQueue());
        var cut = Render<ActivityQueue>();

        await Button(cut, "Refresh").ClickAsync();

        Assert.False(Button(cut, "Refresh").HasAttribute("disabled"));
        Assert.Contains("reload failed", cut.Find("div.alert-danger").TextContent);
    }

    [Fact]
    public async Task RemoveSelected_ThatThrows_ReleasesTheButton()
    {
        var queue = FailingQueue();
        using var factory = SetUpServices(queue);
        SeedTorrent(factory, TorrentDownloadStatus.Completed, code: "ABCD-001");
        var cut = Render<ActivityQueue>();
        await cut.Find("input[aria-label='Select ABCD-001']").ChangeAsync(new ChangeEventArgs { Value = true });

        await Button(cut, "Remove 1 selected…").ClickAsync();
        await queue.DidNotReceiveWithAnyArgs().RemoveAsync(default!, default);
        Assert.Contains("The downloaded files stay on disk.", cut.Find(".delete-confirm-message").TextContent);
        await Button(cut, "Remove torrent").ClickAsync();

        Assert.False(Button(cut, "Remove 1 selected…").HasAttribute("disabled"));
    }

    [Fact]
    public async Task RemoveSelected_WhenQBittorrentDidNotRemoveATorrent_ShowsTheError()
    {
        var queue = FailingQueue();
        using var factory = SetUpServices(queue);
        var download = SeedTorrent(factory, TorrentDownloadStatus.Completed, code: "ABCD-001");
        queue.RemoveAsync(Arg.Any<IReadOnlyCollection<int>>(), Arg.Any<CancellationToken>())
            .Returns(new TorrentQueueRemovalResult([], [new TorrentQueueRemovalFailure(download.Id, "timed out")]));
        var cut = Render<ActivityQueue>();
        await cut.Find("input[aria-label='Select ABCD-001']").ChangeAsync(new ChangeEventArgs { Value = true });

        await Button(cut, "Remove 1 selected…").ClickAsync();
        await queue.DidNotReceiveWithAnyArgs().RemoveAsync(default!, default);
        Assert.Contains("The downloaded files stay on disk.", cut.Find(".delete-confirm-message").TextContent);
        await Button(cut, "Remove torrent").ClickAsync();

        Assert.Contains("didn't remove 1 of 1", cut.Find("div.alert-danger").TextContent);
    }

    [Fact]
    public void TheHandedOverFirstScreen_RoundTripsThroughJson()
    {
        var download = new TorrentDownload { Id = 4, MovieId = 5, MovieCode = "ABCD-001", ReleaseTitle = "ABCD-001 4K", Status = TorrentDownloadStatus.Queued, Progress = 0.5 };
        var screen = new ActivityQueue.QueueFirstScreen("http://qbittorrent:8080",
            [new SortQueueRow(download, "Title", "v1", new QueuedSort { TorrentDownloadId = 4, Stage = SortStage.Waiting })]);

        var back = HandoverJson.RoundTrip(screen);

        Assert.Equal("http://qbittorrent:8080", back.QBittorrentUrl);
        var row = Assert.Single(back.Rows);
        Assert.Equal(("ABCD-001 4K", 0.5, "Title", SortStage.Waiting), (row.Download.ReleaseTitle, row.Download.Progress, row.Title, row.Sort!.Stage));
    }

    [Fact]
    public void ASortedDownloadThatKeepsSeeding_ShowsHowFarItIs_AndWhetherItIsDeletedThen()
    {
        using var factory = SetUpServices();
        var download = SeedTorrent(factory, TorrentDownloadStatus.Seeding, code: "ABCD-001", stage: SortStage.Sorted);
        using (var db = factory.CreateDbContext())
        {
            var row = db.TorrentDownloads.Single();
            (row.SortedAt, row.SeedRatio, row.SeedDays, row.Ratio, row.SeedingSeconds) = (clock.GetUtcNow().UtcDateTime.AddDays(-12), 5, 30, 1.24, 12 * 86400);
            db.SaveChanges();
        }

        var cut = Render<ActivityQueue>();

        cut.WaitForAssertion(() => Assert.Contains("ratio 1.24 of 5, 12 of 30 days", Group(cut, SortQueueGroup.Seeding).TextContent));
        Assert.Equal("40", Group(cut, SortQueueGroup.Seeding).QuerySelector("[role=progressbar]")!.GetAttribute("aria-valuenow"));
        cut.Find(".queue-row-delete input").Change(true);
        sortQueue.Received(1).SetDeleteAfterwardsAsync(download.Id, true, Arg.Any<CancellationToken>());
    }

    [Fact]
    public void ASortedDownloadWithoutAGoal_ThatCouldNotBeDeletedYet_CanBeKept()
    {
        using var factory = SetUpServices();
        var download = SeedTorrent(factory, TorrentDownloadStatus.Seeding, code: "ABCD-001", stage: SortStage.Sorted);
        using (var db = factory.CreateDbContext())
        {
            var row = db.TorrentDownloads.Single();
            (row.SortedAt, row.DeleteWhenSeeded) = (clock.GetUtcNow().UtcDateTime.AddDays(-2), true);
            db.SaveChanges();
        }

        var cut = Render<ActivityQueue>();

        cut.WaitForAssertion(() => Assert.Contains("Delete download", Group(cut, SortQueueGroup.Seeding).TextContent));
        Assert.Empty(Group(cut, SortQueueGroup.Seeding).QuerySelectorAll("[role=progressbar]"));
        Assert.Equal("Delete download: ABCD-001", cut.Find(".queue-row-delete input").GetAttribute("aria-label"));
        cut.Find(".queue-row-delete input").Change(false);
        sortQueue.Received(1).SetDeleteAfterwardsAsync(download.Id, false, Arg.Any<CancellationToken>());
    }

    // Each sort reloads the list, so a row can be gone by its turn, e.g. removed in another tab.
    [Fact]
    public async Task SortSelected_SkipsADownloadThatLeftTheListMeanwhile()
    {
        using var factory = SetUpServices();
        var downloads = new[] { "j1", "j2", "j3" }.Select(job => SeedTorrent(factory, TorrentDownloadStatus.Completed, code: $"ABCD-{job}", jobId: job)).ToList();
        foreach (var download in downloads) tracker.Set(download.Id, new SortReadiness(download.JavinizerBatchJobId!, SortReadinessState.Ready, []));
        var sorted = new List<int>();
        readiness.SortAsync(Arg.Any<int>(), Arg.Any<CancellationToken>()).Returns(call =>
        {
            if (sorted.Count == 0)
            {
                using var db = factory.CreateDbContext();
                db.TorrentDownloads.Where(t => t.JavinizerBatchJobId == "j2").ExecuteDelete();
            }
            sorted.Add(call.Arg<int>());
            return OperationResult.Ok();
        });
        var cut = Render<ActivityQueue>();
        await cut.Find("input[aria-label='Select all: Ready to sort']").ChangeAsync(new ChangeEventArgs { Value = true });

        await Button(cut, "Sort 3 selected").ClickAsync();

        Assert.Equal(new[] { downloads[0].Id, downloads[2].Id }.Order(), sorted.Order());
        Assert.Empty(cut.FindAll("div.alert-danger"));
        Assert.DoesNotContain("Checking…", cut.Markup);
    }

    [Fact]
    public void ASeededDownloadThatCouldNotBeDeletedYet_SaysWhy()
    {
        using var factory = SetUpServices();
        var download = SeedTorrent(factory, TorrentDownloadStatus.Seeding, code: "ABCD-001", stage: SortStage.Sorted);
        using (var db = factory.CreateDbContext())
        {
            var row = db.TorrentDownloads.Single();
            (row.SortedAt, row.SeedRatio, row.Ratio, row.DeleteWhenSeeded) = (clock.GetUtcNow().UtcDateTime.AddDays(-12), 1, 2, true);
            db.SaveChanges();
        }

        syncMemory.PostponeDeletion(download.Id, "The share is offline.", clock.GetUtcNow().UtcDateTime);

        var cut = Render<ActivityQueue>();

        cut.WaitForAssertion(() => Assert.Contains("Not deleted yet. Javbuddy tries again by itself, or choose Delete download… to do it yourself now. Reason: The share is offline.", Group(cut, SortQueueGroup.Seeding).TextContent));
    }
}
