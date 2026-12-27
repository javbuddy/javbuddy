using Javbuddy.Data;
using Javbuddy.Services.Actors;
using Javbuddy.Services.Scenes;
using Microsoft.EntityFrameworkCore;

namespace Javbuddy.Services.Statistics;

/// <summary>What the Actors tab shows. Placeholders aren't known actors, so none of it counts them.</summary>
/// <param name="AgeAtRelease">An actor's age when each of their movies came out: a movie counts once for each of its actors.</param>
/// <param name="ByMovieCount">How many actors have one, a few or many movies.</param>
public sealed record ActorStatistics(
    TopActors Top,
    IReadOnlyList<RangeStat> AgeAtRelease,
    IReadOnlyList<RangeStat> Height,
    IReadOnlyList<CupSizeStat> CupSize,
    IReadOnlyList<StatRow> ByMovieCount);

/// <summary>How many values are from <paramref name="Min"/> to <paramref name="Max"/>, where null is no limit.</summary>
public sealed record RangeStat(string Label, int Count, int? Min, int? Max);

/// <param name="Sizes">The sizes counted: more than one for "H+".</param>
public sealed record CupSizeStat(string Label, int Count, IReadOnlyList<string> Sizes);

/// <summary>The actors with the most of each. A movie counts in full for each of its actors, a highlight or apex only for
/// the ones it is about.</summary>
/// <param name="ByMovies">Wanted movies included.</param>
/// <param name="ByRuntime">In seconds, over the movies with a file.</param>
/// <param name="BySize">In bytes, all versions of a movie together.</param>
public sealed record TopActors(
    IReadOnlyList<ActorStat> ByMovies,
    IReadOnlyList<ActorStat> ByRuntime,
    IReadOnlyList<ActorStat> BySize,
    IReadOnlyList<ActorStat> ByApexes,
    IReadOnlyList<ActorStat> ByHighlights);

/// <param name="ImageVersion">For the address of the actor's photo, or null when there is none.</param>
public sealed record ActorStat(int Id, string Name, long? ImageVersion, double Value);

public sealed partial class LibraryStatisticsService
{
    private const int MaxAge = 100;

    private sealed record ActorValue(int ActorId, double Value);

    private async Task<ActorStatistics> ComputeActorsAsync(AppDbContext db, CancellationToken ct)
    {
        var totals = await db.MovieActors.AsNoTracking()
            .Where(ma => ma.Actor.PlaceholderMovieId == null)
            .Select(ma => new
            {
                ma.ActorId,
                Seconds = ma.Movie.LocalFileSizeBytes == null ? 0 : ma.Movie.MediaDurationSeconds ?? 0,
                Bytes = ma.Movie.LocalFileSizeBytes ?? 0,
            })
            .GroupBy(ma => ma.ActorId)
            .Select(g => new { ActorId = g.Key, Movies = g.Count(), Seconds = g.Sum(ma => ma.Seconds), Bytes = g.Sum(ma => ma.Bytes) })
            .ToListAsync(ct);

        var top = await LoadTopActorsAsync(
            db,
            Top(totals.Select(t => new ActorValue(t.ActorId, t.Movies))),
            Top(totals.Select(t => new ActorValue(t.ActorId, t.Seconds))),
            Top(totals.Select(t => new ActorValue(t.ActorId, t.Bytes))),
            await TopByClipsAsync(db, ClipRollupQueries.ApexActors(db), ct),
            await TopByClipsAsync(db, ClipRollupQueries.HighlightActors(db), ct),
            ct);

        var bodies = await db.Actors.AsNoTracking()
            .Where(a => a.PlaceholderMovieId == null)
            .Select(a => new
            {
                a.HeightCm,
                // The current one, as the actor's page has it.
                CupSize = a.CupSizePeriods.OrderByDescending(p => p.EffectiveFrom).Select(p => p.CupSize).FirstOrDefault() ?? a.CupSize,
            })
            .Where(a => a.HeightCm != null || a.CupSize != null)
            .ToListAsync(ct);

        return new ActorStatistics(
            top,
            await ComputeAgeAtReleaseAsync(db, ct),
            CountRanges([(null, 149), (150, 154), (155, 159), (160, 164), (165, 169), (170, null)], bodies.Where(b => b.HeightCm > 0).Select(b => b.HeightCm!.Value)),
            CountCupSizes(bodies.Select(b => ActorPhysicalAttributesHelper.NormalizeCupSize(b.CupSize))),
            [
                new("One movie", totals.Count(t => t.Movies == 1)),
                new("Two to four", totals.Count(t => t.Movies is >= 2 and <= 4)),
                new("Five or more", totals.Count(t => t.Movies >= 5)),
            ]);
    }

    // Equal values go by id, so the list is stable.
    private static List<ActorValue> Top(IEnumerable<ActorValue> actors) =>
        [.. actors.Where(a => a.Value > 0).OrderByDescending(a => a.Value).ThenBy(a => a.ActorId).Take(TopCount)];

