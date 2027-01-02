using Javbuddy.Data;
using Javbuddy.Models;
using Javbuddy.Services.Jellyfin;
using Microsoft.EntityFrameworkCore;

namespace Javbuddy.Services.Movies;

/// <summary>A code's place in the library, most owned first: a tracked movie is Got, else Downloading while it has an
/// active torrent, else Wanted; an untracked code is Deleted when the delete history names it, else Untracked.</summary>
public enum LibraryCodeState
{
    Untracked,
    Wanted,
    Downloading,
    Got,
    Deleted,
}

/// <summary>The one rule for a code's <see cref="LibraryCodeState"/>, shared by <see cref="LibraryCodeStatusService"/>,
/// <see cref="MovieLookupService"/> and the API's catalog reads so they can't disagree.</summary>
public static class LibraryCodeStates
{
    /// <summary>The state of a code that matched <paramref name="tracked"/>, or else a deleted movie
    /// (<paramref name="deleted"/>), or else nothing. <paramref name="downloading"/> is what
    /// <see cref="GetDownloadingCodesAsync"/> read.</summary>
    public static LibraryCodeState Of(TrackedMovieRef? tracked, bool deleted, IReadOnlySet<string> downloading) =>
        tracked is null ? (deleted ? LibraryCodeState.Deleted : LibraryCodeState.Untracked)
        : tracked.Status == MovieStatus.Got ? LibraryCodeState.Got
        : downloading.Contains(tracked.Code) ? LibraryCodeState.Downloading
        : LibraryCodeState.Wanted;

    /// <summary>The codes with an active torrent, in one query; none, without a query, when no movie in
    /// <paramref name="tracked"/> is wanted.</summary>
    public static async Task<IReadOnlySet<string>> GetDownloadingCodesAsync(IEnumerable<TrackedMovieRef?> tracked, IMovieGridQueryService gridQueries, CancellationToken ct = default) =>
        tracked.Any(m => m?.Status == MovieStatus.Missing) ? await gridQueries.GetDownloadingCodesAsync(ct) : new HashSet<string>();
}

/// <summary>One input code's status. <see cref="MatchedCode"/> is the tracked movie's code (or the deleted movie's, for
/// <see cref="LibraryCodeState.Deleted"/>), null when nothing matched. <see cref="PrimaryFile"/> is the movie's primary
/// version (only its file name, size, dimensions, codec, overall bitrate and VR format are filled in), null when it has
/// no file rows or isn't Got. <see cref="VersionCount"/> is 0 unless it's Got: a wanted movie's file rows can be stale (a
/// rescan that sets it back to Missing leaves them), so neither is reported for it. <see cref="JellyfinUrl"/> is null when the movie has no linked item or the media server is off.</summary>
public sealed record LibraryCodeStatus(
    string Code,
    string? MatchedCode,
    LibraryCodeState State,
    int? MovieId = null,
    string? Title = null,
    string? JellyfinUrl = null,
    MovieFile? PrimaryFile = null,
    int VersionCount = 0);

public interface ILibraryCodeStatusService
{
    /// <summary>The library status of each code, one entry per input in input order (duplicates included), matched
    /// through <see cref="ILibraryCodeMatcher"/>. A code that doesn't normalize to anything is Untracked, never an
    /// error. Costs a fixed number of queries however many codes there are.</summary>
    Task<IReadOnlyList<LibraryCodeStatus>> GetStatusesAsync(IReadOnlyList<string> codes, CancellationToken ct = default);
}

