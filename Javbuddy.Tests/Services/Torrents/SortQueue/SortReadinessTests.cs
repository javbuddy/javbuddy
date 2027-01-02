using Javbuddy.Models;
using Javbuddy.Services.Common;
using Javbuddy.Services.Infrastructure;
using Javbuddy.Services.Javinizer;
using Javbuddy.Services.Torrents;
using Javbuddy.Services.Torrents.SortQueue;
using Javbuddy.Services.Torrents.SortWizard;
using Javbuddy.Tests.TestSupport;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using NSubstitute;

namespace Javbuddy.Tests.Services.Torrents.SortQueue;

/// <summary>Whether a download may be sorted without a visit to its sort page.</summary>
public sealed class SortReadinessTests : IDisposable
{
    private const string Part1 = "/dl/ABCD-123/ABCD-123-1.mp4", Part2 = "/dl/ABCD-123/ABCD-123-2.mp4";

    private readonly SortPageFixture page = new(t => t.Status = TorrentDownloadStatus.Completed);
    private readonly SortReadinessTracker tracker = TestServices.SortReadinessTracker();
    private readonly SortReadinessService service;

    public SortReadinessTests()
    {
        page.SortQueue.AddAsync(default!, default).ReturnsForAnyArgs(OperationResult.Ok());
        SetConflicts();
        service = Create(SortPageFixture.Destinations);
    }

    public void Dispose() => page.Dispose();

    private SortReadinessService Create(Microsoft.Extensions.Configuration.IConfiguration configuration) =>
        new(page.Factory, page.SortService, page.PlanService, page.SortQueue, SortPageFixture.CreatePathMapping(), tracker, TestServices.TorrentChangeNotifier(), new AutomaticSortSettingsService(page.Factory, configuration, TestServices.TorrentChangeNotifier()));

    private static MovieViewDto Movie(string code = "ABCD-123") => new()
    {
        Id = code,
        Code = code.ToLowerInvariant(),
        Title = "Paper Boats",
        Maker = "Sample Studio",
        ReleaseYear = 2024,
        Actresses = [new ActressViewDto { FirstName = "Sample" }],
    };

    private void SetConflicts(params SortActorConflict[] conflicts) =>
        page.SortService.SettleActorConflictsAsync(page.TorrentId, Arg.Any<CancellationToken>()).Returns(conflicts);

