using System.Linq.Expressions;
using Javbuddy.Data;
using Javbuddy.Models;
using Javbuddy.Services.Infrastructure;
using Javbuddy.Services.Movies;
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

    /// <summary>Keeps only actors who aren't favorites (the API's <c>favorite=false</c>).</summary>
    public bool NonFavoritesOnly { get; init; }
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

    /// <summary>How names compare, in the name sort and as every other sort's tie-break. Null is the current culture's
    /// order, which the Actors page has always sorted by; the API keeps its own <see cref="StringComparer.OrdinalIgnoreCase"/>.</summary>
    public StringComparer? NameComparer { get; init; }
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

/// <summary>The Actors list's query: the database filters the actors and computes each one's counts, and only the
/// requested page's cards are built (<see cref="ActorService"/> builds them for the page's ids). The order, and the
/// text-based filters SQL can't match exactly (a search folding non-ASCII case, whitespace-only values, case-insensitive
/// cup sizes), are applied in memory over those light rows, so the list is exactly what the old in-memory list over every
/// card gave, on both providers. The old list is the reference its tests compare with.</summary>
public static class ActorListQueries
{
    // One row per actor with everything a filter or sort reads. The counts of a movie's cast links are only joined in
    // when the query needs them (a grouped pass over every cast link); otherwise they're zero.
    internal sealed class Row
    {
        public int Id { get; set; }
        public string? FirstName { get; set; }
        public string? LastName { get; set; }
        public int? PlaceholderMovieId { get; set; }
        public bool IsFavorite { get; set; }
        public DateTime CreatedAt { get; set; }
        public string? JapaneseNameKanji { get; set; }
        public string? JapaneseNameKana { get; set; }
        public string? JellyfinPersonId { get; set; }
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

        // Computed in memory once loaded, as ActorCardModel does.
        public string DisplayName { get; set; } = "";
        public int? Age { get; set; }
        public int MissingCount => Math.Max(0, MovieCount - OwnedCount);
    }

    // Each aggregate is only joined in when a filter or the sort reads it; otherwise its rows are empty (WHERE 0, which the
    // database doesn't scan) and the counts read as zero, so the query text keeps one shape.
    private static IQueryable<Row> Rows(AppDbContext db, ActorListQuery q)
    {
        var withMovieCounts = q.Movies != ActorMovieFilter.All || q.ContentTypes.Count > 0 || q.ExcludedContentTypes.Count > 0 || q.MissingMoviesOnly
            || q.SortField is "movie_count" or "owned" or "missing" or "censored" or "uncensored" or "decensored";
        var withPhotoCounts = q.Images != ActorImageFilter.All || q.SortField == "image_count";
        var withThumbnails = q.Photo != ActorPhotoFilter.All;

        // The counts are read as nullable (not tested for a missing row): the database can't order or filter by a null check on a joined subquery.
        var movieCounts =
            from ma in withMovieCounts ? db.MovieActors : db.MovieActors.Where(_ => false)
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
            };
        var photoCounts = (withPhotoCounts ? db.ActorPhotos : db.ActorPhotos.Where(_ => false))
            .GroupBy(photo => photo.ActorId).Select(g => new { ActorId = g.Key, Count = g.Count() });
        // (ActorId, Variant) is unique, so the thumbnail join adds at most one row per actor.
        var thumbnails = withThumbnails ? db.ActorImages.Where(image => image.Variant == "thumb") : db.ActorImages.Where(_ => false);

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
                FirstName = a.FirstName,
                LastName = a.LastName,
                PlaceholderMovieId = a.PlaceholderMovieId,
                IsFavorite = a.IsFavorite,
                CreatedAt = a.CreatedAt,
                JapaneseNameKanji = a.JapaneseNameKanji,
                JapaneseNameKana = a.JapaneseNameKana,
                JellyfinPersonId = a.JellyfinPersonId,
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

