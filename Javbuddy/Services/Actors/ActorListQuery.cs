using System.Linq.Expressions;
using Javbuddy.Data;
using Javbuddy.Models;
using Javbuddy.Services.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace Javbuddy.Services.Actors;

// Saved in the Actors page's view-state cookie as their integer values, so only ever append.
public enum ActorMovieFilter { All, HasMovies, NoMovies }
public enum ActorPhotoFilter { All, HasPhoto, MissingPhoto }
public enum ActorImageFilter { All, HasImages, NoImages }
public enum ActorStatusFilter { All, ActiveOnly, RetiredOnly }
public enum ActorTransgenderFilter { All, TransgenderOnly, Exclude }

/// <summary>What the Actors list shows: its filters and sort order, resolved (a height range already measured against the
/// library's bounds, or null for no limit). Filtering, sorting and paging all happen in SQL (<see cref="ActorListQueries"/>).
/// The defaults list every identified actor by name.</summary>
public sealed record ActorListQuery
{
    /// <summary>The sort fields <see cref="SortField"/> understands; anything else sorts by name.</summary>
    public static readonly string[] SortFields = ["name", "movie_count", "owned", "missing", "image_count", "censored", "uncensored", "decensored", "recent", "favorites", "age", "height", "cup_size"];

    public string? Text { get; init; }
    public ActorMovieFilter Movies { get; init; }
    public ActorPhotoFilter Photo { get; init; }
    public ActorImageFilter Images { get; init; }
    public ActorStatusFilter Status { get; init; }
    public ActorTransgenderFilter Transgender { get; init; }

    /// <summary>Keeps actors with at least one movie of any of these types; empty means no filtering.</summary>
    public IReadOnlyCollection<MovieContentType> ContentTypes { get; init; } = [];

    /// <summary>Drops actors with any movie of these types.</summary>
    public IReadOnlyCollection<MovieContentType> ExcludedContentTypes { get; init; } = [];

    public bool JellyfinLinkedOnly { get; init; }
    public bool FavoritesOnly { get; init; }
    public bool NoMetadataOnly { get; init; }
    public bool MissingMoviesOnly { get; init; }

    /// <summary>Includes unidentified placeholders, which the list hides otherwise.</summary>
    public bool ShowUnidentified { get; init; }

    /// <summary>Keeps actors with one of these cup sizes (case ignored); empty means no filtering.</summary>
    public IReadOnlyCollection<string> CupSizes { get; init; } = [];

    public int? HeightMin { get; init; }
    public int? HeightMax { get; init; }
    public string SortField { get; init; } = "name";
    public bool SortDescending { get; init; }
}

/// <summary>The Actors page's counts that don't depend on its filters: the needs-attention chips, the height filter's
/// track and the cup sizes on offer, over the actors the list can show (unidentified ones only when asked for).</summary>
public sealed record ActorListFacets(
    int ActorCount,
    int IdentifiedCount,
    int NoPhoto,
    int NoMetadata,
    int NoMovies,
    int MissingMovies,
    (int Min, int Max)? HeightBounds,
    IReadOnlyList<string> CupSizes);

/// <summary>The Actors list as one SQL query: the filters, the sort and the paging are applied by the database, so only
/// the requested page's cards are loaded (<see cref="ActorService"/> builds them for the page's ids). The old in-memory
/// list is the reference its tests compare with. Three differences are inherent to doing it in SQL:
/// text ordering is the database's (ASCII case-insensitive binary order on SQLite, the collation on Postgres) where the
/// page used the culture's and the API ordinal case-insensitive; a text search folds case like SQLite's LIKE (ASCII
/// only); and a whitespace-only name part is recognised as blank by the database's trim (spaces) rather than C#'s.</summary>
public static class ActorListQueries
{
    // One row per actor with everything a filter or sort reads. The counts of a movie's cast links are only joined in
    // when the query needs them (a grouped pass over every cast link); otherwise they're zero.
    internal sealed class Row
    {
        public int Id { get; set; }
        public string DisplayName { get; set; } = "";
        public int? PlaceholderMovieId { get; set; }
        public bool IsFavorite { get; set; }
        public DateTime CreatedAt { get; set; }
        public string? JapaneseNameKanji { get; set; }
        public string? JapaneseNameKana { get; set; }
        public bool HasJellyfin { get; set; }
        public string? CupSize { get; set; }
        public DateTime? BirthDate { get; set; }
        public bool IsRetired { get; set; }
        public bool IsTransgender { get; set; }
        public int? HeightCm { get; set; }
        public int MovieCount { get; set; }
        public int OwnedCount { get; set; }
        public int CensoredCount { get; set; }
        public int UncensoredCount { get; set; }
        public int DecensoredCount { get; set; }
        public int ImageCount { get; set; }
        public bool HasImage { get; set; }
    }

