using Javbuddy.Services.Actors;
using Javbuddy.Services.Common;
using Javbuddy.Services.Metrics;
using Javbuddy.Services.Movies;
using Microsoft.Data.Sqlite;

namespace Javbuddy.Services.R18Dev;

public sealed record R18DevFilmographyEntry(
    string DvdId,
    string? TitleEn,
    string? TitleJa,
    DateOnly? ReleaseDate,
    string? PosterUrl,
    string? MakerName = null,
    int ActressCount = 1,
    bool IsCompilation = false,
    bool IsVr = false)
{
    public string DisplayTitle => !string.IsNullOrWhiteSpace(TitleEn) ? TitleEn : !string.IsNullOrWhiteSpace(TitleJa) ? TitleJa : DvdId;
    public bool IsSolo => ActressCount <= 1;
}

public sealed record R18DevFilmographyResult(bool DumpAvailable, IReadOnlyList<R18DevFilmographyEntry> Movies)
{
    /// <summary>The r18.dev performers the releases are of, when it isn't clear that they are the actor; empty when it
    /// is.</summary>
    public IReadOnlyList<string> GuessedFrom { get; init; } = [];
}

/// <summary>The names to find an actor on r18.dev by.</summary>
public sealed record R18DevActorNames(string DisplayName, string? Kanji, string? Kana, IReadOnlyList<string> Aliases);

public sealed record R18DevMovieDetail(
    string DvdId,
    string? TitleEn,
    string? TitleJa,
    string? DescriptionEn,
    string? DescriptionJa,
    int? RuntimeMinutes,
    DateOnly? ReleaseDate,
    string? PosterUrl,
    string? Studio,
    string? Label,
    string? Series,
    string? Director,
    IReadOnlyList<string> Actresses,
    IReadOnlyList<string> Genres,
    string? TrailerUrl,
    IReadOnlyList<string> GalleryUrls,
    IReadOnlyList<string>? GalleryThumbUrls = null,
    R18DevCatalogRef? SeriesRef = null,
    R18DevCatalogRef? LabelRef = null)
{
    public string DisplayTitle => !string.IsNullOrWhiteSpace(TitleEn) ? TitleEn : !string.IsNullOrWhiteSpace(TitleJa) ? TitleJa : DvdId;
    public string? Description => !string.IsNullOrWhiteSpace(DescriptionEn) ? DescriptionEn : DescriptionJa;
}

public interface IR18DevDumpStore
{
    /// <summary>True once a dump has been imported (the sidecar SQLite file exists) — the
    /// Metadata settings page/actor page use this to distinguish "enabled but never imported"
    /// from "disabled".</summary>
    bool IsAvailable();

    /// <summary>Deletes the local sidecar SQLite dump file (and its rollback journal, if one is
    /// present) — a regenerable cache, so this never touches the main AppDbContext or the r18.dev
    /// settings row itself. A no-op when no dump exists.</summary>
    void DeleteDump();

    /// <summary>Finds every movie credited to the same r18.dev actress/actresses as the actor's
    /// already-linked local movies — the actor's full known filmography, not filtered against the
    /// local library (the caller cross-references against Movie.Code/Status itself, since which
    /// entries are already owned/wanted needs the main AppDbContext, not this sidecar DB).
    ///
    /// Starts from the actresses r18.dev credits on linkedMovieCodes. A single one is taken as the actor. Of several (a
    /// collab or compilation) the actor's names decide: main name and kanji first, then the kana reading, then the aliases,
    /// stopping at the first that fits any. When it fits several, or no name fits, the one credited on the most linked
    /// movies is taken (all of them on a tie), which is a guess (<see cref="R18DevFilmographyResult.GuessedFrom"/>).
    /// Without a linked movie r18.dev knows, the names alone decide, and anything but one match of the main name or kanji is
    /// a guess. Latin names are compared as given and, for two words, swapped (r18.dev romanizes "FirstName LastName",
    /// Javbuddy "LastName FirstName"); Japanese ones without their spaces. r18DevNameOverride, when set, skips all of that
    /// and is matched exactly against the romanized name.</summary>
    Task<R18DevFilmographyResult> GetFilmographyForActorAsync(
        IReadOnlyCollection<string> linkedMovieCodes,
        R18DevActorNames actorNames,
        string? r18DevNameOverride,
        CancellationToken ct = default);

