using Bunit;
using Javbuddy.Components.Layout;
using Javbuddy.Data;
using Javbuddy.Models;
using Javbuddy.Services.Infrastructure;
using Javbuddy.Services.Monitoring;
using Javbuddy.Services.Tasks;
using Javbuddy.Services.Torrents;
using Javbuddy.Tests.TestSupport;
using Microsoft.AspNetCore.Components;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using NSubstitute;

namespace Javbuddy.Tests.Components.Layout;

/// <summary>Coverage for the sidebar's Activity badge — the number of torrents still sitting in
/// the queue (same RemovedFromClientAt/SortedAt filter as ActivityQueue.razor's own row query),
/// kept live via <see cref="TorrentChangeNotifier"/> the same way Movies.razor and
/// ActivityQueue.razor stay live — and for the running tasks
/// (<see cref="ActiveTasks"/>, whose list of several is covered by <see cref="ActiveTasksTests"/>), kept live via
/// <see cref="ScheduledTaskChangeNotifier"/> the same way.</summary>
public class NavMenuTests : InteractiveBunitContext
{
    private readonly Javbuddy.Services.MovieDiscovery.IDiscoverySettingsService discoverySettings = Substitute.For<Javbuddy.Services.MovieDiscovery.IDiscoverySettingsService>();

    private sealed class FakeTask(string name, bool showInTasksUi = true) : IScheduledTask
    {
        public string Name { get; } = name;
        public string Slug => Name.ToLowerInvariant().Replace(' ', '-');
        public string Description => "";
        public bool ShowInTasksUi => showInTasksUi;
        public TimeSpan GetInterval() => TimeSpan.FromMinutes(5);
        public Task<string?> RunAsync(CancellationToken ct, IProgress<TaskProgress> progress) => Task.FromResult<string?>(null);
    }

    private TestDbContextFactory SetUpServices(TorrentChangeNotifier? notifier = null, ScheduledTaskChangeNotifier? taskNotifier = null, params IScheduledTask[] tasks)
    {
        Services.AddSingleton(TimeProvider.System);
        Services.AddSingleton(discoverySettings);
        // For the badge of the yearly recap (WrappedBadgeTests).
        Services.AddSingleton(Substitute.For<Javbuddy.Services.Statistics.ILibraryStatisticsService>());
        Services.AddSingleton(Substitute.For<Javbuddy.Services.Playback.IWatchHistorySettingsService>());
        var factory = TestDbContextFactory.ForComponents();
        Services.AddSingleton<IDbContextFactory<AppDbContext>>(factory);
        Services.AddSingleton(notifier ?? TestServices.TorrentChangeNotifier());
        var scheduledTaskNotifier = taskNotifier ?? TestServices.ScheduledTaskChangeNotifier();
        Services.AddSingleton(scheduledTaskNotifier);
        Services.AddSingleton(new TaskActivityTracker(scheduledTaskNotifier, TimeProvider.System));
        Services.AddSingleton(Substitute.For<ILogger<NavMenu>>());
        Services.AddSingleton(Substitute.For<Javbuddy.Services.QBittorrent.IQBittorrentClient>());
        Services.AddSingleton<ScheduledTaskRunTracker>();
        Services.AddSingleton(Substitute.For<ILogger<BackgroundJobRunner>>());
        Services.AddSingleton<DatabaseMaintenanceGate>();
        Services.AddSingleton<BackgroundJobRunner>();
        Services.AddSingleton<ScheduledTaskLauncher>();
        Services.AddSingleton<Javbuddy.Services.Torrents.SortQueue.SortQueueSignal>();
        Services.AddSingleton<TorrentSyncMemory>();
        Services.AddScoped<ITorrentQueueService, TorrentQueueService>();
        Services.AddScoped<IScheduledTaskOverviewService, ScheduledTaskOverviewService>();
        foreach (var task in tasks)
        {
            Services.AddSingleton(task);
        }
        return factory;
    }

    [Fact]
    public void NoActiveTorrents_HidesTheBadge()
    {
        using var factory = SetUpServices();

        var cut = Render<NavMenu>();

        Assert.Empty(cut.FindAll(".nav-badge"));
    }

