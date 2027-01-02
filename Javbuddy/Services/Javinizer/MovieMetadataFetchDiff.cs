using Javbuddy.Models;

namespace Javbuddy.Services.Javinizer;

/// <summary>A field "Refresh with Javinizer" can apply (<see cref="MovieMetadataImportOptions"/>).</summary>
public enum MovieMetadataField
{
    Title,
    OriginalTitle,
    ReleaseDate,
    Studio,
    Label,
    Series,
    Director,
    Runtime,
    Description,
    Cast,
    Genres,
    Cover,
}

/// <summary>One field's current and scraped value, as text (a date as "yyyy-MM-dd", the runtime in minutes).
/// <see cref="Incoming"/> is null when the scrape has no value for it, in which case applying it changes nothing;
/// <see cref="Changed"/> says the scrape has a value that differs from the current one and describes the movie's video, which
/// the runtime of a movie with removed scenes doesn't.</summary>
public sealed record MovieMetadataFieldDiff(MovieMetadataField Field, string? Current, string? Incoming, bool Changed);

/// <summary>The "Refresh with Javinizer" field picker's comparison of a movie with a javinizer-go scrape
/// (<see cref="Services.Movies.IMovieService.FetchJavinizerMetadataAsync"/>): which fields the scrape would change.
/// The modal pre-selects exactly the changed ones.</summary>
public static class MovieMetadataFetchDiff
{
    /// <param name="scrapedActresses">The fetch result's cast as applying it would store it; the raw scraped cast is
    /// used when it's null.</param>
    /// <param name="isShortened">Scenes were removed from the movie's video (<see cref="Services.Movies.MovieMetadataFetchResult"/>).</param>
    public static IReadOnlyList<MovieMetadataFieldDiff> Build(Movie movie, MovieViewDto scraped, string? scrapedActresses, bool isShortened = false)
    {
        var incomingCast = scrapedActresses ?? MovieMetadataMapper.FormatActresses(scraped.Actresses);
        return
        [
            Text(MovieMetadataField.Title, movie.MetaTitle, MovieMetadataMapper.ResolveTitle(scraped, movie.Code)),
            Text(MovieMetadataField.OriginalTitle, movie.MetaOriginalTitle, scraped.OriginalTitle),
            new(MovieMetadataField.ReleaseDate, FormatDate(movie.MetaReleaseDate), FormatDate(scraped.ReleaseDate), DiffersDate(movie.MetaReleaseDate, scraped.ReleaseDate)),
            Text(MovieMetadataField.Studio, movie.MetaStudio, scraped.Maker),
            Text(MovieMetadataField.Label, movie.MetaLabel, scraped.Label),
            Text(MovieMetadataField.Series, movie.MetaSeries, scraped.Series),
            Text(MovieMetadataField.Director, movie.MetaDirector, scraped.Director),
            new(MovieMetadataField.Runtime, movie.MetaRuntimeMinutes?.ToString(System.Globalization.CultureInfo.InvariantCulture), MovieMetadataMapper.ResolveRuntime(scraped)?.ToString(System.Globalization.CultureInfo.InvariantCulture), DiffersRuntime(movie.MetaRuntimeMinutes, scraped, isShortened)),
            Text(MovieMetadataField.Description, movie.MetaDescription, scraped.Description),
            Text(MovieMetadataField.Cast, movie.MetaActresses, incomingCast),
            Text(MovieMetadataField.Genres, movie.MetaGenres, MovieMetadataMapper.FormatGenres(scraped.Genres)),
            Text(MovieMetadataField.Cover, movie.MetaCoverUrl, MovieMetadataMapper.ResolveCoverUrl(scraped)),
        ];
    }

    /// <summary>The import options that apply exactly <paramref name="fields"/>.</summary>
    public static MovieMetadataImportOptions ToImportOptions(IEnumerable<MovieMetadataField> fields)
    {
        var options = new MovieMetadataImportOptions();
        foreach (var field in fields)
        {
            switch (field)
            {
                case MovieMetadataField.Title: options.ImportTitle = true; break;
                case MovieMetadataField.OriginalTitle: options.ImportOriginalTitle = true; break;
                case MovieMetadataField.ReleaseDate: options.ImportReleaseDate = true; break;
                case MovieMetadataField.Studio: options.ImportStudio = true; break;
                case MovieMetadataField.Label: options.ImportLabel = true; break;
                case MovieMetadataField.Series: options.ImportSeries = true; break;
                case MovieMetadataField.Director: options.ImportDirector = true; break;
                case MovieMetadataField.Runtime: options.ImportRuntime = true; break;
                case MovieMetadataField.Description: options.ImportDescription = true; break;
                case MovieMetadataField.Cast: options.ImportActresses = true; break;
                case MovieMetadataField.Genres: options.ImportGenres = true; break;
                case MovieMetadataField.Cover: options.ImportCover = true; break;
                default: throw new ArgumentOutOfRangeException(nameof(fields), field, null);
            }
        }
        return options;
    }

    /// <summary>The fields <paramref name="options"/> apply.</summary>
    public static IEnumerable<MovieMetadataField> FieldsOf(MovieMetadataImportOptions options) => Enum.GetValues<MovieMetadataField>().Where(field => field switch
    {
        MovieMetadataField.Title => options.ImportTitle,
        MovieMetadataField.OriginalTitle => options.ImportOriginalTitle,
        MovieMetadataField.ReleaseDate => options.ImportReleaseDate,
        MovieMetadataField.Studio => options.ImportStudio,
        MovieMetadataField.Label => options.ImportLabel,
        MovieMetadataField.Series => options.ImportSeries,
        MovieMetadataField.Director => options.ImportDirector,
        MovieMetadataField.Runtime => options.ImportRuntime,
        MovieMetadataField.Description => options.ImportDescription,
        MovieMetadataField.Cast => options.ImportActresses,
        MovieMetadataField.Genres => options.ImportGenres,
        MovieMetadataField.Cover => options.ImportCover,
        _ => throw new ArgumentOutOfRangeException(nameof(options), field, null),
    });

    /// <summary>The scrape has a value, and it isn't the current one (ignoring surrounding whitespace).</summary>
    public static bool Differs(string? current, string? incoming) =>
        !string.IsNullOrWhiteSpace(incoming) && !string.Equals(current?.Trim(), incoming.Trim(), StringComparison.Ordinal);

    /// <summary>The scrape has a date, on another day than the current one.</summary>
    public static bool DiffersDate(DateTime? current, DateTime? incoming) =>
        incoming.HasValue && (!current.HasValue || current.Value.Date != incoming.Value.Date);

    /// <summary>The scrape has a runtime other than the current one. Never for a shortened video: the scraped one is that of the
    /// whole release.</summary>
    public static bool DiffersRuntime(int? current, MovieViewDto scraped, bool isShortened) =>
        !isShortened && MovieMetadataMapper.ResolveRuntime(scraped) is { } incoming && current != incoming;

    private static MovieMetadataFieldDiff Text(MovieMetadataField field, string? current, string? incoming) =>
        new(field, NullIfBlank(current), NullIfBlank(incoming), Differs(current, incoming));

    private static string? NullIfBlank(string? value) => string.IsNullOrWhiteSpace(value) ? null : value;

    private static string? FormatDate(DateTime? value) =>
        value?.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
}
