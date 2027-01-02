using System.Text.Json.Serialization;
using Javbuddy.Data;
using Javbuddy.Models;
using Javbuddy.Services.Images;
using Javbuddy.Services.Infrastructure;
using Javbuddy.Services.Playback;
using Javbuddy.Services.Prowlarr;
using Javbuddy.Services.Tags;
using Javbuddy.Services.Torrents;
using Microsoft.EntityFrameworkCore;

namespace Javbuddy.Services.Movies;

/// <summary>Every filter the Movies grid can apply at once. Collections are snapshots taken by
/// the caller, so a filter toggled mid-query can't change a query that's already been built.</summary>
public sealed record MovieGridFilter(
    MovieStatus? Status = null,
    IReadOnlyCollection<string>? Libraries = null,
    IReadOnlyCollection<MovieResolutionFilterOption>? Resolutions = null,
    IReadOnlyCollection<MovieScanTypeFilterOption>? ScanTypes = null,
    IReadOnlyCollection<string>? Codecs = null,
    IReadOnlyCollection<string>? Studios = null,
    IReadOnlyCollection<string>? Genres = null,
    IReadOnlyCollection<MovieFeatureFilterOption>? Features = null,
    string? Text = null,
    string? CodePrefix = null,
    IReadOnlyCollection<NfoDriftKind>? NfoDriftKinds = null,
    ActorAttributeSelection? ActorAttributes = null,
    IReadOnlyCollection<int>? ActorIds = null,
    IReadOnlyCollection<int>? ActorTagIds = null,
    bool MatchAllGenres = false,
    bool MatchAllActorTags = false,
    MovieCountSelection? Counts = null,
    MovieRangeSelection? Ranges = null,
    IReadOnlyCollection<string>? ExcludedStudios = null,
    IReadOnlyCollection<string>? ExcludedGenres = null,
    IReadOnlyCollection<int>? ExcludedActorIds = null,
    IReadOnlyCollection<int>? ExcludedActorTagIds = null,
    IReadOnlyCollection<MovieContentType>? ContentTypes = null,
    IReadOnlyCollection<MovieContentType>? ExcludedContentTypes = null,
    bool NonFavoritesOnly = false,
    WatchedSelection? Watched = null,
    // Not in the JSON: a DeoVR group, which saves this record, never has these.
    [property: JsonIgnore] IReadOnlyCollection<string>? Labels = null,
    [property: JsonIgnore] IReadOnlyCollection<string>? Series = null,
    [property: JsonIgnore] IReadOnlyCollection<string>? Directors = null,
    // Both days included. Only the API and MCP filter by them.
    [property: JsonIgnore] DateOnly? ReleasedFrom = null,
    [property: JsonIgnore] DateOnly? ReleasedTo = null,
    // Whether the movie or one of its clips was ever played. Only MCP filters by it.
    [property: JsonIgnore] bool? MovieOrClipPlayed = null,
    // VrFormat values, with VrFormat.Flat for a video that has none.
    IReadOnlyCollection<string>? VrFormats = null,
    IReadOnlyCollection<string>? ExcludedLibraries = null);

/// <summary>What the label, series and director filters offer: every one some movie has, by name.</summary>
public sealed record MovieCreditOptions(IReadOnlyList<string> Labels, IReadOnlyList<string> Series, IReadOnlyList<string> Directors)
{
    public static readonly MovieCreditOptions None = new([], [], []);
}

/// <summary>A tracked actor offered by an actor-name filter.</summary>
public sealed record MovieActorOption(int Id, string Name);

public sealed record MovieGridSort(string Field, bool Descending, int RandomSeed);

public sealed record MissingMoviesPage(IReadOnlyList<Movie> Movies, int TotalCount);

/// <summary>The All / Missing / Got counts, narrowed by the grid's other active filters (everything but status itself), with
/// the video files of the same movies: every version counts, in the number and in the size.</summary>
public sealed record MovieStatusCounts(int TotalCount, int MissingCount, int GotCount, int FilesCount = 0, long TotalFileSizeBytes = 0);

/// <summary>Library-wide totals and filter options that deliberately ignore every active filter.</summary>
public sealed record MovieLibraryOptions(
    int FilesCount,
    long TotalFileSizeBytes,
    List<string> LibraryNames,
    List<string> Codecs,
    List<string> Studios,
    List<string> Genres,
    ActorAttributeOptions ActorAttributes)
{
    /// <summary>The Scenes / Highlights / Apexes filter's bounds: the most any movie has of each. Like the lists above,
    /// unaffected by the active filters.</summary>
    public MovieCountOptions Counts { get; init; } = MovieCountOptions.None;

    /// <summary>The release year / runtime / bitrate / file size / cast size filters' bounds. Like the lists above,
    /// unaffected by the active filters.</summary>
    public MovieRangeOptions Ranges { get; init; } = MovieRangeOptions.None;

    /// <summary>The Watched filter's bounds. Up to the cache's lifetime behind what is being played.</summary>
    public WatchedOptions Watched { get; init; } = WatchedOptions.None;

    public MovieCreditOptions Credits { get; init; } = MovieCreditOptions.None;

    /// <summary>The VR / 3D formats some movie's primary version has, in the order of <see cref="VrFormat.All"/>.</summary>
    public List<string> VrFormats { get; init; } = [];

    /// <summary>The actor-name filter's options: tracked actors linked to any movie, by name. Like the
    /// lists above, unaffected by the active filters.</summary>
    public IReadOnlyList<MovieActorOption> Actors { get; init; } = [];

    /// <summary>The actor-tag filter's options: actor tags (Tag.IsActorTag) some actor has in a movie or one of its clips.</summary>
    public IReadOnlyList<MovieActorOption> ActorTags { get; init; } = [];
}