    [Fact]
    public async Task QueuedDownloadingSeedingCompletedAndErrorTorrents_AllShowInTheBadge()
    {
        using var factory = SetUpServices();
        await using (var db = await factory.CreateDbContextAsync())
        {
            var movies = Enumerable.Range(1, 5).Select(i => new Movie { Code = $"AAA-{i:000}" }).ToArray();
            db.Movies.AddRange(movies);
            await db.SaveChangesAsync();

            db.TorrentDownloads.AddRange(
                new TorrentDownload { MovieId = movies[0].Id, MovieCode = "AAA-001", Status = TorrentDownloadStatus.Queued },
                new TorrentDownload { MovieId = movies[1].Id, MovieCode = "AAA-002", Status = TorrentDownloadStatus.Downloading },
                new TorrentDownload { MovieId = movies[2].Id, MovieCode = "AAA-003", Status = TorrentDownloadStatus.Seeding },
                new TorrentDownload { MovieId = movies[3].Id, MovieCode = "AAA-004", Status = TorrentDownloadStatus.Completed },
                new TorrentDownload { MovieId = movies[4].Id, MovieCode = "AAA-005", Status = TorrentDownloadStatus.Error });
            await db.SaveChangesAsync();
        }

        var cut = Render<NavMenu>();

        Assert.Equal("5", cut.Find(".nav-badge").TextContent);
    }

    [Fact]
    public async Task RemovedOrSortedTorrents_DoNotShowInTheBadge()
    {
        using var factory = SetUpServices();
        await using (var db = await factory.CreateDbContextAsync())
        {
            var movies = new[] { new Movie { Code = "AAA-001" }, new Movie { Code = "AAA-002" } };
            db.Movies.AddRange(movies);
            await db.SaveChangesAsync();

            db.TorrentDownloads.AddRange(
                new TorrentDownload { MovieId = movies[0].Id, MovieCode = "AAA-001", Status = TorrentDownloadStatus.Removed, RemovedFromClientAt = DateTime.UtcNow },
                new TorrentDownload { MovieId = movies[1].Id, MovieCode = "AAA-002", Status = TorrentDownloadStatus.Completed, SortedAt = DateTime.UtcNow });
            await db.SaveChangesAsync();
        }

        var cut = Render<NavMenu>();

        Assert.Empty(cut.FindAll(".nav-badge"));
    }

    [Fact]
    public async Task TorrentChangeNotification_RefreshesTheBadgeCount()
    {
        var notifier = TestServices.TorrentChangeNotifier();
        using var factory = SetUpServices(notifier);

        var cut = Render<NavMenu>();
        Assert.Empty(cut.FindAll(".nav-badge"));

        await using (var db = await factory.CreateDbContextAsync())
        {
            var movie = new Movie { Code = "AAA-001" };
            db.Movies.Add(movie);
            await db.SaveChangesAsync();
            db.TorrentDownloads.Add(new TorrentDownload { MovieId = movie.Id, MovieCode = "AAA-001", Status = TorrentDownloadStatus.Downloading });
            await db.SaveChangesAsync();
        }

        await cut.InvokeAsync(notifier.NotifyChanged);
        cut.WaitForAssertion(() => Assert.Equal("1", cut.Find(".nav-badge").TextContent));
    }

    [Fact]
    public void NoRunningTask_HidesTheActiveTaskStatus()
    {
        using var factory = SetUpServices(tasks: new FakeTask("Jellyfin Link Sync"));

        var cut = Render<NavMenu>();

        Assert.Empty(cut.FindAll(".active-task-status"));
    }

    [Fact]
    public async Task RunningTask_ShowsNameStageAndProgressInSeparateActiveTaskStatusElements()
    {
        using var factory = SetUpServices(tasks: new FakeTask("Jellyfin Link Sync"));
        await factory.AddAsync(new ScheduledTaskRun
        {
            TaskName = "Jellyfin Link Sync",
            QueuedAt = DateTime.UtcNow,
            StartedAt = DateTime.UtcNow,
            ProgressCurrent = 3,
            ProgressTotal = 10,
            ProgressStage = "Linking movies",
        });

        var cut = Render<NavMenu>();

        Assert.Equal("Jellyfin Link Sync", cut.Find(".active-task-name").TextContent);
        Assert.Equal("Linking movies", cut.Find(".active-task-stage").TextContent);
        Assert.Equal("(3/10)", cut.Find(".active-task-progress").TextContent);
    }

