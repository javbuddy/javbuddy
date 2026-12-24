using Javbuddy.Data;
using Javbuddy.Models;
using Javbuddy.Services.Tasks;
using Javbuddy.Tests.TestSupport;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Javbuddy.Tests.Startup;

/// <summary>What the app records about task runs while it starts, which is only exposed if the metrics pipeline is
/// already listening by then. Isolated because another test's JavbuddyMetrics, disposed mid-test, would deactivate this
/// app's metric streams (see <see cref="JavbuddyMeterIsolatedCollection"/>).</summary>
[Collection(JavbuddyMeterIsolatedCollection.Name)]
public sealed class TaskRunStartupMetricTests
{
    [Fact]
    public async Task Metrics_AfterAStart_ExposeEveryOutcomeOfEveryTask()
    {
        using var factory = new ApiAppFactory();
        using var client = factory.CreateClient();
        List<string> slugs;
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            slugs = [.. scope.ServiceProvider.GetServices<IScheduledTask>().Select(t => t.Slug)];
        }

        var body = await client.GetStringAsync("/metrics");

        Assert.NotEmpty(slugs);
        var samples = body.Split('\n').Where(l => l.StartsWith("javbuddy_scheduled_task_runs_total{", StringComparison.Ordinal)).ToList();
        foreach (var slug in slugs)
        {
            foreach (var outcome in new[] { "succeeded", "failed", "cancelled", "interrupted" })
            {
                Assert.Single(samples, l => l.Contains($"task=\"{slug}\"", StringComparison.Ordinal)
                    && l.Contains($"outcome=\"{outcome}\"", StringComparison.Ordinal));
            }
        }
    }

    [Fact]
    public async Task Metrics_AfterAStartWithAnUnfinishedRun_CountsItAsInterrupted()
    {
        using var first = new ApiAppFactory();
        await using (var db = await first.Services.GetRequiredService<IDbContextFactory<AppDbContext>>().CreateDbContextAsync())
        {
            db.ScheduledTaskRuns.Add(new ScheduledTaskRun { TaskName = "Library Rescan", QueuedAt = DateTime.UtcNow, StartedAt = DateTime.UtcNow });
            await db.SaveChangesAsync();
        }

        // A second start of the app on the same database, as after a crash.
        using var restarted = first.WithWebHostBuilder(_ => { });
        using var client = restarted.CreateClient();
        var body = await client.GetStringAsync("/metrics");

        var sample = Assert.Single(body.Split('\n'), line => line.StartsWith("javbuddy_scheduled_task_runs_total{", StringComparison.Ordinal)
            && line.Contains("task=\"library-rescan\"", StringComparison.Ordinal)
            && line.Contains("outcome=\"interrupted\"", StringComparison.Ordinal));
        Assert.Equal("1", sample[(sample.IndexOf('}') + 1)..].Split(' ', StringSplitOptions.RemoveEmptyEntries)[0]);
    }
}