    private static IQueryable<Row> Rows(AppDbContext db, bool withMovieCounts)
    {
        // The counts are read as nullable (not tested for a missing row): the database can't order or filter by a null check on a joined subquery.
        // Without the counts the join is to the actors themselves with zeros: a primary-key join, so the projection below
        // stays one query text for both.
        var movieCounts = withMovieCounts
            ? (from ma in db.MovieActors
               join m in db.Movies on ma.MovieId equals m.Id
               group m by ma.ActorId into movies
               select new
               {
                   ActorId = movies.Key,
                   MovieCount = movies.Count(),
                   OwnedCount = movies.Count(m => m.Status == MovieStatus.Got),
                   CensoredCount = movies.Count(m => m.ContentType == MovieContentType.Censored),
                   UncensoredCount = movies.Count(m => m.ContentType == MovieContentType.Uncensored),
                   DecensoredCount = movies.Count(m => m.ContentType == MovieContentType.Decensored),
               })
            : db.Actors.Select(a => new { ActorId = a.Id, MovieCount = 0, OwnedCount = 0, CensoredCount = 0, UncensoredCount = 0, DecensoredCount = 0 });
        var photoCounts = db.ActorPhotos.GroupBy(photo => photo.ActorId).Select(g => new { ActorId = g.Key, Count = g.Count() });
        // (ActorId, Variant) is unique, so the thumbnail join adds at most one row per actor.
        var thumbnails = db.ActorImages.Where(image => image.Variant == "thumb");

        return
            from a in db.Actors.AsNoTracking()
            join counts in movieCounts on a.Id equals counts.ActorId into countsJoin
            from counts in countsJoin.DefaultIfEmpty()
            join photoCount in photoCounts on a.Id equals photoCount.ActorId into photoJoin
            from photoCount in photoJoin.DefaultIfEmpty()
            join thumbnail in thumbnails on a.Id equals thumbnail.ActorId into thumbnailJoin
            from thumbnail in thumbnailJoin.DefaultIfEmpty()
            select new Row
            {
                Id = a.Id,
                // ActorDisplayName.For: a placeholder's label with its movie code in brackets, anyone else's "Last First".
                DisplayName = a.PlaceholderMovieId == null
                    ? (a.LastName == null || a.LastName.Trim() == "" ? a.FirstName ?? "" : a.LastName + " " + (a.FirstName ?? ""))
                    : (a.LastName == null || a.LastName.Trim() == "" ? a.FirstName ?? "" : (a.FirstName ?? "") + " (" + a.LastName + ")"),
                PlaceholderMovieId = a.PlaceholderMovieId,
                IsFavorite = a.IsFavorite,
                CreatedAt = a.CreatedAt,
                JapaneseNameKanji = a.JapaneseNameKanji,
                JapaneseNameKana = a.JapaneseNameKana,
                HasJellyfin = a.JellyfinPersonId != null && a.JellyfinPersonId.Trim() != "",
                CupSize = a.CupSize,
                BirthDate = a.BirthDate,
                IsRetired = a.IsRetired,
                IsTransgender = a.IsTransgender,
                HeightCm = a.HeightCm,
                MovieCount = (int?)counts.MovieCount ?? 0,
                OwnedCount = (int?)counts.OwnedCount ?? 0,
                CensoredCount = (int?)counts.CensoredCount ?? 0,
                UncensoredCount = (int?)counts.UncensoredCount ?? 0,
                DecensoredCount = (int?)counts.DecensoredCount ?? 0,
                ImageCount = (int?)photoCount.Count ?? 0,
                HasImage = thumbnail != null,
            };
    }

