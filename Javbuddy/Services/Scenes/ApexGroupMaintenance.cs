using Javbuddy.Data;
using Microsoft.EntityFrameworkCore;

namespace Javbuddy.Services.Scenes;

/// <summary>Keeps <c>MovieApex.GroupWithPrevious</c> and <c>MovieApex.GroupLeaderId</c> in step with effective
/// playback-window overlaps whenever a movie's apexes or the default apex window change.</summary>
internal static class ApexGroupMaintenance
{
    public static async Task RecomputeMovieAsync(AppDbContext db, int movieId, ApexWindow defaultWindow, CancellationToken ct)
    {
        var duration = await db.Movies
            .Where(m => m.Id == movieId)
            .Select(m => m.MediaDurationSeconds)
            .FirstOrDefaultAsync(ct);

        var apexes = await db.MovieApexes
            .Where(a => a.MovieId == movieId)
            .OrderBy(a => a.Seconds).ThenBy(a => a.Id)
            .ToListAsync(ct);

        if (ApplyAssignments(apexes, defaultWindow, duration))
        {
            await db.SaveChangesAsync(ct);
        }
    }

    public static async Task RecomputeAllGroupedMoviesAsync(AppDbContext db, ApexWindow defaultWindow, CancellationToken ct)
    {
        var movieIds = await db.MovieApexes
            .Where(a => a.GroupWithPrevious || a.GroupLeaderId != null)
            .Select(a => a.MovieId)
            .Distinct()
            .ToListAsync(ct);
        if (movieIds.Count == 0) return;

        var durations = await db.Movies
            .Where(m => movieIds.Contains(m.Id))
            .Select(m => new { m.Id, m.MediaDurationSeconds })
            .ToDictionaryAsync(m => m.Id, m => m.MediaDurationSeconds, ct);

        var apexes = await db.MovieApexes
            .Where(a => movieIds.Contains(a.MovieId))
            .OrderBy(a => a.MovieId).ThenBy(a => a.Seconds).ThenBy(a => a.Id)
            .ToListAsync(ct);

        var changed = false;
        foreach (var group in apexes.GroupBy(a => a.MovieId))
        {
            if (ApplyAssignments(group.ToList(), defaultWindow, durations.GetValueOrDefault(group.Key)))
            {
                changed = true;
            }
        }

        if (changed)
        {
            await db.SaveChangesAsync(ct);
        }
    }

    private static bool ApplyAssignments(List<Models.MovieApex> apexes, ApexWindow defaultWindow, double? durationSeconds)
    {
        if (apexes.Count == 0) return false;

        var inputs = apexes
            .Select(a => new ApexGroupInput(a.Id, a.Seconds, ApexRanges.Resolve(a.LeadInSeconds, a.TailSeconds, defaultWindow), a.GroupWithPrevious))
            .ToList();
        var assignments = ApexRanges.ComputeGroupAssignments(inputs, durationSeconds)
            .ToDictionary(x => x.Id);

        var changed = false;
        foreach (var apex in apexes)
        {
            var next = assignments[apex.Id];
            if (apex.GroupWithPrevious != next.GroupWithPrevious)
            {
                apex.GroupWithPrevious = next.GroupWithPrevious;
                changed = true;
            }
            if (apex.GroupLeaderId != next.GroupLeaderId)
            {
                apex.GroupLeaderId = next.GroupLeaderId;
                changed = true;
            }
        }

        return changed;
    }
}
