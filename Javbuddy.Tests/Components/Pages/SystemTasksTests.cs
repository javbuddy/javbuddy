using Bunit;
using Javbuddy.Components.Pages;
using Javbuddy.Data;
using Javbuddy.Models;
using Javbuddy.Services.Infrastructure;
using Javbuddy.Services.Monitoring;
using Javbuddy.Services.Tasks;
using Javbuddy.Tests.TestSupport;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using NSubstitute;

namespace Javbuddy.Tests.Components.Pages;

public class SystemTasksTests : InteractiveBunitContext
{
    private sealed class FakeScheduledTask(string name, string description, TimeSpan interval, bool showInTasksUi = true) : IScheduledTask
    {
        public string Name { get; } = name;
        public string Slug => Name.ToLowerInvariant().Replace(' ', '-');
        public string Description { get; } = description;
        public bool ShowInTasksUi { get; } = showInTasksUi;
        public TimeSpan GetInterval() => interval;
        public Task<string?> RunAsync(CancellationToken ct, IProgress<TaskProgress> progress) => Task.FromResult<string?>("Done");
    }

    private readonly ScheduledTaskCancellationRegistry registry = new();

    private (TestDbContextFactory Factory, ScheduledTaskChangeNotifier Notifier) SetUpServices(params IScheduledTask[] tasks)
    {
        // "Run now" starts a real job that writes its run while the page reloads the tables.
        var factory = TestDbContextFactory.ForComponentsWithConnectionPerContext();
        Services.AddSingleton<IDbContextFactory<AppDbContext>>(factory);

        var notifier = TestServices.ScheduledTaskChangeNotifier();
        Services.AddSingleton(notifier);

        var metrics = TestServices.JavbuddyMetrics();
        Services.AddSingleton(metrics);

        Services.AddSingleton(Substitute.For<ILogger<SystemTasks>>());
        Services.AddSingleton(Substitute.For<ILogger<ScheduledTaskRunner>>());
        Services.AddSingleton(registry);
        Services.AddSingleton<ScheduledTaskRunTracker>();
        Services.AddScoped<ScheduledTaskRunner>();
        Services.AddScoped<IScheduledTaskOverviewService, ScheduledTaskOverviewService>();
        Services.AddSingleton(Substitute.For<ILogger<BackgroundJobRunner>>());
        Services.AddSingleton<DatabaseMaintenanceGate>();
        Services.AddSingleton<BackgroundJobRunner>();
        Services.AddSingleton<ScheduledTaskLauncher>();

        if (tasks.Length == 0)
        {
            Services.AddSingleton<IScheduledTask>(new FakeScheduledTask("Image Cache", "Cache images", TimeSpan.FromHours(1)));
        }
        else
        {
            foreach (var task in tasks)
            {
                Services.AddSingleton(task);
            }
        }

        return (factory, notifier);
    }

    [Fact]
    public void UntilTheOverviewLoads_BothTablesStandWithSlots_NotNoTaskRunsYet()
    {
        SetUpServices();
        var pending = new TaskCompletionSource<ScheduledTaskOverview>();
        var overview = Substitute.For<IScheduledTaskOverviewService>();
        overview.GetOverviewAsync(Arg.Any<CancellationToken>()).Returns(pending.Task);
        Services.AddSingleton(overview);

        var cut = Render<SystemTasks>();

        Assert.Equal(2, cut.FindAll(".tasks-table[aria-busy] .tasks-header").Count);
        Assert.NotEmpty(cut.FindAll(".tasks-table[aria-busy] .skeleton"));
        Assert.DoesNotContain("No task runs yet.", cut.Markup);
        Assert.DoesNotContain("Loading…", cut.Markup);

        pending.SetResult(new ScheduledTaskOverview(
            [new ScheduledTaskRow("Image Cache", "Cache images", TimeSpan.FromHours(1), null, null, DateTime.UtcNow.AddHours(1))], []));

        cut.WaitForAssertion(() => Assert.Contains("No task runs yet.", cut.Markup));
        Assert.Contains("Image Cache", cut.Find(".tasks-row-scheduled:not(.tasks-header)").TextContent);
        Assert.Empty(cut.FindAll(".skeleton"));
    }

