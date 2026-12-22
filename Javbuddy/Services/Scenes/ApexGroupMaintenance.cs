using Javbuddy.Data;
using Microsoft.EntityFrameworkCore;

namespace Javbuddy.Services.Scenes;

/// <summary>Keeps <c>MovieApex.GroupLeaderId</c> in step with effective playback-window overlaps whenever a
/// movie's apexes or the default apex window change (and at startup, for an environment override changed
/// between runs). <c>MovieApex.GroupWithPrevious</c> is the user's opt-in and is never cleared here: an opted-in
/// apex that no longer overlaps just leaves its group, and rejoins once the windows overlap again.</summary>
internal static class ApexGroupMaintenance
{
    private static readonly SemaphoreSlim EditLock = new(1, 1);

    /// <summary>Held by everything that changes apex times, windows or grouping, from its first read to its commit: a
    /// grouping is worked out from all of a movie's apexes, and on Postgres a transaction doesn't keep another from
    /// changing them in between. Release it before anything that takes another lock, such as ClipTagSync.</summary>
    public static async Task<IDisposable> LockAsync(CancellationToken ct)
    {
        await EditLock.WaitAsync(ct);
        return new Lease();
    }

    private sealed class Lease : IDisposable
    {
        private int released;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref released, 1) == 0) EditLock.Release();
        }
    }

    public static async Task RecomputeMovieAsync(AppDbContext db, int movieId, ApexWindow defaultWindow, CancellationToken ct)
    {
        var duration = await db.Movies
            .Where(m => m.Id == movieId)
            .Select(m => m.MediaDurationSeconds)
            .FirstOrDefaultAsync(ct);
        await RecomputeMovieAsync(db, movieId, duration, defaultWindow, ct);
    }

    /// <summary>As <see cref="RecomputeMovieAsync(AppDbContext, int, ApexWindow, CancellationToken)"/>, with the
    /// movie's duration the caller already loaded.</summary>
    public static async Task RecomputeMovieAsync(AppDbContext db, int movieId, double? durationSeconds, ApexWindow defaultWindow, CancellationToken ct)
    {
        var apexes = await db.MovieApexes
            .Where(a => a.MovieId == movieId)
            .ToListAsync(ct);

        if (ApplyAssignments(apexes, defaultWindow, durationSeconds))
        {
            await db.SaveChangesAsync(ct);
        }
    }

    /// <summary>Regroups every movie that has grouped apexes. Call it with <see cref="LockAsync"/> held, taken before
    /// <paramref name="defaultWindow"/> was read, so neither an apex edit nor a newer window can be overwritten.</summary>
    public static async Task RecomputeAllGroupedMoviesAsync(AppDbContext db, ApexWindow defaultWindow, CancellationToken ct)
    {
        // All movies are regrouped, or none.
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        // Without an opt-in nothing can be grouped, so only those movies can change.
        var movieIds = await db.MovieApexes
            .Where(a => a.GroupWithPrevious || a.GroupLeaderId != null)
            .Select(a => a.MovieId)
            .Distinct()
            .ToListAsync(ct);
        if (movieIds.Count == 0)
        {
            await transaction.CommitAsync(ct);
            return;
        }

        var durations = await db.Movies
            .Where(m => movieIds.Contains(m.Id))
            .Select(m => new { m.Id, m.MediaDurationSeconds })
            .ToDictionaryAsync(m => m.Id, m => m.MediaDurationSeconds, ct);

        var apexes = await db.MovieApexes
            .Where(a => movieIds.Contains(a.MovieId))
            .ToListAsync(ct);

        var changed = false;
        foreach (var movie in apexes.GroupBy(a => a.MovieId))
        {
            changed |= ApplyAssignments([.. movie], defaultWindow, durations.GetValueOrDefault(movie.Key));
        }

        if (changed)
        {
            await db.SaveChangesAsync(ct);
        }
        await transaction.CommitAsync(ct);
    }

    private static bool ApplyAssignments(List<Models.MovieApex> apexes, ApexWindow defaultWindow, double? durationSeconds)
    {
        if (apexes.Count == 0) return false;

        var leaders = ApexRanges.ComputeGroupAssignments(
                apexes.Select(a => new ApexGroupInput(a.Id, a.Seconds, ApexRanges.Resolve(a.LeadInSeconds, a.TailSeconds, defaultWindow), a.GroupWithPrevious)),
                durationSeconds)
            .ToDictionary(x => x.Id, x => x.GroupLeaderId);

        var changed = false;
        foreach (var apex in apexes)
        {
            var leaderId = leaders[apex.Id];
            if (apex.GroupLeaderId != leaderId)
            {
                apex.GroupLeaderId = leaderId;
                changed = true;
            }
        }
        return changed;
    }
}
