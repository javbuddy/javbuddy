using Javbuddy.Models;
using Javbuddy.Services.Torrents;

namespace Javbuddy.Services.Javinizer;

/// <summary>Applies a javinizer-go scrape result onto a Movie's Meta* fields.</summary>
public static class MovieMetadataMapper
{
    /// <summary>For a movie just added: takes everything over, blanks included. One the user may have edited gets
    /// <see cref="FillMissing"/>.</summary>
    public static void Apply(Movie movie, MovieViewDto meta, DateTime now)
    {
        movie.MetaTitle = ResolveTitle(meta);
        movie.MetaOriginalTitle = meta.OriginalTitle;
        movie.MetaDescription = meta.Description;
        movie.MetaReleaseDate = meta.ReleaseDate;
        FillRuntime(movie, meta);
        movie.MetaDirector = meta.Director;
        movie.MetaStudio = meta.Maker;
        movie.MetaLabel = meta.Label;
        movie.MetaSeries = meta.Series;
        movie.MetaRatingScore = meta.RatingScore;
        movie.MetaRatingVotes = meta.RatingVotes;
        movie.MetaCoverUrl = ResolveCoverUrl(meta);
        // javinizer-go's live scrape API has no distinct backdrop/fanart field (only
        // poster_url/cover_url — see JavinizerDtos.MovieViewDto), so a Missing/non-local movie has
        // nothing else to use for the hero background. The full cover is already landscape-shaped
        // (see PosterCropGeometry — that's exactly the image RemotePosterCropService crops down
        // for the poster), so it doubles as a perfectly good backdrop as-is, no cropping needed.
        movie.MetaBackdropUrl = movie.MetaCoverUrl;
        movie.MetaActresses = FormatActresses(meta.Actresses);
        movie.MetaGenres = FormatGenres(meta.Genres);
        movie.MetaSourceName = meta.SourceName;
        movie.MetaSourceUrl = meta.SourceUrl;
        movie.MetaFetchedAt = now;
    }

    /// <summary>For a rescan: fills only what is empty, and never replaces or blanks a value, which may be the user's own.
    /// "Refresh with Javinizer" is what replaces, field by field. The genres aren't here, because whether the movie has
    /// any is up to its tag links. Returns whether anything was filled in.</summary>
    /// <param name="fillRuntime">False for a movie whose video is shorter than the release: its runtime stays as it is.</param>
    public static bool FillMissing(Movie movie, MovieViewDto meta, DateTime now, bool fillRuntime)
    {
        var filled = false;
        movie.MetaTitle = Fill(movie.MetaTitle, ResolveTitle(meta));
        movie.MetaOriginalTitle = Fill(movie.MetaOriginalTitle, meta.OriginalTitle);
        movie.MetaDescription = Fill(movie.MetaDescription, meta.Description);
        if (movie.MetaReleaseDate is null && meta.ReleaseDate is not null)
        {
            movie.MetaReleaseDate = meta.ReleaseDate;
            filled = true;
        }
        if (fillRuntime && FillRuntime(movie, meta)) filled = true;
        movie.MetaDirector = Fill(movie.MetaDirector, meta.Director);
        movie.MetaStudio = Fill(movie.MetaStudio, meta.Maker);
        movie.MetaLabel = Fill(movie.MetaLabel, meta.Label);
        movie.MetaSeries = Fill(movie.MetaSeries, meta.Series);
        // The votes belong to the score, so they only come with it.
        if (movie.MetaRatingScore is null && meta.RatingScore is not null)
        {
            movie.MetaRatingScore = meta.RatingScore;
            movie.MetaRatingVotes ??= meta.RatingVotes;
            filled = true;
        }
        movie.MetaCoverUrl = Fill(movie.MetaCoverUrl, ResolveCoverUrl(meta));
        movie.MetaBackdropUrl = Fill(movie.MetaBackdropUrl, movie.MetaCoverUrl);
        movie.MetaActresses = Fill(movie.MetaActresses, FormatActresses(meta.Actresses));
        movie.MetaSourceName = Fill(movie.MetaSourceName, meta.SourceName);
        // The page of another source than the one named isn't where the details came from.
        if (movie.MetaSourceName == meta.SourceName) movie.MetaSourceUrl = Fill(movie.MetaSourceUrl, meta.SourceUrl);
        if (filled || movie.MetaFetchedAt is null) movie.MetaFetchedAt = now;
        return filled;

        string? Fill(string? stored, string? scraped)
        {
            if (!string.IsNullOrWhiteSpace(stored) || string.IsNullOrWhiteSpace(scraped)) return stored;
            filled = true;
            return scraped;
        }
    }

