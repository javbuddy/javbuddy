using Javbuddy.Services.Common;
using Javbuddy.Services.Javinizer;
using Javbuddy.Services.R18Dev;

namespace Javbuddy.Services.Movies;

public enum MovieLookupSource
{
    R18Dev,
    Javinizer,
}

/// <summary>A release's metadata as a source reports it, for a code that may not be in the library.
/// <see cref="MovieId"/> and <see cref="MatchedCode"/> name the tracked movie the code matches, when there is one.
/// <see cref="State"/> is where the library stands on the code, as <see cref="ILibraryCodeStatusService"/> says.</summary>
public sealed record MovieLookupResult(
    string Code,
    MovieLookupSource Source,
    string? Title,
    string? OriginalTitle,
    string? Description,
    DateOnly? ReleaseDate,
    int? RuntimeMinutes,
    string? Studio,
    string? Label,
    string? Series,
    string? Director,
    IReadOnlyList<string> Actresses,
    IReadOnlyList<string> Genres,
    string? CoverUrl,
    string? TrailerUrl,
    int? MovieId,
    string? MatchedCode,
    LibraryCodeState State)
{
    public bool Tracked => MovieId is not null;
}

/// <summary><see cref="Result"/> is null when r18.dev doesn't know the code and javinizer-go gave nothing;
/// <see cref="Failure"/> then says whether it knows no such release, failed or isn't configured, and
/// <see cref="JavinizerError"/> what it answered (null when it isn't configured).</summary>
public sealed record MovieLookupOutcome(MovieLookupResult? Result, string? JavinizerError = null, JavinizerScrapeFailure Failure = JavinizerScrapeFailure.Failed);

public interface IMovieLookupService
{
    /// <summary>Metadata for <paramref name="code"/> without adding it: the r18.dev dump's entry first, else a
    /// javinizer-go scrape (skipped when javinizer-go isn't configured), plus where the library stands on it. Writes
    /// nothing.</summary>
    Task<MovieLookupOutcome> LookupAsync(string code, CancellationToken ct = default);
}

/// <summary>The API's <c>/movies/lookup</c> (Radarr's <c>/movie/lookup</c>): the same two sources the add flow and
/// Movie Detail's preview use, read-only.</summary>
public sealed class MovieLookupService(
    IR18DevReleaseBrowseService r18Dev,
    IJavinizerClient javinizer,
    ILibraryCodeMatcher matcher,
    IMovieGridQueryService gridQueries) : IMovieLookupService
{
    public async Task<MovieLookupOutcome> LookupAsync(string code, CancellationToken ct = default)
    {
        var match = await matcher.MatchAsync(code, ct);
        var downloading = await LibraryCodeStates.GetDownloadingCodesAsync([match.Tracked], gridQueries, ct);
        var state = LibraryCodeStates.Of(match.Tracked, match.Deleted is not null, downloading);

        if (await r18Dev.GetPreviewAsync(code, ct) is { } preview)
        {
            return new MovieLookupOutcome(FromR18Dev(preview, match.Tracked, state));
        }

        if (await javinizer.GetBaseUrlAsync(ct) is null)
        {
            return new MovieLookupOutcome(null, Failure: JavinizerScrapeFailure.NotConfigured);
        }

        var scrape = await javinizer.ScrapeAsync(code, ct);
        return scrape is { Success: true, Movie: { } scraped }
            ? new MovieLookupOutcome(FromJavinizer(code, scraped, match.Tracked, state))
            : new MovieLookupOutcome(null, scrape.ErrorMessage ?? "javinizer-go returned no metadata for this code.", scrape.Failure);
    }

    public static MovieLookupResult FromR18Dev(R18DevMovieDetail detail, TrackedMovieRef? tracked, LibraryCodeState state) => new(
        detail.DvdId,
        MovieLookupSource.R18Dev,
        detail.TitleEn.TrimToNull() ?? detail.TitleJa.TrimToNull(),
        detail.TitleJa.TrimToNull(),
        detail.Description.TrimToNull(),
        detail.ReleaseDate,
        detail.RuntimeMinutes,
        detail.Studio.TrimToNull(),
        detail.Label.TrimToNull(),
        detail.Series.TrimToNull(),
        detail.Director.TrimToNull(),
        detail.Actresses,
        detail.Genres,
        detail.PosterUrl.TrimToNull(),
        detail.TrailerUrl.TrimToNull(),
        tracked?.Id,
        tracked?.Code,
        state);

    public static MovieLookupResult FromJavinizer(string code, MovieViewDto scraped, TrackedMovieRef? tracked, LibraryCodeState state) => new(
        scraped.Id.TrimToNull() ?? code,
        MovieLookupSource.Javinizer,
        scraped.Title.TrimToNull() ?? scraped.DisplayTitle.TrimToNull(),
        scraped.OriginalTitle.TrimToNull(),
        scraped.Description.TrimToNull(),
        scraped.ReleaseDate is { } released ? DateOnly.FromDateTime(released) : null,
        MovieMetadataMapper.ResolveRuntime(scraped),
        scraped.Maker.TrimToNull(),
        scraped.Label.TrimToNull(),
        scraped.Series.TrimToNull(),
        scraped.Director.TrimToNull(),
        MovieMetadataMapper.ActressNames(scraped.Actresses),
        [.. (scraped.Genres ?? []).Select(g => g.Name).OfType<string>().Where(n => !string.IsNullOrWhiteSpace(n))],
        MovieMetadataMapper.ResolveCoverUrl(scraped).TrimToNull(),
        scraped.TrailerUrl.TrimToNull(),
        tracked?.Id,
        tracked?.Code,
        state);
}
