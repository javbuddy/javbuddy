using Javbuddy.Models;

namespace Javbuddy.Services.R18Dev;

public interface IR18DevDumpService
{
    /// <summary>Whether an imported dump is on disk.</summary>
    bool IsDumpAvailable();

    /// <summary>Saves the r18.dev tile's form. Switching the source from enabled to disabled then also deletes the
    /// imported dump and clears the import bookkeeping, which would otherwise describe a dump that is gone. Returns
    /// null, or why the dump is still there although the settings are saved.</summary>
    Task<string?> SaveAsync(R18DevSettings settings, bool wasEnabled, CancellationToken ct = default);

    /// <summary>Deletes the imported dump and clears the saved import bookkeeping; every other setting stays as saved.</summary>
    Task DeleteDumpAsync(CancellationToken ct = default);
}

/// <summary>What Settings &gt; Metadata's r18.dev tile does with the imported dump: the file deletion
/// (<see cref="IR18DevDumpStore"/>) together with the settings bookkeeping that records the import.</summary>
public sealed class R18DevDumpService(IR18DevDumpStore dumpStore, IR18DevSettingsService settingsService, ILogger<R18DevDumpService> logger) : IR18DevDumpService
{
    public bool IsDumpAvailable() => dumpStore.IsAvailable();

    public async Task<string?> SaveAsync(R18DevSettings settings, bool wasEnabled, CancellationToken ct = default)
    {
        // First, so a failed save can't lose the dump of a source that is still on.
        await settingsService.SaveAsync(settings, ct);
        if (!wasEnabled || settings.Enabled) return null;

        try
        {
            dumpStore.DeleteDump();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The bookkeeping stays: it still describes the dump on disk.
            logger.LogError(ex, "r18.dev was switched off, but its dump could not be deleted");
            return $"r18.dev is switched off, but its dump could not be deleted: {ex.Message} Use Delete dump to try again.";
        }
        await settingsService.ClearImportBookkeepingAsync(ct);
        // The form shows it too.
        settings.ClearImportBookkeeping();
        return null;
    }

    public async Task DeleteDumpAsync(CancellationToken ct = default)
    {
        dumpStore.DeleteDump();
        await settingsService.ClearImportBookkeepingAsync(ct);
    }
}
