using Javbuddy.Data;
using Javbuddy.Services.Actors;
using Microsoft.EntityFrameworkCore;

namespace Javbuddy.Services.Statistics;

public sealed record ActorStatistics(IReadOnlyList<StatRow> TopActors);

public sealed partial class LibraryStatisticsService
{
    private static async Task<ActorStatistics> ComputeActorsAsync(AppDbContext db, CancellationToken ct)
    {
        // Counted by id over the link table alone, which is much cheaper on Postgres than grouping by the joined names.
        // Equal counts go by id, so the list is stable. A placeholder isn't a known actor, so it is dropped before the
        // cut and never takes a place in the list.
        var topActors = await db.MovieActors.AsNoTracking()
            .GroupBy(ma => ma.ActorId)
            .Select(g => new { ActorId = g.Key, Count = g.Count() })
            .Join(db.Actors.Where(a => a.PlaceholderMovieId == null), r => r.ActorId, a => a.Id, (r, a) => new { r.ActorId, r.Count, a.FirstName, a.LastName })
            .OrderByDescending(r => r.Count).ThenBy(r => r.ActorId)
            .Take(TopCount)
            .ToListAsync(ct);

        return new ActorStatistics([.. topActors.Select(a => new StatRow(ActorDisplayName.Format(a.FirstName, a.LastName), a.Count))]);
    }
}
