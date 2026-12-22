using Javbuddy.Models;
using Javbuddy.Services.R18Dev;

namespace Javbuddy.Services.Movies;

/// <summary>What one code resolved to in the library: the tracked movie it names, else the delete-history record it
/// names, else neither. <see cref="NormalizedCode"/> and <see cref="CanonicalKey"/> are the code's own keys (empty for
/// a code that has none, which never matches anything).</summary>
public sealed record LibraryCodeMatch(string NormalizedCode, string CanonicalKey, TrackedMovieRef? Tracked, DeletedMovie? Deleted);

/// <summary>A tracked movie as code matching sees it: only its id, code and status. Kept this small because the
/// library snapshot holds one per movie in a singleton.</summary>
public sealed record TrackedMovieRef(int Id, string? Code, MovieStatus Status)
{
    public static TrackedMovieRef From(Movie movie) => new(movie.Id, movie.Code, movie.Status);
}

/// <summary>The one rule for matching a code against the library: by exact normalized code first, then by canonical key
/// (tolerating zero-padding and distributor/retailer prefixes and suffixes); a code that matches no tracked movie is
/// checked against the delete history the same two ways. Pure and immutable once built, so it can be shared.</summary>
public sealed class LibraryCodeIndex
{
    private readonly Dictionary<string, TrackedMovieRef> byCode = new(StringComparer.Ordinal);
    private readonly Dictionary<string, TrackedMovieRef> byCanonical = new(StringComparer.Ordinal);
    private readonly Dictionary<string, DeletedMovie> deletedByCode = new(StringComparer.Ordinal);
    private readonly Dictionary<string, DeletedMovie> deletedByCanonical = new(StringComparer.Ordinal);

    /// <summary>The first movie (and history record) per key wins. An empty key is never indexed, so a code with no
    /// letters or digits can't match a movie with a blank code.</summary>
    public LibraryCodeIndex(IEnumerable<TrackedMovieRef> movies, IEnumerable<DeletedMovie>? deleted = null)
    {
        foreach (var movie in movies.Where(m => m.Code is not null))
        {
            AddFirst(byCode, CodeNormalization.Normalize(movie.Code), movie);
            AddFirst(byCanonical, CodeNormalization.GetCanonicalKey(movie.Code), movie);
        }
        foreach (var record in deleted ?? [])
        {
            AddFirst(deletedByCode, record.NormalizedCode, record);
            AddFirst(deletedByCanonical, record.CanonicalKey, record);
        }
    }

    /// <summary>The index of full movie rows a caller already has.</summary>
    public LibraryCodeIndex(IEnumerable<Movie> movies, IEnumerable<DeletedMovie>? deleted = null)
        : this(movies.Select(TrackedMovieRef.From), deleted)
    {
    }

    public LibraryCodeMatch Match(string? code) =>
        Match(CodeNormalization.Normalize(code), CodeNormalization.GetCanonicalKey(code));

    /// <summary><see cref="Match(string?)"/> for a code whose keys the caller already has.</summary>
    public LibraryCodeMatch Match(string normalizedCode, string canonicalKey)
    {
        var tracked = Find(byCode, normalizedCode) ?? Find(byCanonical, canonicalKey);
        var deleted = tracked is null ? Find(deletedByCode, normalizedCode) ?? Find(deletedByCanonical, canonicalKey) : null;
        return new LibraryCodeMatch(normalizedCode, canonicalKey, tracked, deleted);
    }

    private static void AddFirst<T>(Dictionary<string, T> index, string? key, T value)
    {
        if (!string.IsNullOrEmpty(key)) index.TryAdd(key, value);
    }

    private static T? Find<T>(Dictionary<string, T> index, string key) where T : class =>
        key.Length > 0 && index.TryGetValue(key, out var value) ? value : null;
}

public interface ILibraryCodeMatcher
{
    /// <summary>Matches one code against the current library (see <see cref="LibraryCodeIndex"/>).</summary>
    Task<LibraryCodeMatch> MatchAsync(string? code, CancellationToken ct = default);

    /// <summary>Matches each code, in order, against one read of the library.</summary>
    Task<IReadOnlyList<LibraryCodeMatch>> MatchAsync(IReadOnlyList<string?> codes, CancellationToken ct = default);
}

/// <summary>Matches codes against <see cref="R18DevLibrarySnapshotCache"/>'s view of the library (tracked movies' ids,
/// codes and statuses, and the delete history), so a call costs at most one library read, shared with other callers and
/// at most a few seconds old.</summary>
public sealed class LibraryCodeMatcher(R18DevLibrarySnapshotCache libraryCache) : ILibraryCodeMatcher
{
    public async Task<LibraryCodeMatch> MatchAsync(string? code, CancellationToken ct = default) =>
        (await libraryCache.GetAsync(ct)).Index.Match(code);

    public async Task<IReadOnlyList<LibraryCodeMatch>> MatchAsync(IReadOnlyList<string?> codes, CancellationToken ct = default)
    {
        var index = (await libraryCache.GetAsync(ct)).Index;
        return [.. codes.Select(index.Match)];
    }
}
