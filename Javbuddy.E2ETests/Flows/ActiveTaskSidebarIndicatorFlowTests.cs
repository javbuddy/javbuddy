using Javbuddy.E2ETests.Fixtures;
using Javbuddy.E2ETests.Support;
using Javbuddy.Services.Monitoring;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace Javbuddy.E2ETests.Flows;

[Collection(E2ECollection.Name)]
public class ActiveTaskSidebarIndicatorFlowTests
{
    private readonly E2EFixture fixture;

    public ActiveTaskSidebarIndicatorFlowTests(E2EFixture fixture)
    {
        this.fixture = fixture;
        fixture.ResetFakes();
    }

    /// <summary>Holds Jellyfin Link Sync's per-item lookups on FakeJellyfinServer.ItemLookupGate
    /// so the run's ScheduledTaskRun.EndedAt stays null for as long as the assertions need — an
    /// instant/empty run would finish before any assertion could catch it. The one
    /// seeded movie guarantees at least one lookup to hold. This replaces seeding 600 movies to keep
    /// the run busy, which depended on machine speed and left 600 more Got movies in the shared
    /// fixture DB for every later test.</summary>
    [Fact]
    public async Task RunningTask_ShowsInSidebarOnAnyPage_AndClearsWhenDone()
    {
        await DbSeeding.SeedMovieAsync(fixture.DbFactory, "E2E-SIDEBAR-TASK");
        var lookupGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        fixture.FakeJellyfin.ItemLookupGate = lookupGate.Task;

        var page = await fixture.NewPageAsync();
        try
        {
            await page.GotoInteractiveAsync("/system/tasks");
            var scheduledRow = page.Locator(".tasks-row-scheduled", new() { HasText = "Jellyfin Link Sync" });
            await scheduledRow.GetByRole(AriaRole.Button, new() { Name = "Run now" }).ClickAsync();

            // A different page than the one that triggered the run — proves this is a sidebar-wide
            // status (kept live across enhanced navigation via ScheduledTaskChangeNotifier), not
            // something scoped to System > Tasks' own polling.
            await page.GetByRole(AriaRole.Link, new() { Name = "Movies", Exact = true }).ClickAsync();
            await Expect(page.GetByRole(AriaRole.Heading, new() { Name = "Movies", Exact = true })).ToBeVisibleAsync();
            var indicator = page.Locator(".active-task-status", new() { HasText = "Jellyfin Link Sync" });
            await Expect(indicator).ToBeVisibleAsync();

            // Check real CSS geometry: progress must touch the collapse button at the bottom,
            // including when the viewport is short enough to make navigation scroll.
            foreach (var height in new[] { 900, 400 })
            {
                await page.SetViewportSizeAsync(1280, height);
                var statusBounds = await page.Locator(".active-tasks").BoundingBoxAsync();
                var buttonBounds = await page.Locator(".sidebar-collapse-toggle").BoundingBoxAsync();
                Assert.NotNull(statusBounds);
                Assert.NotNull(buttonBounds);
                Assert.InRange(Math.Abs(statusBounds.Y + statusBounds.Height - buttonBounds.Y), 0, 1);
                Assert.InRange(Math.Abs(buttonBounds.Y + buttonBounds.Height - height), 0, 1);
            }

            await page.AssertNoBlazorErrorAsync();

            lookupGate.SetResult();
            await Expect(indicator).ToBeHiddenAsync(new() { Timeout = 30_000 });
        }
        finally
        {
            // Released on failure too, so a held lookup can't keep the run open into later tests.
            lookupGate.TrySetResult();
            await page.CloseAsync();
        }
    }