    private static bool NeedsMovieCounts(ActorListQuery q) =>
        q.Movies != ActorMovieFilter.All || q.ContentTypes.Count > 0 || q.ExcludedContentTypes.Count > 0 || q.MissingMoviesOnly
        || q.SortField is "movie_count" or "owned" or "missing" or "censored" or "uncensored" or "decensored";

    // Whether any of the types' counts (MovieContentType.Censored is also what an unknown type counts as, as ActorCardModel.CountOf does).
    private static Expression<Func<Row, bool>> HasMovieOfAny(IReadOnlyCollection<MovieContentType> types)
    {
        var uncensored = types.Contains(MovieContentType.Uncensored);
        var decensored = types.Contains(MovieContentType.Decensored);
        var censored = types.Any(t => t is not (MovieContentType.Uncensored or MovieContentType.Decensored));
        return r => (censored && r.CensoredCount > 0) || (uncensored && r.UncensoredCount > 0) || (decensored && r.DecensoredCount > 0);
    }

    // An OR of equalities rather than Contains over an array: a case-insensitive equality, which the cup column isn't on its own.
    private static Expression<Func<Row, bool>> CupSizeIn(IEnumerable<string> cups)
    {
        var row = Expression.Parameter(typeof(Row), "r");
        Expression body = Expression.Constant(false);
        foreach (var cup in cups)
        {
            body = Expression.OrElse(body, Expression.Equal(Expression.Call(typeof(DbText).GetMethod(nameof(DbText.NoCase))!, Expression.Property(row, nameof(Row.CupSize))), Expression.Constant(cup, typeof(string))));
        }
        return Expression.Lambda<Func<Row, bool>>(body, row);
    }

    private static IQueryable<Row> Filter(AppDbContext db, IQueryable<Row> rows, ActorListQuery q)
    {
        if (!q.ShowUnidentified) rows = rows.Where(r => r.PlaceholderMovieId == null);

        if (!string.IsNullOrWhiteSpace(q.Text))
        {
            // ActorSearch.MatchesCard: the display name, either Japanese name or an alias contains the term.
            var pattern = SqlLike.Contains(q.Text.Trim());
            const string esc = SqlLike.EscapeChar;
            rows = rows.Where(r => DbText.Like(r.DisplayName, pattern, esc)
                || (r.JapaneseNameKanji != null && DbText.Like(r.JapaneseNameKanji, pattern, esc))
                || (r.JapaneseNameKana != null && DbText.Like(r.JapaneseNameKana, pattern, esc))
                || db.ActorAliases.Any(al => al.ActorId == r.Id && DbText.Like(al.Name, pattern, esc)));
        }

        if (q.Movies == ActorMovieFilter.HasMovies) rows = rows.Where(r => r.MovieCount > 0);
        else if (q.Movies == ActorMovieFilter.NoMovies) rows = rows.Where(r => r.MovieCount == 0);

        if (q.Photo == ActorPhotoFilter.HasPhoto) rows = rows.Where(r => r.HasImage);
        else if (q.Photo == ActorPhotoFilter.MissingPhoto) rows = rows.Where(r => !r.HasImage);

        if (q.Images == ActorImageFilter.HasImages) rows = rows.Where(r => r.ImageCount > 0);
        else if (q.Images == ActorImageFilter.NoImages) rows = rows.Where(r => r.ImageCount == 0);

        if (q.ContentTypes.Count > 0) rows = rows.Where(HasMovieOfAny(q.ContentTypes));
        if (q.ExcludedContentTypes.Count > 0) rows = rows.Where(Not(HasMovieOfAny(q.ExcludedContentTypes)));

        if (q.JellyfinLinkedOnly) rows = rows.Where(r => r.HasJellyfin);
        if (q.FavoritesOnly) rows = rows.Where(r => r.IsFavorite);

        if (q.Status == ActorStatusFilter.ActiveOnly) rows = rows.Where(r => !r.IsRetired);
        else if (q.Status == ActorStatusFilter.RetiredOnly) rows = rows.Where(r => r.IsRetired);

        if (q.Transgender == ActorTransgenderFilter.TransgenderOnly) rows = rows.Where(r => r.IsTransgender);
        else if (q.Transgender == ActorTransgenderFilter.Exclude) rows = rows.Where(r => !r.IsTransgender);

        // ActorCardModel.HasMetadata: a birth date, a height or a cup size.
        if (q.NoMetadataOnly) rows = rows.Where(r => r.BirthDate == null && r.HeightCm == null && (r.CupSize == null || r.CupSize.Trim() == ""));
        // MissingCount: the movies that aren't owned.
        if (q.MissingMoviesOnly) rows = rows.Where(r => r.MovieCount - r.OwnedCount > 0);

        if (q.CupSizes.Count > 0) rows = rows.Where(CupSizeIn(q.CupSizes));

        if (q.HeightMin is { } min && q.HeightMax is { } max)
        {
            rows = rows.Where(r => r.HeightCm != null && r.HeightCm >= min && r.HeightCm <= max);
        }

        return rows;
    }