    /// <summary>Looks up a single movie by code, with studio/label/series/director, genres,
    /// cast, trailer and gallery images — enough to render a preview of a not-yet-added movie
    /// (see MovieDetail.razor's preview branch). Returns null on a dump miss (including when no
    /// dump is available).</summary>
    Task<R18DevMovieDetail?> GetMovieByCodeAsync(string code, CancellationToken ct = default);

    /// <summary>The dump's spelling of a release's code, or null when it doesn't have the release (or there is no dump).
    /// Finds a plain code whatever its hyphen and zero-padding, and one with a distributor's prefix ("118ABW-001") by the
    /// DMM content id it stands for, which is the only thing that confirms the prefix isn't part of the code. A release the
    /// dump lists under the very code asked for comes first.</summary>
    Task<string?> FindCodeAsync(string code, CancellationToken ct = default);

    /// <summary>Whether the catalog methods below can run: they need a dump imported with
    /// <see cref="R18DevCatalogFacets"/>' columns.</summary>
    Task<R18DevCatalogAvailability> GetCatalogAvailabilityAsync(CancellationToken ct = default);

    /// <summary>One page of the catalog matching <paramref name="filter"/> (and, when given,
    /// <paramref name="keys"/>), newest first. Distributor variants are left out; other variants of one
    /// release can still come back as separate rows (the caller collapses them). Not cross-referenced
    /// against the local library — <paramref name="keys"/> is how the caller narrows by it.</summary>
    Task<IReadOnlyList<R18DevFilmographyEntry>> GetCatalogPageAsync(
        R18DevCatalogFilter filter,
        R18DevCanonicalKeyFilter? keys,
        int offset,
        int limit,
        CancellationToken ct = default);

    /// <summary>How many distinct releases (canonical codes) <see cref="GetCatalogPageAsync"/> can
    /// page through for the same arguments.</summary>
    Task<int> CountCatalogAsync(R18DevCatalogFilter filter, R18DevCanonicalKeyFilter? keys, CancellationToken ct = default);

    /// <summary>Every r18.dev category with at least one release, by name, for the genre filter.</summary>
    Task<IReadOnlyList<R18DevCategoryOption>> GetCategoriesAsync(CancellationToken ct = default);

    /// <summary>Every studio (maker) the studio filter finds at least one release for, by name. Reads the table of the makers,
    /// which is small, and through an index only as many of a maker's releases as it takes to find one the browse shows.</summary>
    Task<IReadOnlyList<string>> GetStudiosAsync(CancellationToken ct = default);

    /// <summary>The years of the oldest and newest release dates in the dump, or null when it has none.</summary>
    Task<(int Min, int Max)?> GetReleaseYearBoundsAsync(CancellationToken ct = default);

    /// <summary>Up to <paramref name="limit"/> releases whose code starts with <paramref name="term"/>
    /// (ignoring case, hyphens and spaces): an exact code first, then newest first, one per release.
    /// Empty for a term shorter than two characters.</summary>
    Task<IReadOnlyList<R18DevFilmographyEntry>> SuggestAsync(string term, int limit, CancellationToken ct = default);
}

/// <summary>Read-only queries against the r18.dev dump's sidecar SQLite file (see
/// R18DevDumpImporter). Opened in read-only mode so it can be safely queried while a re-import is
/// building the next temp file — the atomic rename only swaps the new file in once it's complete.</summary>
public sealed partial class R18DevDumpStore(IConfiguration configuration) : IR18DevDumpStore
{
    // The columns (and their order) ReadFilmographyEntry expects — shared by the actor filmography
    // and the prefix/studio release browse so both classify compilations/VR identically.
    private const string FilmographyEntryColumnsSql = """
        v.dvd_id,
        v.title_en,
        v.title_ja,
        v.release_date,
        v.jacket_thumb_url,
        m.name_en,
        (SELECT COUNT(*) FROM video_actresses va2 WHERE va2.content_id = v.content_id) as actress_count,
        (
            EXISTS (
                SELECT 1 FROM video_categories vc
                JOIN categories cat ON cat.id = vc.category_id
                WHERE vc.content_id = v.content_id AND (cat.name_en IN ('Compilation', 'Over 4 Hours') OR cat.name_ja LIKE '%総集編%' OR cat.name_ja LIKE '%ベスト%')
            ) OR
            v.dvd_id LIKE '%BOX%' OR
            (v.title_en IS NOT NULL AND (v.title_en LIKE '%BOX%' OR v.title_en LIKE '%Collection%' OR v.title_en LIKE '%Hours%')) OR
            (SELECT COUNT(*) FROM video_actresses va2 WHERE va2.content_id = v.content_id) >= 5
        ) as is_compilation,
        (
            v.dvd_id LIKE '%VR%' OR v.dvd_id LIKE '%3DBD%' OR
            EXISTS (
                SELECT 1 FROM video_categories vc
                JOIN categories cat ON cat.id = vc.category_id
                WHERE vc.content_id = v.content_id AND (cat.name_en = 'VR' OR cat.name_ja LIKE '%VR%')
            )
        ) as is_vr
        """;