    /// <summary>What bUnit can't see: the phone menu's own onclick (any click in it closes it) must leave the menu open
    /// when the list is expanded, and the collapsed sidebar swaps the rows for one icon with a count.</summary>
    [Fact]
    public async Task MoreTasksThanFit_ExpandInTheOpenPhoneMenu_AndBecomeACountInTheCollapsedSidebar()
    {
        string[] names = ["Image Cache", "Library Rescan", "Library Maintenance", "Trickplay Backfill"];
        var runIds = new List<int>();
        foreach (var name in names)
        {
            var run = await DbSeeding.SeedScheduledTaskRunAsync(
                fixture.DbFactory, name, progressStage: "Checking movies", progressCurrent: 812, progressTotal: 2410);
            runIds.Add(run.Id);
        }

        var page = await fixture.NewPageAsync();
        try
        {
            await page.SetViewportSizeAsync(390, 800);
            await page.GotoInteractiveAsync("/system/tasks");
            await page.Locator(".navbar-toggler").ClickAsync();
            var rows = page.Locator(".active-task-status");
            await Expect(rows).ToHaveCountAsync(3);

            await page.GetByRole(AriaRole.Button, new() { Name = "+1 more" }).ClickAsync();
            await Expect(rows).ToHaveCountAsync(4);
            await Expect(rows.Last).ToBeVisibleAsync();
            await Expect(page.GetByRole(AriaRole.Button, new() { Name = "Show less" })).ToBeVisibleAsync();

            // Expanded on a short window, the list scrolls and the collapse button stays at the bottom.
            await page.SetViewportSizeAsync(1280, 400);
            var list = await page.Locator(".active-tasks-list").BoundingBoxAsync();
            var button = await page.Locator(".sidebar-collapse-toggle").BoundingBoxAsync();
            Assert.NotNull(list);
            Assert.NotNull(button);
            Assert.InRange(list.Height, 1, 201);
            Assert.InRange(Math.Abs(button.Y + button.Height - 400), 0, 1);

            await page.Locator(".sidebar-collapse-toggle").ClickAsync();
            await Expect(rows.First).ToBeHiddenAsync();
            await Expect(page.Locator(".active-tasks-summary")).ToBeVisibleAsync();
            await Expect(page.Locator(".active-tasks-count")).ToHaveTextAsync("4");
            await page.AssertNoBlazorErrorAsync();
        }
        finally
        {
            // Unfinished runs would stay in the sidebar of every later test.
            await using var db = await fixture.DbFactory.CreateDbContextAsync();
            await db.ScheduledTaskRuns.Where(r => runIds.Contains(r.Id)).ExecuteDeleteAsync();
            await page.CloseAsync();
        }
    }

    /// <summary>What bUnit can't see: the phone menu stays open for the second step, a real double-click counts once,
    /// and the focus really lands on the row when its button goes.</summary>
    [Fact]
    public async Task CancellingInThePhoneMenu_TakesTwoSeparateClicks_AndKeepsTheMenuOpen()
    {
        var tracker = fixture.App.Services.GetRequiredService<TaskActivityTracker>();
        var id = tracker.Start("E2E Trickplay", "Movie 1 of 3");
        tracker.SetCancel(id, new TaskActivityCancel("First step", () =>
            tracker.SetCancel(id, new TaskActivityCancel("Second step", () => tracker.SetCancel(id, null)))));

        var page = await fixture.NewPhonePageAsync();
        try
        {
            await page.GotoInteractiveAsync("/system/tasks");
            await page.Locator(".navbar-toggler").ClickAsync();
            var row = page.Locator(".active-task-status", new() { HasText = "E2E Trickplay" });

            await row.GetByRole(AriaRole.Button, new() { Name = "First step" }).DblClickAsync();
            var second = row.GetByRole(AriaRole.Button, new() { Name = "Second step" });
            await Expect(second).ToBeVisibleAsync();

            await second.ClickAsync();
            await Expect(row.GetByRole(AriaRole.Button)).ToHaveCountAsync(0);
            await Expect(row).ToBeVisibleAsync();
            await Expect(row).ToBeFocusedAsync();
            await page.AssertNoBlazorErrorAsync();
        }
        finally
        {
            tracker.Complete(id, "Done");
            await page.CloseAsync();
        }
    }
}
