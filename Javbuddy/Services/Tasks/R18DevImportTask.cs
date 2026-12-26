using Javbuddy.Services.R18Dev;

namespace Javbuddy.Services.Tasks;

/// <summary>Downloads and imports the r18.dev database dump into its sidecar SQLite file (see
/// R18DevDumpImporter), on a weekly interval matching r18.dev's own Tuesday publish cadence.
/// A no-op — skipped, not run, and checked again daily — while the r18.dev metadata source is disabled in Settings, since
/// the whole feature is opt-in.</summary>
public sealed class R18DevImportTask(IR18DevDumpImporter importer, IR18DevSettingsService settingsService, IR18DevDumpService dumpService) : IScheduledTask
{
    private static readonly TimeSpan Interval = TimeSpan.FromDays(7);

    public string Name => "r18.dev Dump Import";

    public string Slug => "r18dev-dump-import";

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

        await settingsService.RecordImportAsync(result, ct);

        // Switched off meanwhile, which deleted the dump that was there then. Checked last: switching off saves before it
        // deletes, so if it's still on here, a later switch-off deletes this dump itself.
        if (!(await settingsService.GetEffectiveAsync(ct)).Enabled)
        {
            await dumpService.DeleteDumpAsync(ct);
            return OffSummary;
        }

        if (!result.Success)
        {
            throw new InvalidOperationException(result.ErrorMessage ?? "r18.dev import failed");
        }

        return result.Summary;
    }
}