    [Fact]
    public async Task RunningTaskHiddenFromTasksUi_IsExcludedFromTheActiveTaskStatus()
    {
        using var factory = SetUpServices(tasks: new FakeTask("QBittorrent Sync", showInTasksUi: false));
        await factory.AddAsync(new ScheduledTaskRun { TaskName = "QBittorrent Sync", QueuedAt = DateTime.UtcNow, StartedAt = DateTime.UtcNow });

        var cut = Render<NavMenu>();

        Assert.Empty(cut.FindAll(".active-task-status"));
    }

    [Fact]
    public async Task ScheduledTaskChangeNotification_RefreshesTheActiveTaskStatus()
    {
        var taskNotifier = TestServices.ScheduledTaskChangeNotifier();
        using var factory = SetUpServices(taskNotifier: taskNotifier, tasks: new FakeTask("Jellyfin Link Sync"));

        var cut = Render<NavMenu>();
        Assert.Empty(cut.FindAll(".active-task-status"));

        await factory.AddAsync(new ScheduledTaskRun { TaskName = "Jellyfin Link Sync", QueuedAt = DateTime.UtcNow, StartedAt = DateTime.UtcNow });

        await cut.InvokeAsync(taskNotifier.NotifyChanged);
        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll(".active-task-status")));
    }

    [Fact]
    public async Task AProgressUpdateOfTheShownRun_ChangesItsProgressInPlace_WithoutAQuery()
    {
        var taskNotifier = TestServices.ScheduledTaskChangeNotifier();
        using var factory = SetUpServices(taskNotifier: taskNotifier, tasks: new FakeTask("Image Cache"));
        var run = new ScheduledTaskRun { TaskName = "Image Cache", QueuedAt = DateTime.UtcNow, StartedAt = DateTime.UtcNow, ProgressCurrent = 1, ProgressTotal = 10 };
        await factory.AddAsync(run);
        var runId = run.Id;
        var cut = Render<NavMenu>();
        cut.WaitForAssertion(() => Assert.Contains("(1/10)", cut.Find(".active-task-status").TextContent));

        // The stored row now says something else: a reload would show it, the in-place update doesn't.
        await using (var db = await factory.CreateDbContextAsync())
        {
            (await db.ScheduledTaskRuns.SingleAsync()).ProgressCurrent = 99;
            await db.SaveChangesAsync();
        }
        await cut.InvokeAsync(() => taskNotifier.NotifyProgress(new ScheduledTaskProgressUpdate(runId, 5, 10, null)));
        cut.WaitForAssertion(() => Assert.Contains("(5/10)", cut.Find(".active-task-status").TextContent));

        // Another run's progress leaves it alone.
        await cut.InvokeAsync(() => taskNotifier.NotifyProgress(new ScheduledTaskProgressUpdate(runId + 1, 7, 10, null)));
        Assert.Contains("(5/10)", cut.Find(".active-task-status").TextContent);
    }

    [Fact]
    public async Task ManualScan_ShowsProgressThenFailureInTheSameSidebarIndicator()
    {
        using var factory = SetUpServices();
        var tracker = Services.GetRequiredService<TaskActivityTracker>();
        var cut = Render<NavMenu>();

        long activityId = 0;
        await cut.InvokeAsync(() => activityId = tracker.Start("Jellyfin · ABC-123", "Checking Jellyfin…"));
        cut.WaitForAssertion(() => Assert.Contains("Checking Jellyfin…", cut.Find(".active-task-status").TextContent));
        Assert.Single(cut.FindAll(".active-task-status .active-task-spinner"));

        await cut.InvokeAsync(() => tracker.Complete(activityId, "Jellyfin is not configured.", failed: true));
        cut.WaitForAssertion(() => Assert.Contains("Jellyfin is not configured.", cut.Find(".active-task-status").TextContent));
        Assert.Empty(cut.FindAll(".active-task-status .active-task-spinner"));
        Assert.Single(cut.FindAll(".active-task-status .active-task-result-error"));
    }

    [Fact]
    public void NavigatingToActorsSection_ExpandsItsSubItems()
    {
        // NavMenu is now @rendermode InteractiveServer (needed for the live badge above), which
        // means it persists as one long-lived component instance across navigations instead of
        // being freshly re-rendered per request like before. Nothing re-renders it on navigation
        // unless it explicitly subscribes to NavigationManager.LocationChanged — without that,
        // clicking "Actors" changes the URL but the sidebar never shows Actors' sub-items.
        using var factory = SetUpServices();

        var cut = Render<NavMenu>();
        Assert.DoesNotContain("actors/add/new", cut.Markup);

        var nav = Services.GetRequiredService<NavigationManager>();
        nav.NavigateTo("actors");

        cut.WaitForAssertion(() =>
        {
            Assert.Contains("actors/photos", cut.Markup);
            Assert.Contains("actors/add/new", cut.Markup);
        });
    }

    [Theory]
    [InlineData("actors?q=x", true)]
    [InlineData("actorsx", false)]
    public void ActorsSection_MatchesWholePathSegmentsOnly(string url, bool active)
    {
        using var factory = SetUpServices();
        var cut = Render<NavMenu>();

        Services.GetRequiredService<NavigationManager>().NavigateTo(url);

        cut.WaitForAssertion(() => Assert.Equal(active, cut.Find("a.nav-link[href='actors']").ClassList.Contains("active")));
    }

    [Fact]
    public void Always_RendersTheSidebarCollapseToggle()
    {
        // The toggle's collapsed/expanded visuals are pure CSS driven by a data-sidebar-collapsed
        // attribute a client-side script sets on <html> (mirroring the ls-theme cookie
        // pattern) — nothing bUnit can observe, so this only guards the toggle button itself existing.
        using var factory = SetUpServices();

        var cut = Render<NavMenu>();

        var toggle = cut.Find(".sidebar-collapse-toggle");
        Assert.Contains("lsSidebar.toggle()", toggle.GetAttribute("onclick"));
    }

    [Fact]
    public async Task MultipleVideoRepairsQueued_SidebarActiveTaskIndicatorUpdatesToEachRunningJob()
    {
        var taskNotifier = TestServices.ScheduledTaskChangeNotifier();
        using var factory = SetUpServices(taskNotifier: taskNotifier);
        var tracker = Services.GetRequiredService<TaskActivityTracker>();
        var jobTracker = TestServices.VideoRepairJobTracker(tracker);
        var cut = Render<NavMenu>();

        var firstStarted = new TaskCompletionSource();
        var firstGate = new TaskCompletionSource();
        var secondGate = new TaskCompletionSource();

        var first = jobTracker.GetOrStart(1, null, "AAA-001", "AAA-001.mp4", async (_, _) =>
        {
            firstStarted.SetResult();
            await firstGate.Task;
            return Javbuddy.Services.VideoRepair.VideoRepairResult.Ok("/path/AAA-001.mp4");
        });

        // Jobs start on the thread pool, so the second is queued only once the first runs.
        await firstStarted.Task;
        var second = jobTracker.GetOrStart(2, null, "BBB-002", "BBB-002.mp4", async (_, _) =>
        {
            await secondGate.Task;
            return Javbuddy.Services.VideoRepair.VideoRepairResult.Ok("/path/BBB-002.mp4");
        });

        // First repair is running; sidebar must show the first movie.
        cut.WaitForAssertion(() => Assert.Equal("Repairing · AAA-001", cut.Find(".active-task-name").TextContent));

        // Complete the first repair; second repair begins running.
        firstGate.SetResult();
        await first.Task!;

        // Sidebar must show the second movie now actively repairing, below the first one's result (shown for 5 seconds).
        cut.WaitForAssertion(() =>
        {
            var running = Assert.Single(cut.FindAll(".active-task-status"), r => r.QuerySelector(".active-task-spinner") is not null);
            Assert.Equal("Repairing · BBB-002", running.QuerySelector(".active-task-name")!.TextContent);
        });

        // Complete the second repair.
        secondGate.SetResult();
        await second.Task!;

        cut.WaitForAssertion(() =>
        {
            var row = Assert.Single(cut.FindAll(".active-task-status"), r => r.TextContent.Contains("Repairing · BBB-002"));
            Assert.Contains("Repaired BBB-002.mp4 (BBB-002).", row.QuerySelector(".active-task-message")!.TextContent);
            Assert.NotNull(row.QuerySelector(".active-task-result"));
        });
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, true)]
    public void MoviesSection_ShowsTheDiscoverLinkOnlyWhenDiscoveryIsEnabled(bool enabled, bool expectLink)
    {
        discoverySettings.IsAnyEnabledAsync(Arg.Any<CancellationToken>()).Returns(enabled);
        using var factory = SetUpServices();
        Services.GetRequiredService<NavigationManager>().NavigateTo("movies/tags");

        var cut = Render<NavMenu>();

        Assert.Contains("add/new", cut.Markup);
        Assert.Equal(expectLink, cut.Markup.Contains("movies/discover"));
    }

    [Fact]
    public void NewReleasesOfWantedMovies_ShowAsACountOnMissing_KeptUpToDate()
    {
        using var factory = SetUpServices();
        var wanted = Substitute.For<Javbuddy.Services.Prowlarr.IWantedReleaseService>();
        wanted.CountNewAsync(Arg.Any<CancellationToken>()).Returns(2);
        Services.AddSingleton(wanted);

        var cut = Render<NavMenu>();
        Assert.Equal("2", cut.Find("a[href=missing] .nav-badge").TextContent);

        wanted.CountNewAsync(Arg.Any<CancellationToken>()).Returns(0);
        Services.GetRequiredService<Javbuddy.Services.Prowlarr.WantedReleaseNotifier>().NotifyChanged();
        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll("a[href=missing] .nav-badge")));
    }

    // The icon of the collapsed sidebar (CSS shows it only there): each click opens the section's next page.
    [Theory]
    [InlineData("Movies", true, "", "add/new", "add/import", "movies/discover", "movies/tags", "movies/scenes", "movies/review")]
    [InlineData("Movies", false, "", "add/new", "add/import", "movies/tags", "movies/scenes", "movies/review")]
    [InlineData("Actors", true, "actors", "actors/photos", "actors/add/new", "actors/add/import")]
    [InlineData("Missing", true, "missing")]
    [InlineData("Activity", true, "activity/queue", "activity/history", "activity/torrents")]
    [InlineData("Settings", true, "settings", "settings/connections", "settings/metadata", "settings/automatic-sorting", "settings/deovr", "settings/ui")]
    [InlineData("System", true, "system/status", "system/tasks", "system/backups", "system/statistics")]
    public void CollapsedIcon_GoesThroughTheSectionsPages_AndBackToTheFirst(string section, bool discovery, params string[] pages)
    {
        discoverySettings.IsAnyEnabledAsync(Arg.Any<CancellationToken>()).Returns(discovery);
        using var factory = SetUpServices();
        var nav = Services.GetRequiredService<NavigationManager>();
        nav.NavigateTo("not-in-any-section");
        var cut = Render<NavMenu>();

        foreach (var page in pages.Append(pages[0]))
        {
            cut.WaitForAssertion(() => Assert.Equal(page, CollapsedIcon(cut, section).GetAttribute("href")));
            nav.NavigateTo(page);
        }
    }

    [Theory]
    [InlineData("missing", "Movies", "Movies", "")]
    [InlineData("", "Movies", "Movies, next: Add New", "add/new")]
    [InlineData("?q=x", "Movies", "Movies, next: Add New", "add/new")]
    [InlineData("movies/review", "Movies", "Movies", "")]
    [InlineData("movies/ABC-123", "Movies", "Movies", "")]
    [InlineData("movies/ABC-123", "Activity", "Activity", "activity/queue")]
    [InlineData("activity/torrents", "Activity", "Activity, next: Queue", "activity/queue")]
    public void CollapsedIcon_SaysWhereItLeads(string url, string section, string label, string href)
    {
        using var factory = SetUpServices();
        Services.GetRequiredService<NavigationManager>().NavigateTo(url);

        var icon = CollapsedIcon(Render<NavMenu>(), section);

        Assert.Equal((label, label, href), (icon.GetAttribute("title"), icon.GetAttribute("aria-label"), icon.GetAttribute("href")));
    }

    private static AngleSharp.Dom.IElement CollapsedIcon(IRenderedComponent<NavMenu> cut, string section) =>
        cut.Find($".nav-cycle-link[aria-label^='{section}']");
}