    private static Expression<Func<Row, bool>> Not(Expression<Func<Row, bool>> predicate) =>
        Expression.Lambda<Func<Row, bool>>(Expression.Not(predicate.Body), predicate.Parameters);

    private static IOrderedQueryable<Row> Order<TKey>(IQueryable<Row> rows, Expression<Func<Row, TKey>> key, bool descending) =>
        descending ? rows.OrderByDescending(key) : rows.OrderBy(key);

    private static IOrderedQueryable<Row> ThenOrder<TKey>(IOrderedQueryable<Row> rows, Expression<Func<Row, TKey>> key, bool descending) =>
        descending ? rows.ThenByDescending(key) : rows.ThenBy(key);

    // Every order ends in the id: a unique key, so a page boundary never repeats or drops an actor.
    private static IOrderedQueryable<Row> Ordered(IQueryable<Row> rows, ActorListQuery q, DateOnly today)
    {
        var desc = q.SortDescending;
        // DbText.NoCase: the name is a computed expression, which the database would otherwise compare case-sensitively.
        IOrderedQueryable<Row> ordered;
        switch (q.SortField)
        {
            case "name":
                return Order(rows, r => DbText.NoCase(r.DisplayName), desc).ThenBy(r => r.Id);
            case "movie_count": ordered = Order(rows, r => r.MovieCount, desc); break;
            case "image_count": ordered = Order(rows, r => r.ImageCount, desc); break;
            case "recent": ordered = Order(rows, r => r.CreatedAt, desc); break;
            case "favorites": ordered = Order(rows, r => r.IsFavorite, desc); break;
            case "censored": ordered = Order(rows, r => r.CensoredCount, desc); break;
            case "uncensored": ordered = Order(rows, r => r.UncensoredCount, desc); break;
            case "decensored": ordered = Order(rows, r => r.DecensoredCount, desc); break;
            case "owned": ordered = Order(rows, r => r.OwnedCount, desc); break;
            case "missing": ordered = Order(rows, r => r.MovieCount - r.OwnedCount, desc); break;
            case "height":
                // Unknown heights last in both directions.
                ordered = ThenOrder(rows.OrderBy(r => r.HeightCm == null), r => r.HeightCm, desc);
                break;
            case "age":
                {
                    // ActorPhysicalAttributesHelper.CalculateAge as of today; no birth date, or one in the future, has no age and sorts last.
                    var (year, month, day) = (today.Year, today.Month, today.Day);
                    ordered = ThenOrder(
                        rows.OrderBy(r => r.BirthDate == null || year - r.BirthDate.Value.Year - (month < r.BirthDate.Value.Month || (month == r.BirthDate.Value.Month && day < r.BirthDate.Value.Day) ? 1 : 0) < 0),
                        r => r.BirthDate == null || year - r.BirthDate.Value.Year - (month < r.BirthDate.Value.Month || (month == r.BirthDate.Value.Month && day < r.BirthDate.Value.Day) ? 1 : 0) < 0
                            ? 0
                            : year - r.BirthDate.Value.Year - (month < r.BirthDate.Value.Month || (month == r.BirthDate.Value.Month && day < r.BirthDate.Value.Day) ? 1 : 0),
                        desc);
                    break;
                }
            case "cup_size":
                // Unknown last; then the shorter cup first ("B" before "AA"), then by value, as the cup chips do.
                ordered = ThenOrder(ThenOrder(rows.OrderBy(r => r.CupSize == null), r => r.CupSize == null ? 0 : r.CupSize.Length, desc), r => DbText.NoCase(r.CupSize), desc);
                break;
            default:
                return Order(rows, r => DbText.NoCase(r.DisplayName), false).ThenBy(r => r.Id);
        }
        return ordered.ThenBy(r => DbText.NoCase(r.DisplayName)).ThenBy(r => r.Id);
    }

