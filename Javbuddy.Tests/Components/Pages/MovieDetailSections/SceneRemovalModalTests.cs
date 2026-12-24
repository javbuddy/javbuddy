using Bunit;
using Javbuddy.Components.Pages.MovieDetailSections;
using Javbuddy.Models;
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
    };

    private IRenderedComponent<SceneRemovalModal> Open(Action? onRemoved = null) => Render<SceneRemovalModal>(p => p
        .Add(x => x.Movie, new Movie { Id = 1, Code = "ABC-123", Status = MovieStatus.Got })
        .Add(x => x.Show, true)
        .Add(x => x.OnRemoved, () => onRemoved?.Invoke()));

    private static VideoRepairJob Job(Task<VideoRepairResult> task) => new()
    {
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
        Assert.Contains("can't be undone", cut.Find(".scene-removal-warning").TextContent);
        Assert.True(cut.Find(".btn-danger").HasAttribute("disabled"));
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
}
