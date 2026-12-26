using Javbuddy.Models;
using Javbuddy.Services.MovieDiscovery;
using Javbuddy.Services.Movies;
using Javbuddy.Services.R18Dev;

namespace Javbuddy.Services.Api;

// r18.dev catalog and discovery mapping (ApiCatalogContracts.cs).
public static partial class ApiMappers
{
    /// <summary>The row's link is already app-relative and names the tracked movie's code when there is one.
    /// <paramref name="downloading"/> is what <see cref="LibraryCodeStates.GetDownloadingCodesAsync"/> read for the
    /// rows.</summary>
    public static CatalogRelease ToCatalogRelease(R18DevReleaseRow row, IReadOnlySet<string> downloading) => new(
        row.Movie.DvdId,
        FirstNonBlank(row.Movie.TitleEn, row.Movie.TitleJa),
        NullIfBlank(row.Movie.TitleJa),
        row.Movie.ReleaseDate,
        NullIfBlank(row.Movie.MakerName),
        row.Movie.IsVr,
        row.Movie.IsCompilation,
        row.Movie.ActressCount,
        NullIfBlank(row.Movie.PosterUrl),
        ToCodeLibraryStatus(LibraryCodeStates.Of(row.Tracked, row.PreviouslyDeleted, downloading)),
        row.LinkUrl);

    public static CatalogReleaseDetail ToCatalogReleaseDetail(R18DevMovieDetail detail, LibraryCodeMatch match, IReadOnlySet<string> downloading)
    {
        var matchedCode = match.Tracked?.Code ?? match.Deleted?.Code;
        return new CatalogReleaseDetail(
            detail.DvdId,
            FirstNonBlank(detail.TitleEn, detail.TitleJa),
            NullIfBlank(detail.TitleJa),
            NullIfBlank(detail.Description),
            detail.ReleaseDate,
            detail.RuntimeMinutes,
            NullIfBlank(detail.Studio),
            NullIfBlank(detail.Label),
            NullIfBlank(detail.Series),
            NullIfBlank(detail.Director),
            detail.Actresses,
            detail.Genres,
            NullIfBlank(detail.PosterUrl),
            NullIfBlank(detail.TrailerUrl),
            detail.GalleryUrls,
            ToCodeLibraryStatus(LibraryCodeStates.Of(match.Tracked, match.Deleted is not null, downloading)),
            match.Tracked?.Id,
            matchedCode,
            MovieWebUrl(match.Tracked?.Code ?? detail.DvdId));
    }

    public static CatalogRelated ToCatalogRelated(R18DevRelatedReleases related, IReadOnlySet<string> downloading) => new(
        related.Series is { } series ? new CatalogRef(series.Id, series.Name) : null,
        related.Label is { } label ? new CatalogRef(label.Id, label.Name) : null,
        [.. related.Rows.Select(r => ToCatalogRelease(r, downloading))],
        related.Total);

    public static DiscoverCandidateItem ToDiscoverCandidateItem(DiscoveredMovieCandidateView view) => new(
        view.Candidate.Id,
        view.Candidate.Code,
        view.Candidate.Title,
        view.Candidate.Studio,
        DateOf(view.Candidate.ReleaseDate),
        view.Candidate.IsUpcoming,
        [.. view.Actresses.Select(a => new DiscoverActressName(a.Name, a.ActorId))],
        NullIfBlank(view.Candidate.CoverImageUrl),
        MovieWebUrl(view.Candidate.Code));

    public static ApiDiscoverStatus ToApiDiscoverStatus(DiscoveredMovieStatus status) => status switch
    {
        DiscoveredMovieStatus.Dismissed => ApiDiscoverStatus.Dismissed,
        DiscoveredMovieStatus.Added => ApiDiscoverStatus.Added,
        _ => ApiDiscoverStatus.New,
    };

    public static DiscoverCandidate ToDiscoverCandidate(DiscoveredMovieCandidateView view) => new(
        view.Candidate.Id,
        view.Candidate.Code,
        view.Candidate.Title,
        view.Candidate.Studio,
        DateOf(view.Candidate.ReleaseDate),
        view.Candidate.IsUpcoming,
        ToApiDiscoverStatus(view.Candidate.Status),
        NullIfBlank(view.Candidate.CoverImageUrl),
        view.Candidate.GalleryImageUrls,
        [.. view.Actresses.Select(a => new DiscoverActress(
            a.Name,
            a.ActorId,
            a is { ActorId: not null, ActorDisplayName: { } name } ? ActorWebUrl(name) : null))],
        Utc(view.Candidate.FirstSeenAt),
        MovieWebUrl(view.Candidate.Code));

    private static string? FirstNonBlank(string? first, string? second) =>
        !string.IsNullOrWhiteSpace(first) ? first : NullIfBlank(second);
}
