using Javbuddy.Data;
using Javbuddy.Models;
using Javbuddy.Services.Infrastructure;
using Javbuddy.Services.Javinizer;
using Microsoft.EntityFrameworkCore;

namespace Javbuddy.Services.Torrents.SortQueue;

/// <summary>Reads the <c>AutomaticSorting__*</c> environment overrides, each for just its own Settings field.</summary>
public static class AutomaticSortEnvConfig
{
    public static bool? GetBool(IConfiguration configuration, string field) =>
        EnvConfig.GetBool(configuration, $"AutomaticSorting:{field}");
}

/// <summary>A reason to leave a download to the user although every check passes.</summary>
public enum SortReservation
{
    /// <summary>A movie of it is in the library already. Only counts while the setting for that is on.</summary>
    Owned,

    /// <summary>The user ticked its indexer under "Leave these indexers to me".</summary>
    ExcludedIndexer,

    /// <summary>The user added the torrent to qBittorrent. Nothing says where it came from, so it may have to keep seeding.</summary>
    AddedByHand,

    /// <summary>The user took it out of the sort queue.</summary>
    TakenOut,
}

public interface IAutomaticSortSettingsService
{
    /// <summary>The settings in effect: each field from its environment variable when set, else the saved row, else the defaults.</summary>
    Task<AutomaticSortSettings> GetEffectiveAsync(CancellationToken ct = default);

    /// <summary>The saved row (or the defaults), for the Settings form.</summary>
    Task<AutomaticSortSettings> GetStoredAsync(CancellationToken ct = default);

    Task SaveAsync(AutomaticSortSettings settings, CancellationToken ct = default);

    /// <summary>Whether a field (by its property name) is set by its environment variable, so the Settings form shows it read-only.</summary>
    bool IsSetByEnvironment(string field);

    /// <summary>The indexers downloads came from so far, and the excluded ones, by name.</summary>
    Task<List<string>> GetKnownIndexersAsync(CancellationToken ct = default);

    /// <summary>Where downloads are sorted to unless the user chooses otherwise; empty without a destination alias.</summary>
    Task<string> GetDestinationAsync(CancellationToken ct = default);

    /// <summary>Whether "Delete the download afterwards" starts ticked for this download.</summary>
    Task<bool> DeletesAfterSortingAsync(TorrentDownload download, CancellationToken ct = default);

    /// <summary>How long the download has to keep seeding after it is sorted; null when it doesn't have to.</summary>
    Task<SeedRule?> FindSeedRuleAsync(TorrentDownload download, CancellationToken ct = default);

    /// <summary>The rules that may be meant for the download, when its tracker isn't known. Empty when there is nothing to ask.</summary>
    Task<IReadOnlyList<SeedRule>> FindUnclearSeedRulesAsync(TorrentDownload download, CancellationToken ct = default);
}

public sealed class AutomaticSortSettingsService(IDbContextFactory<AppDbContext> dbFactory, IConfiguration configuration, TorrentChangeNotifier changeNotifier) : IAutomaticSortSettingsService
{
    private readonly SingleRowSettingsRepository<AutomaticSortSettings> repository = new(dbFactory,
        (existing, form) =>
        {
            existing.PrepareFinished = form.PrepareFinished;
            existing.SortWhenReady = form.SortWhenReady;
            existing.Destination = form.Destination;
            existing.OnlyMissingMovies = form.OnlyMissingMovies;
            existing.DeleteAfterSorting = form.DeleteAfterSorting;
            existing.ExcludedIndexers = [.. form.ExcludedIndexers];
            existing.SeedRules = [.. form.SeedRules];
        });