    // Whether any of the types' counts (MovieContentType.Censored is also what an unknown type counts as, as ActorCardModel.CountOf does).
    private static Expression<Func<Row, bool>> HasMovieOfAny(IReadOnlyCollection<MovieContentType> types)
    {
        var uncensored = types.Contains(MovieContentType.Uncensored);
        var decensored = types.Contains(MovieContentType.Decensored);
        var censored = types.Any(t => t is not (MovieContentType.Uncensored or MovieContentType.Decensored));
        return r => (censored && r.CensoredCount > 0) || (uncensored && r.UncensoredCount > 0) || (decensored && r.DecensoredCount > 0);
    }

    // The filters in SQL: exact for the flags, ids and counts; for text only a superset, which ExactFilter then narrows.
    private static IQueryable<Row> Filter(AppDbContext db, IQueryable<Row> rows, ActorListQuery q, string? term, string? searchPattern)
    {
        if (!q.ShowUnidentified) rows = rows.Where(r => r.PlaceholderMovieId == null);

        // The shown name is the first name, "Last First" or "First (Last)" (ActorDisplayName.For). A term without a space or
        // a bracket can only lie inside one of the two names, so it narrows on each column, which ignore case on both
        // providers; a concatenation wouldn't on PostgreSQL (citext || text is text). A term that may span them doesn't
        // narrow on the name at all: ExactFilter checks it.
        if (term is not null && searchPattern is not null && term.AsSpan().IndexOfAny(" ()") < 0)
        {
            const string esc = SqlLike.EscapeChar;
            rows = rows.Where(r => DbText.Like(r.FirstName, searchPattern, esc)
                || (r.LastName != null && DbText.Like(r.LastName, searchPattern, esc))
                || (r.JapaneseNameKanji != null && DbText.Like(r.JapaneseNameKanji, searchPattern, esc))
                || (r.JapaneseNameKana != null && DbText.Like(r.JapaneseNameKana, searchPattern, esc))
                || db.ActorAliases.Any(al => al.ActorId == r.Id && DbText.Like(al.Name, searchPattern, esc)));
        }

        if (q.Movies == ActorMovieFilter.HasMovies) rows = rows.Where(r => r.MovieCount > 0);
        else if (q.Movies == ActorMovieFilter.NoMovies) rows = rows.Where(r => r.MovieCount == 0);

        if (q.Photo == ActorPhotoFilter.HasPhoto) rows = rows.Where(r => r.HasImage);
        else if (q.Photo == ActorPhotoFilter.MissingPhoto) rows = rows.Where(r => !r.HasImage);

        if (q.Images == ActorImageFilter.HasImages) rows = rows.Where(r => r.ImageCount > 0);
        else if (q.Images == ActorImageFilter.NoImages) rows = rows.Where(r => r.ImageCount == 0);

        if (q.ContentTypes.Count > 0) rows = rows.Where(HasMovieOfAny(q.ContentTypes));
        if (q.ExcludedContentTypes.Count > 0) rows = rows.Where(Not(HasMovieOfAny(q.ExcludedContentTypes)));

        // A superset (the database's trim only drops spaces); ExactFilter applies IsNullOrWhiteSpace.
        if (q.JellyfinLinkedOnly) rows = rows.Where(r => r.JellyfinPersonId != null && r.JellyfinPersonId.Trim() != "");
        if (q.FavoritesOnly) rows = rows.Where(r => r.IsFavorite);
        if (q.NonFavoritesOnly) rows = rows.Where(r => !r.IsFavorite);

        if (q.Status == ActorStatusFilter.ActiveOnly) rows = rows.Where(r => !r.IsRetired);
        else if (q.Status == ActorStatusFilter.RetiredOnly) rows = rows.Where(r => r.IsRetired);

        if (q.Transgender == ActorTransgenderFilter.TransgenderOnly) rows = rows.Where(r => r.IsTransgender);
        else if (q.Transgender == ActorTransgenderFilter.Exclude) rows = rows.Where(r => !r.IsTransgender);

        // ActorCardModel.HasMetadata: a birth date, a height or a cup size (that last one checked by ExactFilter).
        if (q.NoMetadataOnly) rows = rows.Where(r => r.BirthDate == null && r.HeightCm == null);
        // MissingCount: the movies that aren't owned.
        if (q.MissingMoviesOnly) rows = rows.Where(r => r.MovieCount - r.OwnedCount > 0);

        // Which cups match is decided by ExactFilter (OrdinalIgnoreCase, which SQLite's NOCASE isn't beyond ASCII).
        if (q.CupSizes.Count > 0) rows = rows.Where(r => r.CupSize != null);

        if (q.HeightMin is { } min && q.HeightMax is { } max)
        {
            rows = rows.Where(r => r.HeightCm != null && r.HeightCm >= min && r.HeightCm <= max);
        }

        return rows;
    }

