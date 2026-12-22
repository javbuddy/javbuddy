using Javbuddy.Data;
using Javbuddy.Services.HealthChecks;
using Javbuddy.Startup;
using Javbuddy.Tests.TestSupport;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace Javbuddy.Tests.Services.HealthChecks;

public class DbHealthCheckTests
{
    private sealed class BrokenDbContextFactory : IDbContextFactory<AppDbContext>
    {
        private readonly DbContextOptions<AppDbContext> options = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite("Data Source=" + Path.Combine(Path.GetTempPath(), "javbuddy-tests-" + Guid.NewGuid().ToString("N"), "missing-dir", "db.sqlite"))
            .Options;

        public AppDbContext CreateDbContext() => new(options);

        public Task<AppDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(CreateDbContext());
    }

    /// <summary>Connects only when cancelled, like an unreachable Postgres server before Npgsql's own timeout.</summary>
    private sealed class HangingDbContextFactory : IDbContextFactory<AppDbContext>
    {
        public AppDbContext CreateDbContext() => throw new NotSupportedException();

        public async Task<AppDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default)
        {
            await Task.Delay(Timeout.Infinite, cancellationToken);
            throw new NotSupportedException();
        }
    }

    [Fact]
    public async Task ReadyCheck_ReportsUnhealthy_WhenTheDatabaseDoesNotAnswerInTime()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddJavbuddyObservability(new ConfigurationBuilder().Build());
        services.AddSingleton<IDbContextFactory<AppDbContext>>(new HangingDbContextFactory());
        await using var provider = services.BuildServiceProvider();

        var report = await provider.GetRequiredService<HealthCheckService>()
            .CheckHealthAsync(c => c.Tags.Contains("ready")).WaitAsync(TimeSpan.FromSeconds(30));

        Assert.Equal(HealthStatus.Unhealthy, report.Status);
        Assert.InRange(report.TotalDuration, TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(12));
    }

    [Fact]
    public async Task CheckHealthAsync_ReturnsHealthy_WhenDatabaseReachable()
    {
        using var factory = new TestDbContextFactory();
        var check = new DbHealthCheck(factory);

        var result = await check.CheckHealthAsync(new HealthCheckContext());

        Assert.Equal(HealthStatus.Healthy, result.Status);
    }

    [Fact]
    public async Task CheckHealthAsync_ReturnsUnhealthy_WhenDatabaseUnreachable()
    {
        var check = new DbHealthCheck(new BrokenDbContextFactory());

        var result = await check.CheckHealthAsync(new HealthCheckContext());

        Assert.Equal(HealthStatus.Unhealthy, result.Status);
    }
}
