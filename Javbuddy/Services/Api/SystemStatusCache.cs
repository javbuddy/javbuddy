using Javbuddy.Services.Monitoring;

namespace Javbuddy.Services.Api;

/// <summary>The REST <c>/system/status</c> and MCP <c>get_system_status</c> answer, kept for <see cref="Lifetime"/> after
/// it was worked out (counted from when it finished, so a slow integration timing out doesn't use the window up):
/// working it out tests every configured integration live (and asks Prowlarr for its disabled indexers), so a
/// monitoring script polling the route would otherwise hit each of them on every call. Callers in the same window,
/// including ones that arrive while it's being worked out, share one result. A failed one isn't kept. System &gt; Status
/// in the UI doesn't go through this: its checks stay live. Singleton.</summary>
public sealed class SystemStatusCache(IServiceScopeFactory scopeFactory, TimeProvider timeProvider)
{
    public static readonly TimeSpan Lifetime = TimeSpan.FromSeconds(30);

    private readonly Lock gate = new();
    private Task<SystemStatus>? current;
    private long completedAt;

    /// <summary>The status finished at most <see cref="Lifetime"/> ago, or a fresh one. <paramref name="ct"/> only stops
    /// this caller's wait: the work itself carries on for the others sharing it.</summary>
    public Task<SystemStatus> GetAsync(CancellationToken ct)
    {
        Task<SystemStatus> status;
        lock (gate)
        {
            if (current is null
                || current.IsFaulted
                || current.IsCanceled
                || (current.IsCompletedSuccessfully && timeProvider.GetElapsedTime(completedAt) >= Lifetime))
            {
                current = ComputeAsync();
            }
            status = current;
        }
        return status.WaitAsync(ct);
    }

    // In a scope of its own, not the first caller's request scope, which may end (a client disconnecting) while the
    // others still wait on it.
    private async Task<SystemStatus> ComputeAsync()
    {
        await Task.Yield();
        using var scope = scopeFactory.CreateScope();
        var status = await ApiSystemOperations.ComputeStatusAsync(scope.ServiceProvider.GetRequiredService<ISystemStatusService>(), CancellationToken.None);
        // Stamped before the task completes, so whoever sees it completed reads this time, not an older one.
        lock (gate)
        {
            completedAt = timeProvider.GetTimestamp();
        }
        return status;
    }
}
