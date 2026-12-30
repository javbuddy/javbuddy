using Bunit;
using Javbuddy.Components.Pages.MovieDetailSections;
using Javbuddy.Models;
using Javbuddy.Services.Ffmpeg;
using Javbuddy.Services.SceneRemoval;
using Javbuddy.Services.Trickplay;
using Javbuddy.Services.VideoRepair;
using Javbuddy.Tests.TestSupport;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;
using NSubstitute.ExceptionExtensions;

namespace Javbuddy.Tests.Components.Pages.MovieDetailSections;

public class SceneRemovalModalTests : BunitContext
{
    private const long Gib = 1L << 30;

    private readonly ISceneRemovalService sceneRemoval = Substitute.For<ISceneRemovalService>();
    private readonly IVideoRepairJobTracker jobTracker = Substitute.For<IVideoRepairJobTracker>();
    private readonly SceneRemovalPart intro = new(null, "No scene", 0, 100);
    private readonly SceneRemovalPart first = new(1, "First", 100, 600);
    private readonly SceneRemovalPart second = new(2, "Second", 600, 1000);

    private SceneKeepChoices keep = SceneKeepChoices.None;

    public SceneRemovalModalTests()
    {
        JSInterop.AllowModalShell();
        JSInterop.SetupModule("./Components/Pages/MovieDetailSections/SceneRemovalModal.razor.js").Mode = JSRuntimeMode.Loose;
        sceneRemoval.GetRunningJob(1).Returns((VideoRepairJob?)null);
        sceneRemoval.GetOverviewAsync(1).Returns(Overview());
        Services.AddSingleton(sceneRemoval);
        Services.AddSingleton(jobTracker);
        Services.AddSingleton(Substitute.For<ITrickplayService>());
        Services.AddSingleton<TrickplayGenerationTracker>();
        Services.AddLogging();
    }

    private SceneRemovalOverview Overview(long size = 10 * Gib, string? error = null) => new()
    {
        ErrorMessage = error,
        FileName = "ABC-123.mp4",
        FileSizeBytes = size,
        DurationSeconds = 1000,
        Parts = error is null ? [intro, first, second] : [],
        Highlights = [new RemovalRange(200, 210), new RemovalRange(590, 610), new RemovalRange(700, 710)],
        Apexes = [300, 400, 800],
        FixedSubtitles = ["ABC-123.sup"],
        Keep = keep,
    };

    private IRenderedComponent<SceneRemovalModal> Open(Action? onRemoved = null)
    {
        var cut = OpenWithoutWaiting(onRemoved);
        cut.WaitForState(() => cut.FindAll(".skeleton").Count == 0, TimeSpan.FromSeconds(5));
        return cut;
    }

    private IRenderedComponent<SceneRemovalModal> OpenWithoutWaiting(Action? onRemoved = null) => Render<SceneRemovalModal>(p => p
        .Add(x => x.Movie, new Movie { Id = 1, Code = "ABC-123", Status = MovieStatus.Got })
        .Add(x => x.Show, true)
        .Add(x => x.OnRemoved, () => onRemoved?.Invoke()));

    private static VideoRepairJob Job(Task<VideoRepairResult> task) => new()
    {
        StartedAt = DateTime.UtcNow,
        MovieId = 1,
        MovieCode = "ABC-123",
        FileName = "ABC-123.mp4",
        Kind = VideoFileJobKind.SceneRemoval,
        Task = task,
    };

    [Fact]
    public void ListsEveryPart_AndWarnsThatItCannotBeUndone()
    {
        var cut = Open();

        Assert.Equal(["No scene", "First", "Second"], cut.FindAll(".scene-removal-name").Select(n => n.TextContent));
        Assert.Equal(3, cut.FindAll(".scene-removal-segment").Count);
        Assert.Contains("can't be undone", cut.Find(".scene-removal-irreversible").TextContent, StringComparison.OrdinalIgnoreCase);
        Assert.True(cut.Find(".btn-danger").HasAttribute("disabled"));
    }

    [Fact]
    public void Opens_BeforeTheVideoIsRead_AndFillsInAfterwards()
    {
        var read = new TaskCompletionSource<SceneRemovalOverview>();
        sceneRemoval.GetOverviewAsync(1).Returns(read.Task);

        var cut = OpenWithoutWaiting();

        Assert.Contains("Remove scenes from ABC-123", cut.Markup);
        Assert.NotEmpty(cut.FindAll(".skeleton"));
        Assert.True(cut.Find(".btn-danger").HasAttribute("disabled"));

        read.SetResult(Overview());

        cut.WaitForAssertion(() => Assert.Equal(3, cut.FindAll(".scene-removal-segment").Count), TimeSpan.FromSeconds(5));
        Assert.Empty(cut.FindAll(".skeleton"));
    }

