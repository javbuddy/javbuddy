using Javbuddy.Models;
using Javbuddy.Services.Api;
using Javbuddy.Services.Common;
using Javbuddy.Services.Infrastructure;
using Javbuddy.Services.Javinizer;
using Javbuddy.Services.Movies;
using Javbuddy.Services.QBittorrent;
using Javbuddy.Services.Torrents;
using Javbuddy.Services.Torrents.SortQueue;
using Javbuddy.Services.Torrents.SortWizard;
using Javbuddy.Services.VrMerge;
using Javbuddy.Tests.TestSupport;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;

namespace Javbuddy.Tests.Services.Api;

/// <summary>Sorting a download over MCP: the real checks, sort queue and worker on a real database and real files in a temp
/// folder. Only javinizer-go is fake.</summary>
public sealed class ApiSortOperationsTests : IDisposable
{
    private readonly string folder = Directory.CreateTempSubdirectory("javbuddy-api-sort-").FullName;
    private readonly RemovalSaves removalSaves = new();
    private readonly TestDbContextFactory factory;
    private readonly ITorrentSortService sortService = SortPageFixture.CreateSortService();
    private readonly ISortPlanService planService = SortPageFixture.CreatePlanService();
    private readonly SortReadinessTracker tracker = TestServices.SortReadinessTracker();
    private readonly SortQueueSignal signal = new();
    private readonly TorrentSyncMemory syncMemory = new();
    private readonly DatabaseMaintenanceGate gate = new();
    private readonly IQBittorrentClient qBittorrent = Substitute.For<IQBittorrentClient>();
    private readonly AutomaticSortSettingsService settings;
    private readonly TorrentQueueService queue;
    private readonly SortQueueService sorts;
    private readonly SortReadinessService readiness;
    private readonly List<DestinationAlias> destinations;

    public ApiSortOperationsTests()
    {
        factory = TestDbContextFactory.WithConnectionPerContext(removalSaves);
        Library = Directory.CreateDirectory(Path.Combine(folder, "secret library")).FullName;
        destinations = [new DestinationAlias("Movies", $"{Library}/"), new DestinationAlias("VR", "/nowhere/vr")];
        settings = new AutomaticSortSettingsService(factory, TestConfig.Empty, TestServices.TorrentChangeNotifier());
        qBittorrent.GetTorrentsAsync(Arg.Any<CancellationToken>()).Returns(QBittorrentTorrentsResult.WithoutSettings());
        // Only a refresh uses the task launcher.
        queue = new TorrentQueueService(factory, qBittorrent, null!, TestServices.TorrentChangeNotifier(), gate, signal, syncMemory, TimeProvider.System);
        sorts = new SortQueueService(factory, Substitute.For<IVrMergeJobTracker>(), signal, TestServices.TorrentChangeNotifier(), TimeProvider.System);
        readiness = new SortReadinessService(factory, sortService, planService, sorts, SortPageFixture.CreatePathMapping(), tracker, TestServices.TorrentChangeNotifier(), settings);
        sortService.SettleActorConflictsAsync(default, default).ReturnsForAnyArgs([]);
        sortService.CleanupSourceAsync(default, default, default).ReturnsForAnyArgs(new TorrentCleanupResult(true));
    }

    private string Library { get; }

    public void Dispose()
    {
        factory.Dispose();
        Directory.Delete(folder, recursive: true);
    }

    /// <summary>A finished download of ABCD-123 whose movie was looked up, which passes every check.</summary>
    private async Task<int> ReadyAsync(Action<TorrentDownload>? configure = null, string code = "ABCD-123")
    {
        var download = new TorrentDownload { Movie = new Movie { Code = code }, MovieCode = code, Indexer = "Indexer A", Status = TorrentDownloadStatus.Seeding, JavinizerBatchJobId = "job-1" };
        configure?.Invoke(download);
        await factory.AddAsync(download);
        SetJob(download.Id, JavinizerJobStatus.Completed, JavinizerJobFakes.CompleteMovie(code));
        return download.Id;
    }