    [Fact]
    public async Task ThePrerender_HandsOverTheTables_WithoutTheRunsResultAndErrorText()
    {
        Interactive = false;
        var (factory, _) = SetUpServices();
        await using (var db = await factory.CreateDbContextAsync())
        {
            db.ScheduledTaskRuns.Add(new ScheduledTaskRun
            {
                TaskName = "Image Cache",
                QueuedAt = DateTime.UtcNow.AddMinutes(-5),
                StartedAt = DateTime.UtcNow.AddMinutes(-4),
                EndedAt = DateTime.UtcNow.AddMinutes(-3),
                Success = false,
                ResultSummary = "Did things",
                ErrorMessage = "boom",
                ProgressCurrent = 3,
                ProgressTotal = 9,
            });
            await db.SaveChangesAsync();
        }

        var cut = Render<SystemTasks>();

        var handedOver = cut.Instance.PrerenderedOverview;
        Assert.NotNull(handedOver);
        Assert.Equal("Image Cache", Assert.Single(handedOver.Rows).Name);
        var run = Assert.Single(handedOver.History);
        Assert.Equal((3, 9), (run.ProgressCurrent, run.ProgressTotal));
        Assert.Null(run.ResultSummary);
        Assert.Null(run.ErrorMessage);
    }

    [Fact]
    public async Task QueueTable_RunningTask_RendersDismissButton()
    {
        var (factory, _) = SetUpServices();
        await using (var db = await factory.CreateDbContextAsync())
        {
            db.ScheduledTaskRuns.Add(new ScheduledTaskRun
            {
                TaskName = "Image Cache",
                QueuedAt = DateTime.UtcNow.AddMinutes(-5),
                StartedAt = DateTime.UtcNow.AddMinutes(-4),
                EndedAt = null
            });
            await db.SaveChangesAsync();
        }

        var cut = Render<SystemTasks>();

        var dismissBtn = cut.Find(".tasks-dismiss-btn");
        Assert.NotNull(dismissBtn);
        Assert.Equal("Mark as Failed", dismissBtn.GetAttribute("title"));
        Assert.Contains("tasks-icon-running", cut.Find(".status-icon").ClassName);
    }

    [Fact]
    public async Task QueueTable_CompletedTask_DoesNotRenderDismissButton()
    {
        var (factory, _) = SetUpServices();
        await using (var db = await factory.CreateDbContextAsync())
        {
            db.ScheduledTaskRuns.Add(new ScheduledTaskRun
            {
                TaskName = "Image Cache",
                QueuedAt = DateTime.UtcNow.AddMinutes(-5),
                StartedAt = DateTime.UtcNow.AddMinutes(-4),
                EndedAt = DateTime.UtcNow.AddMinutes(-1),
                Success = true
            });
            await db.SaveChangesAsync();
        }

        var cut = Render<SystemTasks>();

        Assert.Empty(cut.FindAll(".tasks-dismiss-btn"));
        Assert.Contains("status-icon-ok", cut.Find(".status-icon").ClassName);
    }

    [Fact]
    public async Task QueueTable_ClickingDismiss_InvokesRunnerAndMarksRunFailed()
    {
        var (factory, _) = SetUpServices();
        int runId;
        await using (var db = await factory.CreateDbContextAsync())
        {
            var run = new ScheduledTaskRun
            {
                TaskName = "Image Cache",
                QueuedAt = DateTime.UtcNow.AddMinutes(-10),
                StartedAt = DateTime.UtcNow.AddMinutes(-9),
                EndedAt = null
            };
            db.ScheduledTaskRuns.Add(run);
            await db.SaveChangesAsync();
            runId = run.Id;
        }

        var cut = Render<SystemTasks>();

        var dismissBtn = cut.Find(".tasks-dismiss-btn");
        await cut.InvokeAsync(() => dismissBtn.Click());

        await using (var db = await factory.CreateDbContextAsync())
        {
            var run = await db.ScheduledTaskRuns.SingleAsync(r => r.Id == runId);
            Assert.False(run.Success);
            Assert.NotNull(run.EndedAt);
            Assert.Equal("Manually marked as failed", run.ErrorMessage);
        }

        cut.WaitForAssertion(() =>
        {
            Assert.Empty(cut.FindAll(".tasks-dismiss-btn"));
            Assert.Contains("status-icon-warning", cut.Find(".status-icon").ClassName);
        });
    }

