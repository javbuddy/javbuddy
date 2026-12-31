using Javbuddy.Data;
using Javbuddy.Models;
using Javbuddy.Services.Movies;
using Microsoft.EntityFrameworkCore;

namespace Javbuddy.Services.Prowlarr;

/// <summary>What is known about a wanted movie's releases. <see cref="BestSeeders"/> is the most seeders any of them has.</summary>
public sealed record WantedReleaseState(int ReleaseCount, int BestSeeders, bool IsNew, DateTime? LastSearchedAt, bool Downloading);

/// <summary>How many movies are wanted, how many of those have a release to grab, and the <see cref="States"/> of the asked ones
/// by movie id (one never searched has none).</summary>
public sealed record WantedReleaseOverview(int WantedCount, int AvailableCount, IReadOnlyDictionary<int, WantedReleaseState> States);

/// <summary>Which wanted movies have a release that can be grabbed, as the searches found (<see cref="Tasks.WantedReleaseSearchTask"/>
/// and those made by hand). While the search for wanted movies is off, it knows and stores nothing.</summary>
public interface IWantedReleaseService
{
    /// <summary>Whether the search is turned on and Prowlarr is set up.</summary>
    Task<bool> IsEnabledAsync(CancellationToken ct = default);

    /// <summary>How the search works; null while it is off (<see cref="IsEnabledAsync"/>).</summary>
    Task<WantedReleaseOptions?> GetOptionsAsync(CancellationToken ct = default);

    /// <summary>How many movies "Search all" on Missing would search now; null while the search is off.</summary>
    Task<int?> CountSearchAllAsync(CancellationToken ct = default);

    /// <summary>How many movies have a release to grab that the user hasn't seen yet.</summary>
    Task<int> CountNewAsync(CancellationToken ct = default);

    /// <summary>Null when the movie has nothing to grab: none found, downloading already, or not wanted any more.</summary>
    Task<WantedReleaseState?> GetAvailableAsync(int movieId, CancellationToken ct = default);

    /// <summary>For the Missing page; null while the search is off.</summary>
    Task<WantedReleaseOverview?> GetOverviewAsync(IReadOnlyCollection<int> movieIds, CancellationToken ct = default);

    /// <summary>The user opened the movie or its search.</summary>
    Task MarkSeenAsync(int movieId, CancellationToken ct = default);

    /// <summary>Stores what an answered search for the code found, by the same rules (indexers, seeders) whoever searched. Does nothing for a code that isn't a wanted movie's.</summary>
    Task RecordSearchAsync(string code, IReadOnlyCollection<ReleaseResourceDto> releases, CancellationToken ct = default);

    /// <summary>Looks for wanted movies among the indexers' newest releases and returns how many have one now that had none.
    /// The list says nothing about the movies that aren't in it.</summary>
    Task<int> RecordNewestAsync(IReadOnlyCollection<ReleaseResourceDto> releases, CancellationToken ct = default);
}

