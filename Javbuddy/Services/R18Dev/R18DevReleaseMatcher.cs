using Javbuddy.Models;
using Javbuddy.Services.Movies;

namespace Javbuddy.Services.R18Dev;

public sealed record R18DevReleaseRow(
    R18DevFilmographyEntry Movie,
    string StatusClass,
    string StatusLabel,
    string LinkUrl,
    string CanonicalKey)
{
    /// <summary>The library movie the release matched, whose status <see cref="StatusClass"/> shows; null when the library
    /// doesn't track it.</summary>
    public TrackedMovieRef? Tracked { get; init; }

    /// <summary>True when the local library tracks this release (Got or Wanted); false for one
    /// only r18.dev knows about.</summary>
    public bool InLibrary => StatusClass is "got" or "wanted";
    public bool PreviouslyDeleted => StatusClass == "deleted";
}

/// <summary>Cross-references r18.dev releases against the local library (which needs the main
/// AppDbContext, so the sidecar-backed store can't do it) — shared by the actor Missing page and
/// the Movies page's "All releases" browse.</summary>
public static class R18DevReleaseMatcher
{
    /// <summary>Matches each entry to a local movie by exact normalized code first, then by
    /// canonical key (tolerating zero-padding and distributor/retailer prefixes and suffixes), the
    /// rule <see cref="LibraryCodeIndex"/> holds. Unmatched entries get the class "missing" and count as untracked.</summary>
    public static List<R18DevReleaseRow> Classify(IEnumerable<R18DevFilmographyEntry> entries, IEnumerable<Movie> localMovies, IEnumerable<DeletedMovie>? deletedMovies = null) =>
        Classify(entries, new LibraryCodeIndex(localMovies, deletedMovies));

    /// <summary><see cref="Classify(IEnumerable{R18DevFilmographyEntry}, IEnumerable{Movie}, IEnumerable{DeletedMovie}?)"/>
    /// against an index the caller already built (a library snapshot's).</summary>
    public static List<R18DevReleaseRow> Classify(IEnumerable<R18DevFilmographyEntry> entries, LibraryCodeIndex library) =>
        entries.Select(entry =>
        {
            var match = library.Match(entry.DvdId);

            if (match.Tracked is { } localMovie)
            {
                return new R18DevReleaseRow(entry, localMovie.Status.ToPosterStatusSuffix(), TrackedLabel(localMovie.Status), MovieLink(localMovie.Code!), match.CanonicalKey) { Tracked = localMovie };
            }

            if (match.Deleted is not null)
            {
                return new R18DevReleaseRow(entry, "deleted", "Previously Deleted", MovieLink(entry.DvdId), match.CanonicalKey);
            }

            var label = entry.ReleaseDate?.ToString("yyyy-MM-dd") ?? "Untracked";
            return new R18DevReleaseRow(entry, "missing", label, MovieLink(entry.DvdId), match.CanonicalKey);
        }).ToList();

    /// <summary>Updates the row(s) matching a just-added movie in place — the same exact-code-
    /// then-canonical matching <see cref="Classify(IEnumerable{R18DevFilmographyEntry}, LibraryCodeIndex)"/> uses, so
    /// duplicate releases under one canonical key all flip over too, not just the one that was acted on.</summary>
    public static List<R18DevReleaseRow> ApplyAddedMovie(IEnumerable<R18DevReleaseRow> rows, Movie movie)
    {
        if (movie.Code is null) return rows.ToList();

        var added = new LibraryCodeIndex([movie]);

        return rows.Select(r =>
            added.Match(CodeNormalization.Normalize(r.Movie.DvdId), r.CanonicalKey).Tracked is { } tracked
                ? r with { StatusClass = movie.Status.ToPosterStatusSuffix(), StatusLabel = TrackedLabel(movie.Status), LinkUrl = MovieLink(movie.Code), Tracked = tracked }
                : r).ToList();
    }

    /// <summary>Collapses rows sharing a canonical key (retailer/distributor variants of one
    /// release) down to the cleanest-looking code. If any variant is already tracked locally, the
    /// survivor shows that status instead of "missing".</summary>
    public static List<R18DevReleaseRow> CollapseDuplicates(IEnumerable<R18DevReleaseRow> rows)
    {
        var collapsed = new List<R18DevReleaseRow>();
        foreach (var group in rows.GroupBy(r => r.CanonicalKey))
        {
            var localMatch = group.FirstOrDefault(r => r.InLibrary) ?? group.FirstOrDefault(r => r.PreviouslyDeleted);

            var best = group.OrderByDescending(r => CodeNormalization.ScoreDvdIdForCanonical(
                    r.Movie.DvdId,
                    !string.IsNullOrWhiteSpace(r.Movie.PosterUrl),
                    !string.IsNullOrWhiteSpace(r.Movie.TitleEn) || !string.IsNullOrWhiteSpace(r.Movie.TitleJa)))
                .First();

            if (localMatch is not null && !best.InLibrary)
            {
                best = best with
                {
                    StatusClass = localMatch.StatusClass,
                    StatusLabel = localMatch.StatusLabel,
                    LinkUrl = localMatch.LinkUrl,
                    Tracked = localMatch.Tracked,
                };
            }

            collapsed.Add(best);
        }
        return collapsed;
    }

    /// <summary>What the actor Missing page shows by default: variants collapsed (<see cref="CollapseDuplicates"/>),
    /// then only releases the library neither tracks nor deleted, leaving out distributor releases and compilations,
    /// newest first (undated last), then by code.</summary>
    public static List<R18DevReleaseRow> MissingReleases(IEnumerable<R18DevReleaseRow> rows) =>
        CollapseDuplicates(rows)
            .Where(r => r.StatusClass == "missing"
                && !CodeNormalization.IsDistributorRelease(r.Movie.DvdId)
                && !r.Movie.IsCompilation)
            .OrderByDescending(r => r.Movie.ReleaseDate.HasValue)
            .ThenByDescending(r => r.Movie.ReleaseDate)
            .ThenBy(r => r.Movie.DvdId, StringComparer.OrdinalIgnoreCase)
            .ToList();

    /// <summary>A tracked release's label, worded like the status buttons above the cards. MovieStatus.Missing is
    /// "Wanted" here, since among r18.dev releases "Missing" could also be read as one that isn't tracked.</summary>
    private static string TrackedLabel(MovieStatus status) => status == MovieStatus.Got ? "Got" : "Wanted";

    private static string MovieLink(string code) => $"/movies/{Uri.EscapeDataString(code)}";
}