    // Only the columns the order and ExactFilter read are loaded: EF Core then leaves out the aggregates nobody reads (a
    // movie count without the Movies join, no date parsing), which is most of the cost over thousands of actors.
    private static IQueryable<Row> Loaded(IQueryable<Row> rows, ActorListQuery q, bool search)
    {
        List<string> columns = [nameof(Row.Id), nameof(Row.FirstName), nameof(Row.LastName), nameof(Row.PlaceholderMovieId)];
        if (search) columns.AddRange([nameof(Row.JapaneseNameKanji), nameof(Row.JapaneseNameKana)]);
        if (q.JellyfinLinkedOnly) columns.Add(nameof(Row.JellyfinPersonId));
        if (q.NoMetadataOnly || q.CupSizes.Count > 0 || q.SortField == "cup_size") columns.Add(nameof(Row.CupSize));
        columns.AddRange(q.SortField switch
        {
            "movie_count" => [nameof(Row.MovieCount)],
            "owned" => [nameof(Row.OwnedCount)],
            "missing" => [nameof(Row.MovieCount), nameof(Row.OwnedCount)],
            "censored" => [nameof(Row.CensoredCount)],
            "uncensored" => [nameof(Row.UncensoredCount)],
            "decensored" => [nameof(Row.DecensoredCount)],
            "image_count" => [nameof(Row.ImageCount)],
            "recent" => [nameof(Row.CreatedAt)],
            "favorites" => [nameof(Row.IsFavorite)],
            "height" => [nameof(Row.HeightCm)],
            "age" => [nameof(Row.BirthDate)],
            _ => (string[])[],
        });

        var row = Expression.Parameter(typeof(Row), "r");
        var body = Expression.MemberInit(
            Expression.New(typeof(Row)),
            columns.Distinct().Select(name => Expression.Bind(typeof(Row).GetProperty(name)!, Expression.Property(row, name))));
        return rows.Select(Expression.Lambda<Func<Row, Row>>(body, row));
    }

    private static Expression<Func<Row, bool>> Not(Expression<Func<Row, bool>> predicate) =>
        Expression.Lambda<Func<Row, bool>>(Expression.Not(predicate.Body), predicate.Parameters);

    // The old in-memory filters SQL only approximated, over the loaded rows.
    private static IEnumerable<Row> ExactFilter(IEnumerable<Row> rows, ActorListQuery q, string? term, ILookup<int, string> aliases)
    {
        if (term is not null)
        {
            // The old ActorSearch.MatchesCard: the display name, either Japanese name or an alias contains the term.
            const StringComparison ignoreCase = StringComparison.OrdinalIgnoreCase;
            rows = rows.Where(r => r.DisplayName.Contains(term, ignoreCase)
                || (r.JapaneseNameKanji != null && r.JapaneseNameKanji.Contains(term, ignoreCase))
                || (r.JapaneseNameKana != null && r.JapaneseNameKana.Contains(term, ignoreCase))
                || aliases[r.Id].Any(alias => alias.Contains(term, ignoreCase)));
        }
        if (q.JellyfinLinkedOnly) rows = rows.Where(r => !string.IsNullOrWhiteSpace(r.JellyfinPersonId));
        if (q.NoMetadataOnly) rows = rows.Where(r => string.IsNullOrWhiteSpace(r.CupSize));
        if (q.CupSizes.Count > 0)
        {
            var cups = new HashSet<string>(q.CupSizes, StringComparer.OrdinalIgnoreCase);
            rows = rows.Where(r => r.CupSize != null && cups.Contains(r.CupSize));
        }
        return rows;
    }