public sealed class WantedReleaseService(
    IDbContextFactory<AppDbContext> dbFactory,
    WantedReleaseOptionsCache options,
    WantedReleaseNotifier notifier,
    TimeProvider timeProvider) : IWantedReleaseService
{
    /// <summary>The wanted movies with a release to grab.</summary>
    internal static IQueryable<MovieReleaseCheck> Available(AppDbContext db) =>
        db.MovieReleaseChecks.Where(c => c.ReleaseCount > 0 && Wanted(db).Any(m => m.Id == c.MovieId));

    /// <summary>The movies to find a release for: wanted, and not downloading.</summary>
    internal static IQueryable<Movie> Wanted(AppDbContext db) =>
        db.Movies.Where(m => m.Status == MovieStatus.Missing && !MovieGridQueryService.Downloading(db).Any(d => d.MovieId == m.Id));

    /// <summary>The movies to search now, those not tried for the longest time first: the due ones, or those of "Search all".</summary>
    internal static async Task<List<(int Id, string Code)>> LoadToSearchAsync(AppDbContext db, WantedReleaseOptions options, bool all, DateTime now, CancellationToken ct)
    {
        var movies = await Wanted(db).Select(m => new { m.Id, m.Code, m.MetaReleaseDate }).ToListAsync(ct);
        var checks = await db.MovieReleaseChecks.AsNoTracking().ToDictionaryAsync(c => c.MovieId, ct);
        return [.. movies
            .Select(m => (m.Id, m.Code, m.MetaReleaseDate, Check: checks.GetValueOrDefault(m.Id)))
            .Where(m => all ? WantedReleaseRules.IsInSearchAll(m.MetaReleaseDate, m.Check, now) : WantedReleaseRules.IsDue(m.MetaReleaseDate, m.Check, options.Again, now))
            // By the last try, not the last answer: a movie whose search keeps failing would otherwise always come first.
            .OrderBy(m => m.Check?.LastTriedAt ?? m.Check?.LastSearchedAt ?? DateTime.MinValue)
            .ThenBy(m => m.Id)
            .Take(all ? int.MaxValue : options.SearchesPerRun)
            .Select(m => (m.Id, m.Code))];
    }

    public async Task<bool> IsEnabledAsync(CancellationToken ct = default) => await options.GetAsync(ct) is not null;

    public Task<WantedReleaseOptions?> GetOptionsAsync(CancellationToken ct = default) => options.GetAsync(ct);

    public async Task<int?> CountSearchAllAsync(CancellationToken ct = default)
    {
        if (await options.GetAsync(ct) is not { } current) return null;
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        return (await LoadToSearchAsync(db, current, all: true, timeProvider.GetUtcNow().UtcDateTime, ct)).Count;
    }

    public async Task<int> CountNewAsync(CancellationToken ct = default)
    {
        if (!await IsEnabledAsync(ct)) return 0;
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        return await Available(db).CountAsync(c => c.IsNew, ct);
    }

    public async Task<WantedReleaseState?> GetAvailableAsync(int movieId, CancellationToken ct = default)
    {
        if (!await IsEnabledAsync(ct)) return null;
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        return await Available(db)
            .Where(c => c.MovieId == movieId)
            .Select(c => new WantedReleaseState(c.ReleaseCount, c.BestSeeders, c.IsNew, c.LastSearchedAt, false))
            .FirstOrDefaultAsync(ct);
    }

    public async Task<WantedReleaseOverview?> GetOverviewAsync(IReadOnlyCollection<int> movieIds, CancellationToken ct = default)
    {
        if (!await IsEnabledAsync(ct)) return null;
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var wanted = await db.Movies.CountAsync(m => m.Status == MovieStatus.Missing, ct);
        var available = await Available(db).CountAsync(ct);
        var checks = await db.MovieReleaseChecks.AsNoTracking().Where(c => movieIds.Contains(c.MovieId)).ToListAsync(ct);
        var downloading = (await MovieGridQueryService.Downloading(db)
            .Where(d => movieIds.Contains(d.MovieId))
            .Select(d => d.MovieId)
            .Distinct()
            .ToListAsync(ct)).ToHashSet();

        var states = checks.ToDictionary(
            c => c.MovieId,
            c => new WantedReleaseState(c.ReleaseCount, c.BestSeeders, c.IsNew, c.LastSearchedAt, downloading.Contains(c.MovieId)));
        foreach (var id in downloading) states.TryAdd(id, new WantedReleaseState(0, 0, false, null, true));
        return new WantedReleaseOverview(wanted, available, states);
    }

    public async Task MarkSeenAsync(int movieId, CancellationToken ct = default)
    {
        if (!await IsEnabledAsync(ct)) return;
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var seen = await db.MovieReleaseChecks
            .Where(c => c.MovieId == movieId && c.IsNew)
            .ExecuteUpdateAsync(s => s.SetProperty(c => c.IsNew, false), ct);
        if (seen > 0) notifier.NotifyChanged();
    }

    public async Task RecordSearchAsync(string code, IReadOnlyCollection<ReleaseResourceDto> releases, CancellationToken ct = default)
    {
        if (await options.GetAsync(ct) is not { } current) return;

        int movieId;
        await using (var db = await dbFactory.CreateDbContextAsync(ct))
        {
            movieId = await db.Movies.Where(m => m.Code == code && m.Status == MovieStatus.Missing).Select(m => m.Id).FirstOrDefaultAsync(ct);
        }
        if (movieId == 0) return;

        var matching = new WantedReleaseMatcher(releases.Where(current.Covers), current.MinimumSeeders).For(code);
        var now = timeProvider.GetUtcNow().UtcDateTime;
        await UpdateAsync(movieId, check =>
        {
            check.LastSearchedAt = now;
            SetFound(check, matching, now);
        }, ct);
        notifier.NotifyChanged();
    }

    public async Task<int> RecordNewestAsync(IReadOnlyCollection<ReleaseResourceDto> releases, CancellationToken ct = default)
    {
        if (releases.Count == 0 || await options.GetAsync(ct) is not { } current) return 0;

        List<(int Id, string Code)> without;
        await using (var db = await dbFactory.CreateDbContextAsync(ct))
        {
            // One with a release keeps the numbers of its own search, which covers more than the newest.
            without = [.. (await Wanted(db)
                .Where(m => !db.MovieReleaseChecks.Any(c => c.MovieId == m.Id && c.ReleaseCount > 0))
                .Select(m => new { m.Id, m.Code })
                .ToListAsync(ct)).Select(m => (m.Id, m.Code))];
        }

        var now = timeProvider.GetUtcNow().UtcDateTime;
        var matcher = new WantedReleaseMatcher(releases.Where(current.Covers), current.MinimumSeeders);
        var found = 0;
        foreach (var (id, code) in without)
        {
            var matching = matcher.For(code);
            if (matching.Count == 0) continue;
            await UpdateAsync(id, check => SetFound(check, matching, now), ct);
            found++;
        }
        if (found > 0) notifier.NotifyChanged();
        return found;
    }

    private static void SetFound(MovieReleaseCheck check, IReadOnlyList<ReleaseResourceDto> matching, DateTime now)
    {
        check.ReleaseCount = matching.Count;
        check.BestSeeders = matching.Count == 0 ? 0 : matching.Max(r => r.Seeders ?? 0);
        if (matching.Count == 0)
        {
            check.NothingFoundSince ??= now;
            return;
        }

        check.NothingFoundSince = null;
        // Only the first match is news, not one whose seeders come and go.
        if (check.FirstFoundAt is not null) return;
        check.FirstFoundAt = now;
        check.IsNew = true;
    }

    private async Task UpdateAsync(int movieId, Action<MovieReleaseCheck> change, CancellationToken ct)
    {
        for (var retry = false; ; retry = true)
        {
            await using var db = await dbFactory.CreateDbContextAsync(ct);
            var check = await db.MovieReleaseChecks.FirstOrDefaultAsync(c => c.MovieId == movieId, ct);
            if (check is null)
            {
                // Deleted since it was read.
                if (!await db.Movies.AnyAsync(m => m.Id == movieId, ct)) return;
                check = new MovieReleaseCheck { MovieId = movieId };
                db.MovieReleaseChecks.Add(check);
            }
            change(check);
            try
            {
                await db.SaveChangesAsync(ct);
                return;
            }
            catch (DbUpdateException) when (!retry)
            {
                // A search by hand and the task's added the movie's row at the same moment.
            }
        }
    }
}