    private void SetJob(int id, string status, params MovieViewDto[] movies)
    {
        sortService.PollJobAsync(id, Arg.Any<bool>(), Arg.Any<CancellationToken>()).Returns(new JavinizerBatchJobResult(true, JavinizerJobFakes.Job("job-1", status, Library, movies), null));
        sortService.PreviewAsync(id, Arg.Any<string>(), Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(
            new JavinizerOrganizePreviewResult(true, new OrganizePreviewResponseDto { FolderName = movies.FirstOrDefault()?.Id }, null));
    }

    private Task<ApiOutcome<DownloadSort>> SortAsync(int id) =>
        ApiSortOperations.SortAsync(id, queue, sorts, readiness, tracker, destinations, CancellationToken.None);

    private async Task<DownloadSort> SortedAsync(int id)
    {
        var outcome = await SortAsync(id);
        Assert.True(outcome.IsSuccess, outcome.Error?.Message);
        return outcome.Value;
    }

    /// <summary>Nothing may be queued, and the error is of this kind and has no server path.</summary>
    private async Task<string> RefusedAsync(int id, ApiErrorKind kind, int sortsLeft = 0)
    {
        var outcome = await SortAsync(id);
        Assert.Equal(kind, outcome.Error?.Kind);
        Assert.Equal(sortsLeft, (await SortsAsync()).Count);
        Assert.DoesNotContain("secret", outcome.Error!.Message);
        await AssertNothingMovedAsync();
        return outcome.Error.Message;
    }

    private async Task AssertNothingMovedAsync()
    {
        await sortService.DidNotReceiveWithAnyArgs().OrganizeAsync(default, default!, default!, default);
        await sortService.DidNotReceiveWithAnyArgs().CleanupSourceAsync(default, default, default);
        await planService.DidNotReceiveWithAnyArgs().LookUpAsync(default, default!, default!, default);
        Assert.Empty(Directory.EnumerateFileSystemEntries(Library));
    }

    private async Task<List<QueuedSort>> SortsAsync()
    {
        await using var db = await factory.CreateDbContextAsync();
        return await db.QueuedSorts.AsNoTracking().OrderBy(s => s.TorrentDownloadId).ToListAsync();
    }

    private async Task ChangeAsync(int id, Action<TorrentDownload> change)
    {
        await using var db = await factory.CreateDbContextAsync();
        change(await db.TorrentDownloads.SingleAsync(d => d.Id == id));
        await db.SaveChangesAsync();
    }

    private Task<QueuedSort> QueuedAsync(int id, SortStage stage, string? error = null) =>
        factory.AddAsync(new QueuedSort { TorrentDownloadId = id, JavinizerJobId = "job-1", Destination = Library, Stage = stage, Error = error });

    // ---- a ready download ----

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task AReadyDownload_IsSortedAsQuickSortDoes_WithTheUsersSettings(bool delete, bool seed)
    {
        await settings.SaveAsync(new AutomaticSortSettings { DeleteAfterSorting = delete, SeedRules = seed ? [new SeedRule { Tracker = "Indexer A", Ratio = 2 }] : [] });
        var overMcp = await ReadyAsync(code: "ABCD-001");
        var onThePage = await ReadyAsync(code: "ABCD-002");

        var result = await SortedAsync(overMcp);
        Assert.True((await readiness.SortAsync(onThePage)).Success);

        Assert.Equal(new DownloadSort(overMcp, "ABCD-001", "Movies", delete, seed, null), result);
        var (mine, quick) = ((await SortsAsync())[0], (await SortsAsync())[1]);
        Assert.Equal((SortStage.Waiting, Library, delete, "job-1"), (mine.Stage, mine.Destination, mine.DeleteAfterwards, mine.JavinizerJobId));
        Assert.Equal((quick.Stage, quick.Destination, quick.DeleteAfterwards, quick.JavinizerJobId, quick.Position), (mine.Stage, mine.Destination, mine.DeleteAfterwards, mine.JavinizerJobId, mine.Position + 1));
        await using (var db = await factory.CreateDbContextAsync())
        {
            var downloads = await db.TorrentDownloads.OrderBy(d => d.Id).ToListAsync();
            Assert.Equal(seed ? 2d : null, downloads[0].SeedRatio);
            Assert.Equal((downloads[1].SeedRatio, downloads[1].SeedDays, downloads[1].SortByHand), (downloads[0].SeedRatio, downloads[0].SeedDays, downloads[0].SortByHand));
            Assert.Equal(["ABCD-001", "ABCD-002"], await db.TorrentDownloadMovies.OrderBy(m => m.TorrentDownloadId).Select(m => m.MovieCode).ToListAsync());
        }

        Assert.Equal(DownloadSortState.Queued, await StateAsync(overMcp));

        await RunWorkerAsync([overMcp, onThePage]);

        Assert.Equal(["ABCD-001.mp4", "ABCD-002.mp4"], Directory.EnumerateFiles(Library).Select(Path.GetFileName).Order());
        Assert.All(await SortsAsync(), s => Assert.Equal((SortStage.Sorted, null), (s.Stage, s.Error)));
        // One that keeps seeding is deleted by the sync, once it has seeded enough.
        await sortService.Received(delete && !seed ? 1 : 0).CleanupSourceAsync(overMcp, null, Arg.Any<CancellationToken>());
        await sortService.Received(delete && !seed ? 1 : 0).CleanupSourceAsync(onThePage, null, Arg.Any<CancellationToken>());
        Assert.Contains("was already sorted", (await SortAsync(overMcp)).Error?.Message);
        // Where the tool says to look next.
        Assert.Empty((await ApiDownloadOperations.GetQueueAsync(queue, sorts, tracker, CancellationToken.None)).Items);
        Assert.Contains((await new TorrentHistoryService(factory).GetRangeAsync(0, 10)).Rows, d => d.Id == overMcp && d.SortedAt is not null);
    }

    [Fact]
    public async Task ASortThatFailsLater_NeedsTheUser_InTheQueue()
    {
        var id = await ReadyAsync();
        await SortedAsync(id);

        await RunWorkerAsync([id], fails: $"no room in {Library}");

        var item = Assert.Single((await ApiDownloadOperations.GetQueueAsync(queue, sorts, tracker, CancellationToken.None)).Items);
        Assert.Equal(DownloadSortState.NeedsYou, item.SortState);
        Assert.Equal(["no room in …"], item.SortQuestions);
        Assert.Empty(Directory.EnumerateFileSystemEntries(Library));
    }

    /// <summary>Runs the queue, with a javinizer-go that moves each download's one file.</summary>
    private async Task RunWorkerAsync(int[] ids, string? fails = null)
    {
        foreach (var id in ids)
        {
            var code = (await queue.FindAsync(id))!.MovieCode;
            var file = Path.Combine(Directory.CreateDirectory(Path.Combine(folder, $"download-{id}")).FullName, $"{code}.mp4");
            await File.WriteAllBytesAsync(file, [1, 2, 3]);
            sortService.OrganizeAsync(id, Library, "job-1", Arg.Any<CancellationToken>()).Returns(async _ =>
            {
                if (fails is not null) return OperationResult.Fail(fails);
                File.Move(file, Path.Combine(Library, Path.GetFileName(file)));
                await ChangeAsync(id, d => d.SortedAt = DateTime.UtcNow);
                return OperationResult.Ok();
            });
        }

        await using var services = new ServiceCollection().AddSingleton(sortService).AddSingleton(Substitute.For<IVrMergeService>()).BuildServiceProvider();
        using var worker = new SortQueueWorker(services.GetRequiredService<IServiceScopeFactory>(), factory, Substitute.For<IVrMergeJobTracker>(), signal, TestServices.TaskActivityTracker(),
            TestServices.TorrentChangeNotifier(), syncMemory, gate, NullLogger<SortQueueWorker>.Instance, TimeProvider.System);
        while (await worker.RunNextAsync(CancellationToken.None))
        {
        }
    }

    [Theory]
    [InlineData("/nowhere/vr", "VR")]
    [InlineData("/nowhere/vr/", "VR")]
    [InlineData("/nowhere/server/Elsewhere/", "Elsewhere")]
    [InlineData(@"D:\server\Elsewhere", "Elsewhere")]
    [InlineData("/", "Other")]
    public async Task TheDestination_IsItsName_NeverItsPath(string path, string expected)
    {
        var id = await ReadyAsync();
        var job = JavinizerJobFakes.Job("job-1", JavinizerJobStatus.Completed, path, JavinizerJobFakes.CompleteMovie("ABCD-123"));
        sortService.PollJobAsync(id, Arg.Any<bool>(), Arg.Any<CancellationToken>()).Returns(new JavinizerBatchJobResult(true, job, null));

        Assert.Equal(expected, (await SortedAsync(id)).Destination);
        Assert.Equal(path, Assert.Single(await SortsAsync()).Destination);
    }

    // ---- every other state ----

    [Fact]
    public async Task AnUnknownId_IsNotFound() =>
        Assert.Equal("No download has the id 987654.", await RefusedAsync(987654, ApiErrorKind.NotFound));

    /// <summary>The tool it names is offered whenever sort_download is.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task NotLookedUp_NamesTheToolThatLooksItUp_AndStartsNothing(bool addedByHand)
    {
        var id = await ReadyAsync(d => (d.JavinizerBatchJobId, d.AddedOutsideJavbuddy) = (null, addedByHand));

        var error = await RefusedAsync(id, ApiErrorKind.Conflict);

        Assert.Equal($"The movie of download {id} (ABCD-123) isn't looked up, so Javbuddy can't check whether it can be sorted. look_up_download looks it up. Nothing was moved or queued.", error);
        await sortService.DidNotReceiveWithAnyArgs().ScanAsync(default, default!, default, default);
    }

    /// <summary>javinizer-go was down when it was to be looked up. Nothing checks it again, so waiting doesn't help.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task WhenTheLookupNeverStarted_ItSaysWhy_AndHowToLookItUp(bool addedByHand)
    {
        var id = await ReadyAsync(d => (d.JavinizerBatchJobId, d.SavePath, d.AddedOutsideJavbuddy) = (null, Path.Combine(folder, "secret download"), addedByHand));
        var lookups = new SortReadinessService(factory, sortService, planService, sorts, SortPageFixture.CreatePathMapping(), tracker, TestServices.TorrentChangeNotifier(),
            new AutomaticSortSettingsService(factory, SortPageFixture.Destinations, TestServices.TorrentChangeNotifier()));
        sortService.ScanAsync(default, default!, default, default).ReturnsForAnyArgs(new TorrentScanResult(false, null, $"refused, see '{Library}/log'"));
        sortService.GetScrapersAsync(default).ReturnsForAnyArgs(new JavinizerScrapersResult(false, null, "refused"));
        Assert.Equal(SortReadinessState.Unavailable, (await lookups.PrepareAsync(id)).State);
        sortService.ClearReceivedCalls();

        var error = await RefusedAsync(id, ApiErrorKind.Conflict);

        Assert.StartsWith($"The movie of download {id} (ABCD-123) isn't looked up: the last try failed. refused, see '…'.", error);
        Assert.Contains("press Look up in Activity > Queue", error);
        Assert.Equal(addedByHand, error.Contains("but not a torrent the user added to qBittorrent", StringComparison.Ordinal));
        Assert.DoesNotContain("ry again", error);
        // Which leaves such a download to the user.
        Assert.DoesNotContain("look_up_download", error);
        await sortService.DidNotReceiveWithAnyArgs().ScanAsync(default, default!, default, default);
        Assert.Equal(DownloadSortState.Unavailable, await StateAsync(id));
    }

    /// <summary>That is an environment variable, which the web UI can't set.</summary>
    [Fact]
    public async Task WithoutADestination_ItDoesNotSendTheUserToTheWebUi()
    {
        var id = await ReadyAsync();
        var job = JavinizerJobFakes.Job("job-1", JavinizerJobStatus.Completed, "", JavinizerJobFakes.CompleteMovie("ABCD-123"));
        sortService.PollJobAsync(id, Arg.Any<bool>(), Arg.Any<CancellationToken>()).Returns(new JavinizerBatchJobResult(true, job, null));

        Assert.Equal(
            $"Download {id} (ABCD-123) needs the user: Javbuddy doesn't know where to sort to. Set the Javinizer__DestinationAliases environment variables first. Nothing was moved or queued.",
            await RefusedAsync(id, ApiErrorKind.Unprocessable));
    }

    [Fact]
    public async Task ALookupJavinizerNoLongerHas_IsNotLookedUp()
    {
        var id = await ReadyAsync();
        sortService.PollJobAsync(id, Arg.Any<bool>(), Arg.Any<CancellationToken>()).Returns(new JavinizerBatchJobResult(false, null, "404", NotFound: true));

        Assert.Contains("isn't looked up", await RefusedAsync(id, ApiErrorKind.Conflict));
    }

    [Fact]
    public async Task WhileItIsLookedUp_ItSaysToTryAgain()
    {
        var id = await ReadyAsync();
        SetJob(id, JavinizerJobStatus.Running);

        Assert.Equal($"Download {id} (ABCD-123) is still being looked up in javinizer-go. Try again in a minute. Nothing was moved or queued.", await RefusedAsync(id, ApiErrorKind.Conflict));
    }

    /// <summary>Shown as ready before: the check made right before sorting decides.</summary>
    [Fact]
    public async Task ACheckThatFailsSinceItWasListed_StopsIt_AndNamesEveryQuestion()
    {
        var id = await ReadyAsync();
        await readiness.CheckAsync(id);
        Assert.Equal(DownloadSortState.Ready, await StateAsync(id));

        var movie = JavinizerJobFakes.CompleteMovie("ABCD-123");
        (movie.Maker, movie.Actresses) = (null, null);
        SetJob(id, JavinizerJobStatus.Completed, movie);
        planService.CheckDestinationSpaceAsync(default!, default!, default, default, default).ReturnsForAnyArgs($"No room in {Library}/sub folder");
        sortService.SettleActorConflictsAsync(id, Arg.Any<CancellationToken>()).Returns([new SortActorConflict(1, "abcd-123", "ABCD-123", false, "Sample B", "Sample A", [])]);

        var error = await RefusedAsync(id, ApiErrorKind.Unprocessable);

        Assert.Equal($"Download {id} (ABCD-123) needs the user: No actresses. No maker / studio. No room in … folder. Is Sample B the same person as Sample A?"
            + " Only the user can answer whether Sample B and Sample A are the same person. The user can review it in the web UI, under Activity > Queue. Nothing was moved or queued.", error);
        Assert.Equal(DownloadSortState.NeedsYou, await StateAsync(id));
    }

    [Theory]
    [InlineData(SamePersonAnswer.Alias, "Ask the user whether Sample B and Sample A are the same person. Only once they have confirmed it, add_actor_alias settles that: give the actor with one of the names the other as an alias.")]
    [InlineData(SamePersonAnswer.Merge, "Ask the user whether the actors Sample B and Sample A are the same person. Only once they have confirmed it, merge_actors settles that, or Same person in the web UI.")]
    [InlineData(SamePersonAnswer.InWebUi, "Only the user can answer whether Sample B and Sample A are the same person.")]
    public async Task AQuestionWhetherTwoNamesAreOnePerson_SaysWhatSettlesIt_OnceTheUserHasConfirmedIt(SamePersonAnswer answer, string advice)
    {
        var id = await ReadyAsync();
        sortService.SettleActorConflictsAsync(id, Arg.Any<CancellationToken>()).Returns([NameConflict("Sample B", "Sample A", answer)]);

        Assert.Equal(
            $"Download {id} (ABCD-123) needs the user: Is Sample B the same person as Sample A? {advice} The user can review it in the web UI, under Activity > Queue. Nothing was moved or queued.",
            await RefusedAsync(id, ApiErrorKind.Unprocessable));
    }

    [Fact]
    public async Task SeveralQuestionsAboutNames_EachSayWhatSettlesThem()
    {
        var id = await ReadyAsync();
        sortService.SettleActorConflictsAsync(id, Arg.Any<CancellationToken>()).Returns(
        [
            NameConflict("Sample B", "Sample A", SamePersonAnswer.Alias),
            NameConflict("Sample D", "Sample C", SamePersonAnswer.Merge),
            NameConflict("Sample F", $"{Library}/Sample E", SamePersonAnswer.Alias),
        ]);

        var error = await RefusedAsync(id, ApiErrorKind.Unprocessable);

        Assert.Contains("whether Sample B and Sample A, or Sample F and … E are the same person. Only once they have confirmed it, add_actor_alias", error);
        Assert.Contains("whether the actors Sample D and Sample C are the same person. Only once they have confirmed it, merge_actors", error);
    }

    /// <summary>An alias doesn't tell two actors of one name apart.</summary>
    [Fact]
    public async Task AQuestionWhoAnActorIs_IsTheUsers()
    {
        var id = await ReadyAsync();
        sortService.SettleActorConflictsAsync(id, Arg.Any<CancellationToken>()).Returns([NameConflict("Sample B", "Sample A", default) with { IsIdentity = true }]);

        Assert.Equal(
            $"Download {id} (ABCD-123) needs the user: javinizer-go isn't sure which actor Sample B is. The user can review it in the web UI, under Activity > Queue. Nothing was moved or queued.",
            await RefusedAsync(id, ApiErrorKind.Unprocessable));
    }

    private static SortActorConflict NameConflict(string scraped, string known, SamePersonAnswer answer) =>
        new(1, "abcd-123", "ABCD-123", false, scraped, known, [JavinizerConflictResolution.AddAlias]) { Answer = answer };

    private async Task<DownloadSortState?> StateAsync(int id) =>
        (await ApiDownloadOperations.GetQueueAsync(queue, sorts, tracker, CancellationToken.None)).Items.Single(i => i.Id == id).SortState;

    [Fact]
    public async Task WithoutAnAnswerFromJavinizer_ItSaysThatItCouldNotBeChecked()
    {
        var id = await ReadyAsync();
        sortService.PollJobAsync(id, Arg.Any<bool>(), Arg.Any<CancellationToken>()).Returns(new JavinizerBatchJobResult(false, null, $"refused, see '{Library}/log'", Unreachable: true));

        var error = await RefusedAsync(id, ApiErrorKind.BadGateway);

        Assert.StartsWith($"Download {id} (ABCD-123) couldn't be checked, so it wasn't sorted. refused, see '…'.", error);
    }

    [Theory]
    [InlineData(TorrentDownloadStatus.Queued, ApiErrorKind.Conflict, "hasn't finished downloading")]
    [InlineData(TorrentDownloadStatus.Downloading, ApiErrorKind.Conflict, "hasn't finished downloading")]
    [InlineData(TorrentDownloadStatus.Error, ApiErrorKind.Unprocessable, "has an error, so it can't be sorted: missing files.")]
    public async Task ADownloadThatIsNotFinished_IsNotChecked(TorrentDownloadStatus status, ApiErrorKind kind, string says)
    {
        var id = await ReadyAsync(d => (d.Status, d.ErrorMessage) = (status, status == TorrentDownloadStatus.Error ? "missing files" : null));

        Assert.Contains(says, await RefusedAsync(id, kind));
        await sortService.DidNotReceiveWithAnyArgs().PollJobAsync(default, default, default);
    }

    [Theory]
    [InlineData(SortStage.Waiting, "is already in the sort queue, waiting for its turn")]
    [InlineData(SortStage.Merging, "is being sorted right now")]
    [InlineData(SortStage.Organizing, "is being sorted right now")]
    [InlineData(SortStage.Deleting, "is being sorted right now")]
    public async Task OneInTheSortQueue_IsNotAddedAgain_AndNotChecked(SortStage stage, string says)
    {
        var id = await ReadyAsync();
        await QueuedAsync(id, stage);

        Assert.Contains(says, await RefusedAsync(id, ApiErrorKind.Conflict, sortsLeft: 1));
        Assert.Equal(stage, Assert.Single(await SortsAsync()).Stage);
        // A check would take the running job for a lookup.
        await sortService.DidNotReceiveWithAnyArgs().PollJobAsync(default, default, default);
    }

    [Fact]
    public async Task OneWhoseSortFailed_IsLeftToTheUser_WithTheReason()
    {
        var id = await ReadyAsync();
        await QueuedAsync(id, SortStage.Failed, $"file already exists at destination: {Library}/ABCD-123/ABCD-123.mp4");

        var error = await RefusedAsync(id, ApiErrorKind.Unprocessable, sortsLeft: 1);

        Assert.Equal($"Download {id} (ABCD-123) needs the user: sorting it failed. file already exists at destination: … Activity > Queue in the web UI has Try again and Review for it. Nothing was moved or queued.", error);
        Assert.Equal(SortStage.Failed, Assert.Single(await SortsAsync()).Stage);
    }

    [Fact]
    public async Task OneThatLeftTheQueue_SaysSo()
    {
        var sorted = await ReadyAsync(d => d.SortedAt = DateTime.UtcNow);
        var removed = await ReadyAsync(d => (d.Status, d.RemovedFromClientAt) = (TorrentDownloadStatus.Removed, DateTime.UtcNow), "ABCD-002");

        Assert.Contains("was already sorted and is in the download history", await RefusedAsync(sorted, ApiErrorKind.Conflict));
        Assert.Contains("was removed from the queue", await RefusedAsync(removed, ApiErrorKind.Conflict));
    }

    // ---- races ----

    [Fact]
    public async Task TwoCallsAtOnce_QueueOneSort()
    {
        var id = await ReadyAsync();
        // Both are through the first look before either is queued.
        var checking = 0;
        var both = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        planService.CheckDestinationSpaceAsync(default!, default!, default, default, default).ReturnsForAnyArgs(async _ =>
        {
            if (Interlocked.Increment(ref checking) == 2) both.TrySetResult();
            await both.Task.WaitAsync(TimeSpan.FromSeconds(30));
            return (string?)null;
        });

        var outcomes = await Task.WhenAll(Task.Run(() => SortAsync(id)), Task.Run(() => SortAsync(id)));

        Assert.Single(outcomes, o => o.IsSuccess);
        var refused = Assert.Single(outcomes, o => !o.IsSuccess).Error!;
        Assert.Equal(ApiErrorKind.Conflict, refused.Kind);
        Assert.Contains("is already in the sort queue", refused.Message);
        Assert.Single(await SortsAsync());
    }

    public enum Meanwhile
    {
        QueuedByAutomaticSorting,
        Sorted,
        Failed,
        Removed,
        LookedUpAgain,
    }

    /// <summary>What happens between the check and the sort queue.</summary>
    [Theory]
    [InlineData(Meanwhile.QueuedByAutomaticSorting, "is already in the sort queue", SortStage.Waiting)]
    [InlineData(Meanwhile.Sorted, "was already sorted", SortStage.Sorted)]
    [InlineData(Meanwhile.Failed, "sorting it failed. disk full.", SortStage.Failed)]
    [InlineData(Meanwhile.Removed, "was removed from the queue", null)]
    [InlineData(Meanwhile.LookedUpAgain, "was looked up again in the meantime", null)]
    public async Task ADownloadSomethingElseGotToFirst_IsNotQueuedAgain(Meanwhile what, string says, SortStage? left)
    {
        var id = await ReadyAsync();
        var done = false;
        planService.CheckDestinationSpaceAsync(default!, default!, default, default, default).ReturnsForAnyArgs(async _ =>
        {
            if (done) return (string?)null;
            done = true;
            switch (what)
            {
                case Meanwhile.QueuedByAutomaticSorting:
                    Assert.True((await readiness.SortAsync(id)).Success);
                    break;
                case Meanwhile.Sorted:
                    await QueuedAsync(id, SortStage.Sorted);
                    await ChangeAsync(id, d => d.SortedAt = DateTime.UtcNow);
                    break;
                case Meanwhile.Failed:
                    await QueuedAsync(id, SortStage.Failed, "disk full");
                    break;
                case Meanwhile.Removed:
                    await ChangeAsync(id, d => d.RemovedFromClientAt = DateTime.UtcNow);
                    break;
                case Meanwhile.LookedUpAgain:
                    await ChangeAsync(id, d => d.JavinizerBatchJobId = "job-2");
                    break;
            }
            return null;
        });

        var outcome = await SortAsync(id);

        Assert.Contains(says, outcome.Error?.Message);
        Assert.Equal(left is null ? [] : [left.Value], (await SortsAsync()).Select(s => s.Stage));
    }

    /// <summary>The result is what was queued, not what the check found.</summary>
    [Fact]
    public async Task SettingsChangedAfterTheCheck_CountForTheSort_AndTheResult()
    {
        var id = await ReadyAsync();
        var saved = false;
        // Raised as soon as the check is done.
        tracker.Changed += () =>
        {
            if (saved) return;
            saved = true;
            SaveNow(new AutomaticSortSettings { DeleteAfterSorting = true, SeedRules = [new SeedRule { Tracker = "Indexer A", Ratio = 2 }] });
        };

        var result = await SortedAsync(id);

        Assert.False(tracker.Get(id, "job-1")!.KeepsSeeding);
        Assert.Equal((true, true), (result.DeletesDownload, result.KeepsSeeding));
        Assert.True(Assert.Single(await SortsAsync()).DeleteAfterwards);
        Assert.Equal(2, (await queue.FindAsync(id))!.SeedRatio);
    }

    private void SaveNow(AutomaticSortSettings changed) => settings.SaveAsync(changed).GetAwaiter().GetResult();

    // ---- while the download is removed ----

    public enum Way
    {
        Tool,
        QuickSort,
        SortPage,
        MarkAsSorted,
        TryAgain,
    }

    /// <summary>A removable download, which passes every check, and what its removal is answered with. <paramref name="during"/>
    /// runs while qBittorrent is being asked.</summary>
    private async Task<int> RemovableAsync(string hash, bool? deletes, Func<int, Task> during, string code = "ABCD-123")
    {
        var id = await ReadyAsync(d => d.Hash = hash, code);
        qBittorrent.DeleteTorrentAsync(hash, Arg.Any<bool>(), Arg.Any<CancellationToken>()).Returns(async _ =>
        {
            await during(id);
            return deletes is { } deleted ? new QBittorrentDeleteResult(deleted, deleted ? null : "refused") : throw new HttpRequestException("connection lost");
        });
        return id;
    }

    private async Task<string?> TryToSortAsync(Way way, int id)
    {
        var reviewed = new SortRequest(id, "job-1", Library, true, []) { Movies = way == Way.SortPage ? [new SortMovieRequest("ABCD-123", ["/nowhere/downloads/job-1/0.mp4"])] : [] };
        return way switch
        {
            Way.Tool => (await SortAsync(id)).Error?.Message,
            Way.QuickSort => (await readiness.SortAsync(id)).ErrorMessage,
            Way.SortPage => (await sorts.AddAsync(reviewed)).ErrorMessage,
            Way.MarkAsSorted => (await sorts.FinishAsync(reviewed)).ErrorMessage,
            Way.TryAgain => (await sorts.RetryAsync(id)).ErrorMessage,
            _ => throw new ArgumentOutOfRangeException(nameof(way), way, null),
        };
    }

    public static TheoryData<Way, bool, bool?> Removals()
    {
        var data = new TheoryData<Way, bool, bool?>();
        foreach (var way in Enum.GetValues<Way>())
        {
            foreach (var queuedBefore in new[] { false, true })
            {
                foreach (var deletes in new bool?[] { true, false, null }) data.Add(way, queuedBefore, deletes);
            }
        }
        return data;
    }

    /// <summary>qBittorrent deletes the torrent, refuses, or the call breaks off.</summary>
    [Theory]
    [MemberData(nameof(Removals))]
    public async Task WhileADownloadIsRemoved_NothingCanSortIt(Way way, bool queuedBefore, bool? deletes)
    {
        string? refusal = null;
        List<QueuedSort> during = [];
        var id = await RemovableAsync("abc", deletes, async id =>
        {
            refusal = await TryToSortAsync(way, id);
            during = await SortsAsync();
        });
        if (queuedBefore) await QueuedAsync(id, way == Way.TryAgain ? SortStage.Failed : SortStage.Waiting, "disk full");

        if (deletes is null) await Assert.ThrowsAsync<HttpRequestException>(() => queue.RemoveAsync([id]));
        else Assert.Equal(deletes, (await queue.RemoveAsync([id])).Success);

        Assert.Contains("This download is being removed right now.", refusal);
        Assert.Empty(during);
        if (deletes == true)
        {
            Assert.Empty(await SortsAsync());
            Assert.NotNull((await queue.FindAsync(id))!.RemovedFromClientAt);
            await RunWorkerAsync([id]);
            await AssertNothingMovedAsync();
            Assert.True(File.Exists(Path.Combine(folder, $"download-{id}", "ABCD-123.mp4")));
            return;
        }

        // It is still there, so it can be sorted as before.
        Assert.Equal(queuedBefore ? 1 : 0, (await SortsAsync()).Count);
        if (!queuedBefore) Assert.Null(await TryToSortAsync(Way.Tool, id));
        else if (way == Way.TryAgain) Assert.Null(await TryToSortAsync(Way.TryAgain, id));
        await RunWorkerAsync([id]);
        Assert.True(File.Exists(Path.Combine(Library, "ABCD-123.mp4")));
    }

    /// <summary>A removal of many can take minutes, and each download is only kept from being sorted when it is its turn.</summary>
    [Theory]
    [InlineData(Way.Tool)]
    [InlineData(Way.SortPage)]
    public async Task OneSortedWhileThoseBeforeItAreRemoved_LeavesTheSortQueueAgain(Way way)
    {
        var second = 0;
        string? refusal = "not tried";
        var first = await RemovableAsync("abc", true, async _ => refusal = await TryToSortAsync(way, second), "ABCD-001");
        second = await RemovableAsync("def", true, _ => Task.CompletedTask);

        Assert.Equal([first, second], (await queue.RemoveAsync([first, second])).Removed);

        Assert.Null(refusal);
        Assert.Empty(await SortsAsync());
        await RunWorkerAsync([first, second]);
        await AssertNothingMovedAsync();
    }

    /// <summary>As before: the sort page of a download that was removed can still sort its files, as they are still there.</summary>
    [Fact]
    public async Task OnceADownloadIsRemoved_OnlyItsSortPageCanSortIt()
    {
        var id = await RemovableAsync("abc", true, _ => Task.CompletedTask);
        Assert.True((await queue.RemoveAsync([id])).Success);

        Assert.Contains("was removed from the queue", await TryToSortAsync(Way.Tool, id));
        Assert.Equal("This download is no longer in the queue.", await TryToSortAsync(Way.QuickSort, id));
        Assert.Null(await TryToSortAsync(Way.SortPage, id));
    }

    /// <summary>The user removes it several times at once. The sort only comes back when none of the removals went through, and
    /// not before the last one is over.</summary>
    /// <param name="ends">In which order the removals end, each with its number by start: "+" when qBittorrent deletes the
    /// torrent, "-" when it refuses, "x" when the call breaks off.</param>
    [Theory]
    [InlineData("0- 1+")]
    [InlineData("0- 1-")]
    [InlineData("0x 1-")]
    [InlineData("0x 1x")]
    [InlineData("0+ 1-")]
    [InlineData("1- 0-")]
    [InlineData("1- 0+")]
    [InlineData("1+ 0-")]
    [InlineData("1x 0x")]
    [InlineData("0- 1+ 2-")]
    [InlineData("0- 2- 1+")]
    [InlineData("1+ 2x 0-")]
    [InlineData("0x 1- 2-")]
    [InlineData("2- 0- 1x")]
    public async Task OfSeveralRemovalsAtOnce_TheLastOneDecidesAboutTheSort(string ends)
    {
        var id = await ReadyAsync(d => d.Hash = "abc");
        var sort = await factory.AddAsync(new QueuedSort { TorrentDownloadId = id, JavinizerJobId = "job-1", Destination = Library, Stage = SortStage.Waiting, Position = 4 });
        var steps = ends.Split(' ');
        var asked = steps.Select(_ => new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously)).ToList();
        var answers = steps.Select(_ => new TaskCompletionSource<QBittorrentDeleteResult>(TaskCreationOptions.RunContinuationsAsynchronously)).ToList();
        var calls = -1;
        qBittorrent.DeleteTorrentAsync("abc", Arg.Any<bool>(), Arg.Any<CancellationToken>()).Returns(_ =>
        {
            var call = Interlocked.Increment(ref calls);
            asked[call].SetResult();
            return answers[call].Task;
        });
        List<Task<TorrentQueueRemovalResult>> removals = [];
        foreach (var start in asked)
        {
            removals.Add(queue.RemoveAsync([id]));
            await start.Task.WaitAsync(TimeSpan.FromSeconds(30));
        }

        foreach (var (i, step) in steps.Index())
        {
            var number = step[0] - '0';
            if (step[1] == 'x')
            {
                answers[number].SetException(new HttpRequestException("connection lost"));
                await Assert.ThrowsAsync<HttpRequestException>(() => removals[number]);
            }
            else
            {
                answers[number].SetResult(new QBittorrentDeleteResult(step[1] == '+', "refused"));
                Assert.Equal(step[1] == '+', (await removals[number]).Success);
            }

            if (i == steps.Length - 1) break;
            Assert.Empty(await SortsAsync());
            Assert.Equal("This download is being removed right now.", await TryToSortAsync(Way.SortPage, id));
            await RunWorkerAsync([id]);
            await AssertNothingMovedAsync();
        }

        if (ends.Contains('+'))
        {
            Assert.Empty(await SortsAsync());
            await RunWorkerAsync([id]);
            await AssertNothingMovedAsync();
            return;
        }

        var back = Assert.Single(await SortsAsync());
        Assert.Equal((sort.Id, 4, SortStage.Waiting, Library), (back.Id, back.Position, back.Stage, back.Destination));
        await RunWorkerAsync([id]);
        Assert.True(File.Exists(Path.Combine(Library, "ABCD-123.mp4")));
    }