    [Fact]
    public void QueuedBanner_GoesAwayAfterAFewSeconds()
    {
        SetUpServices();
        var cut = Render<SystemTasks>();

        cut.Find(".tasks-run-btn").Click();
        cut.WaitForAssertion(() => Assert.Contains("Image Cache queued.", cut.Markup), TimeSpan.FromSeconds(5));

        cut.WaitForAssertion(() => Assert.DoesNotContain("Image Cache queued.", cut.Markup), TimeSpan.FromSeconds(15));
    }

    [Fact]
    public void ARunThatFails_ShowsItsErrorWithoutTheQueuedBanner()
    {
        SetUpServices();
        var rows = new ScheduledTaskOverview([new ScheduledTaskRow("Image Cache", "Cache images", TimeSpan.FromHours(1), null, null, DateTime.UtcNow)], []);
        var overview = Substitute.For<IScheduledTaskOverviewService>();
        overview.GetOverviewAsync(Arg.Any<CancellationToken>()).Returns(_ => Task.FromResult(rows), _ => throw new InvalidOperationException("database is locked"));
        Services.AddSingleton(overview);
        var cut = Render<SystemTasks>();

        cut.Find(".tasks-run-btn").Click();

        cut.WaitForAssertion(() => Assert.Contains("Could not run Image Cache", cut.Markup), TimeSpan.FromSeconds(5));
        Assert.DoesNotContain("Image Cache queued.", cut.Markup);
    }

    [Fact]
    public async Task ScheduledTasksChangedElsewhere_RefreshesQueue()
    {
        var (factory, notifier) = SetUpServices();
        var cut = Render<SystemTasks>();

        Assert.Contains("No task runs yet.", cut.Markup);

        await using (var db = await factory.CreateDbContextAsync())
        {
            db.ScheduledTaskRuns.Add(new ScheduledTaskRun
            {
                TaskName = "Image Cache",
                QueuedAt = DateTime.UtcNow,
                StartedAt = DateTime.UtcNow,
                EndedAt = DateTime.UtcNow,
                Success = true
            });
            await db.SaveChangesAsync();
        }

        await cut.InvokeAsync(notifier.NotifyChanged);

        cut.WaitForAssertion(() =>
        {
            Assert.DoesNotContain("No task runs yet.", cut.Markup);
            Assert.Contains("status-icon-ok", cut.Find(".status-icon").ClassName);
        });
    }

    [Fact]
    public async Task AProgressUpdate_ChangesTheRunsRowInPlace_WithoutReReadingTheRuns()
    {
        var (factory, notifier) = SetUpServices();
        int runId;
        await using (var db = await factory.CreateDbContextAsync())
        {
            var run = new ScheduledTaskRun { TaskName = "Image Cache", QueuedAt = DateTime.UtcNow, StartedAt = DateTime.UtcNow, ProgressCurrent = 1, ProgressTotal = 10 };
            db.ScheduledTaskRuns.Add(run);
            await db.SaveChangesAsync();
            runId = run.Id;
        }
        var cut = Render<SystemTasks>();
        cut.WaitForAssertion(() => Assert.Contains("1 / 10", cut.Find(".tasks-progress-cell").TextContent));

        // The stored row now says something else: a reload would show it, the in-place update doesn't.
        await using (var db = await factory.CreateDbContextAsync())
        {
            var run = await db.ScheduledTaskRuns.SingleAsync();
            run.ProgressCurrent = 99;
            await db.SaveChangesAsync();
        }
        await cut.InvokeAsync(() => notifier.NotifyProgress(new ScheduledTaskProgressUpdate(runId, 5, 10, "Converting")));

        cut.WaitForAssertion(() =>
        {
            Assert.Contains("5 / 10", cut.Find(".tasks-progress-cell").TextContent);
            Assert.Contains("Converting", cut.Find(".tasks-progress-stage").TextContent);
        });
    }

