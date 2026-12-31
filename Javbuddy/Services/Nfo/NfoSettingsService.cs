using Javbuddy.Data;
using Javbuddy.Models;
using Javbuddy.Services.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace Javbuddy.Services.Nfo;

/// <summary>Reads the .nfo environment override: <c>Nfo__AutoResolveDrift</c> (Never, OnImport or Always).</summary>
public static class NfoEnvConfig
{
    public const string AutoResolveDriftKey = $"Nfo:{nameof(NfoSettings.AutoResolveDrift)}";

    public static NfoAutoResolveMode? GetAutoResolveDrift(IConfiguration configuration) =>
        EnvConfig.GetEnum<NfoAutoResolveMode>(configuration, AutoResolveDriftKey);
}

public interface INfoSettingsService : IEnvOverridableSettingsService<NfoSettings>;

public sealed class NfoSettingsService(IDbContextFactory<AppDbContext> dbFactory, IConfiguration configuration) : INfoSettingsService
{
    private readonly SingleRowSettingsRepository<NfoSettings> repository = new(dbFactory,
        (existing, form) => existing.AutoResolveDrift = form.AutoResolveDrift);

    public async Task<NfoSettings> GetEffectiveAsync(CancellationToken ct = default)
    {
        var stored = await GetStoredAsync(ct);
        return new NfoSettings
        {
            Id = stored.Id,
            AutoResolveDrift = NfoEnvConfig.GetAutoResolveDrift(configuration) ?? stored.AutoResolveDrift,
        };
    }

    public Task<NfoSettings> GetStoredAsync(CancellationToken ct = default) =>
        repository.GetAsync(() => new NfoSettings(), ct);

    public Task SaveAsync(NfoSettings settings, CancellationToken ct = default) => repository.SaveAsync(settings, ct);

    public bool IsSetByEnvironment(string field) =>
        field == nameof(NfoSettings.AutoResolveDrift) && NfoEnvConfig.GetAutoResolveDrift(configuration) is not null;
}
