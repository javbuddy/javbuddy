using Javbuddy.Models;
using Javbuddy.Services.Common;
using Javbuddy.Services.Javinizer;
using Javbuddy.Services.Monitoring;
using Javbuddy.Services.Torrents;
using Javbuddy.Services.Torrents.SortQueue;
using Javbuddy.Services.Torrents.SortWizard;
using Javbuddy.Services.VrMerge;
using Javbuddy.Tests.TestSupport;
using Microsoft.Extensions.Time.Testing;
using NSubstitute;
using NSubstitute.ExceptionExtensions;

namespace Javbuddy.Tests.Services.Torrents.SortWizard;

/// <summary>Exercises the sort page's parts on their own — no coordinator, no real delays.</summary>
public sealed class SortWizardStepTests
{
    private readonly ITorrentSortService sortService = SortPageFixture.CreateSortService();
    private readonly ISortPlanService planService = SortPageFixture.CreatePlanService();
    private readonly ISortQueueService sortQueue = Substitute.For<ISortQueueService>();
    private readonly TaskActivityTracker activities = TestServices.TaskActivityTracker();
    private readonly WizardSession session;
    private readonly FilesStep files;
    private int lookupsStarted;

    public SortWizardStepTests()
    {
        session = new WizardSession(activities, TestServices.SortReadinessTracker()) { TorrentDownloadId = 7, Destination = "/media" };
        files = new FilesStep(session, sortService, planService, () => lookupsStarted++);
    }

    private static FileInfoDto Video(string path, long size = 1000, string? code = "ABCD-123") =>
        new() { Name = path[(path.LastIndexOf('/') + 1)..], Path = path, Size = size, Matched = code is not null, MovieId = code };

    private void Scan(string folder, bool recursive, params FileInfoDto[] found) =>
        sortService.ScanAsync(7, folder, recursive, Arg.Any<CancellationToken>()).Returns(new TorrentScanResult(true, [.. found], null));

    private IEnumerable<string> Selected => files.Selection.Movies.SelectMany(m => m.Files).Select(f => f.Path!);

    [Fact]
    public async Task Files_NothingOpen_IsLookedUpRightAway()
    {
        Scan("/dl/x", true, Video("/dl/x/ABCD-123.mp4"));
        files.SetDownloadPath("/dl/x", mapped: false);

        await files.OpenDownloadAsync(lookUpWhenClear: true);

        Assert.Equal((1, SortPhase.LookingUp, false), (lookupsStarted, session.Phase, session.ChoosingFiles));
        await sortService.DidNotReceiveWithAnyArgs().BrowseAsync(default!, default);
    }

    [Fact]
    public async Task Files_LookupRefused_ShowsTheFilesAndWhy()
    {
        Scan("/dl/x", true, Video("/dl/x/ABCD-123.mp4"));
        planService.LookUpAsync(default, default!, default!, default).ReturnsForAnyArgs(OperationResult.Fail("javinizer-go is down"));
        files.SetDownloadPath("/dl/x", mapped: false);

        await files.OpenDownloadAsync(lookUpWhenClear: true);

        Assert.Equal((0, true, "javinizer-go is down", "/dl/x"), (lookupsStarted, session.ChoosingFiles, files.LookupError, files.CurrentFolder));
        Assert.False(files.StartingLookup);
    }

