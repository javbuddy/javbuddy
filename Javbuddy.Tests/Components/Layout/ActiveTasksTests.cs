using Bunit;
using Javbuddy.Components.Layout;
using Javbuddy.Models;
using Javbuddy.Services.Monitoring;
using Javbuddy.Services.Tasks;
using Javbuddy.Tests.TestSupport;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;

namespace Javbuddy.Tests.Components.Layout;

/// <summary>The sidebar's list of running tasks when there are several: both sources together, the limit of three and
/// its button, failures, progress per row and what is announced.</summary>
public class ActiveTasksTests : BunitContext
{
    private static readonly DateTime LongAgo = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    private readonly ScheduledTaskChangeNotifier notifier = TestServices.ScheduledTaskChangeNotifier();
    private readonly IScheduledTaskOverviewService overview = Substitute.For<IScheduledTaskOverviewService>();
    private readonly TaskActivityTracker tracker;

    public ActiveTasksTests()
    {
        tracker = new TaskActivityTracker(notifier, TimeProvider.System);
        Services.AddSingleton(notifier);
        Services.AddSingleton(overview);
        Services.AddSingleton(tracker);
        SetRuns();
    }

    private void SetRuns(params ScheduledTaskRun[] runs) =>
        overview.GetActiveRunsAsync(Arg.Any<CancellationToken>()).Returns(runs);

    private static ScheduledTaskRun Run(int id, string name) =>
        new() { Id = id, TaskName = name, QueuedAt = LongAgo.AddMinutes(id), StartedAt = LongAgo.AddMinutes(id) };

    private static string[] Names(IRenderedComponent<ActiveTasks> cut) =>
        [.. cut.FindAll(".active-task-name").Select(e => e.TextContent)];

    private static string Announcement(IRenderedComponent<ActiveTasks> cut) => cut.Find("[role=status]").TextContent;

    [Fact]
    public void ScheduledRunsAndActivities_AreListedTogether_OldestFirst()
    {
        SetRuns(Run(1, "Image Cache"), Run(2, "Library Rescan"));
        tracker.Start("Trickplay", "Movie 12 of 340");

        var cut = Render<ActiveTasks>();

        Assert.Equal(["Image Cache", "Library Rescan", "Trickplay"], Names(cut));
        Assert.Empty(cut.FindAll(".active-tasks-toggle"));
        Assert.Equal("3", cut.Find(".active-tasks-count").TextContent);
        Assert.Equal("Image Cache\nLibrary Rescan\nTrickplay: Movie 12 of 340", cut.Find(".active-tasks-summary").GetAttribute("title"));
    }

    [Fact]
    public void ASingleTask_HasNoCount()
    {
        SetRuns(Run(1, "Image Cache"));

        Assert.Empty(Render<ActiveTasks>().FindAll(".active-tasks-count"));
    }

    [Fact]
    public void MoreThanThree_ExpandAndCollapseInPlace()
    {
        SetRuns([.. Enumerable.Range(1, 5).Select(i => Run(i, $"Task {i}"))]);
        var cut = Render<ActiveTasks>();
        Assert.Equal(["Task 1", "Task 2", "Task 3"], Names(cut));
        Assert.Equal("+2 more", cut.Find(".active-tasks-toggle").TextContent.Trim());
        Assert.Equal("false", cut.Find(".active-tasks-toggle").GetAttribute("aria-expanded"));

        cut.Find(".active-tasks-toggle").Click();
        Assert.Equal(5, Names(cut).Length);
        Assert.Equal("Show less", cut.Find(".active-tasks-toggle").TextContent.Trim());
        Assert.Equal("true", cut.Find(".active-tasks-toggle").GetAttribute("aria-expanded"));

        cut.Find(".active-tasks-toggle").Click();
        Assert.Equal(3, Names(cut).Length);
    }

    [Fact]
    public async Task Failures_ComeFirst_AndAreNeverBehindTheButton()
    {
        SetRuns(Run(1, "Task 1"), Run(2, "Task 2"), Run(3, "Task 3"));
        var ids = Enumerable.Range(1, 4).Select(i => tracker.Start($"Repair {i}", "Repairing…")).ToList();
        var cut = Render<ActiveTasks>();
        Assert.Equal(["Task 1", "Task 2", "Task 3"], Names(cut));

        await cut.InvokeAsync(() => tracker.Complete(ids[1], "Repair failed", failed: true));
        cut.WaitForAssertion(() => Assert.Equal(["Repair 2", "Task 1", "Task 2"], Names(cut)));

        await cut.InvokeAsync(() =>
        {
            foreach (var id in ids) tracker.Complete(id, "Repair failed", failed: true);
        });
        cut.WaitForAssertion(() => Assert.Equal(["Repair 1", "Repair 2", "Repair 3", "Repair 4"], Names(cut)));
        Assert.Equal("+3 more", cut.Find(".active-tasks-toggle").TextContent.Trim());
    }

    [Fact]
    public async Task Progress_UpdatesOnlyItsOwnRow_WithoutAQueryOrAnAnnouncement()
    {
        SetRuns(Run(1, "Image Cache"), Run(2, "Library Rescan"));
        var cut = Render<ActiveTasks>();

        await cut.InvokeAsync(() => notifier.NotifyProgress(new ScheduledTaskProgressUpdate(2, 5, 10, "Checking files")));

        cut.WaitForAssertion(() => Assert.Contains("(5/10)", cut.FindAll(".active-task-status")[1].TextContent));
        Assert.Equal("Image Cache", cut.FindAll(".active-task-status")[0].TextContent.Trim());
        Assert.Equal("", Announcement(cut));
        await overview.Received(1).GetActiveRunsAsync(Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task StartsAndEnds_AreAnnounced()
    {
        SetRuns(Run(1, "Image Cache"));
        var cut = Render<ActiveTasks>();
        Assert.Equal("", Announcement(cut));

        long id = 0;
        await cut.InvokeAsync(() => id = tracker.Start("Rescan", "Rescanning…"));
        cut.WaitForAssertion(() => Assert.Equal("Rescan started.", Announcement(cut)));

        await cut.InvokeAsync(() => tracker.Update(id, "Still rescanning…"));
        cut.WaitForAssertion(() => Assert.Contains("Still rescanning…", cut.Markup));
        Assert.Equal("Rescan started.", Announcement(cut));

        await cut.InvokeAsync(() => tracker.Complete(id, "Nothing changed."));
        cut.WaitForAssertion(() => Assert.Equal("Rescan: Nothing changed.", Announcement(cut)));

        SetRuns();
        await cut.InvokeAsync(notifier.NotifyChanged);
        cut.WaitForAssertion(() => Assert.Equal("Image Cache ended.", Announcement(cut)));
    }
}