public interface IMovieGridQueryService
{
    Task<int> CountAsync(MovieGridFilter filter, CancellationToken ct = default);

    /// <summary>The All / Missing / Got counts and the files under <paramref name="filter"/>'s other filters.</summary>
    Task<MovieStatusCounts> GetStatusCountsAsync(MovieGridFilter filter, CancellationToken ct = default);

    /// <summary>How many of the movies <see cref="GetStatusCountsAsync"/> counts for <paramref name="filter"/> (its status is
    /// ignored here too) are in <see cref="GetDownloadingCodesAsync"/>.</summary>
    Task<int> GetDownloadingCountAsync(MovieGridFilter filter, CancellationToken ct = default);

    /// <summary>The library-wide totals and filter options. They don't depend on any filter, so a caller reads them
    /// once and again only when the library changes.</summary>
    Task<MovieLibraryOptions> GetLibraryOptionsAsync(CancellationToken ct = default);

    /// <summary>Only the columns the grid renders (and the API's movie summary: studio, release date, content type, runtime, drift),
    /// untracked — the window is re-queried on every scroll, so a Movie row's unread text columns would be dead weight.</summary>
    Task<List<Movie>> GetRangeAsync(MovieGridFilter filter, MovieGridSort sort, int skip, int take, CancellationToken ct = default);

    /// <summary>Every Got movie matching <paramref name="filter"/> that has a local video file, in
    /// <paramref name="sort"/> order — the DeoVR lists; a Missing movie has nothing to
    /// play. Only the columns those lists render, untracked.</summary>
    Task<List<Movie>> GetWithFilesAsync(MovieGridFilter filter, MovieGridSort sort, CancellationToken ct = default);

    /// <summary>How many movies <see cref="GetWithFilesAsync"/> would list for <paramref name="filter"/>, counted in the
    /// database — the DeoVR group editor's match count.</summary>
    Task<int> CountWithFilesAsync(MovieGridFilter filter, CancellationToken ct = default);

    /// <summary>The tracked actors linked to any movie, by name — the same list as
    /// <see cref="MovieLibraryOptions.Actors"/>, on its own for a caller that already has the rest of
    /// the summary.</summary>
    Task<List<MovieActorOption>> GetActorOptionsAsync(CancellationToken ct = default);

    /// <summary>The actor-tag filter's options (as in <see cref="MovieLibraryOptions.ActorTags"/>), for a page restored from its
    /// prerendered state, which carries the other options but not these.</summary>
    Task<List<MovieActorOption>> GetActorTagOptionsAsync(CancellationToken ct = default);

    /// <summary>The studio filter's options (as in <see cref="MovieLibraryOptions.Studios"/>), for a page restored from its
    /// prerendered state, which leaves out the lists that grow with the library.</summary>
    Task<List<string>> GetStudioOptionsAsync(CancellationToken ct = default);

    /// <summary>The label, series and director filters' options (as in <see cref="MovieLibraryOptions.Credits"/>), for a page
    /// restored from its prerendered state, which leaves out the lists that grow with the library.</summary>
    Task<MovieCreditOptions> GetCreditOptionsAsync(CancellationToken ct = default);

    /// <summary>The genre filter's options (as in <see cref="MovieLibraryOptions.Genres"/>), for a page restored from its
    /// prerendered state, which leaves out the lists that grow with the library.</summary>
    Task<List<string>> GetGenreOptionsAsync(CancellationToken ct = default);

    /// <summary>Every studio some movie has, with how many movies <see cref="MovieGridFilter.Studios"/> finds for it: most used
    /// first, then by name. Names that differ only in case are one, in the spelling most movies have. With <paramref name="text"/> only those holding it, ignoring case.</summary>
    Task<List<MovieFilterValue>> GetStudioValuesAsync(string? text = null, CancellationToken ct = default);

    /// <summary>As <see cref="GetStudioValuesAsync"/>, for <see cref="MovieGridFilter.Genres"/>: a subtag is "Parent##Name", a
    /// parent counts its subtags' movies too, and actor tags are left out.</summary>
    Task<List<MovieFilterValue>> GetGenreValuesAsync(string? text = null, CancellationToken ct = default);

