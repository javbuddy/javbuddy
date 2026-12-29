using Javbuddy.Data;
using Javbuddy.Models;
using Javbuddy.Services.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace Javbuddy.Services.DeoVr;

/// <summary>Reads the DeoVR environment override <c>DeoVr__Enabled</c> (true/false), which
/// overrides just its own Settings field.</summary>
public static class DeoVrEnvConfig
{
    public static string? Get(IConfiguration configuration, string field) =>
        configuration[$"DeoVr:{field}"] is { Length: > 0 } value ? value : null;

    public static bool? GetBool(IConfiguration configuration, string field) =>
        EnvConfig.GetBool(configuration, $"DeoVr:{field}");
}

/// <summary>Whether DeoVR is on (<see cref="IDeoVrSettingsService.IsEnabledAsync"/>), which every request to its routes
/// asks: a playing video sends many.</summary>
public sealed class DeoVrEnabledCache : EnabledFlagCache;

public interface IDeoVrSettingsService
{
    /// <summary>Whether the integration is on, as <see cref="GetEffectiveAsync"/> has it, without reading the database each time.</summary>
    Task<bool> IsEnabledAsync(CancellationToken ct = default);

    /// <summary>The settings in effect: each field from its environment variable when set, else the
    /// saved row, else the defaults.</summary>
    Task<DeoVrSettings> GetEffectiveAsync(CancellationToken ct = default);

    /// <summary>The saved row (or the defaults), for the Settings form.</summary>
    Task<DeoVrSettings> GetStoredAsync(CancellationToken ct = default);

    Task SaveAsync(DeoVrSettings settings, CancellationToken ct = default);

    /// <summary>Whether a field (by its property name) is set by its environment variable, so
    /// the Settings form shows it read-only.</summary>
    bool IsSetByEnvironment(string field);
}

public sealed class DeoVrSettingsService(
    IDbContextFactory<AppDbContext> dbFactory,
    IConfiguration configuration,
    DeoVrEnabledCache enabledCache) : IDeoVrSettingsService
{
    private readonly SingleRowSettingsRepository<DeoVrSettings> repository = new(dbFactory,
        (existing, form) => existing.Enabled = form.Enabled);

    private bool? EnabledFromEnvironment => DeoVrEnvConfig.GetBool(configuration, nameof(DeoVrSettings.Enabled));

    public async Task<bool> IsEnabledAsync(CancellationToken ct = default) =>
        EnabledFromEnvironment ?? await enabledCache.GetOrLoadAsync(async token => (await GetStoredAsync(token)).Enabled, ct);

    public async Task<DeoVrSettings> GetEffectiveAsync(CancellationToken ct = default)
    {
        var stored = await GetStoredAsync(ct);
        return new DeoVrSettings
        {
            Id = stored.Id,
            Enabled = EnabledFromEnvironment ?? stored.Enabled,
        };
    }

    public Task<DeoVrSettings> GetStoredAsync(CancellationToken ct = default) =>
        repository.GetAsync(() => new DeoVrSettings(), ct);

    public async Task SaveAsync(DeoVrSettings settings, CancellationToken ct = default)
    {
        await repository.SaveAsync(settings, ct);
        enabledCache.Invalidate();
    }

    public bool IsSetByEnvironment(string field) => field == nameof(DeoVrSettings.Enabled)
        ? EnabledFromEnvironment is not null
        : DeoVrEnvConfig.Get(configuration, field) is not null;
}
