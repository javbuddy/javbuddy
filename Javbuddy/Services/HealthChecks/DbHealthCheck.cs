using Javbuddy.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace Javbuddy.Services.HealthChecks;

/// <summary>Backs the k8s readiness probe (/healthz/ready) — reports unhealthy if
/// the database (SQLite or PostgreSQL) can't be connected to within <see cref="Timeout"/>. On SQLite that only means the
/// file can be opened; it says nothing about a lock or a full disk. Deliberately not wired into the liveness probe: a
/// briefly slow/locked DB should take the pod out of load-balancer rotation, not restart it.</summary>
public sealed class DbHealthCheck(IDbContextFactory<AppDbContext> dbFactory) : IHealthCheck
{
    /// <summary>Well under the 15 s Npgsql waits for an unreachable server, longer than a probe does.</summary>
    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(3);

    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        return await db.Database.CanConnectAsync(cancellationToken)
            ? HealthCheckResult.Healthy()
            : HealthCheckResult.Unhealthy("Cannot connect to the database.");
    }
}