/// <summary>The batch "do I have this?" check behind <c>POST /api/v1/movies/status</c> and <c>/parse</c>: one library
/// snapshot read (shared and short-lived), one downloading-codes query when anything matched is wanted, and one read of
/// the matched movies' titles, Jellyfin links and primary files.</summary>
public sealed class LibraryCodeStatusService(
    ILibraryCodeMatcher matcher,
    IMovieGridQueryService gridQueries,
    IDbContextFactory<AppDbContext> dbFactory,
    IMediaServerClient mediaServer) : ILibraryCodeStatusService
{
    public async Task<IReadOnlyList<LibraryCodeStatus>> GetStatusesAsync(IReadOnlyList<string> codes, CancellationToken ct = default)
    {
        var matches = await matcher.MatchAsync(codes, ct);
        var tracked = matches.Select(m => m.Tracked).OfType<TrackedMovieRef>().DistinctBy(m => m.Id).ToList();

        var downloading = await LibraryCodeStates.GetDownloadingCodesAsync(tracked, gridQueries, ct);
        var details = tracked.Count > 0 ? await LoadDetailsAsync([.. tracked.Select(m => m.Id)], ct) : [];
        var webBase = details.Values.Any(d => HasJellyfinLink(d)) ? await mediaServer.GetWebBaseUrlAsync(ct) : null;

        return [.. codes.Select((code, i) => ToStatus(code, matches[i], downloading, details, webBase))];
    }

    private static LibraryCodeStatus ToStatus(string code, LibraryCodeMatch match, IReadOnlySet<string> downloading, Dictionary<int, MovieDetails> details, string? webBase)
    {
        var state = LibraryCodeStates.Of(match.Tracked, match.Deleted is not null, downloading);
        if (match.Tracked is not { } movie)
        {
            return new LibraryCodeStatus(code, match.Deleted?.Code, state);
        }

        // A movie deleted between the snapshot and the details read keeps its snapshot status, with no details.
        details.TryGetValue(movie.Id, out var detail);
        var jellyfinUrl = webBase is not null && detail is not null && HasJellyfinLink(detail)
            ? JellyfinClient.BuildWebUrl(webBase, detail.JellyfinItemId!, detail.JellyfinServerId!)
            : null;
        // Only a Got movie's files are reported: a wanted one can still have rows a rescan left behind.
        var got = state == LibraryCodeState.Got;
        return new LibraryCodeStatus(
            code,
            movie.Code,
            state,
            movie.Id,
            detail?.Title,
            jellyfinUrl,
            got ? detail?.PrimaryFile : null,
            got ? detail?.VersionCount ?? 0 : 0);
    }

    private static bool HasJellyfinLink(MovieDetails detail) =>
        !string.IsNullOrWhiteSpace(detail.JellyfinItemId) && !string.IsNullOrWhiteSpace(detail.JellyfinServerId);

    private sealed record MovieDetails(string? Title, string? JellyfinItemId, string? JellyfinServerId, MovieFile? PrimaryFile, int VersionCount);

    private async Task<Dictionary<int, MovieDetails>> LoadDetailsAsync(List<int> ids, CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var rows = await db.Movies
            .AsNoTracking()
            .Where(m => ids.Contains(m.Id))
            .Select(m => new
            {
                m.Id,
                m.MetaTitle,
                m.Title,
                m.JellyfinItemId,
                m.JellyfinServerId,
                VersionCount = m.MovieFiles.Count,
                // The primary version, else the first one (a movie mid-rescan can briefly have none marked).
                Primary = m.MovieFiles
                    .OrderByDescending(f => f.IsPrimary)
                    .ThenBy(f => f.Id)
                    .Select(f => new MovieFile
                    {
                        Id = f.Id,
                        FileName = f.FileName,
                        VersionTag = f.VersionTag,
                        IsPrimary = f.IsPrimary,
                        FileSizeBytes = f.FileSizeBytes,
                        Width = f.Width,
                        Height = f.Height,
                        VideoCodec = f.VideoCodec,
                        OverallBitRateKbps = f.OverallBitRateKbps,
                        VrType = f.VrType,
                    })
                    .FirstOrDefault(),
            })
            .ToListAsync(ct);

        return rows.ToDictionary(
            r => r.Id,
            r => new MovieDetails(
                !string.IsNullOrWhiteSpace(r.MetaTitle) ? r.MetaTitle : !string.IsNullOrWhiteSpace(r.Title) ? r.Title : null,
                r.JellyfinItemId,
                r.JellyfinServerId,
                r.Primary,
                r.VersionCount));
    }
}