    [Fact]
    public async Task Files_ADownloadOfOneFile_LeavesTheOthersInItsFolderAlone()
    {
        Scan("/dl", false, Video("/dl/ABCD-123.mp4"), Video("/dl/EFGH-456.mp4", code: "EFGH-456"));
        files.SetDownloadPath("/dl/ABCD-123.mp4", mapped: false);

        await files.OpenDownloadAsync(lookUpWhenClear: false);

        Assert.Equal(["/dl/ABCD-123.mp4"], Selected);
        Assert.Empty(files.LeftOut);
        Assert.Equal("/dl", files.CurrentFolder);
        await sortService.DidNotReceive().ScanAsync(7, "/dl", true, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Files_Browsing_GoesBackAndUp_AndKeepsTheSelection()
    {
        Scan("/dl/x", true, Video("/dl/x/ABCD-123.mp4"));
        Scan("/dl", false, Video("/dl/EFGH-456.mp4", code: "EFGH-456"));
        sortService.BrowseAsync("/dl/x", Arg.Any<CancellationToken>()).Returns(new JavinizerBrowseResult(true, new BrowseResponseDto { CurrentPath = "/dl/x", ParentPath = "/dl" }, null));
        files.SetDownloadPath("/dl/x", mapped: false);
        await files.OpenDownloadAsync(lookUpWhenClear: false);

        await files.GoUpAsync();
        Assert.Equal(("/dl", true), (files.CurrentFolder, files.CanGoBack));
        files.ToggleFile("/dl/EFGH-456.mp4");
        await files.GoBackAsync();

        Assert.Equal(("/dl/x", false), (files.CurrentFolder, files.CanGoBack));
        Assert.Equal(["/dl/x/ABCD-123.mp4", "/dl/EFGH-456.mp4"], Selected);
        // The rest of the parent folder isn't scanned: it can hold a whole disk.
        await sortService.DidNotReceive().ScanAsync(7, "/dl", true, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Files_TickingAFolder_TakesItsVideosButNotTheAds()
    {
        Scan("/other", true, Video("/other/a/ABCD-123.mp4", 2_900_000_000), Video("/other/a/ad.mp4", 1_900_000));
        Scan("/dl/x", true);
        files.SetDownloadPath("/dl/x", mapped: false);
        await files.OpenDownloadAsync(lookUpWhenClear: false);

        await files.ToggleFolderAsync("/other");
        Assert.Equal(["/other/a/ABCD-123.mp4"], Selected);
        Assert.True(files.FolderSelected("/other"));

        await files.ToggleFolderAsync("/other");
        Assert.Empty(Selected);
        await sortService.Received(1).ScanAsync(7, "/other", true, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Files_AutoSelect_OnlyLooksInTheOpenFolder()
    {
        Scan("/dl/x", true, Video("/dl/x/a/ABCD-123.mp4"), Video("/dl/x/b/EFGH-456.mp4", code: "EFGH-456"));
        files.SetDownloadPath("/dl/x", mapped: false);
        await files.OpenDownloadAsync(lookUpWhenClear: false);
        files.ClearSelection();
        await files.OpenFolderAsync("/dl/x/a");

        await files.AutoSelectAsync();

        Assert.Equal(["/dl/x/a/ABCD-123.mp4"], Selected);
    }

    [Fact]
    public async Task Files_CancelChange_GoesBackToTheFilesOfTheJob()
    {
        Scan("/dl/x", true, Video("/dl/x/ABCD-123.mp4"), Video("/dl/x/EFGH-456.mp4", code: "EFGH-456"));
        session.JobData = new BatchJobResponseDto { Results = new() { ["1"] = new() { ResultId = "1", FilePath = "/dl/x/ABCD-123.mp4" } } };
        session.Phase = SortPhase.Matched;
        files.SetDownloadPath("/dl/x", mapped: false);

        await files.ChangeAsync();
        Assert.Equal(["/dl/x/ABCD-123.mp4"], Selected);
        files.ToggleFile("/dl/x/EFGH-456.mp4");
        files.CancelChange();

        Assert.False(session.ChoosingFiles);
        Assert.Equal(["/dl/x/ABCD-123.mp4"], Selected);
    }

    [Fact]
    public async Task Files_WhenTheFolderCantBeOpened_ATypedPathIsTakenForTheDownloads()
    {
        sortService.ScanAsync(7, "/wrong", true, Arg.Any<CancellationToken>()).Returns(new TorrentScanResult(false, null, "not found"));
        Scan("/right", true, Video("/right/ABCD-123.mp4"));
        files.SetDownloadPath("/wrong", mapped: false);
        await files.OpenDownloadAsync(lookUpWhenClear: true);
        Assert.Equal(("not found", true), (files.Error, session.ChoosingFiles));

        await files.OpenPathAsync("/right/");

        Assert.Equal((null, "/right"), (files.Error, files.DownloadPath));
        Assert.Equal(["/right/ABCD-123.mp4"], Selected);
        Assert.Equal(0, lookupsStarted);
    }

    [Fact]
    public async Task Files_AllowFolder_AllowsTheOfferedFolderAndScansAgain()
    {
        var issue = new DestinationAccessIssue(new DestinationAccessPath(DestinationAccessPathKind.DownloadFolder, "", "/dl"), DestinationAccessProblem.NotAllowed);
        sortService.ScanAsync(7, "/dl/x", true, Arg.Any<CancellationToken>()).Returns(new TorrentScanResult(false, null, "403", issue), new TorrentScanResult(true, [], null));
        sortService.AllowScanFolderAsync("/dl", Arg.Any<CancellationToken>()).Returns(OperationResult.Fail("no"), OperationResult.Ok());
        files.SetDownloadPath("/dl/x", mapped: false);

        await files.OpenDownloadAsync(lookUpWhenClear: true);
        Assert.Equal(issue, files.AccessIssue);

        await files.AllowFolderAsync();
        Assert.Equal(("no", issue), (files.AllowError, files.AccessIssue));

        await files.AllowFolderAsync();
        Assert.Equal((null, null, null, true), (files.AccessIssue, files.AllowError, files.Error, files.Scanned));
    }

    [Fact]
    public async Task Lookup_PollsUntilTheJobIsDone_ThenWorksOutTheResult()
    {
        var time = new SignalingFakeTimeProvider();
        sortService.PollJobAsync(7, false, Arg.Any<CancellationToken>()).Returns(Job(JavinizerJobStatus.Running), Job(JavinizerJobStatus.Completed));
        sortService.PollJobAsync(7, true, Arg.Any<CancellationToken>()).Returns(Job(JavinizerJobStatus.Completed, "full"));
        var matched = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var lookup = new LookupStep(session, sortService, time, _ =>
        {
            matched.SetResult();
            return Task.CompletedTask;
        });

        lookup.StartPolling();
        Assert.Equal(new TaskActivity("Sorting · movie sort", "Looking up the movie…", true), activities.Current);
        await time.WaitForTimerAsync();
        time.Advance(TimeSpan.FromSeconds(2));
        await matched.Task.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Equal((SortPhase.Matched, "full"), (session.Phase, session.JobData!.Id));
        Assert.Equal(new TaskActivity("Sorting · movie sort", "The movie is looked up.", false), activities.Current);
    }

    [Fact]
    public void Activity_OfAKnownMovie_CarriesItsCode()
    {
        session.Torrent = new TorrentDownload { MovieCode = "ABCD-123" };

        session.StartActivity("Looking up the movie…");

        Assert.Equal(new TaskActivity("Sorting · ABCD-123", "Looking up the movie…", true, MovieCode: "ABCD-123"), activities.Current);
    }

    [Fact]
    public async Task Lookup_LeavingThePage_EndsTheActivity()
    {
        var gate = new TaskCompletionSource<JavinizerBatchJobResult>();
        sortService.PollJobAsync(7, Arg.Any<bool>(), Arg.Any<CancellationToken>()).Returns(call => gate.Task.WaitAsync(call.Arg<CancellationToken>()));
        var lookup = new LookupStep(session, sortService, new FakeTimeProvider(), _ => Task.CompletedTask);

        lookup.StartPolling();
        await lookup.DisposeAsync();

        Assert.Equal(new TaskActivity("Sorting · movie sort", "Stopped following the lookup.", false), activities.Current);
    }

    [Fact]
    public async Task Lookup_JavinizerUnreachable_KeepsTheJob_AndCanBeTriedAgain()
    {
        sortService.PollJobAsync(7, true, Arg.Any<CancellationToken>()).Returns(new JavinizerBatchJobResult(false, null, "unreachable"), Job(JavinizerJobStatus.Reverted), Job(JavinizerJobStatus.Organized));
        await using var lookup = new LookupStep(session, sortService, new FakeTimeProvider(), _ => Task.CompletedTask);

        Assert.True(await lookup.ResumeAsync());
        Assert.Equal(("unreachable", SortPhase.LookingUp), (lookup.Error, session.Phase));

        await lookup.RetryAsync();
        Assert.Contains("moved back", lookup.Error);

        await lookup.RetryAsync();
        Assert.Equal((null, SortPhase.Organized), (lookup.Error, session.Phase));
    }

    [Fact]
    public async Task Result_OnlyAsksForFolders_OnceNothingIsOpen()
    {
        var result = Result();
        session.Phase = SortPhase.Matched;
        session.JobData = Matched();
        session.ActorConflicts = [Conflict("Name"), Conflict("Name")];

        await result.ReloadAsync();
        Assert.Equal((1, false), (result.OpenQuestions, result.CanSort));
        await sortService.DidNotReceiveWithAnyArgs().PreviewAsync(default, default!, default!, default);

        session.ActorConflicts = [];
        sortService.PreviewAsync(7, "1", "/media", Arg.Any<CancellationToken>()).Returns(new JavinizerOrganizePreviewResult(true, new OrganizePreviewResponseDto(), null));
        await result.ReloadAsync();
        Assert.Equal((0, true), (result.OpenQuestions, result.CanSort));
    }

    [Fact]
    public async Task Result_AnOlderAnswer_DoesntReplaceANewerOne()
    {
        var result = Result();
        session.Phase = SortPhase.Matched;
        session.JobData = Matched();
        var slow = new TaskCompletionSource<JavinizerOrganizePreviewResult>();
        sortService.PreviewAsync(7, "1", "/media", Arg.Any<CancellationToken>()).Returns(slow.Task);
        sortService.PreviewAsync(7, "1", "/vr", Arg.Any<CancellationToken>()).Returns(new JavinizerOrganizePreviewResult(true, new OrganizePreviewResponseDto { FolderName = "new" }, null));

        var first = result.ReloadAsync();
        await result.SelectDestinationAsync("/vr");
        slow.SetResult(new JavinizerOrganizePreviewResult(true, new OrganizePreviewResponseDto { FolderName = "old" }, null));
        await first;

        Assert.Equal("new", result.Previews["1"].FolderName);
    }

    [Fact]
    public async Task Queued_WhenTheSortEnds_ReadsTheJobAgain()
    {
        var reloads = 0;
        var queued = new QueuedSortStep(session, sortQueue, Substitute.For<IVrMergeJobTracker>(), _ =>
        {
            reloads++;
            return Task.CompletedTask;
        });
        sortQueue.FindAsync(7, Arg.Any<CancellationToken>()).Returns(Sort(SortStage.Waiting), Sort(SortStage.Organizing), Sort(SortStage.Sorted), Sort(SortStage.Sorted));

        for (var i = 0; i < 4; i++) await queued.RefreshAsync();

        Assert.Equal(1, reloads);
    }

    [Fact]
    public async Task Queued_ARefusedChange_SaysWhy()
    {
        var queued = new QueuedSortStep(session, sortQueue, Substitute.For<IVrMergeJobTracker>(), _ => Task.CompletedTask);
        session.Queued = Sort(SortStage.Waiting);
        sortQueue.FindAsync(7, Arg.Any<CancellationToken>()).Returns(Sort(SortStage.Organizing));
        sortQueue.RemoveAsync(7, Arg.Any<CancellationToken>()).Returns(OperationResult.Fail("being sorted"));

        await queued.TakeOutAsync();

        Assert.Equal(("being sorted", SortStage.Organizing), (queued.Error, session.Queued!.Stage));
    }

    [Fact]
    public async Task Review_FixAndExclude_ApplyToEveryFileOfTheMovie()
    {
        var reloads = 0;
        var review = new ReviewStep(session, sortService, _ =>
        {
            reloads++;
            return Task.CompletedTask;
        });
        var movie = new MovieViewDto { Id = "ABCD-123", Code = "ABCD-123" };
        session.JobData = new BatchJobResponseDto { Results = new() { ["a"] = SortPageFixture.Result("1", movie), ["b"] = SortPageFixture.Result("2", movie) } };
        sortService.PollJobAsync(7, true, Arg.Any<CancellationToken>()).Returns(new JavinizerBatchJobResult(true, session.JobData, null));
        sortService.RescrapeAsync(7, Arg.Any<string>(), "EFGH-456", Arg.Any<CancellationToken>()).Returns(OperationResult.Ok());
        sortService.ExcludeResultAsync(7, Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(OperationResult.Fail("no"));
        var match = Assert.Single(session.Matches);

        review.SetFixMatchInput(match.Id, " EFGH-456 ");
        await review.FixMatchAsync(match);
        await sortService.Received(1).RescrapeAsync(7, "1", "EFGH-456", Arg.Any<CancellationToken>());
        await sortService.Received(1).RescrapeAsync(7, "2", "EFGH-456", Arg.Any<CancellationToken>());
        Assert.Null(session.ReviewError);

        await review.ExcludeAsync(match);
        Assert.Equal(("no", 2), (session.ReviewError, reloads));
        Assert.Empty(review.Excluding);
    }

    [Fact]
    public async Task PutBack_FollowsTheNewLookup_OrSaysWhyNot()
    {
        session.Phase = SortPhase.Matched;
        planService.PutBackAsync(7, "/media", Arg.Any<CancellationToken>()).Returns(OperationResult.Fail("no"), OperationResult.Ok());

        await files.PutBackAsync();
        Assert.Equal(("no", SortPhase.Matched, 0), (session.ReviewError, session.Phase, lookupsStarted));

        await files.PutBackAsync();
        Assert.Equal((null, SortPhase.LookingUp, 1), (session.ReviewError, session.Phase, lookupsStarted));
        Assert.False(files.StartingLookup);
    }

    [Fact]
    public async Task FailedCalls_DontLeaveTheStepsBusy()
    {
        sortService.ScanAsync(7, "/dl", true, Arg.Any<CancellationToken>()).Returns(new TorrentScanResult(false, null, "403",
            new DestinationAccessIssue(new DestinationAccessPath(DestinationAccessPathKind.DownloadFolder, "", "/dl"), DestinationAccessProblem.NotAllowed)));
        sortService.AllowScanFolderAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns<OperationResult>(_ => throw new InvalidOperationException());
        sortService.FixLayoutAsync(Arg.Any<int>(), Arg.Any<IReadOnlyCollection<string>>(), Arg.Any<CancellationToken>()).Returns<OperationResult>(_ => throw new InvalidOperationException());
        files.SetDownloadPath("/dl", mapped: false);
        var result = Result();
        await files.OpenDownloadAsync(lookUpWhenClear: false);

        await Assert.ThrowsAsync<InvalidOperationException>(() => files.AllowFolderAsync());
        await Assert.ThrowsAsync<InvalidOperationException>(() => result.FixLayoutAsync([]));

        Assert.False(files.AllowingFolder);
        Assert.False(result.FixingLayout);
    }

    private ResultStep Result() => new(session, sortService, planService, sortQueue, TestConfig.Empty, Substitute.For<IAutomaticSortSettingsService>(), _ => Task.CompletedTask);

    private static BatchJobResponseDto Matched() =>
        new() { Id = "job", Results = new() { ["a"] = SortPageFixture.Result("1", new MovieViewDto { Id = "ABCD-123", Code = "ABCD-123" }) } };

    private static JavinizerBatchJobResult Job(string status, string id = "job") => new(true, new BatchJobResponseDto { Id = id, Status = status }, null);

    private static SortActorConflict Conflict(string name) => new(1, "ABCD-123", "ABCD-123", IsIdentity: false, name, "Known", []);

    private static QueuedSort Sort(SortStage stage) => new() { TorrentDownloadId = 7, Destination = "/media", Stage = stage };

    [Fact]
    public async Task Cleanup_WhenTheCheckFails_IsBlocked_AndLogsWhy()
    {
        var service = Substitute.For<ITorrentSortService>();
        service.CheckCleanupAllowedAsync(default).ThrowsAsyncForAnyArgs(new IOException("share is offline"));
        var logger = new ListLogger<CleanupStep>();
        var step = new CleanupStep(TestServices.WizardSession(), service, logger);

        await step.EnsureEligibilityCheckedAsync();

        Assert.False(step.CleanupAllowed);
        Assert.Contains("share is offline", step.CleanupBlockedReason);
        Assert.IsType<IOException>(Assert.Single(logger.Entries).Exception);
    }
}
