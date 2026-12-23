using Javbuddy.Data;
using Javbuddy.Models;
using Javbuddy.Services.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace Javbuddy.Services.R18Dev;

/// <summary>Reads the r18.dev environment override <c>R18Dev__Enabled</c> (true/false), which
/// overrides just its own Settings field.</summary>
public static class R18DevEnvConfig
{
    public static bool? GetEnabled(IConfiguration configuration) =>
        EnvConfig.GetBool(configuration, $"R18Dev:{nameof(R18DevSettings.Enabled)}");
}

public interface IR18DevSettingsService
{
    /// <summary>The settings in effect: <c>Enabled</c> from its environment variable when set, else the
    /// saved row, else the defaults.</summary>
    Task<R18DevSettings> GetEffectiveAsync(CancellationToken ct = default);

    /// <summary>The saved row (or the defaults), for the Settings form.</summary>
    Task<R18DevSettings> GetStoredAsync(CancellationToken ct = default);

    /// <summary>Saves the form's settings (<c>Enabled</c>, <c>DumpSourceOverride</c>), leaving what the saved row
    /// records about the last import as it is: the form may be older than the last import.</summary>
    Task SaveAsync(R18DevSettings settings, CancellationToken ct = default);

    /// <summary>Records an import's outcome, leaving the settings as they are. A failed one records only its
    /// error, so the other fields keep describing the dump that is still in place.</summary>
    Task RecordImportAsync(R18DevImportResult result, CancellationToken ct = default);

    /// <summary>Clears only what the saved row records about the last import, for a dump that was deleted.</summary>
    Task ClearImportBookkeepingAsync(CancellationToken ct = default);

    /// <summary>Whether <c>Enabled</c> is set by its environment variable, so the Settings form
    /// shows it read-only.</summary>
    bool IsEnabledSetByEnvironment { get; }
}

/// <summary>Settings &gt; Metadata's r18.dev tile: a single-row upsert onto <see cref="R18DevSettings"/>.
/// The form and the import each write only their own fields.</summary>
public class R18DevSettingsService(IDbContextFactory<AppDbContext> dbFactory, IConfiguration configuration) : IR18DevSettingsService
{
    // So that two saves can't both find the table empty and each insert a row.
    private static readonly SemaphoreSlim SaveLock = new(1, 1);

    private readonly SingleRowSettingsRepository<R18DevSettings> repository = new(dbFactory, db => db.R18DevSettings, x => x.Id,
        (existing, form) =>
        {
            existing.Enabled = form.Enabled;
            existing.DumpSourceOverride = form.DumpSourceOverride;
        });

    public async Task<R18DevSettings> GetEffectiveAsync(CancellationToken ct = default)
    {
        var settings = await GetStoredAsync(ct);
        if (R18DevEnvConfig.GetEnabled(configuration) is { } enabled) settings.Enabled = enabled;
        return settings;
    }

    public Task<R18DevSettings> GetStoredAsync(CancellationToken ct = default) => repository.GetAsync(() => new R18DevSettings(), ct);

    public Task SaveAsync(R18DevSettings settings, CancellationToken ct = default) =>
        LockedAsync(() => repository.SaveAsync(settings, ct), ct);

    public Task RecordImportAsync(R18DevImportResult result, CancellationToken ct = default) =>
        UpdateAsync(s =>
        {
            if (result.Success)
            {
                s.LastImportedAt = DateTime.UtcNow;
                s.LastImportSourceDate = result.SourceDate;
                s.LastImportSummary = result.Summary;
                s.LastImportError = null;
            }
            else
            {
                s.LastImportError = result.Summary;
            }
        }, ct);

    public Task ClearImportBookkeepingAsync(CancellationToken ct = default) =>
        UpdateAsync(s => s.ClearImportBookkeeping(), ct);

    private Task UpdateAsync(Action<R18DevSettings> apply, CancellationToken ct) =>
        LockedAsync(() => repository.UpdateAsync(() => new R18DevSettings(), apply, ct), ct);

    private static async Task LockedAsync(Func<Task> write, CancellationToken ct)
    {
        await SaveLock.WaitAsync(ct);
        try
        {
            await write();
        }
        finally
        {
            SaveLock.Release();
        }
    }

    public bool IsEnabledSetByEnvironment => R18DevEnvConfig.GetEnabled(configuration) is not null;
}
