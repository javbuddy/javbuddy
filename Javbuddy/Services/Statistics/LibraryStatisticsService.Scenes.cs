using Javbuddy.Data;
using Javbuddy.Services.Scenes;
using Javbuddy.Services.Tags;
using Microsoft.EntityFrameworkCore;

namespace Javbuddy.Services.Statistics;

/// <summary>What the Scenes tab shows. An average of nothing is null.</summary>
/// <param name="AverageSceneSeconds">Over the scenes whose end is known: their own, the next scene's start or the movie's.</param>
/// <param name="ScenesPerMovie">Over the movies with scenes.</param>
/// <param name="ApexesPerHour">Over the movies with apexes and a usable length (<see cref="SpaceHogs.MinMinutes"/>).</param>
/// <param name="ApexPositions">How many apexes fall in each twentieth of their movie, where its length is usable.</param>
/// <param name="TagPairs">The two tags most movies have both of.</param>
public sealed record SceneStatistics(
    double? AverageSceneSeconds,
    double? ScenesPerMovie,
    double? AverageHighlightSeconds,
    double? ApexesPerHour,
    IReadOnlyList<int> ApexPositions,
    ApexMovies ApexMovies,
    TopTags TopTags,
    IReadOnlyList<StatRow> TagPairs);

/// <summary>The movies with the most apexes.</summary>
/// <param name="PerHour">Per hour of the movie's length. Movies without a usable one aren't in it.</param>
public sealed record ApexMovies(IReadOnlyList<ApexMovie> Total, IReadOnlyList<ApexMovie> PerHour);

public sealed record ApexMovie(int Id, string Code, double Apexes);

/// <summary>The most used tags. A scene or highlight has its own tags, those passed down to it and those of the clips
/// inside it. A subtag doesn't count for its parent, unlike in the filters of the Movies and Scenes pages.</summary>
public sealed record TopTags(IReadOnlyList<TagStat> OnMovies, IReadOnlyList<TagStat> OnScenes, IReadOnlyList<TagStat> OnHighlights);

/// <summary>How often a tag is used. <paramref name="Label"/> shows a subtag with its parent; <paramref name="Name"/> is
/// what the Movies page filters by.</summary>
public sealed record TagStat(string Name, string Label, int Count);

public sealed partial class LibraryStatisticsService
{
    private const int ApexPositionCount = 20;

    private static async Task<SceneStatistics> ComputeScenesAsync(AppDbContext db, CancellationToken ct)
    {
        var scenes = await db.Scenes.CountAsync(ct);
        var moviesWithScenes = await db.Scenes.Select(s => s.MovieId).Distinct().CountAsync(ct);

        var apexMovies = await db.MovieApexes.AsNoTracking()
            .GroupBy(a => a.MovieId)
            .Select(g => new { MovieId = g.Key, Apexes = g.Count() })
            .Join(db.Movies, a => a.MovieId, m => m.Id, (a, m) => new { m.Id, m.Code, a.Apexes, m.MediaDurationSeconds })
            .ToListAsync(ct);
        var timed = apexMovies
            .Where(m => m.MediaDurationSeconds >= SpaceHogs.MinMinutes * 60)
            .Select(m => new { m.Id, m.Code, m.Apexes, Hours = m.MediaDurationSeconds!.Value / 3600 })
            .ToList();

        return new SceneStatistics(
            await AverageSceneSecondsAsync(db, ct),
            moviesWithScenes == 0 ? null : (double)scenes / moviesWithScenes,
            await db.MovieHighlights.Where(h => h.EndSeconds > h.StartSeconds).AverageAsync(h => (double?)(h.EndSeconds - h.StartSeconds), ct),
            timed.Count == 0 ? null : timed.Sum(m => m.Apexes) / timed.Sum(m => m.Hours),
            await ComputeApexPositionsAsync(db, ct),
            new ApexMovies(
                [.. apexMovies.OrderByDescending(m => m.Apexes).ThenBy(m => m.Id).Take(TopCount).Select(m => new ApexMovie(m.Id, m.Code, m.Apexes))],
                [.. timed.OrderByDescending(m => m.Apexes / m.Hours).ThenBy(m => m.Id).Take(TopCount).Select(m => new ApexMovie(m.Id, m.Code, m.Apexes / m.Hours))]),
            new TopTags(
                await TopTagsAsync(db, db.MovieTags.Select(mt => mt.TagId), ct),
                await TopTagsAsync(db, OncePerOwner(ClipRollupQueries.SceneTags(db)), ct),
                await TopTagsAsync(db, OncePerOwner(ClipRollupQueries.HighlightTags(db)), ct)),
            await ComputeTagPairsAsync(db, ct));
    }