    /// <summary>A taken-over torrent isn't deleted, so only saving can go wrong.</summary>
    [Fact]
    public async Task WhenTheRemovalCannotBeSaved_TheSortComesBack()
    {
        var id = await ReadyAsync(d => (d.Hash, d.AddedOutsideJavbuddy) = ("abc", true));
        await QueuedAsync(id, SortStage.Waiting);
        removalSaves.Fail = true;

        await Assert.ThrowsAsync<InvalidOperationException>(() => queue.RemoveAsync([id]));

        Assert.Single(await SortsAsync());
        Assert.Null((await queue.FindAsync(id))!.RemovedFromClientAt);
        removalSaves.Fail = false;
        Assert.True((await queue.RemoveAsync([id])).Success);
        Assert.Empty(await SortsAsync());
    }

    private sealed class RemovalSaves : SaveChangesInterceptor
    {
        public bool Fail { get; set; }

        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default) =>
            Fail && eventData.Context!.ChangeTracker.Entries<TorrentDownload>().Any(e => e.Entity.RemovedFromClientAt is not null)
                ? throw new InvalidOperationException("disk full")
                : base.SavingChangesAsync(eventData, result, cancellationToken);
    }

    // ---- warnings ----

    [Fact]
    public async Task AMovieThatIsOwned_IsSortedWithAWarning_WhateverTheSettingsSay()
    {
        // Automatic sorting is off, and would sort a second copy.
        await settings.SaveAsync(new AutomaticSortSettings { OnlyMissingMovies = false });
        planService.FindTrackedAsync(default!, default).ReturnsForAnyArgs(new Dictionary<string, TrackedMovieRef> { ["ABCD-123"] = new(1, "ABCD-123", MovieStatus.Got) });
        var id = await ReadyAsync();

        Assert.Equal("ABCD-123 is in the library already. No video there is replaced: the new one is added next to it, or the sort fails if its file name is taken. The .nfo file there may be rewritten, and a landscape poster.jpg replaced with a portrait crop.", (await SortedAsync(id)).Warning);
        Assert.Single(await SortsAsync());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ADownloadLeftToTheUser_IsSortedWithAWarning(bool keepsSeeding)
    {
        await settings.SaveAsync(new AutomaticSortSettings
        {
            DeleteAfterSorting = true,
            ExcludedIndexers = ["indexer b"],
            SeedRules = keepsSeeding ? [new SeedRule { Tracker = "Indexer B", Days = 3 }, new SeedRule { Tracker = "tracker.example", Days = 3 }] : [],
        });
        var excluded = await ReadyAsync(d => d.Indexer = "Indexer B");
        var byHand = await ReadyAsync(d => (d.Indexer, d.TrackerHost, d.AddedOutsideJavbuddy) = (null, "tracker.example", true), "ABCD-002");
        var seeding = keepsSeeding ? "" : " If it has to keep seeding, it can't once its files are moved.";

        var first = await SortedAsync(excluded);
        var second = await SortedAsync(byHand);

        Assert.Equal($"In Settings > Automatic sorting, downloads from its indexer are left to the user.{seeding}", first.Warning);
        Assert.Equal($"The user added this torrent to qBittorrent, and Javbuddy leaves sorting those to them.{seeding}", second.Warning);
        // These are never deleted unless the user says so for the download.
        Assert.Equal([(false, keepsSeeding), (false, keepsSeeding)], [(first.DeletesDownload, first.KeepsSeeding), (second.DeletesDownload, second.KeepsSeeding)]);
    }

    [Fact]
    public async Task OneTakenOutOfTheQueue_OrWhosePageIsOpen_IsSortedWithAWarning()
    {
        var takenOut = await ReadyAsync(d => d.SortByHand = true);
        var open = await ReadyAsync(code: "ABCD-002");

        Assert.Equal("It was taken out of the sort queue before.", (await SortedAsync(takenOut)).Warning);
        // Opened while it is checked, which can take a while.
        tracker.Changed += () => tracker.Open(open);
        Assert.Equal("Its sort page is open in the web UI, so the user may be working on it.", (await SortedAsync(open)).Warning);
    }
}