    [Fact]
    public void ReopenedWhileReading_IgnoresWhatTheFirstOpeningRead()
    {
        var firstRead = new TaskCompletionSource<SceneRemovalOverview>();
        var secondRead = new TaskCompletionSource<SceneRemovalOverview>();
        sceneRemoval.GetOverviewAsync(1).Returns(firstRead.Task, secondRead.Task);
        var cut = OpenWithoutWaiting();
        cut.WaitForAssertion(() => sceneRemoval.Received(1).GetOverviewAsync(1), TimeSpan.FromSeconds(5));
        cut.Render(p => p.Add(x => x.Show, false));
        Assert.Empty(cut.Markup.Trim());
        cut.Render(p => p.Add(x => x.Show, true));
        cut.WaitForAssertion(() => sceneRemoval.Received(2).GetOverviewAsync(1), TimeSpan.FromSeconds(5));

        firstRead.SetResult(Overview(error: "stale"));
        secondRead.SetResult(Overview());

        cut.WaitForAssertion(() => Assert.Equal(3, cut.FindAll(".scene-removal-segment").Count), TimeSpan.FromSeconds(5));
        Assert.DoesNotContain("stale", cut.Markup);
    }

    [Fact]
    public void ReadingThatFails_ShowsTheError()
    {
        sceneRemoval.GetOverviewAsync(1).ThrowsAsync(new IOException("share gone"));

        var cut = Open();

        Assert.Contains("Could not load the scenes", cut.Find(".alert-warning").TextContent);
        Assert.Empty(cut.FindAll(".btn-danger"));
    }

    [Fact]
    public void TimelineAndList_ShareTheSelection_AndShowTheSaving()
    {
        var cut = Open();

        cut.FindAll(".scene-removal-segment")[1].Click();

        Assert.True(cut.FindAll(".scene-removal-row input")[1].HasAttribute("checked"));
        Assert.Contains("Frees about 5 GB", cut.Find(".scene-removal-summary").TextContent);
        Assert.Equal("Remove 1 part…", cut.Find(".btn-danger").TextContent.Trim());

        cut.FindAll(".scene-removal-row input")[1].Change(false);

        Assert.Equal("false", cut.FindAll(".scene-removal-segment")[1].GetAttribute("aria-pressed"));
    }

    private static readonly SceneKeepChoice Hana = new(SceneKeepKind.Actor, 7, "Hana", new HashSet<int> { 1 });

    private void OfferToKeep(SceneKeepInfo secondScene, params SceneKeepChoice[] choices)
    {
        keep = new SceneKeepChoices(choices, new Dictionary<int, SceneKeepInfo> { [1] = new(["Hana"], false), [2] = secondScene });
        sceneRemoval.GetOverviewAsync(1).Returns(Overview());
    }

    private static string[] SelectedNames(IRenderedComponent<SceneRemovalModal> cut) =>
        [.. cut.FindAll(".scene-removal-row-removed .scene-removal-name").Select(n => n.TextContent)];

    private static void OpenKeepMenu(IRenderedComponent<SceneRemovalModal> cut) => cut.Find(".scene-removal-keep-menu > button").Click();

    private static void PickInMenu(IRenderedComponent<SceneRemovalModal> cut)
    {
        OpenKeepMenu(cut);
        cut.Find(".scene-removal-keep-choice").Click();
    }

    [Fact]
    public void KeepOnly_SelectsTheOtherScenes_WithoutStartingAnything()
    {
        OfferToKeep(new(["Sora"], false), Hana);
        var cut = Open();
        cut.FindAll(".scene-removal-segment")[0].Click();

        PickInMenu(cut);

        Assert.Equal(["Second"], SelectedNames(cut));
        Assert.Equal("true", cut.Find(".scene-removal-keep-choice").GetAttribute("aria-pressed"));
        sceneRemoval.DidNotReceiveWithAnyArgs().StartAsync(default, default!);

        cut.Find(".scene-removal-keep-choice").Click();

        Assert.Empty(SelectedNames(cut));
    }