    // The same end as SceneRanges.ResolveEffectiveRanges gives a scene (no two start at the same time).
    private static async Task<double?> AverageSceneSecondsAsync(AppDbContext db, CancellationToken ct) =>
        await db.Scenes
            .Select(s => new
            {
                s.StartSeconds,
                End = s.EndSeconds
                    ?? db.Scenes.Where(next => next.MovieId == s.MovieId && next.StartSeconds > s.StartSeconds).Min(next => (double?)next.StartSeconds)
                    ?? s.Movie.MediaDurationSeconds,
            })
            .Where(s => s.End > s.StartSeconds)
            .AverageAsync(s => s.End - s.StartSeconds, ct);

    private static async Task<IReadOnlyList<int>> ComputeApexPositionsAsync(AppDbContext db, CancellationToken ct)
    {
        var apexes = await db.MovieApexes.AsNoTracking()
            .Where(a => a.Movie.MediaDurationSeconds >= SpaceHogs.MinMinutes * 60)
            .Select(a => new { a.Seconds, Length = a.Movie.MediaDurationSeconds!.Value })
            .ToListAsync(ct);
        var positions = new int[ApexPositionCount];
        // One at the very end, or past it since the file was replaced by a shorter one, is in the last part.
        foreach (var apex in apexes) positions[(int)Math.Clamp(apex.Seconds * ApexPositionCount / apex.Length, 0, ApexPositionCount - 1)]++;
        return positions;
    }

    private static IQueryable<int> OncePerOwner(IQueryable<OwnerTag> tags) =>
        tags.Select(t => new { t.OwnerId, t.TagId }).Distinct().Select(t => t.TagId);

    /// <param name="uses">The tag's id, once for each use.</param>
    private static async Task<IReadOnlyList<TagStat>> TopTagsAsync(AppDbContext db, IQueryable<int> uses, CancellationToken ct)
    {
        // Counted by id over the link table alone, which is much cheaper on Postgres than grouping by the joined names;
        // only the rows that make the list look up their names. Equal counts go by id, so the list is stable.
        var top = await uses
            .GroupBy(id => id)
            .Select(g => new { TagId = g.Key, Count = g.Count() })
            .OrderByDescending(r => r.Count).ThenBy(r => r.TagId)
            .Take(TopCount)
            .Join(db.Tags, r => r.TagId, t => t.Id, (r, t) => new { r.TagId, r.Count, t.Name, ParentName = t.ParentTag != null ? t.ParentTag.Name : null })
            .OrderByDescending(r => r.Count).ThenBy(r => r.TagId)
            .ToListAsync(ct);
        return [.. top.Select(t => new TagStat(t.Name, TagLabel.Format(t.ParentName, t.Name), t.Count))];
    }

    // Counted here rather than with a self-join in SQL, which takes several times as long on both providers.
    private static async Task<IReadOnlyList<StatRow>> ComputeTagPairsAsync(AppDbContext db, CancellationToken ct)
    {
        var links = await db.MovieTags.AsNoTracking().Select(mt => new { mt.MovieId, mt.TagId }).ToListAsync(ct);
        var tags = await db.Tags.AsNoTracking()
            .Select(t => new { t.Id, t.Name, t.ParentTagId, ParentName = t.ParentTag != null ? t.ParentTag.Name : null })
            .ToDictionaryAsync(t => t.Id, ct);

        // One tag at a time, keeping only the best so far: a big library can have a million different pairs.
        var tagsByMovie = links.ToLookup(l => l.MovieId, l => l.TagId);
        List<(int First, int Second, int Movies)> top = [];
        foreach (var movies in links.GroupBy(l => l.TagId, l => l.MovieId))
        {
            // A tag deleted between the queries is left out.
            if (!tags.TryGetValue(movies.Key, out var first)) continue;
            var together = new Dictionary<int, int>();
            foreach (var movieId in movies)
            {
                foreach (var tagId in tagsByMovie[movieId])
                {
                    // Each pair once, from its lower id.
                    if (tagId > first.Id) together[tagId] = together.GetValueOrDefault(tagId) + 1;
                }
            }
            top = [.. together
                // A tag with its own subtag says nothing.
                .Where(t => tags.TryGetValue(t.Key, out var second) && first.ParentTagId != second.Id && second.ParentTagId != first.Id)
                .Select(t => (First: first.Id, Second: t.Key, Movies: t.Value))
                .Concat(top)
                .OrderByDescending(p => p.Movies).ThenBy(p => p.First).ThenBy(p => p.Second)
                .Take(TopCount)];
        }
        return [.. top.Select(p => new StatRow(string.Join(" + ", new[] { Label(p.First), Label(p.Second) }.Order(StringComparer.OrdinalIgnoreCase)), p.Movies))];

        string Label(int tagId) => TagLabel.Format(tags[tagId].ParentName, tags[tagId].Name);
    }
}
