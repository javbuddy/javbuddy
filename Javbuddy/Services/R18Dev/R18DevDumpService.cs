using Javbuddy.Models;

namespace Javbuddy.Services.R18Dev;

public interface IR18DevDumpService
{
    /// <summary>Whether an imported dump is on disk.</summary>
    bool IsDumpAvailable();

    /// <summary>Saves the r18.dev tile's form. Switching the source from enabled to disabled also deletes the
    /// imported dump and clears the import bookkeeping, which would otherwise describe a dump that is gone.</summary>
    Task SaveAsync(R18DevSettings settings, bool wasEnabled, CancellationToken ct = default);

    /// <summary>Deletes the imported dump and clears the saved import bookkeeping; every other setting stays as saved.</summary>
    Task DeleteDumpAsync(CancellationToken ct = default);
}

/// <summary>What Settings &gt; Metadata's r18.dev tile does with the imported dump: the file deletion
/// (<see cref="IR18DevDumpStore"/>) together with the settings bookkeeping that records the import.</summary>
public class R18DevDumpService(IR18DevDumpStore dumpStore, IR18DevSettingsService settingsService) : IR18DevDumpService
{
    public bool IsDumpAvailable() => dumpStore.IsAvailable();

    public async Task SaveAsync(R18DevSettings settings, bool wasEnabled, CancellationToken ct = default)
    {
        var disabling = wasEnabled && !settings.Enabled;
        if (disabling)
        {
            dumpStore.DeleteDump();
            settings.ClearImportBookkeeping();
        }

        await settingsService.SaveAsync(settings, ct);
        if (disabling)
        {
            await settingsService.ClearImportBookkeepingAsync(ct);
        }
    }

    public async Task DeleteDumpAsync(CancellationToken ct = default)
    {
        dumpStore.DeleteDump();
        await settingsService.ClearImportBookkeepingAsync(ct);
    }
}