    private void SetPreview(OrganizePreviewResponseDto? preview, string? error = null) =>
        page.SortService.PreviewAsync(page.TorrentId, Arg.Any<string>(), Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(new JavinizerOrganizePreviewResult(preview is not null, preview, error));

    private async Task<string> QuestionAsync()
    {
        var result = await service.CheckAsync(page.TorrentId);
        Assert.Equal(SortReadinessState.NeedsYou, result.State);
        return Assert.Single(result.Questions);
    }

    [Fact]
    public async Task WhenTheRestOfAPackIsLeftOut_ItSaysHowToFinish()
    {
        await page.Factory.AddAsync(new TorrentDownloadMovie { TorrentDownloadId = page.TorrentId, MovieCode = "WXYZ-001", SortedAt = DateTime.UtcNow });
        page.SetJob(JavinizerJobStatus.Completed, SortPageFixture.Result("r1", Movie()));
        (await page.SortService.PollJobAsync(page.TorrentId, true)).Data!.Excluded = new() { ["r1"] = true };

        Assert.Equal("The other movies are left out, so nothing is left to sort. Press Review to finish.", await QuestionAsync());
    }

    [Fact]
    public async Task ACompleteMatchOfTheGrabbedMovie_IsReady_AndQuickSortQueuesIt()
    {
        page.SetJob(JavinizerJobStatus.Completed, SortPageFixture.Result("r1", Movie()));

        Assert.Equal(SortReadinessState.Ready, (await service.CheckAsync(page.TorrentId)).State);
        Assert.Equal(SortReadinessState.Ready, tracker.Get(page.TorrentId, "job-123")?.State);
        // Looked up again since.
        Assert.Null(tracker.Get(page.TorrentId, "job-124"));

        var result = Assert.IsType<SortAttempt>(await service.SortAsync(page.TorrentId));
        Assert.True(result.Success);
        await page.SortQueue.Received(1).AddAsync(Arg.Is<SortRequest>(r => r.Destination == "/media/jav" && !r.DeleteAfterwards && r.Merges.Count == 0 && r.Unseen), Arg.Any<CancellationToken>());
        Assert.Same(Assert.Single(page.SortQueue.ReceivedCalls(), c => c.GetMethodInfo().Name == nameof(ISortQueueService.AddAsync)).GetArguments()[0], result.Queued);
        Assert.Empty(result.Reservations);
    }

    /// <summary>The page shows one reason, and the rest of the result has all of them.</summary>
    [Fact]
    public async Task ASortThatIsRefused_HasEveryQuestion_AndQueuedNothing()
    {
        var movie = Movie();
        (movie.Actresses, movie.Maker) = (null, null);
        page.SetJob(JavinizerJobStatus.Completed, SortPageFixture.Result("r1", movie));

        var result = Assert.IsType<SortAttempt>(await service.SortAsync(page.TorrentId));

        Assert.Equal((false, "No actresses.", null), (result.Success, result.ErrorMessage, result.Queued));
        Assert.Equal(["No actresses.", "No maker / studio."], result.Readiness.Questions);
        await page.SortQueue.DidNotReceiveWithAnyArgs().AddAsync(default!, default);
    }

    /// <summary>Only Prepare looks up movies.</summary>
    [Theory]
    [InlineData(null)]
    [InlineData(JavinizerJobStatus.Running)]
    [InlineData(JavinizerJobStatus.Completed)]
    [InlineData(JavinizerJobStatus.Reverted)]
    public async Task ACheckOrASort_StartsNoLookup(string? status)
    {
        if (status is not null) page.SetJob(status, SortPageFixture.Result("r1", Movie()));

        await service.CheckAsync(page.TorrentId);
        await service.SortAsync(page.TorrentId);

        await page.PlanService.DidNotReceiveWithAnyArgs().LookUpAsync(default, default!, default!, default);
        await page.SortService.DidNotReceiveWithAnyArgs().ScanAsync(default, default!, default, default);
        await page.SortService.DidNotReceiveWithAnyArgs().RescrapeAsync(default, default!, default!, default);
    }

    /// <summary>javinizer-go organized part of a pack by itself. Asking for its job then marks that part as sorted and has the
    /// rest looked up, so the next answer is about a new job.</summary>
    [Fact]
    public async Task WhenTheRestOfAPackIsLookedUpMeanwhile_ItIsLookingUp()
    {
        page.SetJob(JavinizerJobStatus.Organized, SortPageFixture.Result("r1", Movie()));
        page.SortService.SettleActorConflictsAsync(page.TorrentId, Arg.Any<CancellationToken>()).Returns(_ =>
        {
            page.SetJob("job-124", JavinizerJobStatus.Running);
            return [];
        });

        var result = await service.CheckAsync(page.TorrentId);

        Assert.Equal(("job-124", SortReadinessState.LookingUp), (result.JobId, result.State));
        Assert.Empty(result.Questions);
        Assert.Same(result, tracker.Get(page.TorrentId, "job-124"));
        // The background worker follows it, and not by asking again at once: that is up to its own interval.
        using var stop = new CancellationTokenSource();
        var followed = tracker.NextAsync(stop.Token);
        Assert.True(followed.IsCompletedSuccessfully);
        Assert.Equal((page.TorrentId, false), await followed);
        Assert.Equal(SortReadinessState.LookingUp, (await service.CheckAsync(page.TorrentId)).State);
        var next = tracker.NextAsync(stop.Token);
        Assert.False(next.IsCompleted);
        await stop.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => next);
    }

    [Fact]
    public async Task AnotherMovieThanGrabbed_NeedsYou()
    {
        page.SetJob(JavinizerJobStatus.Completed, SortPageFixture.Result("r1", Movie("WXYZ-001")));

        Assert.Equal("The files belong to WXYZ-001, but ABCD-123 was downloaded.", await QuestionAsync());
        Assert.False((await service.SortAsync(page.TorrentId)).Success);
        await page.SortQueue.DidNotReceiveWithAnyArgs().AddAsync(default!, default);
    }