    [Fact]
    public void KeepOnly_PickedChoiceShowsBesideTheMenu_AndCanBeTakenBackThere()
    {
        OfferToKeep(new(["Sora"], false), Hana);
        var cut = Open();
        Assert.Empty(cut.FindAll(".scene-removal-chip"));
        PickInMenu(cut);

        cut.Find(".scene-removal-chip").Click();

        Assert.Empty(cut.FindAll(".scene-removal-chip"));
        Assert.Empty(SelectedNames(cut));
    }

    [Fact]
    public void KeepOnly_LeavesScenesWithoutActorsAlone_AndSaysSo()
    {
        OfferToKeep(new([], false), Hana);
        var cut = Open();

        PickInMenu(cut);

        Assert.Empty(SelectedNames(cut));
        Assert.Equal("1 scene without an actor set stays. Check it yourself.", cut.Find(".scene-removal-keep-note").TextContent);
        Assert.Contains("actor not set", cut.FindAll(".scene-removal-row")[2].TextContent);
    }

    [Fact]
    public void KeepOnly_ChangedByHand_IsNoLongerShownAsPicked()
    {
        OfferToKeep(new(["Sora"], false), Hana);
        var cut = Open();
        PickInMenu(cut);

        cut.FindAll(".scene-removal-segment")[2].Click();

        Assert.Empty(cut.FindAll(".scene-removal-chip"));
    }

    [Fact]
    public void KeepOnly_GroupsTheChoices()
    {
        OfferToKeep(new(["Sora"], false), Hana, new(SceneKeepKind.Favorites, 0, "Favorites", new HashSet<int> { 1 }), new(SceneKeepKind.Marked, 0, "With highlights", new HashSet<int> { 1 }), new(SceneKeepKind.Tag, 3, "Beach", new HashSet<int> { 1 }));
        var cut = Open();

        OpenKeepMenu(cut);

        Assert.Equal(["Actors", "Marked", "Tags"], cut.FindAll(".scene-removal-keep-heading").Select(h => h.TextContent));
        Assert.Equal(4, cut.FindAll(".scene-removal-keep-choice").Count);
    }

    [Fact]
    public async Task ClosingWithTheMenuOpen_ClosesOnlyTheMenu()
    {
        OfferToKeep(new(["Sora"], false), Hana);
        var closed = 0;
        var cut = Render<SceneRemovalModal>(p => p.Add(x => x.Movie, new Movie { Id = 1, Code = "ABC-123" }).Add(x => x.Show, true).Add(x => x.OnClose, () => closed++));
        cut.WaitForState(() => cut.FindAll(".skeleton").Count == 0, TimeSpan.FromSeconds(5));
        OpenKeepMenu(cut);

        await cut.PressEscapeInModalAsync();
        Assert.Empty(cut.FindAll(".scene-removal-keep-choice"));
        Assert.Equal(0, closed);

        await cut.PressEscapeInModalAsync();
        Assert.Equal(1, closed);
    }

    [Fact]
    public void FootageOutsideScenes_IsAddedToTheSelection_AndClearEmptiesIt()
    {
        var cut = Open();
        cut.FindAll(".scene-removal-segment")[1].Click();

        cut.FindAll(".scene-removal-keep-actions button")[0].Click();
        Assert.Equal(["No scene", "First"], SelectedNames(cut));

        cut.FindAll(".scene-removal-keep-actions button")[1].Click();
        Assert.Empty(SelectedNames(cut));
    }

    [Fact]
    public void EverythingSelected_CannotBeRemoved()
    {
        var cut = Open();

        for (var i = 0; i < 3; i++) cut.FindAll(".scene-removal-segment")[i].Click();

        Assert.True(cut.Find(".btn-danger").HasAttribute("disabled"));
    }

    [Fact]
    public void Confirmation_NamesThePartsAndWhatGoesWithThem_BeforeAnythingStarts()
    {
        var cut = Open();
        cut.FindAll(".scene-removal-segment")[1].Click();

        cut.Find(".btn-danger").Click();

        Assert.Contains("Permanently remove 1 part?", cut.Markup);
        var consequences = cut.Find(".scene-removal-consequences").TextContent;
        Assert.Contains("1 highlight inside is deleted too.", consequences);
        Assert.Contains("1 highlight reaching into them is shortened.", consequences);
        Assert.Contains("2 apexes inside are deleted too.", consequences);
        Assert.Contains("ABC-123.sup", consequences);
        sceneRemoval.DidNotReceiveWithAnyArgs().StartAsync(default, default!);
    }

