using Javbuddy.Data;
using Javbuddy.Services.Tags;
using Microsoft.EntityFrameworkCore;

namespace Javbuddy.Services.Statistics;

public sealed record SceneStatistics(IReadOnlyList<TagStat> TopTags);

/// <summary>How often a tag is used. <paramref name="Label"/> shows a subtag with its parent; <paramref name="Name"/> is
/// what the Movies page filters by.</summary>
public sealed record TagStat(string Name, string Label, int Count);

public sealed partial class LibraryStatisticsService
{
    private static async Task<SceneStatistics> ComputeScenesAsync(AppDbContext db, CancellationToken ct)
    {
        // Counted by id over the link table alone, which is much cheaper on Postgres than grouping by the joined names;
        // only the rows that make the list look up their names. Equal counts go by id, so the list is stable.
        var topTags = await db.MovieTags.AsNoTracking()
            .GroupBy(mt => mt.TagId)
            .Select(g => new { TagId = g.Key, Count = g.Count() })
            .OrderByDescending(r => r.Count).ThenBy(r => r.TagId)
            .Take(TopCount)
            .Join(db.Tags, r => r.TagId, t => t.Id, (r, t) => new { r.TagId, r.Count, t.Name, ParentName = t.ParentTag != null ? t.ParentTag.Name : null })
            .OrderByDescending(r => r.Count).ThenBy(r => r.TagId)
            .ToListAsync(ct);

        return new SceneStatistics([.. topTags.Select(t => new TagStat(t.Name, TagLabel.Format(t.ParentName, t.Name), t.Count))]);
    }
}
