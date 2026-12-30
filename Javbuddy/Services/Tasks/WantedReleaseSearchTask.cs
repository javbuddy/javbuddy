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
    TimeProvider timeProvider) : IScheduledTask
{
    public const string TaskName = "Wanted Release Search";

    /// <summary>The most movies one run searches on their own.</summary>
    public const int SearchesPerRun = 10;

    /// <summary>The wait before each of those searches.</summary>
    public static readonly TimeSpan Pause = TimeSpan.FromSeconds(30);

    public string Name => TaskName;

    public string Slug => "wanted-release-search";

    public string Description =>
        "Looks through Prowlarr for releases of the movies you want and shows on Missing which ones can be grabbed. " +
        $"Checks the newest releases, then searches up to {SearchesPerRun} movies one by one. Does nothing until it is turned on in Settings > Connections > Prowlarr.";

    public string? OffSummary => "the search for wanted movies is off (turn it on in Settings > Connections > Prowlarr)";

    public TimeSpan GetInterval() => TimeSpan.FromHours(1);

    public async Task<string?> RunAsync(CancellationToken ct, IProgress<TaskProgress> progress)
    {
        if (!await wantedReleases.IsEnabledAsync(ct)) return OffSummary;

        List<(int Id, string Code)> due;
        await using (var db = await dbFactory.CreateDbContextAsync(ct))
        {
            // A movie that is wanted again later starts over.
            await db.MovieReleaseChecks.Where(c => c.Movie!.Status != MovieStatus.Missing).ExecuteDeleteAsync(ct);
            if (!await WantedReleaseService.Wanted(db).AnyAsync(ct)) return "no wanted movies to search for";
        }

        progress.Report(new TaskProgress(0, null, "Checking the newest releases"));
        var newest = await prowlarr.SearchAsync("", ct);
        // Prowlarr can't be reached or refuses: the searches would only fail too.
        if (!newest.Success) throw new InvalidOperationException(newest.ErrorMessage ?? "Prowlarr's newest releases could not be read.");
        var available = await wantedReleases.RecordNewestAsync(newest.Releases ?? [], ct);

        await using (var db = await dbFactory.CreateDbContextAsync(ct))
        {
            due = await LoadDueAsync(db, ct);
        }

        var searched = 0;
        foreach (var (id, code) in due)
        {
            progress.Report(new TaskProgress(searched, due.Count, "Searching wanted movies"));
            await Task.Delay(Pause, timeProvider, ct);
            // Both can have changed in the minutes a run takes.
            if (!await wantedReleases.IsEnabledAsync(ct)) return $"{Summary(searched, available)}; stopped because the search was turned off";
            if (!await IsWantedAsync(id, ct)) continue;
            await MarkTriedAsync(id, ct);

            var before = await wantedReleases.GetAvailableAsync(id, ct);
            var result = await releaseSearch.SearchAsync(code, ct);
            if (result.Releases is null)
            {
                throw new InvalidOperationException($"Stopped after {searched} of {due.Count} searches: {result.ErrorMessage ?? "the search failed"}");
            }
            if (!result.AnyIndexerSearched)
            {
                return $"{Summary(searched, available)}; stopped because Prowlarr has no indexer it can search right now";
            }

            searched++;
            if (before is null && await wantedReleases.GetAvailableAsync(id, ct) is not null) available++;
        }
        progress.Report(new TaskProgress(searched, due.Count, "Searching wanted movies"));
        return Summary(searched, available);
    }

    private static string Summary(int searched, int available) => $"searched {searched}, {available} newly available";

    private async Task<List<(int Id, string Code)>> LoadDueAsync(AppDbContext db, CancellationToken ct)
    {
        var now = timeProvider.GetUtcNow().UtcDateTime;
        var movies = await WantedReleaseService.Wanted(db).Select(m => new { m.Id, m.Code, m.MetaReleaseDate }).ToListAsync(ct);
        var checks = await db.MovieReleaseChecks.AsNoTracking().ToDictionaryAsync(c => c.MovieId, ct);
        return [.. movies
            .Select(m => (m.Id, m.Code, m.MetaReleaseDate, Check: checks.GetValueOrDefault(m.Id)))
            .Where(m => WantedReleaseRules.IsDue(m.MetaReleaseDate, m.Check, now))
            // By the last try, not the last answer: a movie whose search keeps failing would otherwise always come first.
            .OrderBy(m => m.Check?.LastTriedAt ?? m.Check?.LastSearchedAt ?? DateTime.MinValue)
            .ThenBy(m => m.Id)
            .Take(SearchesPerRun)
            .Select(m => (m.Id, m.Code))];
    }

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
