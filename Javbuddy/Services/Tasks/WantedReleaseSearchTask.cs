using Javbuddy.Data;
using Javbuddy.Models;
using Javbuddy.Services.Prowlarr;
using Microsoft.EntityFrameworkCore;

namespace Javbuddy.Services.Tasks;

/// <summary>Looks for releases of the wanted movies through Prowlarr and remembers which have one (<see cref="IWantedReleaseService"/>);
/// it never grabs. One request for the indexers' newest releases is matched against every wanted movie. That list only goes back
/// a page or so per indexer, so a few movies are also searched on their own, slowly: indexers limit or ban clients that ask too
/// much.</summary>
public sealed class WantedReleaseSearchTask(
    IDbContextFactory<AppDbContext> dbFactory,
    IProwlarrClient prowlarr,
    IReleaseSearchService releaseSearch,
    IWantedReleaseService wantedReleases,
    WantedReleaseOptionsCache optionsCache,
    TimeProvider timeProvider) : IScheduledTask
{
    public const string TaskName = "Wanted Release Search";

    /// <summary>The wait before each search of a regular run.</summary>
    public static readonly TimeSpan Pause = TimeSpan.FromSeconds(30);

    /// <summary>How many searches in a row may fail before "Search all" gives up: one slow answer must not end a run of hours.</summary>
    private const int FailuresInARowOfAll = 3;

    /// <summary>Searches every wanted movie that has no release yet, whether or not it is due, one right after the other ("Search all" on Missing).</summary>
    public bool All { get; set; }

    public string Name => TaskName;

    public string Slug => "wanted-release-search";

    public string Description =>
        "Looks through Prowlarr for releases of the movies you want and shows on Missing which ones can be grabbed. " +
        "Checks the newest releases, then searches some movies one by one; Search all on Missing searches every one without a release. Does nothing until it is turned on in Settings > Connections > Prowlarr.";

    public string? OffSummary => "the search for wanted movies is off (turn it on in Settings > Connections > Prowlarr)";

    public TimeSpan GetInterval() => optionsCache.Interval;

    public async Task<string?> RunAsync(CancellationToken ct, IProgress<TaskProgress> progress)
    {
        if (await wantedReleases.GetOptionsAsync(ct) is not { } options) return OffSummary;

        await using (var db = await dbFactory.CreateDbContextAsync(ct))
        {
            // A movie that is wanted again later starts over.
            await db.MovieReleaseChecks.Where(c => c.Movie!.Status != MovieStatus.Missing).ExecuteDeleteAsync(ct);
            if (!await WantedReleaseService.Wanted(db).AnyAsync(ct)) return "no wanted movies to search for";
        }

        progress.Report(new TaskProgress(0, null, "Checking the newest releases"));
        var newest = await prowlarr.SearchAsync("", options.Indexers, ct);
        // Prowlarr can't be reached or refuses: the searches would only fail too.
        if (!newest.Success) throw new InvalidOperationException(newest.ErrorMessage ?? "Prowlarr's newest releases could not be read.");
        var available = await wantedReleases.RecordNewestAsync(newest.Releases ?? [], ct);
        var newestReadAt = timeProvider.GetUtcNow();
        if (!newest.AnyIndexerSearched) return Summary(0, 0, available) + NoIndexer;

        List<(int Id, string Code)> movies;
        await using (var db = await dbFactory.CreateDbContextAsync(ct))
        {
            movies = await WantedReleaseService.LoadToSearchAsync(db, options, All, timeProvider.GetUtcNow().UtcDateTime, ct);
        }

        var (searched, failed, failedInARow) = (0, 0, 0);
        string? lastError = null;
        InvalidOperationException Stopped() => new($"Stopped after {searched} of {movies.Count} searches: {lastError ?? "the search failed"}");
        for (var i = 0; i < movies.Count; i++)
        {
            var (id, code) = movies[i];
            progress.Report(new TaskProgress(i, movies.Count, All ? "Searching all wanted movies" : "Searching wanted movies"));
            // The user asked for "Search all" and waits for it: the next search starts when the last one is answered.
            if (!All) await Task.Delay(Pause, timeProvider, ct);
            // Both can have changed in the minutes a run takes.
            if (await wantedReleases.GetOptionsAsync(ct) is not { } current) return $"{Summary(searched, failed, available)}; stopped because the search was turned off";
            options = current;
            if (!await IsWantedAsync(id, ct)) continue;

            // The regular runs wait for this one, which can take many hours.
            if (All && timeProvider.GetUtcNow() - newestReadAt >= options.Interval)
            {
                newestReadAt = timeProvider.GetUtcNow();
                var newer = await prowlarr.SearchAsync("", options.Indexers, ct);
                available += await wantedReleases.RecordNewestAsync(newer.Releases ?? [], ct);
            }

            var before = await wantedReleases.GetAvailableAsync(id, ct);
            // Found meanwhile.
            if (All && before is not null) continue;
            await MarkTriedAsync(id, ct);

            var result = await releaseSearch.SearchWantedAsync(code, ct);
            if (result.Releases is null)
            {
                failed++;
                failedInARow++;
                lastError = result.ErrorMessage;
                if (failedInARow == (All ? FailuresInARowOfAll : 1)) throw Stopped();
                continue;
            }
            if (!result.AnyIndexerSearched) return Summary(searched, failed, available) + NoIndexer;

            failedInARow = 0;
            searched++;
            if (before is null && await wantedReleases.GetAvailableAsync(id, ct) is not null) available++;
        }
        if (failed > 0 && searched == 0) throw Stopped();
        progress.Report(new TaskProgress(movies.Count, movies.Count, All ? "Searching all wanted movies" : "Searching wanted movies"));
        return Summary(searched, failed, available);
    }

    private const string NoIndexer = "; stopped because Prowlarr has no indexer it can search right now";

    private static string Summary(int searched, int failed, int available) =>
        $"searched {searched}, {(failed > 0 ? $"{failed} failed, " : "")}{available} newly available";

    private async Task<bool> IsWantedAsync(int movieId, CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        return await WantedReleaseService.Wanted(db).AnyAsync(m => m.Id == movieId, ct);
    }

    private async Task MarkTriedAsync(int movieId, CancellationToken ct)
    {
        var now = timeProvider.GetUtcNow().UtcDateTime;
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        if (await db.MovieReleaseChecks.Where(c => c.MovieId == movieId).ExecuteUpdateAsync(s => s.SetProperty(c => c.LastTriedAt, now), ct) > 0) return;
        if (!await db.Movies.AnyAsync(m => m.Id == movieId, ct)) return;
        db.MovieReleaseChecks.Add(new MovieReleaseCheck { MovieId = movieId, LastTriedAt = now });
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException)
        {
            // A search by hand added the row at the same moment, or the movie is gone.
        }
    }
}
