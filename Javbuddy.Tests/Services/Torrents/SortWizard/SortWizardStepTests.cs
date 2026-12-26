using Javbuddy.Services.Common;
using Javbuddy.Services.Javinizer;
using Javbuddy.Services.Torrents;
using Javbuddy.Services.Torrents.SortWizard;
using Javbuddy.Tests.TestSupport;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using NSubstitute;

namespace Javbuddy.Tests.Services.Torrents.SortWizard;

/// <summary>Exercises the wizard's step parts on their own — no coordinator, no real delays.</summary>
public class SortWizardStepTests
{
    [Fact]
    public async Task ScanStep_ScanWithNothingMatched_SelectsVideoFilesOnly()
    {
        var sortService = Substitute.For<ITorrentSortService>();
        sortService.ScanAsync(7, "/dl", Arg.Any<CancellationToken>()).Returns(new TorrentScanResult(true,
        [
            new FileInfoDto { Name = "a.mp4", Path = "/dl/a.mp4" },
            new FileInfoDto { Name = "readme.txt", Path = "/dl/readme.txt" },
            new FileInfoDto { Name = "sub", Path = "/dl/sub", IsDir = true }
        ], null));
        var session = new WizardSession(TestServices.TaskActivityTracker()) { TorrentDownloadId = 7 };
        var scan = new ScanStep(session, sortService);
        scan.SetSourcePath("/dl", mapped: false);

        await scan.ScanAsync();

        Assert.Equal(["/dl/a.mp4"], scan.SelectedFilePaths);
        Assert.False(scan.Scanning);
    }

    [Fact]
    public async Task ScanStep_LeavesOutAnAdMatchedByItsFolder_ButLetsTheUserSelectIt()
    {
        var sortService = Substitute.For<ITorrentSortService>();
        sortService.ScanAsync(Arg.Any<int>(), "/dl", Arg.Any<CancellationToken>()).Returns(new TorrentScanResult(true,
        [
            new FileInfoDto { Name = "ad.mp4", Path = "/dl/ad.mp4", Size = 1_900_000, Matched = true, MovieId = "ABCD-123" },
            new FileInfoDto { Name = "ABCD-123.mp4", Path = "/dl/ABCD-123.mp4", Size = 2_900_000_000, Matched = true, MovieId = "ABCD-123" },
        ], null));
        var scan = new ScanStep(new WizardSession(TestServices.TaskActivityTracker()), sortService);
        scan.SetSourcePath("/dl", mapped: false);

        await scan.ScanAsync();
        Assert.Equal(["/dl/ABCD-123.mp4"], scan.SelectedFilePaths);

        scan.ToggleFileSelection("/dl/ad.mp4", true);
        Assert.Equal(2, scan.SelectedFilePaths.Count);

        scan.SelectMatchedFiles();
        Assert.Equal(["/dl/ABCD-123.mp4"], scan.SelectedFilePaths);
    }

    [Fact]
    public async Task ScanStep_WhenEveryMatchedVideoIsUnclear_SelectsNothing()
    {
        var sortService = Substitute.For<ITorrentSortService>();
        sortService.ScanAsync(Arg.Any<int>(), "/dl", Arg.Any<CancellationToken>()).Returns(new TorrentScanResult(true,
        [
            new FileInfoDto { Name = "one.mp4", Path = "/dl/one.mp4", Size = 2_900_000_000, Matched = true, MovieId = "ABCD-123" },
            new FileInfoDto { Name = "two.mp4", Path = "/dl/two.mp4", Size = 2_800_000_000, Matched = true, MovieId = "ABCD-123" },
        ], null));
        var scan = new ScanStep(new WizardSession(TestServices.TaskActivityTracker()), sortService);
        scan.SetSourcePath("/dl", mapped: false);

        await scan.ScanAsync();

        Assert.Empty(scan.SelectedFilePaths);
    }