    // The old in-memory order, key for key, then the id: a unique key, so a page boundary never repeats or drops an actor.
    private static IOrderedEnumerable<Row> Ordered(IEnumerable<Row> rows, ActorListQuery q)
    {
        var names = q.NameComparer ?? StringComparer.CurrentCulture;
        var ordered = (q.SortField, q.SortDescending) switch
        {
            ("name", false) => rows.OrderBy(r => r.DisplayName, names),
            ("name", true) => rows.OrderByDescending(r => r.DisplayName, names),
            ("movie_count", false) => rows.OrderBy(r => r.MovieCount).ThenBy(r => r.DisplayName, names),
            ("movie_count", true) => rows.OrderByDescending(r => r.MovieCount).ThenBy(r => r.DisplayName, names),
            ("image_count", false) => rows.OrderBy(r => r.ImageCount).ThenBy(r => r.DisplayName, names),
            ("image_count", true) => rows.OrderByDescending(r => r.ImageCount).ThenBy(r => r.DisplayName, names),
            ("recent", false) => rows.OrderBy(r => r.CreatedAt).ThenBy(r => r.DisplayName, names),
            ("recent", true) => rows.OrderByDescending(r => r.CreatedAt).ThenBy(r => r.DisplayName, names),
            ("favorites", false) => rows.OrderBy(r => r.IsFavorite).ThenBy(r => r.DisplayName, names),
            ("favorites", true) => rows.OrderByDescending(r => r.IsFavorite).ThenBy(r => r.DisplayName, names),
            ("height", false) => rows.OrderBy(r => !r.HeightCm.HasValue).ThenBy(r => r.HeightCm).ThenBy(r => r.DisplayName, names),
            ("height", true) => rows.OrderBy(r => !r.HeightCm.HasValue).ThenByDescending(r => r.HeightCm).ThenBy(r => r.DisplayName, names),
            ("age", false) => rows.OrderBy(r => !r.Age.HasValue).ThenBy(r => r.Age).ThenBy(r => r.DisplayName, names),
            ("age", true) => rows.OrderBy(r => !r.Age.HasValue).ThenByDescending(r => r.Age).ThenBy(r => r.DisplayName, names),
            ("censored", false) => rows.OrderBy(r => r.CensoredCount).ThenBy(r => r.DisplayName, names),
            ("censored", true) => rows.OrderByDescending(r => r.CensoredCount).ThenBy(r => r.DisplayName, names),
            ("uncensored", false) => rows.OrderBy(r => r.UncensoredCount).ThenBy(r => r.DisplayName, names),
            ("uncensored", true) => rows.OrderByDescending(r => r.UncensoredCount).ThenBy(r => r.DisplayName, names),
            ("decensored", false) => rows.OrderBy(r => r.DecensoredCount).ThenBy(r => r.DisplayName, names),
            ("decensored", true) => rows.OrderByDescending(r => r.DecensoredCount).ThenBy(r => r.DisplayName, names),
            ("owned", false) => rows.OrderBy(r => r.OwnedCount).ThenBy(r => r.DisplayName, names),
            ("owned", true) => rows.OrderByDescending(r => r.OwnedCount).ThenBy(r => r.DisplayName, names),
            ("missing", false) => rows.OrderBy(r => r.MissingCount).ThenBy(r => r.DisplayName, names),
            ("missing", true) => rows.OrderByDescending(r => r.MissingCount).ThenBy(r => r.DisplayName, names),
            ("cup_size", false) => rows.OrderBy(r => r.CupSize is null).ThenBy(CupSizeRank).ThenBy(r => r.DisplayName, names),
            ("cup_size", true) => rows.OrderBy(r => r.CupSize is null).ThenByDescending(CupSizeRank).ThenBy(r => r.DisplayName, names),
            _ => rows.OrderBy(r => r.DisplayName, names),
        };
        return ordered.ThenBy(r => r.Id);
    }