    [Fact]
    public async Task QueueTable_ActiveRun_ClickingCancelSignalsTokenAndShowsCancelling()
    {
        var (factory, _) = SetUpServices();
        int runId;
        await using (var db = await factory.CreateDbContextAsync())
        {
            var run = new ScheduledTaskRun
            {
                TaskName = "Image Cache",
                QueuedAt = DateTime.UtcNow.AddMinutes(-2),
                StartedAt = DateTime.UtcNow.AddMinutes(-1),
                EndedAt = null
            };
            db.ScheduledTaskRuns.Add(run);
            await db.SaveChangesAsync();
            runId = run.Id;
        }
        using var runCts = new CancellationTokenSource();
        registry.Register(runId, runCts);

        var cut = Render<SystemTasks>();

        var cancelBtn = cut.Find(".tasks-dismiss-btn");
        Assert.Equal("Cancel task", cancelBtn.GetAttribute("title"));
        Assert.Empty(cut.FindAll(".tasks-cancelling"));

        await cut.InvokeAsync(() => cancelBtn.Click());

        Assert.True(runCts.IsCancellationRequested);
        cut.WaitForAssertion(() =>
        {
            Assert.Equal("Cancelling…", cut.Find(".tasks-cancelling").TextContent);
            Assert.True(cut.Find(".tasks-dismiss-btn").HasAttribute("disabled"));
        });

        // Cancelling only signals the token — the row is ended by the runner itself, not here.
        await using (var db = await factory.CreateDbContextAsync())
        {
            Assert.Null((await db.ScheduledTaskRuns.SingleAsync(r => r.Id == runId)).EndedAt);
        }
    }

    [Fact]
    public void TheHandedOverOverview_RoundTripsThroughJson()
    {
        var overview = new ScheduledTaskOverview(
            [new ScheduledTaskRow("Backup", "Backs up the database", TimeSpan.FromDays(1), new DateTime(2026, 12, 20, 3, 0, 0), TimeSpan.FromSeconds(42), new DateTime(2026, 12, 21, 3, 0, 0), ScheduledTaskOutcome.Interrupted)],
            [new ScheduledTaskRun { Id = 7, TaskName = "Backup", QueuedAt = new DateTime(2026, 12, 20, 3, 0, 0), Success = true, Outcome = ScheduledTaskOutcome.Succeeded, ResultSummary = "1 backup" }]);

        var back = HandoverJson.RoundTrip(overview);

        Assert.Equal(overview.Rows, back.Rows);
        Assert.Equal("1 backup", Assert.Single(back.History).ResultSummary);
        Assert.Equal(ScheduledTaskOutcome.Succeeded, back.History[0].Outcome);
    }

    [Fact]
    public async Task ALastRunCutOffByARestart_IsShownAsInterrupted_NotAsANormalCompletion()
    {
        var (factory, _) = SetUpServices();
        await using (var db = await factory.CreateDbContextAsync())
        {
            db.ScheduledTaskRuns.Add(new ScheduledTaskRun
            {
                TaskName = "Image Cache",
                QueuedAt = DateTime.UtcNow.AddMinutes(-5),
                StartedAt = DateTime.UtcNow.AddMinutes(-5),
                EndedAt = DateTime.UtcNow.AddMinutes(-2),
                Outcome = ScheduledTaskOutcome.Interrupted,
                ErrorMessage = ScheduledTaskOutcomes.InterruptedMessage,
            });
            await db.SaveChangesAsync();
        }

        var cut = Render<SystemTasks>();

        cut.WaitForAssertion(() =>
        {
            var lastExecution = cut.Find(".tasks-row-scheduled:not(.tasks-header) [data-label='Last Execution']");
            Assert.Contains("2 minutes ago", lastExecution.TextContent);
            Assert.Equal("Interrupted", lastExecution.QuerySelector(".tasks-outcome")?.TextContent);
            Assert.Equal("Interrupted", cut.Find(".tasks-queue-name .status-icon-warning").GetAttribute("title"));
        });
    }

