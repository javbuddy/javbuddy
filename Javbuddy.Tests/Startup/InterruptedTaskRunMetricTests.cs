using Javbuddy.Data;
using Javbuddy.Models;
using Javbuddy.Tests.TestSupport;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Javbuddy.Tests.Startup;

/// <summary>A run left unfinished by a crash is counted while the app starts, which is only exposed if the metrics
/// pipeline is already listening by then.</summary>
public sealed class InterruptedTaskRunMetricTests
{
    [Fact]
    public async Task Metrics_AfterAStartWithAnUnfinishedRun_CountsItAsInterrupted()
    {
        var taskName = $"orphan-{Guid.NewGuid():N}";
        using var first = new ApiAppFactory();
        await using (var db = await first.Services.GetRequiredService<IDbContextFactory<AppDbContext>>().CreateDbContextAsync())
        {
            db.ScheduledTaskRuns.Add(new ScheduledTaskRun { TaskName = taskName, QueuedAt = DateTime.UtcNow, StartedAt = DateTime.UtcNow });
            await db.SaveChangesAsync();
        }

        // A second start of the app on the same database, as after a crash.
        using var restarted = first.WithWebHostBuilder(_ => { });
        using var client = restarted.CreateClient();
        var body = await client.GetStringAsync("/metrics");

        var sample = Assert.Single(body.Split('\n'), line => line.Contains(taskName, StringComparison.Ordinal));
        Assert.StartsWith("javbuddy_scheduled_task_runs_total{", sample);
        Assert.Contains("outcome=\"interrupted\"", sample);
        Assert.Equal("1", sample[(sample.IndexOf('}') + 1)..].Split(' ', StringSplitOptions.RemoveEmptyEntries)[0]);
    }
}