    private static async Task<List<ActorValue>> TopByClipsAsync(AppDbContext db, IQueryable<OwnerActor> clipActors, CancellationToken ct) =>
        [.. (await clipActors
                .GroupBy(c => c.ActorId)
                .Select(g => new { ActorId = g.Key, Count = g.Count() })
                // Dropped before the cut, so a placeholder never takes a place in the list.
                .Join(db.Actors.Where(a => a.PlaceholderMovieId == null), r => r.ActorId, a => a.Id, (r, _) => r)
                .OrderByDescending(r => r.Count).ThenBy(r => r.ActorId)
                .Take(TopCount)
                .ToListAsync(ct))
            .Select(r => new ActorValue(r.ActorId, r.Count))];

    private static async Task<TopActors> LoadTopActorsAsync(
        AppDbContext db, List<ActorValue> movies, List<ActorValue> runtime, List<ActorValue> size, List<ActorValue> apexes, List<ActorValue> highlights, CancellationToken ct)
    {
        var named = await NameActorsAsync(db, [movies, runtime, size, apexes, highlights], ct);
        return new TopActors(named[0], named[1], named[2], named[3], named[4]);
    }

    /// <summary>The lists with each actor's name and photo.</summary>
    private static async Task<List<IReadOnlyList<ActorStat>>> NameActorsAsync(AppDbContext db, IReadOnlyList<List<ActorValue>> lists, CancellationToken ct)
    {
        var ids = lists.SelectMany(list => list).Select(a => a.ActorId).Distinct().ToList();
        var actors = await db.Actors.AsNoTracking()
            .Where(a => ids.Contains(a.Id))
            .Select(a => new
            {
                a.Id,
                a.FirstName,
                a.LastName,
                ImageUpdatedAt = db.ActorImages.Where(i => i.ActorId == a.Id && i.Variant == "thumb").Select(i => (DateTime?)i.UpdatedAt).FirstOrDefault(),
            })
            .ToDictionaryAsync(a => a.Id, ct);

        return [.. lists.Select(Named)];

        // An actor deleted between the queries is left out.
        IReadOnlyList<ActorStat> Named(List<ActorValue> list) =>
            [.. list.Where(a => actors.ContainsKey(a.ActorId)).Select(a =>
            {
                var actor = actors[a.ActorId];
                return new ActorStat(actor.Id, ActorDisplayName.Format(actor.FirstName, actor.LastName), actor.ImageUpdatedAt?.Ticks, a.Value);
            })];
    }

    private async Task<IReadOnlyList<RangeStat>> ComputeAgeAtReleaseAsync(AppDbContext db, CancellationToken ct)
    {
        // The ages are worked out here: the date arithmetic is slow in SQLite.
        var releases = await Released(db.Movies.AsNoTracking())
            .SelectMany(m => m.MovieActors, (m, ma) => new { m.MetaReleaseDate, ma.Actor.BirthDate, ma.Actor.PlaceholderMovieId })
            .Where(r => r.PlaceholderMovieId == null && r.BirthDate != null)
            .Select(r => new { Birth = r.BirthDate!.Value, Release = r.MetaReleaseDate!.Value })
            .ToListAsync(ct);
        return CountRanges(
            [(ActorPhysicalAttributesHelper.MinimumActorAge, 19), (20, 24), (25, 29), (30, 34), (35, 39), (40, 44), (45, null)],
            // One of the two dates is wrong when they give an age outside these.
            releases.Select(r => ActorPhysicalAttributesHelper.CalculateAge(r.Birth, DateOnly.FromDateTime(r.Release)))
                .OfType<int>().Where(age => age is >= ActorPhysicalAttributesHelper.MinimumActorAge and <= MaxAge));
    }

    private static List<RangeStat> CountRanges(IEnumerable<(int? Min, int? Max)> ranges, IEnumerable<int> values)
    {
        var counts = values.CountBy(v => v).ToList();
        return [.. ranges.Select(r => new RangeStat(
            r.Min is null ? $"<{r.Max + 1}" : r.Max is null ? $"{r.Min}+" : $"{r.Min}–{r.Max}",
            counts.Where(c => (r.Min is null || c.Key >= r.Min) && (r.Max is null || c.Key <= r.Max)).Sum(c => c.Value),
            r.Min,
            r.Max))];
    }

    private static List<CupSizeStat> CountCupSizes(IEnumerable<string?> cupSizes)
    {
        var groups = cupSizes
            .Where(cup => cup is [>= 'A' and <= 'Z']) // anything else is not a cup size
            .ToLookup(cup => cup![0] < 'H' ? cup : "H+", cup => cup!);
        return [.. new[] { "A", "B", "C", "D", "E", "F", "G", "H+" }
            .Select(g => new CupSizeStat(g, groups[g].Count(), [.. groups[g].Distinct().Order(StringComparer.Ordinal)]))];
    }
}