    [Fact]
    public async Task APack_IsReady_OnceJavbuddyHasEveryMovie()
    {
        page.SetJob(JavinizerJobStatus.Completed, SortPageFixture.Result("r1", Movie()), SortPageFixture.Result("r2", Movie("WXYZ-001")));
        page.SortService.PreviewAsync(page.TorrentId, "r2", Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(new JavinizerOrganizePreviewResult(true, new OrganizePreviewResponseDto { FolderName = "WXYZ-001" }, null));

        var ready = await service.CheckAsync(page.TorrentId);
        Assert.Equal((SortReadinessState.Ready, 2), (ready.State, ready.Movies.Count));
        Assert.True((await service.SortAsync(page.TorrentId)).Success);
        await page.SortQueue.Received(1).AddAsync(Arg.Is<SortRequest>(r => r.Movies.Count == 2), Arg.Any<CancellationToken>());

        page.PlanService.FindTrackedAsync(default!, default).ReturnsForAnyArgs(SortPageFixture.Tracked("ABCD-123"));
        Assert.Equal("Javbuddy doesn't have WXYZ-001 yet.", await QuestionAsync());

        // Answered on the sort page.
        tracker.SetToAdd(page.TorrentId, "wxyz-001", true);
        Assert.Equal(SortReadinessState.Ready, (await service.CheckAsync(page.TorrentId)).State);
        tracker.SetToAdd(page.TorrentId, "WXYZ-001", false);
        Assert.Equal(SortReadinessState.NeedsYou, (await service.CheckAsync(page.TorrentId)).State);
    }

    [Fact]
    public async Task TwoFilesWithTheSameNewName_NeedYou()
    {
        page.SetJob(JavinizerJobStatus.Completed, SortPageFixture.Result("a", Movie()), SortPageFixture.Result("b", Movie()));
        SetPreview(new OrganizePreviewResponseDto { FolderName = "ABCD-123", VideoFiles = ["/media/jav/ABCD-123/ABCD-123.mp4"] });

        Assert.StartsWith("2 files would both be named ABCD-123.mp4.", await QuestionAsync());
    }

    [Fact]
    public async Task ASeedingGoalForATracker_AndNoTrackerReported_NeedsYou()
    {
        await page.Factory.AddAsync(new AutomaticSortSettings { SeedRules = [new SeedRule { Tracker = "tracker.example", Days = 30 }] });
        page.SetJob(JavinizerJobStatus.Completed, SortPageFixture.Result("r1", Movie()));

        Assert.StartsWith("qBittorrent doesn't say which tracker this torrent uses.", await QuestionAsync());
    }

    [Fact]
    public async Task AFileWithoutAMovie_NeedsYou()
    {
        page.SetJob(JavinizerJobStatus.Completed, SortPageFixture.Result("r1", Movie()), SortPageFixture.Result("extra", null));

        Assert.Equal("No movie found for extra.mp4.", await QuestionAsync());
    }

    [Fact]
    public async Task MissingMetadata_NeedsYou()
    {
        var movie = Movie();
        movie.Actresses = [];
        page.SetJob(JavinizerJobStatus.Completed, SortPageFixture.Result("r1", movie));

        Assert.Equal("No actresses.", await QuestionAsync());
    }

    [Fact]
    public async Task AFolderJavbuddyCannotRead_OrNoRoomInTheLibrary_NeedsYou()
    {
        page.SetJob(JavinizerJobStatus.Completed, SortPageFixture.Result("r1", Movie()));
        SetPreview(new OrganizePreviewResponseDto { FolderName = "Paper Boats" });
        Assert.StartsWith("Paper Boats/ isn't read as ABCD-123", await QuestionAsync());

        SetPreview(null, "no template");
        Assert.Equal("no template", await QuestionAsync());

        SetPreview(new OrganizePreviewResponseDto { FolderName = "ABCD-123" });
        page.PlanService.CheckDestinationSpaceAsync("/dl/ABCD-123/r1.mp4", "/media/jav", Arg.Any<long>(), false, Arg.Any<CancellationToken>()).Returns("full");
        Assert.Equal("full", await QuestionAsync());
    }

    [Fact]
    public async Task APlannedMerge_IsCheckedAndHandedToTheQueue()
    {
        var result = SortPageFixture.Result("r1", Movie());
        page.SetJob(JavinizerJobStatus.Completed, result);
        page.PlanService.GetPlannedMergesAsync(default, default!, default).ReturnsForAnyArgs(new Dictionary<string, TorrentMerge>
        {
            [result.FilePath!] = new()
            {
                OutputPath = result.FilePath!,
                ChapterName = "ABCD-123",
                Parts = [new() { Position = 1, Path = Part2, Size = 10 }, new() { Position = 0, Path = Part1, Size = 20 }],
            },
        });

        var ready = await service.CheckAsync(page.TorrentId);
        Assert.Equal(SortReadinessState.Ready, ready.State);
        Assert.Equal([Part1, Part2], Assert.Single(ready.Merges).Parts.Select(p => p.Path));
        await page.PlanService.Received().CheckDestinationSpaceAsync(Arg.Any<string>(), Arg.Any<string>(), 30, false, Arg.Any<CancellationToken>());

        page.PlanService.CheckMergeAsync(default!, default!, default!, default).ReturnsForAnyArgs(new SortMergeCheck([], ["Different codecs."]));
        Assert.Equal("Different codecs.", await QuestionAsync());
    }

    [Theory]
    [InlineData("ABCD00123.mp4", "ABCD00123", "ABCD-123")]
    [InlineData("ABCD00123-merged.mp4", "ABCD00123", "ABCD-123")]
    [InlineData("ABCD00123.mp4", "DEMO-305", "DEMO-305")]
    // Queued as another movie before the match was corrected.
    [InlineData("WXYZ00001.mp4", "WXYZ-001", "ABCD-123")]
    public async Task APlannedMerge_IsNamedAfterTheMovieFound_UnlessTheUserNamedIt(string file, string planned, string expected)
    {
        var result = SortPageFixture.Result("r1", Movie(), "/dl/ABCD-123/" + file);
        page.SetJob(JavinizerJobStatus.Completed, result);
        page.PlanService.GetPlannedMergesAsync(default, default!, default).ReturnsForAnyArgs(new Dictionary<string, TorrentMerge>
        {
            [result.FilePath!] = new() { OutputPath = result.FilePath!, ChapterName = planned, Parts = [new() { Position = 0, Path = Part1, Size = 20 }, new() { Position = 1, Path = Part2, Size = 10 }] },
        });

        Assert.Equal(expected, Assert.Single((await service.CheckAsync(page.TorrentId)).Merges).ChapterName);
    }

    [Fact]
    public async Task AMergeAlreadyMade_KeepsItsName_SoItIsntMadeAgain()
    {
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            var output = Path.Combine(folder.FullName, "ABCD00123.mp4");
            await File.WriteAllTextAsync(output, "x");
            var result = SortPageFixture.Result("r1", Movie());
            page.SetJob(JavinizerJobStatus.Completed, result);
            page.PlanService.GetPlannedMergesAsync(default, default!, default).ReturnsForAnyArgs(new Dictionary<string, TorrentMerge>
            {
                [result.FilePath!] = new() { OutputPath = output, ChapterName = "ABCD00123", MergedAt = DateTime.UtcNow, MergedSize = 1, Parts = [new() { Position = 0, Path = Part1, Size = 20 }, new() { Position = 1, Path = Part2, Size = 10 }] },
            });

            Assert.Equal("ABCD00123", Assert.Single((await service.CheckAsync(page.TorrentId)).Merges).ChapterName);
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task APackWithAMerge_NeedsRoomForTheOtherMoviesToo()
    {
        var merged = SortPageFixture.Result("r1", Movie());
        page.SetJob(JavinizerJobStatus.Completed, merged, SortPageFixture.Result("r2", Movie("WXYZ-001")));
        page.SortService.PreviewAsync(page.TorrentId, "r2", Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(new JavinizerOrganizePreviewResult(true, new OrganizePreviewResponseDto { FolderName = "WXYZ-001" }, null));
        page.PlanService.GetPlannedMergesAsync(default, default!, default).ReturnsForAnyArgs(new Dictionary<string, TorrentMerge>
        {
            [merged.FilePath!] = new() { OutputPath = merged.FilePath!, ChapterName = "ABCD-123", Parts = [new() { Position = 0, Path = Part1, Size = 20 }, new() { Position = 1, Path = Part2, Size = 10 }] },
        });
        using (var db = page.Factory.CreateDbContext())
        {
            db.TorrentDownloads.Single().Size = 100;
            db.SaveChanges();
        }

        Assert.Equal(SortReadinessState.Ready, (await service.CheckAsync(page.TorrentId)).State);

        await page.PlanService.Received().CheckDestinationSpaceAsync(Arg.Any<string>(), Arg.Any<string>(), 100, false, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task AnActorConflict_CanBeAnsweredInTheRow_OnlyWhenNothingElseIsOpen()
    {
        var conflict = new SortActorConflict(7, "abcd-123", "ABCD-123", false, "B. Example", "B. Sample", [JavinizerConflictResolution.AddAlias]);
        SetConflicts(conflict);
        var movie = Movie();
        page.SetJob(JavinizerJobStatus.Completed, SortPageFixture.Result("r1", movie));
        Assert.Equal("Is B. Example the same person as B. Sample?", await QuestionAsync());
        Assert.Equal(conflict, tracker.Get(page.TorrentId, "job-123")!.ActorConflict);

        movie.Maker = null;
        var both = await service.CheckAsync(page.TorrentId);
        Assert.Equal(2, both.Questions.Count);
        Assert.Null(both.ActorConflict);

        movie.Maker = "Sample Studio";
        page.SortService.ResolveActorConflictAsync(7, JavinizerConflictResolution.AddAlias, null, Arg.Any<CancellationToken>()).Returns(_ =>
        {
            SetConflicts();
            return OperationResult.Ok();
        });
        Assert.True((await service.ConfirmSamePersonAsync(page.TorrentId, conflict)).Success);
        Assert.Equal(SortReadinessState.Ready, tracker.Get(page.TorrentId, "job-123")!.State);
    }

    private static readonly SortActorConflict Open = new(7, "abcd-123", "ABCD-123", false, "B. Example", "B. Sample", [JavinizerConflictResolution.AddAlias]);

    /// <summary>The downloads the worker would check next, in order.</summary>
    private async Task<List<int>> RequestedAsync()
    {
        const int End = -1;
        tracker.Request(End);
        List<int> ids = [];
        while ((await tracker.NextAsync(CancellationToken.None)).Id is var id && id != End) ids.Add(id);
        return ids;
    }

    /// <summary>Only what still waits for an answer about a name is checked again. Nothing else is asked, so nothing that was
    /// chosen for the others changes.</summary>
    [Fact]
    public async Task AfterAnAliasChanges_OnlyDownloadsThatWaitOnAName_AreCheckedAgain()
    {
        async Task<int> AddAsync(string code, bool asks = true, string? checkedJob = null, SortStage? stage = null, Action<TorrentDownload>? configure = null)
        {
            var download = new TorrentDownload { Movie = new Movie { Code = code }, MovieCode = code, Status = TorrentDownloadStatus.Seeding, JavinizerBatchJobId = $"job-{code}" };
            configure?.Invoke(download);
            await page.Factory.AddAsync(download);
            if (stage is { } s) await page.Factory.AddAsync(new QueuedSort { TorrentDownloadId = download.Id, JavinizerJobId = "j", Destination = "/m", Stage = s });
            tracker.Set(download.Id, SortReadiness.NeedsYou(checkedJob ?? download.JavinizerBatchJobId, "open") with { ActorConflicts = asks ? [Open] : [] });
            return download.Id;
        }

        var waiting = await AddAsync("WXYZ-001");
        await AddAsync("WXYZ-002", asks: false);
        await AddAsync("WXYZ-003", configure: d => d.SortedAt = DateTime.UtcNow);
        await AddAsync("WXYZ-004", configure: d => d.RemovedFromClientAt = DateTime.UtcNow);
        await AddAsync("WXYZ-005", stage: SortStage.Organizing);
        await AddAsync("WXYZ-006", stage: SortStage.Failed);
        await AddAsync("WXYZ-007", checkedJob: "an older job");
        var restOfAPack = await AddAsync("WXYZ-008", stage: SortStage.Sorted);
        page.SortService.ClearReceivedCalls();

        await service.RequestNameChecksAsync();

        Assert.Equal([waiting, restOfAPack], await RequestedAsync());
        Assert.Empty(page.SortService.ReceivedCalls());
    }

    /// <summary>The check has read the names from before, and its question wasn't there yet when the alias was added.</summary>
    [Fact]
    public async Task AnAliasAddedDuringACheck_HasItCheckedAgain()
    {
        page.SetJob(JavinizerJobStatus.Completed, SortPageFixture.Result("r1", Movie()));
        await using (var db = await page.Factory.CreateDbContextAsync())
        {
            (await db.TorrentDownloads.SingleAsync()).Status = TorrentDownloadStatus.Completed;
            await db.SaveChangesAsync();
        }
        page.SortService.SettleActorConflictsAsync(page.TorrentId, Arg.Any<CancellationToken>()).Returns(
            _ =>
            {
                tracker.AliasesChanged();
                return [Open];
            },
            _ => [Open]);

        Assert.Equal([Open], (await service.CheckAsync(page.TorrentId)).ActorConflicts);
        // Not at once: it waits like any other alias change, so a run that goes on changing them doesn't have it checked nonstop.
        Assert.Empty(await RequestedAsync());
        Assert.True(tracker.TakeAliasChange());
        await service.RequestNameChecksAsync();
        Assert.Equal([page.TorrentId], await RequestedAsync());

        await service.CheckAsync(page.TorrentId);
        Assert.False(tracker.TakeAliasChange());
        Assert.Empty(await RequestedAsync());
    }

    /// <summary>The worker has taken the alias change before the check, which took longer, showed the question.</summary>
    [Fact]
    public async Task AnAliasAddedDuringALongCheck_IsNotMissed()
    {
        page.SetJob(JavinizerJobStatus.Completed, SortPageFixture.Result("r1", Movie()));
        page.SortService.SettleActorConflictsAsync(page.TorrentId, Arg.Any<CancellationToken>()).Returns(async _ =>
        {
            tracker.AliasesChanged();
            Assert.True(tracker.TakeAliasChange());
            await service.RequestNameChecksAsync();
            return (IReadOnlyList<SortActorConflict>)[Open];
        });

        await service.CheckAsync(page.TorrentId);

        Assert.Empty(await RequestedAsync());
        Assert.True(tracker.TakeAliasChange());
    }

    /// <summary>javinizer-go is down just when an alias was added. The question stays, so the next change has it checked again.
    /// Any other check says that it is down.</summary>
    [Fact]
    public async Task ACheckAfterAnAliasChange_ThatCannotBeMade_KeepsTheQuestion()
    {
        var asking = SortReadiness.NeedsYou("job-123", "open") with { ActorConflicts = [Open] };
        page.SetJob(JavinizerJobStatus.Completed, SortPageFixture.Result("r1", Movie()));
        page.SortService.PollJobAsync(page.TorrentId, Arg.Any<bool>(), Arg.Any<CancellationToken>()).Returns(new JavinizerBatchJobResult(false, null, "refused"));
        tracker.Set(page.TorrentId, asking);

        Assert.Same(asking, await service.CheckNamesAsync(page.TorrentId));
        Assert.Same(asking, tracker.Get(page.TorrentId, "job-123"));
        Assert.Equal([page.TorrentId], tracker.WaitingOnNames);

        Assert.Equal(SortReadinessState.Unavailable, (await service.CheckAsync(page.TorrentId)).State);
        Assert.Equal(SortReadinessState.Unavailable, tracker.Get(page.TorrentId, "job-123")!.State);

        // Nor does the question of an older lookup stay.
        tracker.Set(page.TorrentId, asking with { JobId = "an older job" });
        Assert.Equal(SortReadinessState.Unavailable, (await service.CheckNamesAsync(page.TorrentId)).State);
        Assert.Equal(SortReadinessState.Unavailable, tracker.Get(page.TorrentId, "job-123")!.State);
    }

    [Fact]
    public async Task ACheckAskedForInAnotherWayToo_IsAnOrdinaryOne()
    {
        tracker.RequestNameCheck(1);
        tracker.RequestNameCheck(1);
        tracker.RequestNameCheck(2);
        tracker.Request(2);
        tracker.Request(3);
        tracker.RequestNameCheck(3);

        Assert.Equal((1, true), await tracker.NextAsync(CancellationToken.None));
        Assert.Equal((2, false), await tracker.NextAsync(CancellationToken.None));
        Assert.Equal((3, false), await tracker.NextAsync(CancellationToken.None));
        tracker.RequestNameCheck(2);
        Assert.Equal((2, true), await tracker.NextAsync(CancellationToken.None));
    }

    [Fact]
    public async Task WithoutAnAnswerFromJavinizer_ItIsUnavailable_AndWithoutAJobNotLookedUp()
    {
        Assert.Equal(SortReadinessState.NotLookedUp, (await service.CheckAsync(page.TorrentId)).State);

        page.SetJob(JavinizerJobStatus.Running);
        Assert.Equal(SortReadinessState.LookingUp, (await service.CheckAsync(page.TorrentId)).State);

        page.SortService.PollJobAsync(page.TorrentId, Arg.Any<bool>(), Arg.Any<CancellationToken>()).Returns(new JavinizerBatchJobResult(false, null, "refused"));
        var result = await service.CheckAsync(page.TorrentId);
        Assert.Equal((SortReadinessState.Unavailable, "refused"), (result.State, Assert.Single(result.Questions)));
    }

    [Fact]
    public async Task Prepare_LooksUpAClearDownload()
    {
        SetScan(Video("ABCD-123.mp4", 2_900_000_000), Video("ad.mp4", 1_900_000));

        Assert.Equal(SortReadinessState.LookingUp, (await service.PrepareAsync(page.TorrentId)).State);

        await page.PlanService.Received(1).LookUpAsync(page.TorrentId,
            Arg.Is<IReadOnlyList<SortPlanMovie>>(p => p.Single().Files.Single().Name == "ABCD-123.mp4"), "/media/jav", Arg.Any<CancellationToken>());
        Assert.Equal((page.TorrentId, false), await tracker.NextAsync(CancellationToken.None));
    }

    [Fact]
    public async Task Prepare_LeavesAVideoTheLibraryDoesntRecognizeToTheUser_AndSaysWhy()
    {
        SetScan(Video("ABCD-123.flv", 2_900_000_000));

        Assert.Contains("doesn't recognize .flv files", Assert.Single((await service.PrepareAsync(page.TorrentId)).Questions));

        await page.PlanService.DidNotReceiveWithAnyArgs().LookUpAsync(default, default!, default!, default);
    }

    [Fact]
    public async Task Prepare_LeavesAnUnclearDownloadToTheUser()
    {
        SetScan(Video("ABCD-123.mp4", 2_900_000_000), Video("ABCD-123-bonus.mp4", 300_000_000));
        Assert.Equal("It isn't clear which files belong to the movie.", Assert.Single((await service.PrepareAsync(page.TorrentId)).Questions));
        // As after a visit to the sort page.
        Assert.Equal("It isn't clear which files belong to the movie.", Assert.Single((await service.CheckAsync(page.TorrentId)).Questions));

        SetScan();
        Assert.Equal("No video found in this download.", Assert.Single((await service.PrepareAsync(page.TorrentId)).Questions));

        Assert.Contains("DestinationAliases", Assert.Single((await Create(TestConfig.Empty).PrepareAsync(page.TorrentId)).Questions));
        await page.PlanService.DidNotReceiveWithAnyArgs().LookUpAsync(default, default!, default!, default);
    }

    [Fact]
    public async Task Prepare_WhenJavinizerIsDown_IsUnavailable_ButAFolderItCannotReadNeedsYou()
    {
        page.SortService.ScanAsync(page.TorrentId, "/dl/ABCD-123", true, Arg.Any<CancellationToken>()).Returns(new TorrentScanResult(false, null, "refused"));
        page.SortService.GetScrapersAsync(Arg.Any<CancellationToken>()).Returns(new JavinizerScrapersResult(false, null, "refused"));
        Assert.Equal(SortReadinessState.Unavailable, (await service.PrepareAsync(page.TorrentId)).State);

        page.SortService.GetScrapersAsync(Arg.Any<CancellationToken>()).Returns(new JavinizerScrapersResult(true, [], null));
        Assert.Equal(SortReadinessState.NeedsYou, (await service.PrepareAsync(page.TorrentId)).State);
    }

    [Fact]
    public async Task QuickSort_DeletesAfterwards_WhenTheSettingSaysSo()
    {
        await new AutomaticSortSettingsService(page.Factory, SortPageFixture.Destinations, TestServices.TorrentChangeNotifier()).SaveAsync(new AutomaticSortSettings { DeleteAfterSorting = true });
        page.SetJob(JavinizerJobStatus.Completed, SortPageFixture.Result("r1", Movie()));

        Assert.True((await service.SortAsync(page.TorrentId)).Success);

        await page.SortQueue.Received(1).AddAsync(Arg.Is<SortRequest>(r => r.DeleteAfterwards), Arg.Any<CancellationToken>());
    }

    private void SetScan(params FileInfoDto[] files) =>
        page.SortService.ScanAsync(page.TorrentId, "/dl/ABCD-123", true, Arg.Any<CancellationToken>()).Returns(new TorrentScanResult(true, [.. files], null));

    private static FileInfoDto Video(string name, long size) =>
        new() { Name = name, Path = "/dl/ABCD-123/" + name, Size = size, Matched = true, MovieId = "ABCD-123" };

    [Fact]
    public async Task TheWorker_FollowsALookupToItsEnd()
    {
        var checker = Substitute.For<ISortReadinessService>();
        checker.CheckAsync(5, Arg.Any<CancellationToken>()).Returns(
            new SortReadiness("j", SortReadinessState.LookingUp, []), new SortReadiness("j", SortReadinessState.Ready, []));
        await using var services = new ServiceCollection().AddSingleton(checker).BuildServiceProvider();
        var clock = new FakeTimeProvider();
        var worker = new SortReadinessWorker(services.GetRequiredService<IServiceScopeFactory>(), tracker, new DatabaseMaintenanceGate(), NullLogger<SortReadinessWorker>.Instance, clock);

        tracker.Request(5);
        tracker.Request(5);
        await worker.CheckNextAsync(CancellationToken.None);
        var next = worker.CheckNextAsync(CancellationToken.None);
        Assert.False(next.IsCompleted);
        clock.Advance(TimeSpan.FromSeconds(3));
        await next.WaitAsync(TimeSpan.FromSeconds(5));

        await checker.Received(2).CheckAsync(5, Arg.Any<CancellationToken>());
    }

    private SortReadinessWorker CreateWorker(ServiceProvider services, TimeProvider time) =>
        new(services.GetRequiredService<IServiceScopeFactory>(), tracker, new DatabaseMaintenanceGate(), NullLogger<SortReadinessWorker>.Instance, time);

    [Fact]
    public async Task TheWorker_TellsACheckAfterAnAliasChangeFromAnyOther()
    {
        var checker = Substitute.For<ISortReadinessService>();
        checker.CheckAsync(default, default).ReturnsForAnyArgs(new SortReadiness("j", SortReadinessState.Ready, []));
        checker.CheckNamesAsync(default, default).ReturnsForAnyArgs(new SortReadiness("j", SortReadinessState.Ready, []));
        await using var services = new ServiceCollection().AddSingleton(checker).BuildServiceProvider();
        var worker = CreateWorker(services, TimeProvider.System);

        tracker.RequestNameCheck(5);
        tracker.Request(6);
        await worker.CheckNextAsync(CancellationToken.None);
        await worker.CheckNextAsync(CancellationToken.None);

        await checker.Received(1).CheckNamesAsync(5, Arg.Any<CancellationToken>());
        await checker.Received(1).CheckAsync(6, Arg.Any<CancellationToken>());
        Assert.Equal(2, checker.ReceivedCalls().Count());
    }

    [Fact]
    public async Task TheWorker_GoesOnAfterAnAliasCheckFails()
    {
        var checker = Substitute.For<ISortReadinessService>();
        checker.RequestNameChecksAsync(Arg.Any<CancellationToken>()).Returns(Task.FromException(new InvalidOperationException("locked")), Task.CompletedTask);
        await using var services = new ServiceCollection().AddSingleton(checker).BuildServiceProvider();
        var time = new SignalingFakeTimeProvider();
        var worker = CreateWorker(services, time);

        for (var i = 0; i < 2; i++)
        {
            var next = worker.RequestNameChecksAsync(CancellationToken.None);
            Assert.False(next.IsCompleted);
            tracker.AliasesChanged();
            await time.AdvanceWhenWaitingAsync(TimeSpan.FromSeconds(5));
            await next.WaitAsync(TimeSpan.FromSeconds(30));
        }

        await checker.Received(2).RequestNameChecksAsync(Arg.Any<CancellationToken>());
        using var stop = new CancellationTokenSource();
        var idle = worker.RequestNameChecksAsync(stop.Token);
        Assert.False(idle.IsCompleted);
        await stop.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => idle);
    }

    /// <summary>An import changes an alias every few seconds. That has names checked once it pauses, and once a minute until
    /// then.</summary>
    [Theory]
    [InlineData(3, 4)]
    [InlineData(100, 12)]
    public async Task TheWorker_TakesManyAliasChangesInARowForOne(int changes, int pauses)
    {
        var checker = Substitute.For<ISortReadinessService>();
        await using var services = new ServiceCollection().AddSingleton(checker).BuildServiceProvider();
        var time = new SignalingFakeTimeProvider();
        var run = CreateWorker(services, time).RequestNameChecksAsync(CancellationToken.None);
        tracker.AliasesChanged();

        for (var i = 1; i <= pauses; i++)
        {
            await time.WaitForTimerAsync();
            await checker.DidNotReceiveWithAnyArgs().RequestNameChecksAsync(default);
            if (i <= changes)
            {
                tracker.AliasesChanged();
                tracker.AliasesChanged();
            }
            time.Advance(TimeSpan.FromSeconds(5));
        }

        await run.WaitAsync(TimeSpan.FromSeconds(30));
        await checker.Received(1).RequestNameChecksAsync(Arg.Any<CancellationToken>());
        // A change after the last look isn't lost.
        Assert.Equal(changes > pauses, tracker.TakeAliasChange());
    }

    [Fact]
    public async Task TheOverview_HasOnlyTodaysSortedDownloads()
    {
        // Noon, so the seeded times stay on the same local day everywhere.
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 6, 15, 12, 0, 0, TimeSpan.Zero));
        var now = clock.GetUtcNow().UtcDateTime;
        using var factory = new TestDbContextFactory();
        using (var db = factory.CreateDbContext())
        {
            TorrentDownload Add(string code, DateTime? sortedAt = null, DateTime? removedAt = null)
            {
                var download = new TorrentDownload { Movie = new Movie { Code = code, MetaTitle = $"Title {code}" }, MovieCode = code, SortedAt = sortedAt, RemovedFromClientAt = removedAt, GrabbedAt = now.AddDays(-3) };
                db.TorrentDownloads.Add(download);
                return download;
            }

            Add("ABCD-001");
            Add("ABCD-002", removedAt: now);
            Add("ABCD-003", sortedAt: now.AddDays(-2));
            db.QueuedSorts.Add(new QueuedSort { TorrentDownload = Add("ABCD-004", now.AddDays(-2), now), Stage = SortStage.Sorted, FinishedAt = now.AddDays(-2), JavinizerJobId = "j", Destination = "/m" });
            db.QueuedSorts.Add(new QueuedSort { TorrentDownload = Add("ABCD-005", now, now), Stage = SortStage.Sorted, FinishedAt = now, JavinizerJobId = "j", Destination = "/m" });
            // Sorted without the queue.
            Add("ABCD-006", sortedAt: now.AddMinutes(-1));
            db.QueuedSorts.Add(new QueuedSort { TorrentDownload = Add("ABCD-007"), Stage = SortStage.Waiting, Position = 2, JavinizerJobId = "j", Destination = "/m" });
            // Sorted long ago: still seeding, seeded long enough, and long enough but about to be deleted.
            Add("ABCD-008", sortedAt: now.AddDays(-4)).SeedDays = 30;
            var done = Add("ABCD-009", sortedAt: now.AddDays(-40));
            (done.SeedRatio, done.Ratio) = (1, 2);
            var deleting = Add("ABCD-010", sortedAt: now.AddDays(-40));
            (deleting.SeedRatio, deleting.Ratio, deleting.DeleteWhenSeeded) = (1, 2, true);
            await db.SaveChangesAsync();
        }

        var rows = await new SortQueueOverviewService(factory, new TorrentSyncMemory(), clock).GetAsync();

        Assert.Equal(["ABCD-007", "ABCD-005", "ABCD-006", "ABCD-001", "ABCD-008", "ABCD-010"], rows.Select(r => r.Download.MovieCode));
        Assert.Equal([SortQueueGroup.Sorting, SortQueueGroup.SortedToday, SortQueueGroup.SortedToday, SortQueueGroup.NotReady, SortQueueGroup.Seeding, SortQueueGroup.Seeding], rows.Select(r => r.GroupFor(null)));
        Assert.Equal("Title ABCD-001", rows[3].Title);
    }

    [Fact]
    public async Task ADownloadThatKeepsSeeding_NeedsRoomForACopy_AndTellsTheQueue()
    {
        using (var db = page.Factory.CreateDbContext())
        {
            db.AutomaticSortSettings.Add(new AutomaticSortSettings { SeedRules = [new SeedRule { Tracker = "tracker.example", Ratio = 5, Days = 30 }] });
            db.TorrentDownloads.Single().TrackerHost = "tracker.example";
            db.SaveChanges();
        }

        page.SetJob(JavinizerJobStatus.Completed, SortPageFixture.Result("r1", Movie()));

        Assert.True((await service.SortAsync(page.TorrentId)).Success);
        await page.PlanService.Received().CheckDestinationSpaceAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<long>(), true, Arg.Any<CancellationToken>());
        await page.SortQueue.Received(1).AddAsync(Arg.Is<SortRequest>(r => r.KeepSeeding!.Ratio == 5 && r.KeepSeeding.Days == 30), Arg.Any<CancellationToken>());
    }
}
