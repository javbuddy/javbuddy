using Javbuddy.Services.R18Dev;

namespace Javbuddy.Services.Tasks;

/// <summary>Downloads and imports the r18.dev database dump into its sidecar SQLite file (see
/// R18DevDumpImporter), on a weekly interval matching r18.dev's own Tuesday publish cadence.
/// A no-op — skipped, not run, and checked again daily — while the r18.dev metadata source is disabled in Settings, since
/// the whole feature is opt-in.</summary>
public class R18DevImportTask(IR18DevDumpImporter importer, IR18DevSettingsService settingsService) : IScheduledTask
{
    private static readonly TimeSpan Interval = TimeSpan.FromDays(7);

    private readonly IR18DevDumpImporter importer = importer;

    public string Name => "r18.dev Dump Import";

    public string Description =>
        "Downloads and imports the weekly r18.dev database dump for local metadata lookups. Skipped " +
        "while the r18.dev metadata source is disabled in Settings.";

    public string? OffSummary => "skipped — r18.dev metadata source is disabled";

    public TimeSpan GetInterval() => Interval;

    public async Task<string?> RunAsync(CancellationToken ct, IProgress<TaskProgress> progress)
    {
        if (!(await settingsService.GetEffectiveAsync(ct)).Enabled)
        {
            return OffSummary;
        }

        var result = await importer.ImportAsync(progress, ct);

        // Save the stored row, not the effective one, so R18Dev__Enabled never leaks into the database.
        var settings = await settingsService.GetStoredAsync(ct);
        if (result.Success)
        {
            settings.LastImportedAt = DateTime.UtcNow;
            settings.LastImportSourceDate = result.SourceDate;
            settings.LastImportSummary = result.Summary;
            settings.LastImportError = null;
        }
        else
        {
            // The other fields keep describing the dump that is still in place.
            settings.LastImportError = result.Summary;
        }
        await settingsService.SaveAsync(settings, ct);

        if (!result.Success)
        {
            throw new InvalidOperationException(result.ErrorMessage ?? "r18.dev import failed");
        }

        return result.Summary;
    }
}
