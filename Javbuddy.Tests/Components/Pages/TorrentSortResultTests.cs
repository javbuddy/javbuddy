using Bunit;
using Javbuddy.Models;
using Javbuddy.Services.Common;
using Javbuddy.Services.Javinizer;
using Javbuddy.Services.Torrents;
using Javbuddy.Services.Torrents.SortQueue;
using Javbuddy.Services.Torrents.SortWizard;
using Javbuddy.Tests.TestSupport;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;

namespace Javbuddy.Tests.Components.Pages;

/// <summary>Covers the sort page's Result section: the folders and the layout warning, planned merges, open questions, and the
/// sort queue's status.</summary>
public sealed class TorrentSortResultTests : BunitContext
{
    private readonly SortPageFixture page = new();

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (disposing) page.Dispose();
    }

    private static MovieViewDto Movie => new() { Id = "ABCD-123", Code = "ABCD-123", Title = "A title" };

    private void SetPreview(string resultId, params OrganizePreviewResponseDto[] previews) =>
        page.SortService.PreviewAsync(page.TorrentId, resultId, Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(Result(previews[0]), [.. previews[1..].Select(Result)]);

    private static JavinizerOrganizePreviewResult Result(OrganizePreviewResponseDto preview) => new(true, preview, null);

    private static AngleSharp.Dom.IElement Button(IRenderedComponent<Javbuddy.Components.Pages.TorrentSort> cut, string text) =>
        cut.FindAll("button").Single(b => b.TextContent.Trim() == text);

    [Fact]
    public void MovieOfTwoFiles_IsShownOnce_AndSortedThroughTheQueue()
    {
        page.SetJob(JavinizerJobStatus.Completed, SortPageFixture.Result("a", Movie), SortPageFixture.Result("b", Movie));
        SetPreview("a", new OrganizePreviewResponseDto { FolderName = "ABCD-123", VideoFiles = ["/media/jav/ABCD-123/ABCD-123-pt1.mp4"] });
        SetPreview("b", new OrganizePreviewResponseDto { FolderName = "ABCD-123", VideoFiles = ["/media/jav/ABCD-123/ABCD-123-pt2.mp4"] });
        page.SortQueue.AddAsync(Arg.Any<SortRequest>(), Arg.Any<CancellationToken>()).Returns(_ =>
        {
            page.SetQueued(SortStage.Waiting);
            return OperationResult.Ok();
        });

        var cut = page.Render(this);

        cut.WaitForAssertion(() => Assert.Single(cut.FindAll(".sort-movie-card")));
        Assert.Equal(["ABCD-123-pt1.mp4", "ABCD-123-pt2.mp4"], cut.FindAll(".sort-preview-tree-item").Select(i => i.TextContent.Trim()));
        cut.Find(".sort-result-body > label input[type=checkbox]").Change(true);
        Button(cut, "Sort into library").Click();

        cut.WaitForAssertion(() => Assert.Contains("Waiting in the sort queue", cut.Markup));
        page.SortQueue.Received(1).AddAsync(Arg.Is<SortRequest>(r => r.TorrentDownloadId == page.TorrentId && r.Destination == "/media/jav" && r.DeleteAfterwards && r.Merges.Count == 0), Arg.Any<CancellationToken>());
        Assert.Empty(cut.FindAll(".sort-movie-card"));
        Assert.DoesNotContain(cut.FindAll("button"), b => b.TextContent.Trim() == "Change");
    }

    [Fact]
    public void TwoFilesWithTheSameNewName_CannotBeSorted()
    {
        page.SetJob(JavinizerJobStatus.Completed, SortPageFixture.Result("a", Movie), SortPageFixture.Result("b", Movie));
        var preview = new OrganizePreviewResponseDto { FolderName = "ABCD-123", VideoFiles = ["/media/jav/ABCD-123/ABCD-123.mp4"] };
        SetPreview("a", preview);
        SetPreview("b", preview);

        var cut = page.Render(this);

        cut.WaitForAssertion(() => Assert.Contains("2 files would both be named ABCD-123.mp4.", cut.Markup));
        Assert.Contains("1 thing to settle", cut.Find(".sort-open-questions").TextContent);
        Assert.True(Button(cut, "Sort into library").HasAttribute("disabled"));
    }

    [Fact]
    public void APack_AsksForMoviesJavbuddyDoesntHave_AndSortsTheReadyOnesFirst()
    {
        var other = new MovieViewDto { Id = "WXYZ-001", Code = "wxyz-001", Title = "Another" };
        page.SetJob(JavinizerJobStatus.Completed, SortPageFixture.Result("a", Movie), SortPageFixture.Result("b", other));
        page.PlanService.FindTrackedAsync(default!, default).ReturnsForAnyArgs(SortPageFixture.Tracked());
        SortRequest? request = null;
        page.SortQueue.AddAsync(Arg.Do<SortRequest>(r => request = r), Arg.Any<CancellationToken>()).Returns(OperationResult.Ok());

        var cut = page.Render(this);
        cut.WaitForAssertion(() => Assert.False(Button(cut, "Sort 1 of 2").HasAttribute("disabled")));
        Assert.Contains("WXYZ-001 isn't in Javbuddy yet.", cut.Find(".sort-add-movie").TextContent);
        cut.Find(".sort-result-body > label input[type=checkbox]").Change(true);
        Assert.Contains("Waits until every movie you keep is sorted.", cut.Markup);
        Button(cut, "Sort 1 of 2").Click();
        Assert.Equal(["ABCD-123"], request!.Movies.Select(m => m.Code));
        page.State.Session.Queued = new QueuedSort { TorrentDownloadId = page.TorrentId, Destination = "/media/jav" };
        Assert.Equal(["ABCD-123"], page.State.Session.SortingMatches.Select(m => m.Code));
        page.State.Session.Queued = null;

        Button(cut, "Add to Javbuddy").Click();
        Assert.Contains("Will be added to Javbuddy once it is sorted.", cut.Markup);
        Button(cut, "Undo").Click();
        Assert.Contains("isn't in Javbuddy yet", cut.Markup);
        Button(cut, "Add to Javbuddy").Click();
        Button(cut, "Sort 2 movies").Click();
        Assert.Equal(["ABCD-123", "WXYZ-001"], request!.Movies.Select(m => m.Code).Order());
    }

    [Fact]
    public void APack_CanHaveAllItsUnknownMoviesAddedAtOnce_AndOneLeftUndone()
    {
        static MovieViewDto Other(string code) => new() { Id = code, Code = code.ToLowerInvariant(), Title = "Another" };
        page.SetJob(JavinizerJobStatus.Completed, SortPageFixture.Result("a", Movie), SortPageFixture.Result("b", Other("WXYZ-001")), SortPageFixture.Result("c", Other("WXYZ-002")));
        page.PlanService.FindTrackedAsync(default!, default).ReturnsForAnyArgs(SortPageFixture.Tracked());

        var cut = page.Render(this);
        cut.WaitForAssertion(() => Assert.False(Button(cut, "Sort 1 of 3").HasAttribute("disabled")));
        Button(cut, "Add all 2 to Javbuddy").Click();

        Assert.Empty(cut.FindAll(".sort-add-all, .sort-add-movie"));
        Assert.False(Button(cut, "Sort 3 movies").HasAttribute("disabled"));

        // A single one left has its own buttons.
        cut.FindAll("button").First(b => b.TextContent.Trim() == "Undo").Click();
        Assert.Empty(cut.FindAll(".sort-add-all"));
        Assert.Single(cut.FindAll(".sort-add-movie"));
        Button(cut, "Sort 2 of 3");
    }

    [Fact]
    public void ADownloadThatKeepsSeeding_SaysThatTheLibraryGetsACopy()
    {
        using (var db = page.Factory.CreateDbContext())
        {
            db.AutomaticSortSettings.Add(new AutomaticSortSettings { SeedRules = [new SeedRule { Tracker = "Indexer A", Days = 30 }] });
            db.TorrentDownloads.Single().Indexer = "Indexer A";
            db.SaveChanges();
        }
        page.SetJob(JavinizerJobStatus.Completed, SortPageFixture.Result("a", Movie));

        var cut = page.Render(this);

        cut.WaitForAssertion(() => Assert.Contains("Keeps seeding for 30 days. The files stay in the download and your library gets a copy.", cut.Find(".sort-keep-seeding").TextContent));
    }

    [Fact]
    public void WhenTheTrackerIsUnknown_AsksWhetherASeedingGoalApplies()
    {
        using (var db = page.Factory.CreateDbContext())
        {
            db.AutomaticSortSettings.Add(new AutomaticSortSettings { SeedRules = [new SeedRule { Tracker = "tracker.example", Days = 30 }] });
            db.SaveChanges();
        }
        page.SetJob(JavinizerJobStatus.Completed, SortPageFixture.Result("a", Movie));

        var cut = page.Render(this);
        cut.WaitForAssertion(() => Assert.Contains("1 thing to settle", cut.Find(".sort-open-questions").TextContent));
        Assert.True(Button(cut, "Sort into library").HasAttribute("disabled"));

        cut.Find(".sort-seed-choice select").Change("0");
        Assert.Contains("Keeps seeding for 30 days", cut.Find(".sort-keep-seeding").TextContent);
        Assert.False(Button(cut, "Sort into library").HasAttribute("disabled"));

        cut.Find(".sort-seed-choice select").Change("none");
        Assert.Empty(cut.FindAll(".sort-keep-seeding"));
        Assert.False(Button(cut, "Sort into library").HasAttribute("disabled"));
    }

    [Fact]
    public void WithoutASeedingGoal_SaysThatTheVideoIsMoved()
    {
        page.SetJob(JavinizerJobStatus.Completed, SortPageFixture.Result("a", Movie));

        var cut = page.Render(this);

        cut.WaitForAssertion(() => Assert.Contains("The video is moved out of the download, so the torrent can't keep seeding it.", cut.Markup));
        // Then the torrent goes as well.
        cut.Find(".sort-result-body > label input[type=checkbox]").Change(true);
        Assert.DoesNotContain("moved out of the download", cut.Markup);
    }

    [Fact]
    public void WhatWasLeftOut_CanBePutBack()
    {
        var job = new BatchJobResponseDto
        {
            Id = "job-123",
            Status = JavinizerJobStatus.Completed,
            Results = new() { ["a"] = SortPageFixture.Result("a", Movie) },
            Excluded = new() { ["a"] = true },
        };
        page.SetJob(JavinizerJobStatus.Completed);
        page.SortService.PollJobAsync(page.TorrentId, Arg.Any<bool>(), Arg.Any<CancellationToken>()).Returns(new JavinizerBatchJobResult(true, job, null));

        var cut = page.Render(this);
        cut.WaitForAssertion(() => Assert.Contains("Every movie is left out", cut.Markup));
        Button(cut, "Put back").Click();

        page.PlanService.Received(1).PutBackAsync(page.TorrentId, "/media/jav", Arg.Any<CancellationToken>());
    }

    [Fact]
    public void WhenTheRestOfAPackIsLeftOut_TheDownloadCanBeMarkedAsSorted()
    {
        using (var db = page.Factory.CreateDbContext())
        {
            db.TorrentDownloadMovies.Add(new TorrentDownloadMovie { TorrentDownloadId = page.TorrentId, MovieCode = "SMPL-001", SortedAt = DateTime.UtcNow });
            db.SaveChanges();
        }
        var left = SortPageFixture.Result("a", Movie);
        page.SetJob(JavinizerJobStatus.Completed);
        page.SortService.PollJobAsync(page.TorrentId, Arg.Any<bool>(), Arg.Any<CancellationToken>()).Returns(new JavinizerBatchJobResult(true, new BatchJobResponseDto
        {
            Id = "job-123",
            Status = JavinizerJobStatus.Completed,
            Results = new() { ["a"] = left },
            Excluded = new() { ["a"] = true },
        }, null));
        page.SortQueue.FinishAsync(Arg.Any<SortRequest>(), Arg.Any<CancellationToken>()).Returns(_ =>
        {
            using var db = page.Factory.CreateDbContext();
            db.TorrentDownloads.Single().SortedAt = DateTime.UtcNow;
            db.SaveChanges();
            return OperationResult.Ok();
        });

        var cut = page.Render(this);
        cut.WaitForAssertion(() => Assert.Equal("Nothing left to sort.", cut.Find(".sort-open-questions").TextContent));
        Assert.DoesNotContain("Sort into library", cut.Markup);
        cut.WaitForAssertion(() => Assert.False(Button(cut, "Mark as sorted").HasAttribute("disabled")));
        Button(cut, "Mark as sorted").Click();

        cut.WaitForAssertion(() => Assert.Contains("Sorted into your library.", cut.Markup));
        Assert.Contains("The other movies were left out", cut.Markup);
        page.SortQueue.Received(1).FinishAsync(Arg.Is<SortRequest>(r => r.Movies.Count == 0 && r.LeftOut.Single().Files.Single() == left.FilePath), Arg.Any<CancellationToken>());
    }

    [Fact]
    public void AfterAPartOfAPackIsSorted_ThePageGoesOnWithTheRest()
    {
        using (var db = page.Factory.CreateDbContext())
        {
            db.TorrentDownloadMovies.Add(new TorrentDownloadMovie { TorrentDownloadId = page.TorrentId, MovieCode = "SMPL-001", Movie = new Movie { Code = "SMPL-001" }, SortedAt = DateTime.UtcNow });
            db.SaveChanges();
        }
        page.SetJob(JavinizerJobStatus.Completed, SortPageFixture.Result("a", Movie));

        var cut = page.Render(this);

        cut.WaitForAssertion(() => Assert.Equal("/movies/SMPL-001", cut.Find(".sort-already-sorted a").GetAttribute("href")));
        cut.WaitForAssertion(() => Assert.Contains("1 of 2 movies is in your library:", cut.Find(".sort-already-sorted").TextContent));
        Assert.EndsWith("Left: ABCD-123", cut.Find(".sort-already-sorted").TextContent.Trim());
        Assert.Equal("Sort ABCD-123", cut.Find("h1").TextContent);
        cut.WaitForAssertion(() => Assert.False(Button(cut, "Sort into library").HasAttribute("disabled")));
    }

    [Fact]
    public void LookedUpAgainInAnotherTab_ThePageShowsTheNewResult()
    {
        page.SetJob(JavinizerJobStatus.Completed, SortPageFixture.Result("a", Movie));
        var cut = page.Render(this);
        cut.WaitForAssertion(() => Assert.False(Button(cut, "Sort into library").HasAttribute("disabled")));

        page.SetJob("job-456", JavinizerJobStatus.Completed, SortPageFixture.Result("b", new MovieViewDto { Id = "WXYZ-001", Code = "wxyz-001", Title = "Another" }));
        Services.GetRequiredService<TorrentChangeNotifier>().NotifyChanged();

        cut.WaitForAssertion(() => Assert.Contains("WXYZ-001", cut.Find(".sort-movie-card").TextContent));
    }

    [Fact]
    public void ARefusedSort_SaysWhy_AndKeepsSayingItAfterTheNewResultIsLoaded()
    {
        page.SetJob(JavinizerJobStatus.Completed, SortPageFixture.Result("a", Movie));
        page.SortQueue.AddAsync(Arg.Any<SortRequest>(), Arg.Any<CancellationToken>()).Returns(_ =>
        {
            page.SetJob("job-456", JavinizerJobStatus.Completed, SortPageFixture.Result("b", new MovieViewDto { Id = "WXYZ-001", Code = "wxyz-001", Title = "Another" }));
            return OperationResult.Fail("Looked up again.");
        });
        var cut = page.Render(this);
        cut.WaitForAssertion(() => Assert.False(Button(cut, "Sort into library").HasAttribute("disabled")));

        Button(cut, "Sort into library").Click();

        cut.WaitForAssertion(() => Assert.Contains("Looked up again.", cut.Find(".sort-result-foot [role=alert]").TextContent));
        Assert.Contains("WXYZ-001", cut.Find(".sort-movie-card").TextContent);
        page.SortQueue.Received(1).AddAsync(Arg.Is<SortRequest>(r => r.JobId == "job-123"), Arg.Any<CancellationToken>());
    }

    [Fact]
    public void OpenQuestions_AreCountedNextToTheButton_WhichStaysDisabled()
    {
        page.SetJob(JavinizerJobStatus.Completed, SortPageFixture.Result("b", null));

        var cut = page.Render(this);

        cut.WaitForAssertion(() => Assert.Equal("1 thing to settle before sorting", cut.Find(".sort-open-questions").TextContent));
        Assert.True(Button(cut, "Sort into library").HasAttribute("disabled"));
        Assert.Contains("No match", cut.FindAll(".sort-movie-card")[0].TextContent);
    }

    [Fact]
    public void AnotherDestination_WorksOutTheFoldersAgain()
    {
        page.SetJob(JavinizerJobStatus.Completed, SortPageFixture.Result("a", Movie));
        var cut = page.Render(this);
        cut.WaitForAssertion(() => Assert.False(Button(cut, "Sort into library").HasAttribute("disabled")));

        cut.Find(".sort-destination select").Change("/media/vr");

        cut.WaitForAssertion(() => page.SortService.Received(1).PreviewAsync(page.TorrentId, "a", "/media/vr", Arg.Any<CancellationToken>()));
    }

    [Theory]
    [InlineData("ABCD00123", "ABCD00123", "ABCD-123")]
    [InlineData("ABCD00123", "DEMO-305", "DEMO-305")]
    // Queued as another movie before the match was corrected.
    [InlineData("WXYZ00001", "WXYZ-001", "ABCD-123")]
    public void PlannedMerge_IsNamedAfterTheMovieFound_UnlessTheUserNamedIt(string scanned, string planned, string expected)
    {
        var result = SortPageFixture.Result("a", Movie, $"/dl/ABCD-123/{scanned}.mp4");
        page.SetJob(JavinizerJobStatus.Completed, result);
        page.PlanService.GetPlannedMergesAsync(page.TorrentId, Arg.Any<IEnumerable<string>>(), Arg.Any<CancellationToken>()).Returns(new Dictionary<string, TorrentMerge>
        {
            [result.FilePath!] = new()
            {
                OutputPath = $"/app/{scanned}.mp4",
                ChapterName = planned,
                Parts = [new() { Position = 0, Path = "/app/p1.mp4", Size = 10 }, new() { Position = 1, Path = "/app/p2.mp4", Size = 10 }]
            }
        });

        var cut = page.Render(this);

        cut.WaitForAssertion(() => Assert.Equal(expected, cut.Find(".sort-merge-name input").GetAttribute("value")));
        Assert.Equal([expected + "-A", expected + "-B"], cut.FindAll(".sort-merge-chapter").Select(c => c.TextContent));
    }

    [Fact]
    public void ResultMerge_FollowsAnotherMatch_UntilTheUserNamesIt()
    {
        var merge = new ResultMerge("/app/ABCD00123.mp4", "ABCD00123", [], isMerged: false);
        merge.SuggestName("ABCD-123");
        merge.SuggestName("WXYZ-001");
        Assert.Equal("WXYZ-001", merge.ChapterName);

        merge.ChapterName = "DEMO-305";
        merge.SuggestName("ABCD-123");
        Assert.Equal("DEMO-305", merge.ChapterName);

        var merged = new ResultMerge("/app/ABCD00123.mp4", "ABCD00123", [], isMerged: true);
        merged.SuggestName("ABCD-123");
        Assert.Equal("ABCD00123", merged.ChapterName);
    }

    [Fact]
    public void PlannedMerge_CanBeRenamedAndReordered_BeforeSorting()
    {
        var result = SortPageFixture.Result("a", Movie, "/dl/ABCD-123/ABCD-123.mp4");
        page.SetJob(JavinizerJobStatus.Completed, result);
        page.PlanService.GetPlannedMergesAsync(page.TorrentId, Arg.Any<IEnumerable<string>>(), Arg.Any<CancellationToken>()).Returns(new Dictionary<string, TorrentMerge>
        {
            [result.FilePath!] = new()
            {
                OutputPath = "/app/ABCD-123.mp4",
                ChapterName = "ABCD-123",
                Parts = [new() { Position = 0, Path = "/app/p1.mp4", Size = 10 }, new() { Position = 1, Path = "/app/p2.mp4", Size = 10 }]
            }
        });
        page.PlanService.CheckMergeAsync(default!, default!, default!, default).ReturnsForAnyArgs(new SortMergeCheck([], ["The parts differ."]));
        SortRequest? request = null;
        page.SortQueue.AddAsync(Arg.Do<SortRequest>(r => request = r), Arg.Any<CancellationToken>()).Returns(OperationResult.Ok());

        var cut = page.Render(this);
        cut.WaitForAssertion(() => Assert.Contains("The parts differ.", cut.Markup));
        Assert.Contains("2 parts to merge", cut.Markup);

        cut.Find(".sort-merge-name input").Input("");
        Assert.True(Button(cut, "Merge and sort").HasAttribute("disabled"));
        cut.Find(".sort-merge-name input").Input("DEMO-305");
        cut.Find("button[aria-label='Move p2.mp4 up']").Click();
        Assert.Equal(["DEMO-305-A", "DEMO-305-B"], cut.FindAll(".sort-merge-chapter").Select(c => c.TextContent));
        Button(cut, "Merge and sort").Click();

        var merge = Assert.Single(request!.Merges);
        Assert.Equal(("/app/ABCD-123.mp4", "DEMO-305"), (merge.OutputPath, merge.ChapterName));
        Assert.Equal(["/app/p2.mp4", "/app/p1.mp4"], merge.Parts.Select(p => p.Path));
    }

    [Theory]
    [InlineData(SortStage.Waiting, "Remove from queue")]
    [InlineData(SortStage.Merging, "Cancel")]
    [InlineData(SortStage.Organizing, null)]
    public void QueuedSort_ShowsItsStage_AndCanBeTakenOutUntilItMovesFiles(SortStage stage, string? button)
    {
        page.SetJob(JavinizerJobStatus.Completed, SortPageFixture.Result("a", Movie));
        page.SetQueued(stage);
        page.SortQueue.RemoveAsync(page.TorrentId, Arg.Any<CancellationToken>()).Returns(_ => TakenOut());
        page.SortQueue.CancelMerge(page.TorrentId).Returns(_ => TakenOut());

        var cut = page.Render(this);
        cut.WaitForAssertion(() => Assert.NotNull(cut.Find("[role=status] strong")));
        var buttons = cut.FindAll(".sort-result-body button");
        Assert.Equal(button is null ? [] : [button], buttons.Select(b => b.TextContent.Trim()));
        if (button is null) return;

        buttons[0].Click();
        cut.WaitForAssertion(() => Assert.False(Button(cut, "Sort into library").HasAttribute("disabled")));

        OperationResult TakenOut()
        {
            page.SetQueued(null);
            return OperationResult.Ok();
        }
    }

    [Fact]
    public void FailedSort_SaysWhy_AndCanBeTriedAgain()
    {
        // javinizer-go calls the files it couldn't organize "failed", also with a movie.
        var result = SortPageFixture.Result("a", Movie);
        result.Status = JavinizerJobStatus.Failed;
        page.SetJob(JavinizerJobStatus.Completed, result);
        page.SetQueued(SortStage.Failed, s => (s.Error, s.DeleteAfterwards) = ("disk full", true));
        page.SortQueue.AddAsync(Arg.Any<SortRequest>(), Arg.Any<CancellationToken>()).Returns(OperationResult.Ok());

        var cut = page.Render(this);

        cut.WaitForAssertion(() => Assert.False(Button(cut, "Try again").HasAttribute("disabled")));
        Assert.Contains("disk full", cut.Find(".alert-danger").TextContent);
        Assert.StartsWith("You can try again", cut.Find(".sort-open-questions").TextContent);
        Assert.True(cut.Find(".sort-result-body > label input[type=checkbox]").HasAttribute("checked"));
        Button(cut, "Try again").Click();
        page.SortQueue.ReceivedWithAnyArgs(1).AddAsync(default!, default);
    }

    [Fact]
    public void UnreadableLayout_WarnsOnceWithTheSettingsAndDocs_AndCanStillBeSorted()
    {
        const string dir = "/media/jav/ABCD-123/ABCD-123";
        page.SetJob(JavinizerJobStatus.Completed, SortPageFixture.Result("a", Movie), SortPageFixture.Result("b", Movie));
        page.SortService.PreviewAsync(default, default!, default!, default).ReturnsForAnyArgs(Result(new OrganizePreviewResponseDto
        {
            SubfolderPath = "ABCD-123",
            FolderName = "ABCD-123",
            VideoFiles = [$"{dir}/ABCD-123-pt1.mp4", $"{dir}/ABCD-123-pt2.mp4"],
            PosterPath = $"{dir}/ABCD-123-pt1-poster.jpg",
            FanartPath = $"{dir}/fanart.jpg"
        }));

        var cut = page.Render(this);

        var warning = cut.WaitForElement(".sort-layout-warning");
        Assert.Equal(["subfolder_format: []", "poster_format: poster.jpg"], warning.QuerySelectorAll("li > code:first-child").Select(c => c.TextContent));
        Assert.Contains("ABCD-123/ABCD-123/", warning.TextContent);
        Assert.Equal(SortLayoutCheck.DocsUrl, warning.QuerySelector("a")!.GetAttribute("href"));
        Assert.False(Button(cut, "Sort into library").HasAttribute("disabled"));
    }

    [Fact]
    public void ReadableLayout_HasNoWarning()
    {
        page.SetJob(JavinizerJobStatus.Completed, SortPageFixture.Result("a", Movie));
        SetPreview("a", new OrganizePreviewResponseDto
        {
            FolderName = "ABCD-123",
            VideoFiles = ["/media/jav/ABCD-123/ABCD-123-pt1.mp4", "/media/jav/ABCD-123/ABCD-123-pt2.mp4"],
            PosterPath = "/media/jav/ABCD-123/poster.jpg",
            FanartPath = "/media/jav/ABCD-123/fanart.jpg"
        });

        var cut = page.Render(this);

        cut.WaitForAssertion(() => Assert.Single(cut.FindAll(".sort-preview-tree")));
        Assert.Empty(cut.FindAll(".sort-layout-warning"));
    }

    [Fact]
    public void FixThis_FixesTheReportedSettings_AndShowsTheNewFolder()
    {
        page.SetJob(JavinizerJobStatus.Completed, SortPageFixture.Result("a", Movie));
        SetPreview("a",
            new OrganizePreviewResponseDto { FolderName = "ABCD-123", PosterPath = "/media/jav/ABCD-123/ABCD-123-poster.jpg" },
            new OrganizePreviewResponseDto { FolderName = "ABCD-123", PosterPath = "/media/jav/ABCD-123/poster.jpg" });
        page.SortService.FixLayoutAsync(page.TorrentId, Arg.Any<IReadOnlyCollection<string>>(), Arg.Any<CancellationToken>()).Returns(OperationResult.Fail("409"), OperationResult.Ok());
        var cut = page.Render(this);

        cut.WaitForElement("button:contains('Fix this')").Click();
        cut.WaitForAssertion(() => Assert.Contains("409", cut.Find(".alert-danger").TextContent));

        cut.Find("button:contains('Fix this')").Click();
        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll(".alert")));
        page.SortService.Received(2).FixLayoutAsync(page.TorrentId, Arg.Is<IReadOnlyCollection<string>>(s => s.SequenceEqual(new[] { "poster_format" })), Arg.Any<CancellationToken>());
        Assert.Contains("poster.jpg", cut.Find(".sort-preview-tree").TextContent);
    }

    [Fact]
    public void FoldersCantBeWorkedOutAfterTheFix_CannotBeSorted()
    {
        page.SetJob(JavinizerJobStatus.Completed, SortPageFixture.Result("a", Movie));
        page.SortService.PreviewAsync(default, default!, default!, default).ReturnsForAnyArgs(
            Result(new OrganizePreviewResponseDto { FolderName = "ABCD-123", PosterPath = "/media/jav/ABCD-123/ABCD-123-poster.jpg" }),
            new JavinizerOrganizePreviewResult(false, null, "gone"));
        page.SortService.FixLayoutAsync(default, default!, default).ReturnsForAnyArgs(OperationResult.Ok());
        var cut = page.Render(this);

        cut.WaitForElement("button:contains('Fix this')").Click();

        cut.WaitForAssertion(() => Assert.Contains("gone", cut.Find(".alert-danger").TextContent));
        Assert.True(Button(cut, "Sort into library").HasAttribute("disabled"));
    }

    [Fact]
    public void DeletedProfile_IsShownEvenWhenTheLayoutFits()
    {
        page.SortService.PollJobAsync(default, default, default).ReturnsForAnyArgs(new JavinizerBatchJobResult(true, new BatchJobResponseDto
        {
            Id = "job-123",
            Status = JavinizerJobStatus.Completed,
            ProfileMissing = true,
            Results = new() { ["/dl/a.mp4"] = SortPageFixture.Result("a", Movie) }
        }, null));
        using (var db = page.Factory.CreateDbContext())
        {
            db.TorrentDownloads.Single().JavinizerBatchJobId = "job-123";
            db.SaveChanges();
        }

        var cut = page.Render(this);

        Assert.Contains("has been deleted", cut.WaitForElement(".sort-layout-warning").TextContent);
        Assert.Empty(cut.FindAll(".sort-layout-warning button"));
    }

    [Fact]
    public async Task ASortThatFailedAfterItsMerge_ShowsThePartsAsMerged_AndKeepsWhatWasLeftOut()
    {
        var output = Path.GetTempFileName();
        var (merged, leftOut) = (SortPageFixture.Result("a", Movie), SortPageFixture.Result("b", new MovieViewDto { Id = "WXYZ-001", Code = "wxyz-001" }));
        page.SetJob(JavinizerJobStatus.Completed, merged, leftOut);
        page.PlanService.CheckMergeAsync(default!, default!, default!, default).ReturnsForAnyArgs(new SortMergeCheck([], []));
        TorrentMerge Merge(DateTime? mergedAt) => new()
        {
            OutputPath = output,
            ChapterName = "ABCD-123",
            MergedAt = mergedAt,
            Parts = [new() { Position = 0, Path = "/app/p1.mp4", Size = 10 }, new() { Position = 1, Path = "/app/p2.mp4", Size = 10 }]
        };
        void SetMerges(Dictionary<string, TorrentMerge> merges) =>
            page.PlanService.GetPlannedMergesAsync(page.TorrentId, Arg.Any<IEnumerable<string>>(), Arg.Any<CancellationToken>()).Returns(merges);
        SetMerges(new() { [merged.FilePath!] = Merge(null), [leftOut.FilePath!] = Merge(null) });
        try
        {
            var cut = page.Render(this);
            cut.WaitForAssertion(() => Assert.Equal(2, page.State.Result.Merges.Count));
            page.SetQueued(SortStage.Merging);
            await cut.InvokeAsync(() => page.State.Queued.RefreshAsync());

            page.SetQueued(SortStage.Failed, s => s.Error = "javinizer-go is down");
            SetMerges(new() { [merged.FilePath!] = Merge(DateTime.UtcNow) });
            await cut.InvokeAsync(() => page.State.Queued.RefreshAsync());

            Assert.True(page.State.Result.Merges[merged.FilePath!].IsMerged);
            Assert.False(page.State.Result.Merges[leftOut.FilePath!].IsMerged);
        }
        finally
        {
            File.Delete(output);
        }
    }

    [Fact]
    public void MovedFilesJavbuddyCouldntRead_SayWhy_AndCanBeTriedAgain()
    {
        page.SetJob(JavinizerJobStatus.Organized, SortPageFixture.Result("a", Movie));
        page.SetQueued(SortStage.Failed, s => s.Error = "unreadable");
        page.SortQueue.RetryAsync(page.TorrentId, Arg.Any<CancellationToken>()).Returns(_ =>
        {
            page.SetQueued(SortStage.Waiting);
            return OperationResult.Ok();
        });

        var cut = page.Render(this);

        cut.WaitForAssertion(() => Assert.Contains("unreadable", cut.Find(".alert-danger").TextContent));
        Assert.Empty(cut.FindAll(".alert-success"));
        Button(cut, "Try again").Click();
        cut.WaitForAssertion(() => Assert.Contains("Waiting in the sort queue", cut.Markup));
    }
}
