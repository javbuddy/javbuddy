using Javbuddy.Data;
using Javbuddy.Models;
using Javbuddy.Services.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace Javbuddy.Services.Playback;

/// <summary>Whether the watch history is on (<see cref="IWatchHistorySettingsService.IsEnabledAsync"/>), which every filter
/// menu and every report of a player asks.</summary>
public sealed class WatchHistoryEnabledCache : EnabledFlagCache;

public interface IWatchHistorySettingsService
{
    /// <summary>Whether what is played is recorded and shown: <c>WatchHistory__Enabled</c> when set, else what was saved,
    /// else on.</summary>
    Task<bool> IsEnabledAsync(CancellationToken ct = default);

    Task SaveAsync(bool enabled, CancellationToken ct = default);

    /// <summary>Whether <c>WatchHistory__Enabled</c> is set, so the Settings form shows the switch read-only.</summary>
    bool IsSetByEnvironment { get; }
}

public sealed class WatchHistorySettingsService(
    IDbContextFactory<AppDbContext> dbFactory,
    IConfiguration configuration,
    WatchHistoryEnabledCache enabledCache) : IWatchHistorySettingsService
{
    private readonly SingleRowSettingsRepository<WatchHistorySettings> repository = new(dbFactory,
        (existing, form) => existing.Enabled = form.Enabled);

    private bool? FromEnvironment => EnvConfig.GetBool(configuration, "WatchHistory:Enabled");

    public bool IsSetByEnvironment => FromEnvironment is not null;

    public async Task<bool> IsEnabledAsync(CancellationToken ct = default) =>
        FromEnvironment ?? await enabledCache.GetOrLoadAsync(
            async token => (await repository.GetAsync(() => new WatchHistorySettings(), token)).Enabled, ct);

    public async Task SaveAsync(bool enabled, CancellationToken ct = default)
    {
        await repository.SaveAsync(new WatchHistorySettings { Enabled = enabled }, ct);
        enabledCache.Invalidate();
    }
}
