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
    IReadOnlyList<StatRow> AgeAtRelease,
    IReadOnlyList<StatRow> Height,
    IReadOnlyList<StatRow> CupSize,
    IReadOnlyList<StatRow> ByMovieCount);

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
            CountPer(["<150", "150–154", "155–159", "160–164", "165–169", "170+"], bodies.Select(b => HeightGroup(b.HeightCm))),
            CountPer(["A", "B", "C", "D", "E", "F", "G", "H+"], bodies.Select(b => CupSizeGroup(b.CupSize))),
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
        var ids = new[] { movies, runtime, size, apexes, highlights }.SelectMany(list => list).Select(a => a.ActorId).Distinct().ToList();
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

        return new TopActors(Named(movies), Named(runtime), Named(size), Named(apexes), Named(highlights));

        // An actor deleted between the queries is left out.
        List<ActorStat> Named(List<ActorValue> list) =>
            [.. list.Where(a => actors.ContainsKey(a.ActorId)).Select(a =>
            {
                var actor = actors[a.ActorId];
                return new ActorStat(actor.Id, ActorDisplayName.Format(actor.FirstName, actor.LastName), actor.ImageUpdatedAt?.Ticks, a.Value);
            })];
    }

    private async Task<IReadOnlyList<StatRow>> ComputeAgeAtReleaseAsync(AppDbContext db, CancellationToken ct)
    {
        // The ages are worked out here: the date arithmetic is slow in SQLite.
        var releases = await Released(db.Movies.AsNoTracking())
            .SelectMany(m => m.MovieActors, (m, ma) => new { m.MetaReleaseDate, ma.Actor.BirthDate, ma.Actor.PlaceholderMovieId })
            .Where(r => r.PlaceholderMovieId == null && r.BirthDate != null)
            .Select(r => new { Birth = r.BirthDate!.Value, Release = r.MetaReleaseDate!.Value })
            .ToListAsync(ct);
        return CountPer(
            ["18–19", "20–24", "25–29", "30–34", "35–39", "40–44", "45+"],
            releases.Select(r => AgeGroup(ActorPhysicalAttributesHelper.CalculateAge(r.Birth, DateOnly.FromDateTime(r.Release)))));
    }

    // One of the two dates is wrong when they give an age outside these.
    private static string? AgeGroup(int? age) => age switch
    {
        null or < ActorPhysicalAttributesHelper.MinimumActorAge or > MaxAge => null,
        < 20 => "18–19",
        >= 45 => "45+",
        { } years => FiveFrom(years),
    };

    private static string? HeightGroup(int? cm) => cm switch
    {
        null or <= 0 => null,
        < 150 => "<150",
        >= 170 => "170+",
        { } height => FiveFrom(height),
    };

    private static string FiveFrom(int value) => $"{value - value % 5}–{value - value % 5 + 4}";

    private static string? CupSizeGroup(string? cupSize) => ActorPhysicalAttributesHelper.NormalizeCupSize(cupSize) switch
    {
        [>= 'A' and < 'H'] and var cup => cup,
        [>= 'H' and <= 'Z'] => "H+",
        _ => null, // not a cup size
    };

    /// <summary>How many of <paramref name="values"/> are in each group; null is in none.</summary>
    private static List<StatRow> CountPer(IEnumerable<string> groups, IEnumerable<string?> values)
    {
        var counts = values.OfType<string>().CountBy(v => v).ToDictionary();
        return [.. groups.Select(g => new StatRow(g, counts.GetValueOrDefault(g)))];
    }
}
