using Javbuddy.Models;
using Javbuddy.Services.Movies;

namespace Javbuddy.Services.R18Dev;

/// <summary>The local library as the catalog matching sees it: tracked movies' ids, codes and statuses plus the delete history,
/// with the canonical-key sets the status filters need. Immutable once built, so it can be shared across requests.</summary>
public sealed class R18DevLibrarySnapshot
{
    public R18DevLibrarySnapshot(List<TrackedMovieRef> movies, List<DeletedMovie> deleted)
    {
        Movies = movies;
        Deleted = deleted;
        index = new Lazy<LibraryCodeIndex>(() => new LibraryCodeIndex(movies, deleted));
        WantedKeys = KeysWith(MovieStatus.Missing);
        GotKeys = KeysWith(MovieStatus.Got);
        // A movie that's tracked again counts as tracked, as in R18DevReleaseMatcher.Classify.
        var tracked = WantedKeys.Concat(GotKeys).ToHashSet(StringComparer.Ordinal);
        DeletedOnlyKeys = deleted.Select(d => d.CanonicalKey).Where(k => k.Length > 0 && !tracked.Contains(k)).Distinct().ToList();
    }

    private readonly Lazy<LibraryCodeIndex> index;

    public List<TrackedMovieRef> Movies { get; }

    public List<DeletedMovie> Deleted { get; }

    public IReadOnlyCollection<string> WantedKeys { get; }

    public IReadOnlyCollection<string> GotKeys { get; }

    public IReadOnlyCollection<string> DeletedOnlyKeys { get; }

    /// <summary>The library's code index (see <see cref="LibraryCodeIndex"/>), built on first use and then shared by
    /// every caller of this snapshot.</summary>
    public LibraryCodeIndex Index => index.Value;

    public List<R18DevReleaseRow> Classify(IEnumerable<R18DevFilmographyEntry> entries) =>
        R18DevReleaseMatcher.Classify(entries, Index);

    public R18DevCanonicalKeyFilter? KeyFilterFor(R18DevCatalogStatus status, bool hidePreviouslyDeleted)
    {
        var hidden = hidePreviouslyDeleted ? DeletedOnlyKeys : [];
        return status switch
        {
            R18DevCatalogStatus.Untracked => new R18DevCanonicalKeyFilter(WantedKeys.Concat(GotKeys).Concat(hidden).Distinct().ToList(), Exclude: true),
            R18DevCatalogStatus.Wanted => new R18DevCanonicalKeyFilter(WantedKeys, Exclude: false),
            R18DevCatalogStatus.Got => new R18DevCanonicalKeyFilter(GotKeys, Exclude: false),
            _ => hidden.Count > 0 ? new R18DevCanonicalKeyFilter(hidden, Exclude: true) : null,
        };
    }

    private List<string> KeysWith(MovieStatus status) => Movies
        .Where(m => m.Status == status)
        .Select(m => CodeNormalization.GetCanonicalKey(m.Code))
        .Where(k => k.Length > 0)
        .Distinct()
        .ToList();
}
