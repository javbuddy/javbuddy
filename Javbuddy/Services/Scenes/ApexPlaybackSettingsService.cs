using Javbuddy.Data;
using Javbuddy.Models;
using Javbuddy.Services.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace Javbuddy.Services.Scenes;

/// <summary>Reads the apex playback environment overrides: <c>ApexPlayback__LeadInSeconds</c>
/// and <c>ApexPlayback__TailSeconds</c> (seconds, each overriding just its own Settings field). A value
/// that isn't a number or fails ApexRanges.ValidateWindow is ignored.</summary>
public static class ApexPlaybackEnvConfig
{
    public static double? GetSeconds(IConfiguration configuration, string field)
    {
        if (EnvConfig.GetDouble(configuration, $"ApexPlayback:{field}") is not { } value)
            return null;
        var error = field == nameof(ApexPlaybackSettings.TailSeconds)
            ? ApexRanges.ValidateWindow(null, value)
            : ApexRanges.ValidateWindow(value, null);
        return error is null ? value : null;
    }
}

public interface IApexPlaybackSettingsService
{
    /// <summary>The default apex window in effect: each side from its environment variable when set, else
    /// the saved row, else <see cref="ApexWindow.Default"/>.</summary>
    Task<ApexWindow> GetEffectiveAsync(CancellationToken ct = default);

    /// <summary>The saved row (or the defaults), for the Settings form.</summary>
    Task<ApexPlaybackSettings> GetStoredAsync(CancellationToken ct = default);

    /// <summary>Saves the sides given, leaving a null one as stored, and regroups overlapping apexes by the new
    /// window; returns an error message when the resulting window is invalid, else null.</summary>
    Task<string?> SaveAsync(double? leadInSeconds = null, double? tailSeconds = null, CancellationToken ct = default);

    /// <summary>Brings every movie's apex overlap groups in step with the default window in effect. Run on save
    /// and at startup, since an environment override can change the window between runs.</summary>
    Task RecomputeApexGroupsAsync(CancellationToken ct = default);

    /// <summary>Whether a field (by its property name) is set by its environment variable, so the
    /// Settings form shows it read-only.</summary>
    bool IsSetByEnvironment(string field);
}

public sealed class ApexPlaybackSettingsService(IDbContextFactory<AppDbContext> dbFactory, IConfiguration configuration) : IApexPlaybackSettingsService
{
    // So that two saves can't both find the table empty and each insert a row.
    private static readonly SemaphoreSlim SaveLock = new(1, 1);

    private readonly SingleRowSettingsRepository<ApexPlaybackSettings> repository = new(dbFactory, db => db.ApexPlaybackSettings, x => x.Id,
        (existing, form) =>
        {
            existing.LeadInSeconds = form.LeadInSeconds;
            existing.TailSeconds = form.TailSeconds;
        });

    public async Task<ApexWindow> GetEffectiveAsync(CancellationToken ct = default)
    {
        var stored = await GetStoredAsync(ct);
        return new ApexWindow(
            ApexPlaybackEnvConfig.GetSeconds(configuration, nameof(ApexPlaybackSettings.LeadInSeconds)) ?? stored.LeadInSeconds,
            ApexPlaybackEnvConfig.GetSeconds(configuration, nameof(ApexPlaybackSettings.TailSeconds)) ?? stored.TailSeconds);
    }

    public Task<ApexPlaybackSettings> GetStoredAsync(CancellationToken ct = default) =>
        repository.GetAsync(() => new ApexPlaybackSettings(), ct);

    public async Task<string?> SaveAsync(double? leadInSeconds = null, double? tailSeconds = null, CancellationToken ct = default)
    {
        await SaveLock.WaitAsync(ct);
        try
        {
            var stored = await GetStoredAsync(ct);
            if (ApexRanges.ValidateWindow(leadInSeconds ?? stored.LeadInSeconds, tailSeconds ?? stored.TailSeconds) is { } error) return error;
            await repository.UpdateAsync(() => new ApexPlaybackSettings(), row =>
            {
                row.LeadInSeconds = leadInSeconds ?? row.LeadInSeconds;
                row.TailSeconds = tailSeconds ?? row.TailSeconds;
            }, ct);
        }
        finally
        {
            SaveLock.Release();
        }
        await RecomputeApexGroupsAsync(ct);
        return null;
    }

    public async Task RecomputeApexGroupsAsync(CancellationToken ct = default)
    {
        using var edits = await ApexGroupMaintenance.LockAsync(ct);
        var window = await GetEffectiveAsync(ct);
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        await ApexGroupMaintenance.RecomputeAllGroupedMoviesAsync(db, window, ct);
    }

    public bool IsSetByEnvironment(string field) => ApexPlaybackEnvConfig.GetSeconds(configuration, field) is not null;
}