    public async Task<AutomaticSortSettings> GetEffectiveAsync(CancellationToken ct = default)
    {
        var stored = await GetStoredAsync(ct);
        bool Get(string field, bool saved) => AutomaticSortEnvConfig.GetBool(configuration, field) ?? saved;
        return new AutomaticSortSettings
        {
            Id = stored.Id,
            PrepareFinished = Get(nameof(stored.PrepareFinished), stored.PrepareFinished),
            SortWhenReady = Get(nameof(stored.SortWhenReady), stored.SortWhenReady),
            Destination = stored.Destination,
            OnlyMissingMovies = Get(nameof(stored.OnlyMissingMovies), stored.OnlyMissingMovies),
            DeleteAfterSorting = Get(nameof(stored.DeleteAfterSorting), stored.DeleteAfterSorting),
            ExcludedIndexers = stored.ExcludedIndexers,
            SeedRules = stored.SeedRules,
        };
    }

    public Task<AutomaticSortSettings> GetStoredAsync(CancellationToken ct = default) => repository.GetAsync(() => new AutomaticSortSettings(), ct);

    public async Task SaveAsync(AutomaticSortSettings settings, CancellationToken ct = default)
    {
        // One without a tracker or a goal says nothing.
        settings.SeedRules = [.. settings.SeedRules.Select(r => r with { Tracker = r.Tracker.Trim() }).Where(r => r.Tracker.Length > 0 && (r.Ratio > 0 || r.Days > 0))];
        await repository.SaveAsync(settings, ct);
        // Has AutomaticSortWorker go over the downloads that are there already.
        changeNotifier.NotifyChanged();
    }

    public bool IsSetByEnvironment(string field) => AutomaticSortEnvConfig.GetBool(configuration, field) is not null;

    public async Task<List<string>> GetKnownIndexersAsync(CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var used = await db.TorrentDownloads.Where(d => d.Indexer != null && d.Indexer != "").Select(d => d.Indexer!).Distinct().ToListAsync(ct);
        return [.. used.Concat((await GetStoredAsync(ct)).ExcludedIndexers).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase)];
    }

    public async Task<string> GetDestinationAsync(CancellationToken ct = default)
    {
        var aliases = JavinizerEnvConfig.GetDestinationAliases(configuration);
        // The saved one may have been taken out of the configuration since.
        var saved = (await GetStoredAsync(ct)).Destination;
        return (aliases.FirstOrDefault(a => a.Path == saved) ?? aliases.FirstOrDefault())?.Path ?? "";
    }

    public async Task<bool> DeletesAfterSortingAsync(TorrentDownload download, CancellationToken ct = default) =>
        download.DeleteWhenSorted ?? (await GetEffectiveAsync(ct) is { DeleteAfterSorting: true } settings && IsLeftToJavbuddy(download, settings));

    public async Task<SeedRule?> FindSeedRuleAsync(TorrentDownload download, CancellationToken ct = default) =>
        SeedGoals.Find((await GetStoredAsync(ct)).SeedRules, download.Indexer, download.TrackerHost);

    public async Task<IReadOnlyList<SeedRule>> FindUnclearSeedRulesAsync(TorrentDownload download, CancellationToken ct = default) =>
        download.RemovedFromClientAt is not null ? []
        : SeedGoals.FindUnclear((await GetStoredAsync(ct)).SeedRules, download.Indexer, download.TrackerHost);

    /// <summary>Whether Javbuddy may sort or delete the download by itself.</summary>
    public static bool IsLeftToJavbuddy(TorrentDownload download, AutomaticSortSettings settings) =>
        !FindReservations(download, hasMovie: false, settings).Any(r => r is SortReservation.ExcludedIndexer or SortReservation.AddedByHand);

    /// <summary>Everything that speaks against sorting the download unattended, whether or not that is switched on.</summary>
    public static IReadOnlyList<SortReservation> FindReservations(TorrentDownload download, bool hasMovie, AutomaticSortSettings settings)
    {
        List<SortReservation> found = [];
        if (hasMovie) found.Add(SortReservation.Owned);
        if (settings.ExcludedIndexers.Contains(download.Indexer ?? "", StringComparer.OrdinalIgnoreCase)) found.Add(SortReservation.ExcludedIndexer);
        if (download.AddedOutsideJavbuddy) found.Add(SortReservation.AddedByHand);
        if (download.SortByHand) found.Add(SortReservation.TakenOut);
        return found;
    }
}