    /// <summary>As <see cref="GetStudioValuesAsync"/>, for <see cref="MovieGridFilter.Codecs"/>.</summary>
    Task<List<MovieFilterValue>> GetCodecValuesAsync(string? text = null, CancellationToken ct = default);

    /// <summary>The tracked actors linked to a movie GetWithFilesAsync can list, by name — the DeoVR
    /// group editor's actor-name filter.</summary>
    Task<List<MovieActorOption>> GetActorOptionsWithFilesAsync(CancellationToken ct = default);

    /// <summary>One window of the movies marked Missing, sorted by release date (undated counts as oldest,
    /// ties by insertion order), plus how many there are in all — the Missing page's virtualized list.
    /// Only the columns it renders or the grab needs (Id, Code, title, studio, release date,
    /// whether metadata was fetched), untracked — a full row's description and media columns were most of
    /// the page's memory.</summary>
    /// <param name="availableOnly">Only those with a release to grab (<see cref="IWantedReleaseService"/>).</param>
    Task<MissingMoviesPage> GetMissingPageAsync(bool sortDescending, int skip, int take, bool availableOnly = false, CancellationToken ct = default);

    /// <summary>Codes of movies with a torrent that's queued, downloading, seeding, or completed
    /// (but not yet imported).</summary>
    Task<HashSet<string>> GetDownloadingCodesAsync(CancellationToken ct = default);

    /// <summary>How many movies matching <paramref name="filter"/> drift in each direction
    /// (directions with no movies are absent) — the bulk .nfo push's confirmation counts.</summary>
    Task<Dictionary<NfoDriftKind, int>> GetNfoDriftCountsAsync(MovieGridFilter filter, CancellationToken ct = default);

    /// <summary>Ids of the movies matching <paramref name="filter"/> whose drift is one of
    /// <paramref name="kinds"/>, in no particular order — the bulk .nfo push's target set.</summary>
    Task<List<int>> GetNfoDriftMovieIdsAsync(MovieGridFilter filter, IReadOnlyCollection<NfoDriftKind> kinds, CancellationToken ct = default);
}

public sealed class MovieGridQueryService(IDbContextFactory<AppDbContext> dbFactory, MovieLibraryOptionsCache optionsCache, ILibraryCodeMatcher codeMatcher, TimeProvider timeProvider) : IMovieGridQueryService
{
    public async Task<int> CountAsync(MovieGridFilter filter, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        return await (await BuildFilterQueryAsync(db, filter, ct)).CountAsync(ct);
    }

    public async Task<MovieStatusCounts> GetStatusCountsAsync(MovieGridFilter filter, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);

