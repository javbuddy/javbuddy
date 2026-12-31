using Javbuddy.Data;
using Javbuddy.Models;
using Javbuddy.Services.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace Javbuddy.Services.Prowlarr;

/// <summary>How the search for wanted movies works, from the settings in effect.</summary>
public sealed record WantedReleaseOptions(
    TimeSpan Interval, int SearchesPerRun, int MinimumSeeders, IReadOnlyList<string> Indexers, WantedSearchAgain Again)
{
    public static WantedReleaseOptions From(ProwlarrSettings settings) => new(
        TimeSpan.FromHours(settings.SearchIntervalHours),
        settings.SearchesPerRun,
        settings.MinimumSeeders,
        settings.SearchIndexers,
        settings.SearchAgain);

    /// <summary>Whether the release is from an indexer the search uses.</summary>
    public bool Covers(ReleaseResourceDto release) =>
        Indexers.Count == 0 || Indexers.Contains(release.Indexer, StringComparer.OrdinalIgnoreCase);
}

/// <summary>The <see cref="WantedReleaseOptions"/> in effect, kept in memory: the sidebar asks on every navigation in every open
/// tab, and the scheduler every minute. A singleton, so that a save in one tab reaches the others.</summary>
public sealed class WantedReleaseOptionsCache(IDbContextFactory<AppDbContext> dbFactory, IConfiguration configuration)
{
    private sealed record Loaded(WantedReleaseOptions? Options);

    private readonly EffectiveSettingsResolver<ProwlarrSettings> settings = new(
        dbFactory, configuration, ProwlarrEnvConfig.Fields, (db, ct) => db.ProwlarrSettings.ReadSingleRowAsync(ct), ProwlarrEnvConfig.HasRequiredFields);

    private readonly Lock gate = new();
    private Loaded? cached;
    private long generation;
    private WantedReleaseOptions? lastKnown;

    /// <summary>How often the search runs, never querying the database: as last read, which happens at startup and after every
    /// save, and the default while the search is off.</summary>
    public TimeSpan Interval => Volatile.Read(ref lastKnown)?.Interval ?? WantedReleaseOptions.From(new ProwlarrSettings()).Interval;

    /// <summary>Null while the search is off or Prowlarr isn't set up.</summary>
    public async Task<WantedReleaseOptions?> GetAsync(CancellationToken ct = default)
    {
        long loadingGeneration;
        lock (gate)
        {
            if (cached is { } known) return known.Options;
            loadingGeneration = generation;
        }

        var loaded = await settings.ResolveAsync(ct) is { SearchWantedMovies: true } on ? WantedReleaseOptions.From(on) : null;
        lock (gate)
        {
            // What was read may be older than a save that landed meanwhile.
            if (generation == loadingGeneration)
            {
                cached = new Loaded(loaded);
                lastKnown = loaded;
            }
        }
        return loaded;
    }

    public void Invalidate()
    {
        lock (gate)
        {
            cached = null;
            generation++;
        }
    }
}
