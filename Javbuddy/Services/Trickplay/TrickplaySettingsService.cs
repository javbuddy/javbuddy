using Javbuddy.Data;
using Javbuddy.Models;
using Javbuddy.Services.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace Javbuddy.Services.Trickplay;

/// <summary>Reads the trickplay environment overrides: <c>Trickplay__GenerateForNewFiles</c>
/// and <c>Trickplay__KeyframeOnly</c> (true/false, each overriding just its own Settings field).</summary>
public static class TrickplayEnvConfig
{
    public static bool? GetBool(IConfiguration configuration, string field) =>
        EnvConfig.GetBool(configuration, $"Trickplay:{field}");
}

public interface ITrickplaySettingsService : IEnvOverridableSettingsService<TrickplaySettings>;

public sealed class TrickplaySettingsService(IDbContextFactory<AppDbContext> dbFactory, IConfiguration configuration) : ITrickplaySettingsService
{
    private readonly SingleRowSettingsRepository<TrickplaySettings> repository = new(dbFactory,
        (existing, form) =>
        {
            existing.GenerateForNewFiles = form.GenerateForNewFiles;
            existing.KeyframeOnly = form.KeyframeOnly;
        });

    public async Task<TrickplaySettings> GetEffectiveAsync(CancellationToken ct = default)
    {
        var stored = await GetStoredAsync(ct);
        return new TrickplaySettings
        {
            Id = stored.Id,
            GenerateForNewFiles = TrickplayEnvConfig.GetBool(configuration, nameof(TrickplaySettings.GenerateForNewFiles)) ?? stored.GenerateForNewFiles,
            KeyframeOnly = TrickplayEnvConfig.GetBool(configuration, nameof(TrickplaySettings.KeyframeOnly)) ?? stored.KeyframeOnly,
        };
    }

    public Task<TrickplaySettings> GetStoredAsync(CancellationToken ct = default) =>
        repository.GetAsync(() => new TrickplaySettings(), ct);

    public Task SaveAsync(TrickplaySettings settings, CancellationToken ct = default) => repository.SaveAsync(settings, ct);

    public bool IsSetByEnvironment(string field) => TrickplayEnvConfig.GetBool(configuration, field) is not null;
}