    [Fact]
    public async Task OrganizeStep_TickerNotifiesEverySecondUntilOrganizeReturns()
    {
        var time = new SignalingFakeTimeProvider();
        var release = new TaskCompletionSource<OperationResult>();
        var sortService = Substitute.For<ITorrentSortService>();
        sortService.OrganizeAsync(7, "/media", Arg.Any<CancellationToken>()).Returns(release.Task);
        var session = new WizardSession(TestServices.TaskActivityTracker()) { TorrentDownloadId = 7, Destination = "/media" };
        var notifications = 0;
        var ticked = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var armed = false;
        session.Changed += () =>
        {
            notifications++;
            if (Volatile.Read(ref armed)) ticked.TrySetResult();
        };
        var organize = new OrganizeStep(session, sortService, time, NullLogger<OrganizeStep>.Instance);

        var running = organize.OrganizeAsync();
        await time.WaitForTimerAsync(); // the ticker is waiting on the clock
        var before = notifications;
        Volatile.Write(ref armed, true);
        time.Advance(TimeSpan.FromSeconds(1));
        await ticked.Task.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.True(organize.Organizing);
        Assert.True(notifications > before);
        Assert.Equal(TimeSpan.FromSeconds(1), organize.OrganizeElapsed);

        release.SetResult(new OperationResult(true, null));
        await running;

        Assert.False(organize.Organizing);
        Assert.Equal(WizardStep.Done, session.Step);
    }

    [Fact]
    public async Task ScrapeStep_PollLoopMovesToReviewWhenJobCompletes_AndDisposeStopsIt()
    {
        var time = new FakeTimeProvider();
        var sortService = Substitute.For<ITorrentSortService>();
        sortService.PollJobAsync(7, Arg.Any<bool>(), Arg.Any<CancellationToken>())
            .Returns(ci => new JavinizerBatchJobResult(true, new BatchJobResponseDto { Status = JavinizerJobStatus.Completed }, null));
        var session = new WizardSession(TestServices.TaskActivityTracker()) { TorrentDownloadId = 7 };
        var scrape = new ScrapeStep(session, sortService, TestConfig.Empty, time);

        var reviewing = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        session.Changed += () =>
        {
            if (session.Step == WizardStep.Review) reviewing.TrySetResult();
        };

        scrape.StartPolling();
        await reviewing.Task.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Equal(WizardStep.Review, session.Step);
        await scrape.DisposeAsync();
    }

    [Fact]
    public async Task ScanStep_AllowFolder_AllowsTheOfferedFolderAndScansAgain()
    {
        var sortService = Substitute.For<ITorrentSortService>();
        var issue = new DestinationAccessIssue(new DestinationAccessPath(DestinationAccessPathKind.DownloadFolder, "", "/dl"), DestinationAccessProblem.NotAllowed);
        sortService.ScanAsync(Arg.Any<int>(), "/dl/x", Arg.Any<CancellationToken>()).Returns(
            new TorrentScanResult(false, null, "403", issue), new TorrentScanResult(true, [], null));
        sortService.AllowScanFolderAsync("/dl", Arg.Any<CancellationToken>()).Returns(OperationResult.Fail("no"), OperationResult.Ok());
        var scan = new ScanStep(new WizardSession(TestServices.TaskActivityTracker()), sortService);
        scan.SetSourcePath("/dl/x", mapped: false);

        await scan.ScanAsync();
        Assert.Equal(issue, scan.AccessIssue);

        await scan.AllowFolderAsync();
        Assert.Equal(("no", issue), (scan.AllowError, scan.AccessIssue));

        await scan.AllowFolderAsync();
        Assert.Null(scan.AccessIssue);
        Assert.Null(scan.AllowError);
        Assert.Null(scan.ScanError);
        Assert.NotNull(scan.ScannedFiles);
    }

    [Fact]
    public async Task FailedCalls_DontLeaveTheStepsBusy()
    {
        var sortService = Substitute.For<ITorrentSortService>();
        sortService.ScanAsync(Arg.Any<int>(), Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(new TorrentScanResult(false, null, "403",
            new DestinationAccessIssue(new DestinationAccessPath(DestinationAccessPathKind.DownloadFolder, "", "/dl"), DestinationAccessProblem.NotAllowed)));
        sortService.AllowScanFolderAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns<OperationResult>(_ => throw new InvalidOperationException());
        sortService.FixLayoutAsync(Arg.Any<int>(), Arg.Any<IReadOnlyCollection<string>>(), Arg.Any<CancellationToken>()).Returns<OperationResult>(_ => throw new InvalidOperationException());
        var session = new WizardSession(TestServices.TaskActivityTracker());
        var scan = new ScanStep(session, sortService);
        var preview = new PreviewStep(session, sortService);
        await scan.ScanAsync();

        await Assert.ThrowsAsync<InvalidOperationException>(() => scan.AllowFolderAsync());
        await Assert.ThrowsAsync<InvalidOperationException>(() => preview.FixLayoutAsync([]));

        Assert.False(scan.AllowingFolder);
        Assert.False(preview.FixingLayout);
    }
}