    public bool IsAvailable() => File.Exists(R18DevDumpPaths.GetDbPath(configuration));

    public void DeleteDump()
    {
        var dbPath = R18DevDumpPaths.GetDbPath(configuration);
        R18DevDumpPaths.ClearReadPool(dbPath);
        if (File.Exists(dbPath)) File.Delete(dbPath);
        // Again for a read that started before the file was gone; the first one is for Windows, which deletes no open file.
        R18DevDumpPaths.ClearReadPool(dbPath);
        var journalPath = dbPath + "-journal";
        if (File.Exists(journalPath)) File.Delete(journalPath);
    }

    public async Task<R18DevFilmographyResult> GetFilmographyForActorAsync(
        IReadOnlyCollection<string> linkedMovieCodes,
        R18DevActorNames actorNames,
        string? r18DevNameOverride,
        CancellationToken ct = default)
    {
        if (!IsAvailable())
        {
            return new R18DevFilmographyResult(false, Array.Empty<R18DevFilmographyEntry>());
        }

        using var activity = JavbuddyTracing.StartR18DevQuery("actor_filmography");
        await using var connection = await OpenReadOnlyAsync(ct);

        List<string> actressIds;
        var isGuess = false;
        if (!string.IsNullOrWhiteSpace(r18DevNameOverride))
        {
            // An explicit override is trusted exactly as given — no reordering guesswork.
            actressIds = await QueryActressIdsByRomajiAsync(connection, [r18DevNameOverride.Trim()], ct);
        }
        else
        {
            var credits = await CountCreditsOnCodesAsync(connection, linkedMovieCodes, ct);
            if (credits.Count == 1)
            {
                actressIds = [.. credits.Keys];
            }
            else
            {
                (actressIds, var tier) = await FindByNamesAsync(connection, actorNames, credits, ct);
                if (credits.Count == 0)
                {
                    // No movie of the actor to back up a name several performers can have.
                    isGuess = actressIds.Count > 1 || tier != NameTier.Main;
                }
                else if (actressIds.Count != 1)
                {
                    // Taking every co-star for the actor would list each of their unrelated filmographies as well.
                    var candidates = actressIds.Count > 0 ? actressIds : [.. credits.Keys];
                    var most = candidates.Max(id => credits[id]);
                    actressIds = [.. candidates.Where(id => credits[id] == most)];
                    isGuess = true;
                }
            }
        }

        if (actressIds.Count == 0)
        {
            return new R18DevFilmographyResult(true, Array.Empty<R18DevFilmographyEntry>());
        }

        var filmography = new List<R18DevFilmographyEntry>();
        await using (var cmd = connection.CreateCommand())
        {
            cmd.CommandText = $"""
                SELECT DISTINCT
                    {FilmographyEntryColumnsSql}
                FROM video_actresses va
                JOIN videos v ON v.content_id = va.content_id
                LEFT JOIN makers m ON m.id = v.maker_id
                WHERE va.actress_id IN ({InClause(actressIds, "a")})
                  AND v.dvd_id IS NOT NULL
                """;
            BindInClause(cmd, actressIds, "a");

            await using var reader = await cmd.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
            {
                filmography.Add(ReadFilmographyEntry(reader));
            }
        }

        return new R18DevFilmographyResult(true, DedupeByCode(filmography))
        {
            GuessedFrom = isGuess ? await QueryActressNamesAsync(connection, actressIds, ct) : []
        };
    }