    /// <summary>Only when empty: removing scenes stores the shortened length here, which the scraped one must not replace.</summary>
    private static bool FillRuntime(Movie movie, MovieViewDto meta)
    {
        if (movie.MetaRuntimeMinutes is > 0 || ResolveRuntime(meta) is not { } runtime) return false;
        movie.MetaRuntimeMinutes = runtime;
        return true;
    }

    /// <summary>The scraped runtime in whole minutes, or null when javinizer-go doesn't know it, for which it sends 0.</summary>
    public static int? ResolveRuntime(MovieViewDto meta) => meta.Runtime is > 0 ? meta.Runtime : null;

    /// <summary>Shared with the selective "Refresh with Javinizer" field picker, which needs
    /// the same title-resolution fallback when previewing/applying just the Title field.
    /// Prepends the movie's DVD ID / release code if not already present.</summary>
    public static string? ResolveTitle(MovieViewDto meta, string? code = null)
    {
        var rawTitle = string.IsNullOrWhiteSpace(meta.Title) ? meta.DisplayTitle : meta.Title;
        if (string.IsNullOrWhiteSpace(rawTitle))
        {
            return null;
        }

        var trimmed = rawTitle.Trim();
        var effectiveCode = !string.IsNullOrWhiteSpace(code) ? code.Trim() : meta.Id?.Trim();
        if (string.IsNullOrWhiteSpace(effectiveCode))
        {
            return trimmed;
        }

        if ((!string.IsNullOrWhiteSpace(code) && StartsWithCode(trimmed, code)) ||
            (!string.IsNullOrWhiteSpace(meta.Id) && StartsWithCode(trimmed, meta.Id)))
        {
            return trimmed;
        }

        return $"{effectiveCode} {trimmed}";
    }

    private static bool StartsWithCode(string title, string code)
    {
        if (string.IsNullOrWhiteSpace(title) || string.IsNullOrWhiteSpace(code))
        {
            return false;
        }

        var trimmedCode = code.Trim();
        if (!title.StartsWith(trimmedCode, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (title.Length == trimmedCode.Length)
        {
            return true;
        }

        return !char.IsAsciiLetterOrDigit(title[trimmedCode.Length]);
    }

    /// <summary>Shared with the selective "Refresh with Javinizer" field picker.</summary>
    public static string? ResolveCoverUrl(MovieViewDto meta) =>
        string.IsNullOrWhiteSpace(meta.CoverUrl) ? meta.PosterUrl : meta.CoverUrl;

    /// <summary>Shared with the selective "Refresh with Javinizer" field picker, which needs
    /// the same comma-joined display format to preview the incoming value before it's applied.
    /// javinizer-go aggregates cast from several scrapers, which can list one actress in both name
    /// orderings, as one combined field, or twice: an entry sharing any identity key (DMM id,
    /// either name ordering, Japanese name) with an earlier one is dropped, keeping the first.</summary>
    public static string? FormatActresses(IReadOnlyList<ActressViewDto>? actresses)
    {
        var names = ActressNames(actresses);
        return names.Count > 0 ? string.Join(", ", names) : null;
    }

    /// <summary>The cast <see cref="FormatActresses"/> joins: each actress's display name, duplicates dropped, in order.</summary>
    public static List<string> ActressNames(IReadOnlyList<ActressViewDto>? actresses)
    {
        if (actresses is not { Count: > 0 }) return [];

        var seenKeys = new HashSet<string>(StringComparer.Ordinal);
        var names = new List<string>();
        foreach (var actress in actresses)
        {
            var name = FormatActressName(actress);
            if (name.Length == 0) continue;

            var keys = SortSourceHelper.ActressSourceKeys(actress).ToList();
            var isDuplicate = keys.Any(seenKeys.Contains);
            // A duplicate's keys still count, so a third entry matching only the duplicate is caught.
            seenKeys.UnionWith(keys);
            if (!isDuplicate) names.Add(name);
        }
        return names;
    }

    /// <summary>Shared with the selective "Refresh with Javinizer" field picker.</summary>
    public static string? FormatGenres(IReadOnlyList<GenreViewDto>? genres) =>
        genres is { Count: > 0 }
            ? string.Join(", ", genres.Select(g => g.Name))
            : null;

    private static string FormatActressName(ActressViewDto a)
    {
        if (!string.IsNullOrWhiteSpace(a.LastName) || !string.IsNullOrWhiteSpace(a.FirstName))
        {
            return $"{a.LastName} {a.FirstName}".Trim();
        }
        return a.JapaneseName ?? "";
    }
}