    // Cup sizes aren't limited to a single letter, so plain alphabetical order would sort "AA" before "B": by length,
    // then value, as the cup chips do.
    private static (int Length, string Value) CupSizeRank(Row r) => r.CupSize is null ? (0, "") : (r.CupSize.Length, r.CupSize);

    /// <summary>The ids of one page of the actors matching <paramref name="query"/>, in its order, and how many match in all.</summary>
    public static async Task<(List<int> Ids, int Total)> LoadPageIdsAsync(AppDbContext db, ActorListQuery query, int skip, int take, DateOnly today, CancellationToken ct)
    {
        var term = string.IsNullOrWhiteSpace(query.Text) ? null : query.Text.Trim();
        // At least as loose as the OrdinalIgnoreCase match ExactFilter makes: a non-ASCII letter with a case becomes a wildcard.
        var searchPattern = term is null ? null : MovieActorAssociation.CaseFoldingContainsPattern(term);

        // Only the light rows of the matching actors: no aliases, photos or card building.
        var rows = await Loaded(Filter(db, Rows(db, query), query, term, searchPattern), query, searchPattern is not null).ToListAsync(ct);
        foreach (var row in rows)
        {
            row.DisplayName = ActorDisplayName.For(row.FirstName, row.LastName, row.PlaceholderMovieId);
            row.Age = ActorPhysicalAttributesHelper.CalculateAge(row.BirthDate, today);
        }

        // Every alias that could match the term (the same loose pattern), for the exact check.
        var aliases = searchPattern is null
            ? Enumerable.Empty<int>().ToLookup(id => id, _ => "")
            : (await db.ActorAliases.AsNoTracking()
                .Where(al => DbText.Like(al.Name, searchPattern, SqlLike.EscapeChar))
                .Select(al => new { al.ActorId, al.Name })
                .ToListAsync(ct))
                .ToLookup(al => al.ActorId, al => al.Name);

        var matches = Ordered(ExactFilter(rows, query, term, aliases), query).ToList();
        if (take <= 0 || skip >= matches.Count) return ([], matches.Count);
        return ([.. matches.Skip(Math.Max(0, skip)).Take(take).Select(r => r.Id)], matches.Count);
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
        // ActorCardModel.HasMetadata: a birth date, a height or a cup size. Whether a cup is blank is decided here, by C#'s
        // whitespace rather than the database's trim (spaces only).
        var noMetadata = (await pool.Where(a => a.BirthDate == null && a.HeightCm == null).Select(a => a.CupSize).ToListAsync(ct))
            .Count(string.IsNullOrWhiteSpace);
        var noMovies = await pool.CountAsync(a => !withMovies.Contains(a.Id), ct);
        // MissingCount > 0: a movie that isn't owned.
        var missingMovies = await pool.CountAsync(a => withMissingMovies.Contains(a.Id), ct);
        var heights = (await pool
            .GroupBy(_ => 1)
            .Select(g => new { Min = g.Min(a => a.HeightCm), Max = g.Max(a => a.HeightCm) })
            .ToListAsync(ct)).SingleOrDefault();

        // The standard cups plus any other value seen in the data, shortest first ("B" before "AA"), then in the culture's order
        // as the page always listed them.
        var cups = new HashSet<string>(ActorPhysicalAttributesHelper.StandardCupSizes, StringComparer.OrdinalIgnoreCase);
        foreach (var cup in await pool.Where(a => a.CupSize != null && a.CupSize.Trim() != "").Select(a => a.CupSize!).Distinct().ToListAsync(ct))
        {
            if (!string.IsNullOrWhiteSpace(cup)) cups.Add(cup.Trim().ToUpperInvariant());
        }

        return new ActorListFacets(
            actorCount, identifiedCount,
            noPhoto, noMetadata, noMovies, missingMovies,
            heights is { Min: { } lo, Max: { } hi } ? (lo, hi) : null,
            [.. cups.OrderBy(c => c.Length).ThenBy(c => c, StringComparer.CurrentCulture)]);
    }
}