    [Fact]
    public void Confirming_StartsTheSelectedParts_AndReportsTheFreedSpace()
    {
        var done = new TaskCompletionSource<VideoRepairResult>();
        sceneRemoval.StartAsync(1, Arg.Any<IReadOnlyList<SceneRemovalPart>>()).Returns(Job(done.Task));
        var removed = 0;
        var cut = Open(() => removed++);
        cut.FindAll(".scene-removal-segment")[1].Click();
        cut.Find(".btn-danger").Click();

        cut.Find(".delete-confirm-confirm-btn").Click();

        cut.WaitForAssertion(() => Assert.Contains("Cutting ABC-123.mp4", cut.Find(".scene-removal-progress").TextContent));
        sceneRemoval.Received(1).StartAsync(1, Arg.Is<IReadOnlyList<SceneRemovalPart>>(p => p.SequenceEqual(new[] { first })));

        sceneRemoval.GetOverviewAsync(1).Returns(Overview(size: 5 * Gib));
        done.SetResult(new VideoRepairResult { Success = true });

        cut.WaitForAssertion(() => Assert.Contains("freed 5 GB", cut.Find(".alert-success").TextContent), TimeSpan.FromSeconds(5));
        Assert.Equal(1, removed);
    }

    [Fact]
    public void EverythingCopied_SaysTheFileIsBeingFinishedInsteadOfAPercentage()
    {
        var job = Job(new TaskCompletionSource<VideoRepairResult>().Task);
        job.LatestProgress = new FfmpegProgress(100, TimeSpan.FromSeconds(1000), Finishing: true);
        sceneRemoval.GetRunningJob(1).Returns(job);

        var label = Open().Find(".scene-removal-progress-label").TextContent;

        Assert.Equal("Finishing and checking the new file…", label);
    }

    [Fact]
    public void WhileTheVideoIsChecked_SaysSoInsteadOfAPercentage()
    {
        var job = Job(new TaskCompletionSource<VideoRepairResult>().Task);
        job.LatestProgress = new FfmpegProgress(0, TimeSpan.Zero, Checking: true);
        sceneRemoval.GetRunningJob(1).Returns(job);

        var label = Open().Find(".scene-removal-progress-label").TextContent;

        Assert.Equal("Checking the video…", label);
    }

    [Fact]
    public void FailedStart_ShowsTheReason_AndKeepsTheSelection()
    {
        sceneRemoval.StartAsync(1, Arg.Any<IReadOnlyList<SceneRemovalPart>>()).ThrowsAsync(new InvalidOperationException("Not enough space."));
        var cut = Open();
        cut.FindAll(".scene-removal-segment")[2].Click();
        cut.Find(".btn-danger").Click();

        cut.Find(".delete-confirm-confirm-btn").Click();

        cut.WaitForAssertion(() => Assert.Contains("Not enough space.", cut.Find(".alert-danger").TextContent));
        Assert.Equal("Remove 1 part…", cut.Find(".btn-danger").TextContent.Trim());
    }

    [Fact]
    public void RefusedMovie_ShowsOnlyTheReason()
    {
        sceneRemoval.GetOverviewAsync(1).Returns(Overview(error: "This movie has several versions."));

        var cut = Open();

        Assert.Contains("several versions", cut.Find(".alert-warning").TextContent);
        Assert.Empty(cut.FindAll(".scene-removal-segment"));
        Assert.Empty(cut.FindAll(".btn-danger"));
    }

    [Fact]
    public void RunningJob_IsFollowed_AndCanBeCancelled()
    {
        sceneRemoval.GetRunningJob(1).Returns(Job(new TaskCompletionSource<VideoRepairResult>().Task));

        var cut = Open();
        cut.Find(".btn-outline-danger").Click();

        Assert.NotNull(cut.Find(".scene-removal-progress"));
        jobTracker.Received(1).Cancel(1);
    }

    [Fact]
    public async Task StartThatThrows_ShowsTheError_AndKeepsTheSelection()
    {
        sceneRemoval.StartAsync(1, Arg.Any<IReadOnlyList<SceneRemovalPart>>()).ThrowsAsync(new TimeoutException("database is locked"));
        var cut = Open();
        await cut.FindAll(".scene-removal-segment")[2].ClickAsync();
        await cut.Find(".btn-danger").ClickAsync();

        await cut.Find(".delete-confirm-confirm-btn").ClickAsync();

        Assert.Equal("Could not start removing the scenes: database is locked", cut.Find(".alert-danger").TextContent.Trim());
        Assert.Equal("Remove 1 part…", cut.Find(".btn-danger").TextContent.Trim());
        Assert.False(cut.Find(".btn-danger").HasAttribute("disabled"));
    }
}