    [Fact]
    public async Task ASucceededLastRun_ShowsNoOutcomeLabel()
    {
        var (factory, _) = SetUpServices();
        await using (var db = await factory.CreateDbContextAsync())
        {
            db.ScheduledTaskRuns.Add(new ScheduledTaskRun
            {
                TaskName = "Image Cache",
                QueuedAt = DateTime.UtcNow.AddMinutes(-5),
                StartedAt = DateTime.UtcNow.AddMinutes(-5),
                EndedAt = DateTime.UtcNow.AddMinutes(-2),
                Success = true,
                Outcome = ScheduledTaskOutcome.Succeeded,
            });
            await db.SaveChangesAsync();
        }

        var cut = Render<SystemTasks>();

        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll(".tasks-queue-name .status-icon-ok")));
        Assert.Empty(cut.FindAll(".tasks-outcome"));
    }

    private IRenderedComponent<SystemTasks> RenderWithMaintenance(Func<string?> run)
    {
        SetUpServices(new FakeMaintenance(run));
        JSInterop.AllowModalShell();
        return Render<SystemTasks>();
    }

    private sealed class FakeMaintenance(Func<string?> run) : IScheduledTask
    {
        public string Name => DatabaseMaintenanceTask.TaskName;
        public string Slug => Name.ToLowerInvariant().Replace(' ', '-');
        public string Description => "";
        public TimeSpan GetInterval() => TimeSpan.FromDays(7);
        public Task<string?> RunAsync(CancellationToken ct, IProgress<TaskProgress> progress) => Task.FromResult(run());
    }

    [Fact]
    public void CompactDatabase_AsksFirst_ThenShowsHowTheRunEnded()
    {
        var runs = 0;
        var cut = RenderWithMaintenance(() =>
        {
            runs++;
            return "optimized statistics, vacuumed 2 MB → 1 MB";
        });

        cut.Find(".tasks-compact-btn").Click();
        cut.WaitForAssertion(() => Assert.Contains("changes can't be saved", cut.Find(".delete-confirm-backdrop").TextContent));
        Assert.Equal(0, runs);
        cut.Find(".delete-confirm-confirm-btn").Click();

        cut.WaitForAssertion(() => Assert.Equal(
            "Compacting the database: optimized statistics, vacuumed 2 MB → 1 MB.", cut.Find(".alert-success").TextContent), TimeSpan.FromSeconds(10));
        Assert.Equal(1, runs);
        Assert.Empty(cut.FindAll(".delete-confirm-backdrop"));
    }

    [Fact]
    public void CompactDatabase_ThatHasNoDiskSpace_SaysWhy()
    {
        var cut = RenderWithMaintenance(() => throw new InvalidOperationException("The database was not compacted: it needs 2 GB free on /data, which has 1 GB."));

        cut.Find(".tasks-compact-btn").Click();
        cut.WaitForElement(".delete-confirm-confirm-btn").Click();

        cut.WaitForAssertion(() => Assert.Contains("it needs 2 GB free on /data", cut.Find(".alert-danger").TextContent), TimeSpan.FromSeconds(10));
    }

    [Fact]
    public void CompactDatabase_IsOnlyOfferedWhereTheFileCanBeRebuilt()
    {
        SetUpServices();
        var overview = Substitute.For<IScheduledTaskOverviewService>();
        overview.GetOverviewAsync(Arg.Any<CancellationToken>()).Returns(new ScheduledTaskOverview(
            [new ScheduledTaskRow(DatabaseMaintenanceTask.TaskName, "", TimeSpan.FromDays(7), null, null, DateTime.UtcNow)], [], CanCompactDatabase: false));
        Services.AddSingleton(overview);

        var cut = Render<SystemTasks>();

        Assert.Single(cut.FindAll(".tasks-run-btn"));
        Assert.Empty(cut.FindAll(".tasks-compact-btn"));
    }
}