        // Status itself is exactly what these three counts distinguish, so it's left out — "All (N)"
        // still reflects every other active filter instead of the library's unfiltered total.
        var query = await BuildFilterQueryAsync(db, filter with { Status = null }, ct);
        var counts = await query
            .GroupBy(m => m.Status)
            .Select(g => new
            {
                Status = g.Key,
                Count = g.Count(),
                // A movie that has a file but wasn't scanned since versions are tracked has no FileCount yet.
                Files = g.Sum(m => m.FileCount > 0 ? m.FileCount : m.LocalFileSizeBytes != null ? 1 : 0),
                Bytes = g.Sum(m => m.LocalFileSizeBytes ?? 0),
            })
            .ToDictionaryAsync(g => g.Status, ct);
        return new MovieStatusCounts(
            counts.Values.Sum(g => g.Count),
            counts.GetValueOrDefault(MovieStatus.Missing)?.Count ?? 0,
            counts.GetValueOrDefault(MovieStatus.Got)?.Count ?? 0,
            counts.Values.Sum(g => g.Files),
            counts.Values.Sum(g => g.Bytes));
    }

    public async Task<int> GetDownloadingCountAsync(MovieGridFilter filter, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        // By code, like the posters' Downloading colour.
        var codes = Downloading(db).Select(t => t.MovieCode);
        return await (await BuildFilterQueryAsync(db, filter with { Status = null }, ct)).CountAsync(m => codes.Contains(m.Code), ct);
    }

    /// <summary>Served from <see cref="MovieLibraryOptionsCache"/>: the lists are shared between callers,
    /// so they must be treated as read-only.</summary>
    public Task<MovieLibraryOptions> GetLibraryOptionsAsync(CancellationToken ct = default) =>
        optionsCache.GetAsync(() => LoadLibraryOptionsAsync(default), ct);

    private async Task<MovieLibraryOptions> LoadLibraryOptionsAsync(CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);

        var filesCount = await db.MovieFiles.CountAsync(ct);
        if (filesCount == 0)
        {
            filesCount = await db.Movies.CountAsync(m => m.LocalFileSizeBytes != null, ct);
        }
        var totalFileSizeBytes = await db.Movies
            .Where(m => m.LocalFileSizeBytes != null)
            .SumAsync(m => m.LocalFileSizeBytes!.Value, ct);

        // Filter options are always the library's full set, unaffected by other active filters —
        // matching ActorMissing.razor's availableMakers/availableYears, so the lists don't shrink
        // as other filters narrow the grid.
        var libraryNames = await db.Movies
            .Where(m => m.LocalRootPath != null && m.LocalRootPath != "")
            .Select(m => m.LocalRootPath!)
            .Distinct()
            .OrderBy(n => n)
            .ToListAsync(ct);
        var codecs = await db.Movies
            .Where(m => m.MediaVideoCodec != null && m.MediaVideoCodec != "")
            .Select(m => m.MediaVideoCodec!)
            .Distinct()
            .OrderBy(c => c)
            .ToListAsync(ct);
        var vrTypes = await db.Movies.Where(m => m.VrType != null).Select(m => m.VrType).Distinct().ToListAsync(ct);
        // One spelling for each, as the filter ignores case.
        var studios = (await MovieFilterValues.LoadStudiosAsync(db, null, ct)).Select(s => s.Value).Order(StringComparer.OrdinalIgnoreCase).ToList();

        // Actress attribute options come from actors linked to a movie (an actor with no movies can't match
        // anything), and like the lists above ignore every active filter.
        var actorAttributes = await ActorAttributeOptionsQuery.LoadAsync(
            db, ActorAttributeOptionsQuery.ForMovies(db), DateOnly.FromDateTime(timeProvider.GetUtcNow().UtcDateTime), ct);

        return new MovieLibraryOptions(
            filesCount, totalFileSizeBytes,
            libraryNames, codecs, studios, await LoadGenreOptionsAsync(db, ct),
            actorAttributes)
        {
            Credits = new(
                await LoadNamesAsync(db.Movies.Select(m => m.MetaLabel), ct),
                await LoadNamesAsync(db.Movies.Select(m => m.MetaSeries), ct),
                await LoadNamesAsync(db.Movies.Select(m => m.MetaDirector), ct)),
            VrFormats = VrFormat.Present(vrTypes),
            Counts = await LoadCountOptionsAsync(db, ct),
            Ranges = await LoadRangeOptionsAsync(db, ct),
            Watched = await WatchedQueries.LoadOptionsAsync(WatchedQueries.Movies(db), ct),
            Actors = await LoadLinkedActorOptionsAsync(db, ct),
            ActorTags = await LoadActorTagOptionsAsync(db, ct),
        };
    }

    private static async Task<MovieCountOptions> LoadCountOptionsAsync(AppDbContext db, CancellationToken ct)
    {
        // One aggregate row per kind (MAX over the per-movie counts); an empty table has none, hence the null becomes 0.
        var scenes = await db.Scenes.GroupBy(s => s.MovieId).Select(g => (int?)g.Count()).MaxAsync(ct) ?? 0;
        var highlights = await db.MovieHighlights.GroupBy(h => h.MovieId).Select(g => (int?)g.Count()).MaxAsync(ct) ?? 0;
        var apexes = await db.MovieApexes.GroupBy(a => a.MovieId).Select(g => (int?)g.Count()).MaxAsync(ct) ?? 0;
        return MovieCountOptions.FromMaximums(scenes, highlights, apexes);
    }

    private static async Task<MovieRangeOptions> LoadRangeOptionsAsync(AppDbContext db, CancellationToken ct)
    {
        // One aggregate row over every movie (none when the table is empty); MIN/MAX skip nulls, and an all-null column
        // gives null. Read as a list, not FirstOrDefault, which EF warns about without an OrderBy.
        var rows = await db.Movies
            .GroupBy(_ => 1)
            .Select(g => new
            {
                ReleaseMin = g.Min(m => m.MetaReleaseDate),
                ReleaseMax = g.Max(m => m.MetaReleaseDate),
                RuntimeMin = g.Min(m => m.MetaRuntimeMinutes),
                RuntimeMax = g.Max(m => m.MetaRuntimeMinutes),
                BitrateMin = g.Min(m => m.MediaVideoBitRateKbps ?? m.MediaOverallBitRateKbps),
                BitrateMax = g.Max(m => m.MediaVideoBitRateKbps ?? m.MediaOverallBitRateKbps),
                SizeMin = g.Min(m => m.LocalFileSizeBytes),
                SizeMax = g.Max(m => m.LocalFileSizeBytes),
            })
            .ToListAsync(ct);
        var extremes = rows.SingleOrDefault();
        var maxCast = await db.MovieActors.GroupBy(ma => ma.MovieId).Select(g => (int?)g.Count()).MaxAsync(ct) ?? 0;
        if (extremes is null) return MovieRangeOptions.FromExtremes(null, null, null, null, maxCast);

        return MovieRangeOptions.FromExtremes(
            extremes is { ReleaseMin: { } r0, ReleaseMax: { } r1 } ? (r0.Year, r1.Year) : null,
            extremes is { RuntimeMin: { } t0, RuntimeMax: { } t1 } ? (t0, t1) : null,
            extremes is { BitrateMin: { } b0, BitrateMax: { } b1 } ? (b0, b1) : null,
            extremes is { SizeMin: { } s0, SizeMax: { } s1 } ? (s0, s1) : null,
            maxCast);
    }

    // The actor tags some actor has in a movie or one of its clips (own rows: nothing flows down or rolls up a new tag).
    private static async Task<List<MovieActorOption>> LoadActorTagOptionsAsync(AppDbContext db, CancellationToken ct) =>
        [.. (await ActorTagOptions.LoadAsync(db.Tags.Where(t => t.IsActorTag && (db.MovieActorTags.Any(a => a.TagId == t.Id) || db.SceneActorTags.Any(a => a.TagId == t.Id)
                || db.HighlightActorTags.Any(a => a.TagId == t.Id) || db.ApexActorTags.Any(a => a.TagId == t.Id))), ct))
            .Select(o => new MovieActorOption(o.Id, o.Label))];

    private static Task<List<string>> LoadNamesAsync(IQueryable<string?> names, CancellationToken ct) =>
        names
            .Where(n => n != null && n != "")
            .Select(n => n!)
            .Distinct()
            .OrderBy(n => n)
            .ToListAsync(ct);

    /// <summary>Sourced from the canonical Tags/MovieTags relation, not MetaGenres's comma-joined
    /// cache string — a Tag name containing its own comma can't be told apart from two
    /// separate genres once joined into that string. One row per tag linked to any movie, through
    /// an EXISTS on MovieTags' TagId index: a DISTINCT over every (movie, tag) row instead took
    /// ~430 ms on PostgreSQL at 225,000 links (sorting citext names), against ~5 ms.</summary>
    private static async Task<List<string>> LoadGenreOptionsAsync(AppDbContext db, CancellationToken ct)
    {
        // Actor tags (they reach every movie as plain tags) have their own "Actor tag" filter, as on the Scenes wall.
        var linkedTags = await db.Tags
            .Where(t => !t.IsActorTag && db.MovieTags.Any(mt => mt.TagId == t.Id))
            .Select(t => new { t.Name, ParentName = t.ParentTag != null ? t.ParentTag.Name : null })
            .ToListAsync(ct);

        return MovieFilterPredicates.BuildGenreOptions(linkedTags.Select(t => (t.Name, t.ParentName)));
    }

    public async Task<MissingMoviesPage> GetMissingPageAsync(bool sortDescending, int skip, int take, bool availableOnly = false, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var missing = db.Movies
            .AsNoTracking()
            .Where(m => m.Status == MovieStatus.Missing);
        if (availableOnly) missing = missing.Where(m => WantedReleaseService.Available(db).Any(c => c.MovieId == m.Id));

        var total = await missing.CountAsync(ct);
        if (take <= 0) return new MissingMoviesPage([], total);

        // SQLite orders NULL below every date, so an undated movie counts as the oldest either way.
        // Id breaks ties so neighboring windows agree on where each movie sits.
        var ordered = sortDescending
            ? missing.OrderByDescending(m => m.MetaReleaseDate).ThenBy(m => m.Id)
            : missing.OrderBy(m => m.MetaReleaseDate).ThenBy(m => m.Id);

        var movies = await ordered
            .Skip(skip)
            .Take(take)
            .Select(m => new Movie
            {
                Id = m.Id,
                Code = m.Code,
                Status = m.Status,
                Title = m.Title,
                MetaTitle = m.MetaTitle,
                MetaStudio = m.MetaStudio,
                MetaReleaseDate = m.MetaReleaseDate,
                MetaFetchedAt = m.MetaFetchedAt,
            })
            .ToListAsync(ct);
        return new MissingMoviesPage(movies, total);
    }

    public async Task<List<Movie>> GetRangeAsync(MovieGridFilter filter, MovieGridSort sort, int skip, int take, CancellationToken ct = default)
    {
        if (take <= 0) return [];

        await using var db = await dbFactory.CreateDbContextAsync(ct);
        // The window's ids first, then its rows: in one query Postgres computes the per-row subqueries below for every
        // row OFFSET skips (about 170 ms at row 6,000 of 30,000, against 3 ms on SQLite).
        var ids = await (await BuildOrderedQueryAsync(db, filter, sort, ct))
            .Skip(skip)
            .Take(take)
            .Select(m => m.Id)
            .ToListAsync(ct);
        if (ids.Count == 0) return [];

        var rows = await db.Movies
            .Where(m => ids.Contains(m.Id))
            .AsNoTracking()
            .Select(m => new
            {
                Movie = new Movie
                {
                    Id = m.Id,
                    Code = m.Code,
                    Status = m.Status,
                    MetaSourceName = m.MetaSourceName,
                    MetaTitle = m.MetaTitle,
                    Title = m.Title,
                    MetaStudio = m.MetaStudio,
                    MetaReleaseDate = m.MetaReleaseDate,
                    ContentType = m.ContentType,
                    LocalFileSizeBytes = m.LocalFileSizeBytes,
                    MediaWidth = m.MediaWidth,
                    MediaHeight = m.MediaHeight,
                    MediaScanType = m.MediaScanType,
                    FileCount = m.FileCount,
                    VrType = m.VrType,
                    MetaActresses = m.MetaActresses,
                    MetaFetchedAt = m.MetaFetchedAt,
                    MetaRuntimeMinutes = m.MetaRuntimeMinutes,
                    NfoDriftKind = m.NfoDriftKind,
                    HasUnmatchedActors = m.HasUnmatchedActors,
                    UnmatchedActorNames = m.UnmatchedActorNames,
                    HasPlaceholderActors = db.Actors.Any(a => a.PlaceholderMovieId == m.Id),
                    IsFavorite = m.IsFavorite,
                },
                PosterCachedAt = db.CachedImages
                    .Where(c => c.Code == m.Code && c.Role == LocalImageCacheService.RolePoster && c.Index == 0)
                    .Max(c => (DateTime?)c.UpdatedAt),
                PosterBlurHash = db.CachedImages
                    .Where(c => c.Code == m.Code && c.Role == LocalImageCacheService.RolePoster && c.Index == 0 && c.Variant == LocalImageCacheService.VariantThumb)
                    .Select(c => c.BlurHash)
                    .FirstOrDefault(),
                m.MetaCoverUrl,
            })
            .ToListAsync(ct);

        foreach (var row in rows)
        {
            row.Movie.PosterVersion = PosterVersion.Compute(row.PosterCachedAt, row.MetaCoverUrl);
            row.Movie.PosterBlurHash = row.PosterBlurHash;
        }
        var position = ids.Select((id, index) => (id, index)).ToDictionary(p => p.id, p => p.index);
        // A movie deleted between the two queries is simply left out.
        return rows.Select(row => row.Movie).OrderBy(movie => position[movie.Id]).ToList();
    }

    public async Task<List<Movie>> GetWithFilesAsync(MovieGridFilter filter, MovieGridSort sort, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        return await (await BuildOrderedQueryAsync(db, filter, sort, ct))
            .Where(m => m.Status == MovieStatus.Got && m.MovieFiles.Any())
            .AsNoTracking()
            .Select(m => new Movie
            {
                Id = m.Id,
                Code = m.Code,
                MetaTitle = m.MetaTitle,
                Title = m.Title,
                MediaDurationSeconds = m.MediaDurationSeconds,
                MetaRuntimeMinutes = m.MetaRuntimeMinutes,
            })
            .ToListAsync(ct);
    }

    public async Task<int> CountWithFilesAsync(MovieGridFilter filter, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        return await (await BuildFilterQueryAsync(db, filter, ct))
            .CountAsync(m => m.Status == MovieStatus.Got && m.MovieFiles.Any(), ct);
    }

    // The four single-list readers below serve the page restored from its prerendered state; they read the same cached options.
    public async Task<List<MovieActorOption>> GetActorTagOptionsAsync(CancellationToken ct = default) =>
        [.. (await GetLibraryOptionsAsync(ct)).ActorTags];

    public async Task<List<string>> GetStudioOptionsAsync(CancellationToken ct = default) =>
        [.. (await GetLibraryOptionsAsync(ct)).Studios];

    public async Task<MovieCreditOptions> GetCreditOptionsAsync(CancellationToken ct = default) =>
        (await GetLibraryOptionsAsync(ct)).Credits;

    public async Task<List<string>> GetGenreOptionsAsync(CancellationToken ct = default) =>
        [.. (await GetLibraryOptionsAsync(ct)).Genres];

    public async Task<List<MovieFilterValue>> GetStudioValuesAsync(string? text = null, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        return await MovieFilterValues.LoadStudiosAsync(db, text, ct);
    }

    public async Task<List<MovieFilterValue>> GetGenreValuesAsync(string? text = null, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        return await MovieFilterValues.LoadGenresAsync(db, text, ct);
    }

    public async Task<List<MovieFilterValue>> GetCodecValuesAsync(string? text = null, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        return await MovieFilterValues.LoadCodecsAsync(db, text, ct);
    }

    public async Task<List<MovieActorOption>> GetActorOptionsAsync(CancellationToken ct = default) =>
        [.. (await GetLibraryOptionsAsync(ct)).Actors];

    private static Task<List<MovieActorOption>> LoadLinkedActorOptionsAsync(AppDbContext db, CancellationToken ct) =>
        LoadActorOptionsAsync(db.Actors.Where(a => a.PlaceholderMovieId == null && db.MovieActors.Any(ma => ma.ActorId == a.Id)), ct);

    public async Task<List<MovieActorOption>> GetActorOptionsWithFilesAsync(CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        return await LoadActorOptionsAsync(
            db.Actors.Where(a => a.PlaceholderMovieId == null && db.MovieActors.Any(ma => ma.ActorId == a.Id && ma.Movie.Status == MovieStatus.Got && ma.Movie.MovieFiles.Any())), ct);
    }

    // DisplayName is computed in C#, so only the columns it reads are loaded; the actors are named and sorted here.
    private static async Task<List<MovieActorOption>> LoadActorOptionsAsync(IQueryable<Actor> actors, CancellationToken ct) =>
        (await actors.AsNoTracking()
            .Select(a => new { a.Id, a.FirstName, a.LastName, a.PlaceholderMovieId })
            .ToListAsync(ct))
            .Select(a => new MovieActorOption(a.Id, new Actor { FirstName = a.FirstName, LastName = a.LastName, PlaceholderMovieId = a.PlaceholderMovieId }.DisplayName))
            .OrderBy(a => a.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();

    public async Task<HashSet<string>> GetDownloadingCodesAsync(CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        return await QueryDownloadingCodesAsync(db, ct);
    }

    /// <summary>The downloads that make a movie count as downloading.</summary>
    internal static IQueryable<TorrentDownload> Downloading(AppDbContext db) => TorrentQueueService.Active(db.TorrentDownloads)
        .Where(t => t.Status == TorrentDownloadStatus.Queued
            || t.Status == TorrentDownloadStatus.Downloading
            || t.Status == TorrentDownloadStatus.Seeding
            || t.Status == TorrentDownloadStatus.Completed);

    /// <summary>Shared with Actor Detail's poster grid.</summary>
    internal static async Task<HashSet<string>> QueryDownloadingCodesAsync(AppDbContext db, CancellationToken ct)
    {
        var codes = await Downloading(db)
            .Select(t => t.MovieCode)
            .Distinct()
            .ToListAsync(ct);
        return new HashSet<string>(codes, StringComparer.OrdinalIgnoreCase);
    }

    public async Task<Dictionary<NfoDriftKind, int>> GetNfoDriftCountsAsync(MovieGridFilter filter, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        return await (await BuildFilterQueryAsync(db, filter, ct))
            .Where(m => m.NfoDriftKind != NfoDriftKind.None)
            .GroupBy(m => m.NfoDriftKind)
            .Select(g => new { Kind = g.Key, Count = g.Count() })
            .ToDictionaryAsync(g => g.Kind, g => g.Count, ct);
    }

    public async Task<List<int>> GetNfoDriftMovieIdsAsync(MovieGridFilter filter, IReadOnlyCollection<NfoDriftKind> kinds, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        return await (await BuildFilterQueryAsync(db, filter, ct))
            .Where(m => kinds.Contains(m.NfoDriftKind))
            .Select(m => m.Id)
            .ToListAsync(ct);
    }

    private async Task<IQueryable<Movie>> BuildFilterQueryAsync(AppDbContext db, MovieGridFilter filter, CancellationToken ct, bool withoutReleaseDateIndex = false)
    {
        IQueryable<Movie> query = db.Movies;

        if (filter.Status is { } status)
        {
            query = query.Where(m => m.Status == status);
        }
        query = MovieFilterPredicates.WhereLibraries(query, filter.Libraries);
        query = MovieFilterPredicates.WhereNotLibraries(query, filter.ExcludedLibraries);
        query = MovieFilterPredicates.WhereResolutions(query, filter.Resolutions);
        query = MovieFilterPredicates.WhereScanTypes(query, filter.ScanTypes);
        query = MovieFilterPredicates.WhereContentTypes(query, filter.ContentTypes);
        query = MovieFilterPredicates.WhereNotContentTypes(query, filter.ExcludedContentTypes);
        query = MovieFilterPredicates.WhereCodecs(query, filter.Codecs);
        query = MovieFilterPredicates.WhereVrFormats(query, filter.VrFormats, filter.Features);
        query = MovieFilterPredicates.WhereStudios(query, filter.Studios);
        query = MovieFilterPredicates.WhereNotStudios(query, filter.ExcludedStudios);
        if (filter.Labels is { Count: > 0 } labels) query = query.Where(m => m.MetaLabel != null && labels.Contains(m.MetaLabel));
        if (filter.Series is { Count: > 0 } series) query = query.Where(m => m.MetaSeries != null && series.Contains(m.MetaSeries));
        if (filter.Directors is { Count: > 0 } directors) query = query.Where(m => m.MetaDirector != null && directors.Contains(m.MetaDirector));
        query = MovieFilterPredicates.WhereGenres(query, filter.Genres, filter.MatchAllGenres);
        query = MovieFilterPredicates.WhereNotGenres(query, filter.ExcludedGenres);
        query = MovieFilterPredicates.WhereFeatures(query, filter.Features, timeProvider.GetUtcNow().UtcDateTime, db.TrickplaySets);
        if (filter.NonFavoritesOnly)
        {
            query = query.Where(m => !m.IsFavorite);
        }
        query = MovieFilterPredicates.WhereCounts(query, filter.Counts);
        query = MovieFilterPredicates.WhereRanges(query, filter.Ranges, withoutReleaseDateIndex);
        query = MovieFilterPredicates.WhereReleased(query, filter.ReleasedFrom, filter.ReleasedTo, withoutReleaseDateIndex);
        query = WatchedQueries.Where(query, WatchedQueries.Movies(db), never: false, filter.Watched, timeProvider.GetUtcNow().UtcDateTime);
        if (filter.MovieOrClipPlayed is { } played)
        {
            var playedIds = db.MoviePlaybacks.Where(p => p.MovieId != null).Where(PlaybackRules.IsAnyPlay).Select(p => p.MovieId!.Value);
            query = played ? query.Where(m => playedIds.Contains(m.Id)) : query.Where(m => !playedIds.Contains(m.Id));
        }
        query = MovieFilterPredicates.WhereNfoDriftKinds(query, filter.NfoDriftKinds);
        if (filter.ActorIds is { Count: > 0 } actorIds)
        {
            // Any selected actor, like the Scenes wall's actor filter. IN rather than EXISTS (m.MovieActors.Any): SQLite
            // checks an EXISTS for every movie in the library, but looks the ids of an IN up through the ActorId index.
            var linkedMovieIds = db.MovieActors.Where(ma => actorIds.Contains(ma.ActorId)).Select(ma => ma.MovieId);
            query = query.Where(m => linkedMovieIds.Contains(m.Id));
        }
        if (filter.ExcludedActorIds is { Count: > 0 } excludedActorIds)
        {
            query = query.Where(m => !m.MovieActors.Any(ma => excludedActorIds.Contains(ma.ActorId)));
        }
        if (filter.ActorTagIds is { Count: > 0 } || filter.ExcludedActorTagIds is { Count: > 0 })
        {
            // An actor tag (Tag.IsActorTag) on the movie or on any of its scenes, highlights or apexes; with the actor
            // filter, one of those actors must have it. Own rows are enough: what flows down or rolls up never adds a pair.
            // A parent tag matches its subtags, as for plain tags; with match-all, one actor must have every selected tag.
            var anyActor = filter.ActorIds is not { Count: > 0 };
            var onlyActors = filter.ActorIds ?? [];
            var rows = db.MovieActorTags.Select(t => new TaggedRow { OwnerId = t.MovieId, HolderId = t.ActorId, TagId = t.TagId })
                .Concat(db.SceneActorTags.Select(t => new TaggedRow { OwnerId = t.MovieId, HolderId = t.ActorId, TagId = t.TagId }))
                .Concat(db.HighlightActorTags.Select(t => new TaggedRow { OwnerId = t.MovieId, HolderId = t.ActorId, TagId = t.TagId }))
                .Concat(db.ApexActorTags.Select(t => new TaggedRow { OwnerId = t.MovieId, HolderId = t.ActorId, TagId = t.TagId }))
                .Where(r => anyActor || onlyActors.Contains(r.HolderId));
            // Excluded: no actor (with the actor filter, none of those actors) has any of the tags.
            if (filter.ActorTagIds is { Count: > 0 } actorTagIds)
            {
                var withActorTags = TagFilterQueries.OwnersWith(db, rows, actorTagIds, filter.MatchAllActorTags);
                query = query.Where(m => withActorTags.Contains(m.Id));
            }
            if (filter.ExcludedActorTagIds is { Count: > 0 } excludedActorTagIds)
            {
                var withExcludedTags = TagFilterQueries.OwnersWith(db, rows, excludedActorTagIds, matchAll: false);
                query = query.Where(m => !withExcludedTags.Contains(m.Id));
            }
        }
        query = MovieFilterPredicates.WhereActorAttributes(query, filter.ActorAttributes ?? ActorAttributeSelection.Empty, DateOnly.FromDateTime(timeProvider.GetUtcNow().UtcDateTime));
        if (!string.IsNullOrWhiteSpace(filter.Text))
        {
            query = query.Where(MovieTextSearch.Matches(filter.Text, await MovieTextSearch.FindByCodeAsync(codeMatcher, filter.Text, ct)));
        }
        if (!string.IsNullOrWhiteSpace(filter.CodePrefix))
        {
            var codePrefix = SqlLike.StartsWith(filter.CodePrefix);
            query = query.Where(m => DbText.Like(m.Code, codePrefix, SqlLike.EscapeChar));
        }

        return query;
    }

    private async Task<IQueryable<Movie>> BuildOrderedQueryAsync(AppDbContext db, MovieGridFilter filter, MovieGridSort sort, CancellationToken ct)
    {
        // SQLite takes any range for a small one, so for a release year or date filter it would look the movies up by release date
        // and sort them all, rather than walk the date-added index until the page is full. The price: a range that matches
        // less than a page walks every movie. The other sorts have no index of their own to walk, so there the lookup
        // helps, and Postgres knows how many movies a range holds.
        var withoutReleaseDateIndex = sort.Field == "added" && db.Database.IsSqlite();
        return MovieSortOrders.Apply(await BuildFilterQueryAsync(db, filter, ct, withoutReleaseDateIndex), sort, m => EF.Property<DateTime>(m, Movie.DateAddedColumn));
    }
}