    /// <summary>The actresses credited on the releases with these codes, each with how many of those releases it is
    /// (one release can have several rows).</summary>
    private static async Task<Dictionary<string, int>> CountCreditsOnCodesAsync(
        SqliteConnection connection, IReadOnlyCollection<string> linkedMovieCodes, CancellationToken ct)
    {
        var credits = new Dictionary<string, int>();
        var linkedNorms = linkedMovieCodes.Select(CodeNormalization.Normalize).Where(n => n.Length > 0).Distinct().ToList();
        if (linkedNorms.Count == 0) return credits;

        await using var cmd = connection.CreateCommand();
        cmd.CommandText = $"""
            SELECT va.actress_id, COUNT(DISTINCT v.dvd_id_norm)
            FROM videos v
            JOIN video_actresses va ON va.content_id = v.content_id
            WHERE v.dvd_id_norm IN ({InClause(linkedNorms, "n")})
            GROUP BY va.actress_id
            """;
        BindInClause(cmd, linkedNorms, "n");
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            credits[reader.GetValue(0).ToString()!] = reader.GetInt32(1);
        }
        return credits;
    }

    private enum NameTier { Main, Kana, Alias }

    /// <summary>The actresses whose name fits, by the first kind of name that fits any: the main name and kanji, then the
    /// kana reading, which different performers share, then the aliases. Only those in <paramref name="credits"/> count
    /// when it has any.</summary>
    private static async Task<(List<string> Ids, NameTier Tier)> FindByNamesAsync(
        SqliteConnection connection, R18DevActorNames names, Dictionary<string, int> credits, CancellationToken ct)
    {
        List<string> Credited(IEnumerable<string> ids) => [.. ids.Where(id => credits.Count == 0 || credits.ContainsKey(id)).Distinct()];

        var byRomaji = Credited(await QueryActressIdsByRomajiAsync(connection, NameOrderCandidates(names.DisplayName), ct));
        var byKanji = Credited(await QueryActressIdsByJapaneseNameAsync(connection, "name_kanji", [names.DisplayName, names.Kanji], ct));
        // Of namesakes in one spelling, the one who fits the other too.
        var byBoth = byRomaji.Intersect(byKanji).ToList();
        var main = byBoth.Count > 0 ? byBoth : Credited(byRomaji.Concat(byKanji));
        if (main.Count > 0) return (main, NameTier.Main);

        // Some performers have their kana name where others have the kanji.
        string?[] kana = [names.DisplayName, names.Kana];
        var byKana = Credited((await QueryActressIdsByJapaneseNameAsync(connection, "name_kana", kana, ct))
            .Concat(await QueryActressIdsByJapaneseNameAsync(connection, "name_kanji", kana, ct)));
        if (byKana.Count > 0) return (byKana, NameTier.Kana);

        return (Credited((await QueryActressIdsByRomajiAsync(connection, [.. names.Aliases.SelectMany(NameOrderCandidates)], ct))
            .Concat(await QueryActressIdsByJapaneseNameAsync(connection, "name_kanji", names.Aliases, ct))
            .Concat(await QueryActressIdsByJapaneseNameAsync(connection, "name_kana", names.Aliases, ct))), NameTier.Alias);
    }

    /// <summary>The name as given, plus — for a two-word name only — the words swapped, since
    /// r18.dev romanizes "FirstName LastName" while actorName is normally "LastName FirstName".
    /// A name of any other word count only yields the as-given form (nothing to swap).</summary>
    private static List<string> NameOrderCandidates(string? name)
    {
        var candidates = new List<string>();
        var trimmed = name?.Trim();
        if (string.IsNullOrWhiteSpace(trimmed)) return candidates;

        candidates.Add(trimmed);
        var parts = trimmed.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 2)
        {
            candidates.Add($"{parts[1]} {parts[0]}");
        }
        return candidates;
    }

    /// <summary>The actresses' names, for showing: romanized, which is also what the override is matched against, else
    /// Japanese.</summary>
    private static async Task<List<string>> QueryActressNamesAsync(SqliteConnection connection, List<string> ids, CancellationToken ct) =>
        await QueryStringListAsync(connection,
            $"SELECT DISTINCT COALESCE(NULLIF(name_romaji, ''), name_kanji) AS name FROM actresses WHERE id IN ({InClause(ids, "i")}) ORDER BY name",
            ids, "i", ct);

    /// <param name="column"><c>name_kanji</c> or <c>name_kana</c>.</param>
    private static async Task<List<string>> QueryActressIdsByJapaneseNameAsync(
        SqliteConnection connection, string column, IEnumerable<string?> names, CancellationToken ct)
    {
        var compact = names.OfType<string>().Where(JapaneseTextHelper.HasJapaneseCharacters).Select(n => n.CompactName()).Distinct().ToList();
        if (compact.Count == 0) return [];

        // The REPLACE calls are CompactName in SQL.
        return await QueryStringListAsync(connection,
            $"SELECT id FROM actresses WHERE REPLACE(REPLACE({column}, ' ', ''), '\u3000', '') IN ({InClause(compact, "jp")})",
            compact, "jp", ct);
    }

    private static async Task<List<string>> QueryActressIdsByRomajiAsync(SqliteConnection connection, List<string> names, CancellationToken ct)
    {
        if (names.Count == 0) return new List<string>();

        await using var cmd = connection.CreateCommand();
        cmd.CommandText = $"SELECT DISTINCT id FROM actresses WHERE name_romaji COLLATE NOCASE IN ({InClause(names, "nm")})";
        BindInClause(cmd, names, "nm");

        var results = new List<string>();
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            if (!reader.IsDBNull(0)) results.Add(reader.GetValue(0).ToString()!);
        }
        return results;
    }

    public async Task<string?> FindCodeAsync(string code, CancellationToken ct = default)
    {
        if (!IsAvailable()) return null;

        var asked = string.Concat(code.Where(c => !char.IsWhiteSpace(c)));
        var norm = CodeNormalization.Normalize(asked);
        if (norm.Length == 0) return null;
        var norms = CodeNormalization.GetPaddingVariants(asked);
        var contentIds = CodeNormalization.GetContentIds(asked);

        using var activity = JavbuddyTracing.StartR18DevQuery("find_code");
        await using var connection = await OpenReadOnlyAsync(ct);
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = $"""
            SELECT dvd_id FROM videos WHERE dvd_id_norm IN ({InClause(norms, "n")})
            UNION
            SELECT dvd_id FROM videos WHERE content_id IN ({InClause(contentIds, "c")}) AND dvd_id IS NOT NULL
            """;
        BindInClause(cmd, norms, "n");
        BindInClause(cmd, contentIds, "c");

        var found = new List<string>();
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            found.Add(reader.GetString(0).Trim());
        }

        // The library must go on matching the code asked for to the movie. Normalizing alone also makes one of "A1-234" and
        // "A-1234".
        var key = CodeNormalization.GetCanonicalKey(asked);
        return found
            .Where(dvdId => CodeNormalization.GetCanonicalKey(dvdId) == key)
            .OrderByDescending(dvdId => CodeNormalization.Normalize(dvdId) == norm)
            .ThenByDescending(dvdId => CodeNormalization.ScoreDvdIdForCanonical(dvdId))
            .ThenBy(dvdId => dvdId, StringComparer.Ordinal)
            .FirstOrDefault();
    }

    public async Task<R18DevMovieDetail?> GetMovieByCodeAsync(string code, CancellationToken ct = default)
    {
        if (!IsAvailable()) return null;

        var norm = CodeNormalization.Normalize(code);
        if (norm.Length == 0) return null;

        using var activity = JavbuddyTracing.StartR18DevQuery("movie_by_code");
        await using var connection = await OpenReadOnlyAsync(ct);

        string contentId, dvdId;
        string? titleEn, titleJa, commentEn, commentJa, releaseDateText, jacketFullUrl, jacketThumbUrl;
        string? galleryFullFirst, galleryFullLast, galleryThumbFirst, galleryThumbLast;
        int? runtimeMins;
        string? makerId, labelId, seriesId;

        await using (var cmd = connection.CreateCommand())
        {
            // The same dvd_id can appear under more than one content_id — prefer the row with a
            // title (same "most complete" heuristic as GetFilmographyForActorAsync).
            cmd.CommandText = """
                SELECT content_id, dvd_id, title_en, title_ja, comment_en, comment_ja, runtime_mins, release_date,
                       jacket_full_url, jacket_thumb_url, gallery_full_first, gallery_full_last,
                       gallery_thumb_first, gallery_thumb_last, maker_id, label_id, series_id
                FROM videos
                WHERE dvd_id_norm = $norm
                ORDER BY (title_en IS NOT NULL) DESC
                LIMIT 1
                """;
            cmd.Parameters.AddWithValue("$norm", norm);

            await using var reader = await cmd.ExecuteReaderAsync(ct);
            if (!await reader.ReadAsync(ct)) return null;

            contentId = reader.GetString(0);
            dvdId = reader.GetString(1);
            titleEn = reader.IsDBNull(2) ? null : reader.GetString(2);
            titleJa = reader.IsDBNull(3) ? null : reader.GetString(3);
            commentEn = reader.IsDBNull(4) ? null : reader.GetString(4);
            commentJa = reader.IsDBNull(5) ? null : reader.GetString(5);
            runtimeMins = reader.IsDBNull(6) ? null : reader.GetInt32(6);
            releaseDateText = reader.IsDBNull(7) ? null : reader.GetString(7);
            jacketFullUrl = reader.IsDBNull(8) ? null : reader.GetString(8);
            jacketThumbUrl = reader.IsDBNull(9) ? null : reader.GetString(9);
            galleryFullFirst = reader.IsDBNull(10) ? null : reader.GetString(10);
            galleryFullLast = reader.IsDBNull(11) ? null : reader.GetString(11);
            galleryThumbFirst = reader.IsDBNull(12) ? null : reader.GetString(12);
            galleryThumbLast = reader.IsDBNull(13) ? null : reader.GetString(13);
            makerId = reader.IsDBNull(14) ? null : reader.GetValue(14).ToString();
            labelId = reader.IsDBNull(15) ? null : reader.GetValue(15).ToString();
            seriesId = reader.IsDBNull(16) ? null : reader.GetValue(16).ToString();
        }

        var studio = makerId is not null ? await QueryEntityNameAsync(connection, "makers", makerId, ct) : null;
        var label = labelId is not null ? await QueryEntityNameAsync(connection, "labels", labelId, ct) : null;
        var series = seriesId is not null ? await QueryEntityNameAsync(connection, "series", seriesId, ct) : null;

        var actresses = await QueryNamesAsync(connection, """
            SELECT a.name_romaji, a.name_kanji
            FROM video_actresses va
            JOIN actresses a ON a.id = va.actress_id
            WHERE va.content_id = $contentId
            ORDER BY va.ordinality
            """, contentId, ct);

        var director = (await QueryNamesAsync(connection, """
            SELECT d.name_romaji, d.name_kanji
            FROM video_directors vd
            JOIN directors d ON d.id = vd.director_id
            WHERE vd.content_id = $contentId
            """, contentId, ct)).FirstOrDefault();

        var genres = await QueryNamesAsync(connection, """
            SELECT c.name_en, c.name_ja
            FROM video_categories vc
            JOIN categories c ON c.id = vc.category_id
            WHERE vc.content_id = $contentId
            """, contentId, ct);

        string? trailerUrl = null;
        await using (var cmd = connection.CreateCommand())
        {
            cmd.CommandText = "SELECT url FROM trailers WHERE content_id = $contentId";
            cmd.Parameters.AddWithValue("$contentId", contentId);
            var result = await cmd.ExecuteScalarAsync(ct);
            trailerUrl = result as string;
        }

        DateOnly? releaseDate = DateOnly.TryParse(releaseDateText, out var parsed) ? parsed : null;
        var posterUrl = NormalizeDumpUrl(jacketFullUrl) ?? NormalizeDumpUrl(jacketThumbUrl);

        // Prefer the full-size gallery range — the thumb range is a much smaller crop. Only fall
        // back to it when the full range is incomplete (either endpoint missing), matching
        // javinizer-go's ThumbGalleryFallback/AsymmetricGalleryFallback behavior.
        // Full gallery paths are normalized so DMM digital video thumbnail ranges (-1..-20)
        // recorded in gallery_full_first/last (e.g. MGMJ-077) map to full-size jp- preview URLs.
        var galleryUrls = !string.IsNullOrWhiteSpace(galleryFullFirst) && !string.IsNullOrWhiteSpace(galleryFullLast)
            ? ExpandGallery(NormalizeFullGalleryPath(galleryFullFirst), NormalizeFullGalleryPath(galleryFullLast))
            : ExpandGallery(NormalizeFullGalleryPath(galleryThumbFirst), NormalizeFullGalleryPath(galleryThumbLast));

        var galleryThumbUrls = !string.IsNullOrWhiteSpace(galleryThumbFirst) && !string.IsNullOrWhiteSpace(galleryThumbLast)
            ? ExpandGallery(galleryThumbFirst, galleryThumbLast)
            : Array.Empty<string>();

        return new R18DevMovieDetail(dvdId, titleEn, titleJa, commentEn, commentJa, runtimeMins, releaseDate,
            posterUrl, studio, label, series, director, actresses, genres, trailerUrl, galleryUrls, galleryThumbUrls,
            CatalogRef(seriesId, series), CatalogRef(labelId, label));
    }

    private static R18DevCatalogRef? CatalogRef(string? id, string? name) =>
        long.TryParse(id, out var parsed) && !string.IsNullOrWhiteSpace(name) ? new R18DevCatalogRef(parsed, name) : null;

    private static async Task<string?> QueryEntityNameAsync(SqliteConnection connection, string table, string id, CancellationToken ct)
    {
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = $"SELECT name_en, name_ja FROM {table} WHERE id = $id";
        cmd.Parameters.AddWithValue("$id", id);

        await using var reader = await cmd.ExecuteReaderAsync(ct);
        if (!await reader.ReadAsync(ct)) return null;

        var nameEn = reader.IsDBNull(0) ? null : reader.GetString(0);
        var nameJa = reader.IsDBNull(1) ? null : reader.GetString(1);
        return !string.IsNullOrWhiteSpace(nameEn) ? nameEn : nameJa;
    }

    /// <summary>Runs a two-column (primary-name, fallback-name) query scoped to $contentId and
    /// returns one non-blank name per row, preferring the first column. Shared by the
    /// actress/director/genre lookups in GetMovieByCodeAsync — same "romaji/en, falling back to
    /// kanji/ja" shape each time, just different tables.</summary>
    private static async Task<List<string>> QueryNamesAsync(SqliteConnection connection, string sql, string contentId, CancellationToken ct)
    {
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = sql;
        cmd.Parameters.AddWithValue("$contentId", contentId);

        var names = new List<string>();
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            var primary = reader.IsDBNull(0) ? null : reader.GetString(0);
            var fallback = reader.IsDBNull(1) ? null : reader.GetString(1);
            var name = !string.IsNullOrWhiteSpace(primary) ? primary : fallback;
            if (!string.IsNullOrWhiteSpace(name)) names.Add(name);
        }
        return names;
    }

    // DMM's image CDN — dump paths are relative to this. pics.dmm.co.jp, not
    // awsimgsrc.dmm.com/dig/: the dump mixes path shapes from different DMM services (e.g.
    // "digital/video/{id}/{id}pl" vs. "mono/movie/adult/{id}/{id}ps" for mono/physical-media
    // titles), and awsimgsrc's /dig/ prefix only resolves the "digital/" shape — it 404s (DMM
    // then serves a small "Now Printing" placeholder graphic, not an error) for "mono/" and
    // presumably other non-digital service paths. pics.dmm.co.jp serves every shape correctly.
    private const string DmmImageCdnBase = "https://pics.dmm.co.jp/";

    /// <summary>Resolves a dump-relative image path (e.g. "digital/video/x/xps") to an absolute
    /// DMM CDN URL, appending ".jpg" when the path has no extension of its own. Already-absolute
    /// URLs pass through unchanged.</summary>
    public static string? NormalizeDumpUrl(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        var trimmed = path.Trim();
        if (trimmed.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || trimmed.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            return trimmed;
        }
        return Path.HasExtension(trimmed) ? $"{DmmImageCdnBase}{trimmed}" : $"{DmmImageCdnBase}{trimmed}.jpg";
    }

    /// <summary>Normalizes a DMM digital video (or amateur) gallery path or URL to use the
    /// high-resolution full preview filename variant ("jp-") instead of the thumbnail variant
    /// ("-" for digital/video, "js-" for digital/amateur). In the r18.dev dump, many titles (e.g.
    /// MGMJ-077) recorded the thumbnail path in gallery_full_first/last; normalizing repairs them
    /// so full-resolution preview images are resolved.</summary>
    public static string? NormalizeFullGalleryPath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;

        var trimmed = path.Trim();
        var extension = Path.GetExtension(trimmed);
        var withoutExtension = string.IsNullOrEmpty(extension) ? trimmed : trimmed[..^extension.Length];

        var dash = withoutExtension.LastIndexOf('-');
        if (dash < 0) return trimmed;

        if (!int.TryParse(withoutExtension[(dash + 1)..], out _)) return trimmed;

        var prefix = withoutExtension[..dash];
        var suffix = withoutExtension[(dash + 1)..];

        if (trimmed.Contains("digital/video/", StringComparison.OrdinalIgnoreCase))
        {
            if (!prefix.EndsWith("jp", StringComparison.OrdinalIgnoreCase))
            {
                prefix += "jp";
                return $"{prefix}-{suffix}{extension}";
            }
        }
        else if (trimmed.Contains("digital/amateur/", StringComparison.OrdinalIgnoreCase))
        {
            if (prefix.EndsWith("js", StringComparison.OrdinalIgnoreCase))
            {
                prefix = prefix[..^2] + "jp";
                return $"{prefix}-{suffix}{extension}";
            }
        }

        return trimmed;
    }

    /// <summary>Expands a "first"/"last" numbered-filename gallery range (e.g.
    /// ".../xjp-1" .. ".../xjp-12") into individual image URLs. Requires both endpoints to share
    /// the same prefix and a non-decreasing numeric suffix, and caps the range at 1000 images as
    /// a guard against a corrupt/mismatched pair producing a huge loop. Mirrors javinizer-go's
    /// ExpandGallery.</summary>
    public static IReadOnlyList<string> ExpandGallery(string? first, string? last)
    {
        if (string.IsNullOrWhiteSpace(first) || string.IsNullOrWhiteSpace(last)) return Array.Empty<string>();

        var (prefixFirst, numFirst) = SplitTrailingNumber(first);
        var (prefixLast, numLast) = SplitTrailingNumber(last);
        if (prefixFirst is null || prefixLast is null || prefixFirst != prefixLast) return Array.Empty<string>();
        if (numFirst > numLast || numLast - numFirst + 1 > 1000) return Array.Empty<string>();

        var urls = new List<string>(numLast - numFirst + 1);
        for (var n = numFirst; n <= numLast; n++)
        {
            urls.Add(NormalizeDumpUrl($"{prefixFirst}{n}")!);
        }
        return urls;
    }

    private static (string? Prefix, int Number) SplitTrailingNumber(string path)
    {
        var dash = path.LastIndexOf('-');
        if (dash < 0) return (null, 0);
        return int.TryParse(path[(dash + 1)..], out var num) ? (path[..(dash + 1)], num) : (null, 0);
    }

    private static R18DevFilmographyEntry ReadFilmographyEntry(SqliteDataReader reader)
    {
        var dvdId = reader.GetString(0);
        var titleEn = reader.IsDBNull(1) ? null : reader.GetString(1);
        var titleJa = reader.IsDBNull(2) ? null : reader.GetString(2);
        var releaseDateText = reader.IsDBNull(3) ? null : reader.GetString(3);
        var jacketThumbUrl = reader.IsDBNull(4) ? null : reader.GetString(4);
        var makerName = reader.IsDBNull(5) ? null : reader.GetString(5);
        var actressCount = reader.IsDBNull(6) ? 1 : Convert.ToInt32(reader.GetValue(6));
        var isCompilation = !reader.IsDBNull(7) && Convert.ToInt64(reader.GetValue(7)) != 0;
        var isVr = !reader.IsDBNull(8) && Convert.ToInt64(reader.GetValue(8)) != 0;

        DateOnly? releaseDate = DateOnly.TryParse(releaseDateText, out var parsed) ? parsed : null;

        return new R18DevFilmographyEntry(
            dvdId,
            titleEn,
            titleJa,
            releaseDate,
            NormalizeDumpUrl(jacketThumbUrl),
            makerName,
            actressCount,
            isCompilation,
            isVr);
    }

    // The same dvd_id can appear under more than one content_id (e.g. sold through more than
    // one service/site with slightly different metadata) — collapse to one row per movie
    // code, preferring the most complete-looking row when they disagree.
    private static List<R18DevFilmographyEntry> DedupeByCode(IEnumerable<R18DevFilmographyEntry> entries) => entries
        .GroupBy(m => CodeNormalization.Normalize(m.DvdId))
        .Select(g => g
            .OrderByDescending(m => !string.IsNullOrWhiteSpace(m.TitleEn))
            .ThenByDescending(m => !string.IsNullOrWhiteSpace(m.PosterUrl))
            .ThenByDescending(m => !string.IsNullOrWhiteSpace(m.MakerName))
            .First())
        .OrderByDescending(m => m.ReleaseDate)
        .ToList();

    private static string EscapeLike(string value) =>
        value.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_");

    private static string InClause(IReadOnlyCollection<string> values, string prefix) =>
        string.Join(",", Enumerable.Range(0, values.Count).Select(i => $"${prefix}{i}"));

    private static void BindInClause(SqliteCommand cmd, IReadOnlyCollection<string> values, string prefix)
    {
        var i = 0;
        foreach (var value in values)
        {
            cmd.Parameters.AddWithValue($"${prefix}{i}", value);
            i++;
        }
    }

    private static async Task<List<string>> QueryStringListAsync(SqliteConnection connection, string sql, IReadOnlyCollection<string> inValues, string prefix, CancellationToken ct)
    {
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = sql;
        BindInClause(cmd, inValues, prefix);

        var results = new List<string>();
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            if (!reader.IsDBNull(0)) results.Add(reader.GetValue(0).ToString()!);
        }
        return results;
    }
}