    /// <summary>The ids of one page of the actors matching <paramref name="query"/>, in its order, and how many match in all.</summary>
    public static async Task<(List<int> Ids, int Total)> LoadPageIdsAsync(AppDbContext db, ActorListQuery query, int skip, int take, DateOnly today, CancellationToken ct)
    {
        var matches = Filter(db, Rows(db, NeedsMovieCounts(query)), query);
        var total = await matches.CountAsync(ct);
        if (take <= 0 || skip >= total) return ([], total);

        var ids = await Ordered(matches, query, today).Skip(Math.Max(0, skip)).Take(take).Select(r => r.Id).ToListAsync(ct);
        return (ids, total);
    }

    /// <summary>The list's filter-independent counts, over the actors it can show: an unidentified placeholder has no
    /// metadata or filmography to chase, so it only counts once it is shown.</summary>
    public static async Task<ActorListFacets> LoadFacetsAsync(AppDbContext db, bool includeUnidentified, CancellationToken ct)
    {
        var actorCount = await db.Actors.CountAsync(ct);
        var identifiedCount = await db.Actors.CountAsync(a => a.PlaceholderMovieId == null, ct);

        var pool = db.Actors.AsNoTracking();
        if (!includeUnidentified) pool = pool.Where(a => a.PlaceholderMovieId == null);

        // Semi-joins over the link tables (IN over a subquery), not a per-actor lookup or a grouped count of every cast link.
        var withThumbnail = db.ActorImages.Where(image => image.Variant == "thumb").Select(image => image.ActorId);
        var withMovies = db.MovieActors.Select(ma => ma.ActorId);
        var withMissingMovies = db.MovieActors.Where(ma => ma.Movie.Status != MovieStatus.Got).Select(ma => ma.ActorId);

        var noPhoto = await pool.CountAsync(a => !withThumbnail.Contains(a.Id), ct);
        // ActorCardModel.HasMetadata: a birth date, a height or a cup size.
        var noMetadata = await pool.CountAsync(a => a.BirthDate == null && a.HeightCm == null && (a.CupSize == null || a.CupSize.Trim() == ""), ct);
        var noMovies = await pool.CountAsync(a => !withMovies.Contains(a.Id), ct);
        // MissingCount > 0: a movie that isn't owned.
        var missingMovies = await pool.CountAsync(a => withMissingMovies.Contains(a.Id), ct);
        var heights = (await pool
            .GroupBy(_ => 1)
            .Select(g => new { Min = g.Min(a => a.HeightCm), Max = g.Max(a => a.HeightCm) })
            .ToListAsync(ct)).SingleOrDefault();

        // The standard cups plus any other value seen in the data, shortest first ("B" before "AA").
        var cups = new HashSet<string>(ActorPhysicalAttributesHelper.StandardCupSizes, StringComparer.OrdinalIgnoreCase);
        foreach (var cup in await pool.Where(a => a.CupSize != null && a.CupSize.Trim() != "").Select(a => a.CupSize!).Distinct().ToListAsync(ct))
        {
            cups.Add(cup.Trim().ToUpperInvariant());
        }

        return new ActorListFacets(
            actorCount, identifiedCount,
            noPhoto, noMetadata, noMovies, missingMovies,
            heights is { Min: { } lo, Max: { } hi } ? (lo, hi) : null,
            [.. cups.OrderBy(c => c.Length).ThenBy(c => c, StringComparer.Ordinal)]);
    }
}
