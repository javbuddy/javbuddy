using Javbuddy.Data;
using Javbuddy.Models;
using Microsoft.EntityFrameworkCore;

namespace Javbuddy.Services.Movies;

/// <summary>An actress on a movie: her row plus that movie's release date, which decides her age.</summary>
public sealed class ActorAppearance
{
    public Actor Actor { get; init; } = null!;
    public DateTime? Release { get; init; }
}

/// <summary>The cup sizes and range bounds the Actress Attributes filter can offer for a set of appearances.
/// Scalar projections, not entity DISTINCTs: this runs on every filter click.</summary>
public static class ActorAttributeOptionsQuery
{
    public static IQueryable<ActorAppearance> ForMovies(AppDbContext db) =>
        db.MovieActors.Select(ma => new ActorAppearance { Actor = ma.Actor, Release = ma.Movie.MetaReleaseDate });

    public static async Task<ActorAttributeOptions> LoadAsync(AppDbContext db, IQueryable<ActorAppearance> appearances, DateOnly today, CancellationToken ct)
    {
        // The cup each actress had on the release date, as MovieFilterPredicates resolves it. Few have more than one, and
        // looking it up for every appearance was most of this query's time, so everyone else's comes straight from the actor's row.
        var ownCups = db.Actors
            .Where(a => !a.CupSizePeriods.Any() && appearances.Any(x => x.Actor.Id == a.Id))
            .Select(a => a.CupSize);
        var cupsOnRelease = appearances
            .Where(a => a.Actor.CupSizePeriods.Any())
            .Select(a => a.Actor.CupSizePeriods
                .Where(p => a.Release != null && p.EffectiveFrom <= a.Release)
                .OrderByDescending(p => p.EffectiveFrom)
                .Select(p => p.CupSize)
                .FirstOrDefault() ?? a.Actor.CupSize);
        var cupSizes = (await ownCups.Union(cupsOnRelease)
                .Where(c => c != null && c.Trim() != "")
                .Select(c => c!.Trim().ToUpper())
                .Distinct()
                .ToListAsync(ct))
            .OrderBy(c => c.Length).ThenBy(c => c, StringComparer.Ordinal)
            .ToList();

        // One aggregate (this runs on every filter click). An actor's youngest and oldest ages are those on her first and
        // last release, so the date arithmetic, most of the time on SQLite, runs once per actor instead of once per
        // appearance. Ages are exact ages on release, the same arithmetic as MovieFilterPredicates, so the slider never
        // offers an age nobody had.
        var todayDate = today.ToDateTime(TimeOnly.MinValue);
        // Grouped by the joined actor's id: by the cast link's, SQLite looks up every movie before it checks which links count
        // for the Apexes filter.
        var careers = appearances
            .GroupBy(a => a.Actor.Id)
            .Select(g => new { ActorId = g.Key, First = g.Min(a => a.Release ?? todayDate), Last = g.Max(a => a.Release ?? todayDate) });
        // GroupBy(_ => 1) yields at most one row; reading it client-side avoids EF's "First without OrderBy" warning.
        var totals = (await careers
            .Join(db.Actors, c => c.ActorId, a => a.Id, (c, a) => new
            {
                a.HeightCm,
                a.Bust,
                a.Waist,
                a.Hips,
                Youngest = a.BirthDate == null ? (int?)null :
                    c.First.Year - a.BirthDate.Value.Year - ((c.First.Month < a.BirthDate.Value.Month || (c.First.Month == a.BirthDate.Value.Month && c.First.Day < a.BirthDate.Value.Day)) ? 1 : 0),
                Oldest = a.BirthDate == null ? (int?)null :
                    c.Last.Year - a.BirthDate.Value.Year - ((c.Last.Month < a.BirthDate.Value.Month || (c.Last.Month == a.BirthDate.Value.Month && c.Last.Day < a.BirthDate.Value.Day)) ? 1 : 0),
            })
            .GroupBy(_ => 1)
            .Select(g => new
            {
                HeightMin = g.Min(a => a.HeightCm),
                HeightMax = g.Max(a => a.HeightCm),
                BustMin = g.Min(a => a.Bust),
                BustMax = g.Max(a => a.Bust),
                WaistMin = g.Min(a => a.Waist),
                WaistMax = g.Max(a => a.Waist),
                HipsMin = g.Min(a => a.Hips),
                HipsMax = g.Max(a => a.Hips),
                AgeMin = g.Min(a => a.Youngest),
                AgeMax = g.Max(a => a.Oldest),
            })
            .ToListAsync(ct)).SingleOrDefault();

        var hasTransgender = await appearances.AnyAsync(a => a.Actor.IsTransgender, ct);

        return new ActorAttributeOptions
        {
            Transgender = hasTransgender,
            CupSizes = cupSizes,
            Height = Bounds(totals?.HeightMin, totals?.HeightMax),
            Bust = Bounds(totals?.BustMin, totals?.BustMax),
            Waist = Bounds(totals?.WaistMin, totals?.WaistMax),
            Hips = Bounds(totals?.HipsMin, totals?.HipsMax),
            Age = Bounds(totals?.AgeMin, totals?.AgeMax),
        };
    }

    private static RangeBounds? Bounds(int? min, int? max) => min is { } lo && max is { } hi ? new RangeBounds(lo, hi) : null;
}
