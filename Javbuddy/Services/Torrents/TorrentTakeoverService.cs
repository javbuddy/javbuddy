using Javbuddy.Data;
using Javbuddy.Models;
using Javbuddy.Services.Movies;
using Javbuddy.Services.QBittorrent;
using Microsoft.EntityFrameworkCore;

namespace Javbuddy.Services.Torrents;

/// <summary>One torrent qBittorrent reports, with the Javbuddy download tracking it (if any) and the movie code
/// suggested by its name.</summary>
public sealed record ClientTorrent(QBittorrentTorrentDto Torrent, int? TrackedDownloadId, string? TrackedMovieCode, string? SuggestedCode)
{
    public bool IsComplete => Torrent.Progress >= 1;
}

/// <summary>Outcome of listing qBittorrent's torrents.</summary>
public sealed record ClientTorrentList(bool Success, string? ErrorMessage, List<ClientTorrent> Torrents);

/// <summary>Why a takeover failed: a missing hash or code, qBittorrent unreachable (or not configured), the torrent
/// gone from qBittorrent, or not finished downloading yet.</summary>
public enum TorrentTakeoverFailure { Invalid, Unreachable, NotFound, NotFinished }

/// <summary>Outcome of taking a torrent over; <see cref="TorrentDownloadId"/> is the download to open the sort wizard on.
/// <see cref="FailureKind"/> says why a failed one failed.</summary>
public sealed record TorrentTakeoverResult(bool Success, string? ErrorMessage, int? TorrentDownloadId, TorrentTakeoverFailure? FailureKind = null)
{
    public static TorrentTakeoverResult Failure(string message, TorrentTakeoverFailure kind = TorrentTakeoverFailure.Invalid) => new(false, message, null, kind);
}

public interface ITorrentTakeoverService
{
    /// <summary>Every torrent in qBittorrent, whatever the configured category, each
    /// marked with the active download already tracking it.</summary>
    Task<ClientTorrentList> ListAsync(CancellationToken ct = default);

    /// <summary>Links a finished torrent to the movie with <paramref name="code"/> (adding the movie first when it isn't
    /// tracked yet) and records it as a download, so it can go through the sort wizard. A torrent already tracked
    /// returns its existing download. qBittorrent itself isn't changed: no tag, no category.</summary>
    Task<TorrentTakeoverResult> TakeOverAsync(string hash, string code, CancellationToken ct = default);
}

/// <summary>Activity &gt; Torrents: lists every torrent in qBittorrent, including ones Javbuddy didn't grab, and takes one
/// over so it can be merged, scanned, scraped and organized like a grabbed torrent.</summary>
public class TorrentTakeoverService(
    IQBittorrentClient qBittorrentClient,
    IDbContextFactory<AppDbContext> dbFactory,
    IMovieAddService movieAddService,
    TorrentChangeNotifier changeNotifier) : ITorrentTakeoverService
{
    public async Task<ClientTorrentList> ListAsync(CancellationToken ct = default)
    {
        var result = await qBittorrentClient.GetAllTorrentsAsync(ct);
        if (!result.Success)
        {
            return new ClientTorrentList(false, result.ErrorMessage ?? "qBittorrent unreachable.", []);
        }

        Dictionary<string, (int Id, string MovieCode)> trackedByHash;
        await using (var db = await dbFactory.CreateDbContextAsync(ct))
        {
            var tracked = await db.TorrentDownloads
                .AsNoTracking()
                .Where(d => d.RemovedFromClientAt == null && d.Hash != null)
                .Select(d => new { d.Id, d.Hash, d.MovieCode })
                .ToListAsync(ct);
            // Newest row wins should a hash ever be tracked twice.
            trackedByHash = tracked
                .OrderBy(d => d.Id)
                .GroupBy(d => d.Hash!, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => (g.Last().Id, g.Last().MovieCode), StringComparer.OrdinalIgnoreCase);
        }

        var torrents = result.Torrents
            .Where(t => !string.IsNullOrEmpty(t.Hash))
            .OrderByDescending(t => t.AddedOn)
            .Select(t =>
            {
                var isTracked = trackedByHash.TryGetValue(t.Hash!, out var row);
                return new ClientTorrent(
                    t,
                    isTracked ? row.Id : null,
                    isTracked ? row.MovieCode : null,
                    CodeNormalization.ExtractMovieCode(t.Name)?.ToUpperInvariant());
            })
            .ToList();
        return new ClientTorrentList(true, null, torrents);
    }

    public async Task<TorrentTakeoverResult> TakeOverAsync(string hash, string code, CancellationToken ct = default)
    {
        code = code.Trim();
        if (string.IsNullOrWhiteSpace(hash)) return TorrentTakeoverResult.Failure("No torrent selected.", TorrentTakeoverFailure.Invalid);
        if (code.Length == 0) return TorrentTakeoverResult.Failure("Enter the movie code.", TorrentTakeoverFailure.Invalid);

        // Re-read the torrent rather than trusting what the page loaded: it may have been removed since.
        var lookup = await qBittorrentClient.GetTorrentsByHashAsync([hash], ct);
        if (!lookup.Success) return TorrentTakeoverResult.Failure(lookup.ErrorMessage ?? "qBittorrent unreachable.", TorrentTakeoverFailure.Unreachable);
        var live = lookup.Torrents.FirstOrDefault(t => string.Equals(t.Hash, hash, StringComparison.OrdinalIgnoreCase));
        if (live is null) return TorrentTakeoverResult.Failure("qBittorrent no longer has this torrent.", TorrentTakeoverFailure.NotFound);

        await using (var db = await dbFactory.CreateDbContextAsync(ct))
        {
            var existingId = await db.TorrentDownloads
                .Where(d => d.RemovedFromClientAt == null && d.Hash != null && d.Hash.ToLower() == hash.ToLower())
                .OrderByDescending(d => d.Id)
                .Select(d => (int?)d.Id)
                .FirstOrDefaultAsync(ct);
            if (existingId is not null) return new TorrentTakeoverResult(true, null, existingId);
        }

        if (live.Progress < 1) return TorrentTakeoverResult.Failure("This torrent hasn't finished downloading yet.", TorrentTakeoverFailure.NotFinished);

        Movie? movie;
        await using (var db = await dbFactory.CreateDbContextAsync(ct))
        {
            // Movie.Code is NOCASE, so this finds the movie whatever case the code was typed in. A code typed (or read
            // from a torrent name) without its hyphen, "SIVR505", still has to find a tracked "SIVR-505" rather than
            // add a second movie.
            movie = await db.Movies.AsNoTracking().FirstOrDefaultAsync(m => m.Code == code, ct);
            if (movie is null)
            {
                var normalized = CodeNormalization.Normalize(code);
                movie = await db.Movies.AsNoTracking()
                    .Where(m => m.Code != null && m.Code.Replace("-", "").Replace(" ", "").ToUpper() == normalized)
                    .OrderBy(m => m.Id)
                    .FirstOrDefaultAsync(ct);
            }
        }
        if (movie is null)
        {
            try
            {
                movie = (await movieAddService.AddAsync(code, ct)).Movie;
            }
            catch (DbUpdateException)
            {
                // Added elsewhere (another tab, a list sync) since the lookup above: use that movie.
                await using var db = await dbFactory.CreateDbContextAsync(ct);
                movie = await db.Movies.AsNoTracking().FirstOrDefaultAsync(m => m.Code == code, ct);
                if (movie is null) throw;
            }
        }

        var row = new TorrentDownload
        {
            MovieId = movie.Id,
            MovieCode = movie.Code ?? code,
            ReleaseTitle = live.Name,
            Size = live.Size,
            Hash = live.Hash,
            AddedOutsideJavbuddy = true
        };
        // Status, progress and paths straight away, so the Queue shows it as finished (and sortable) before the next sync.
        TorrentLiveProgress.ApplyLiveState(row, live);
        // A finished torrent in a transient state (moving, checkingResumeData) maps to Downloading, which hides Sort.
        if (row.Status == TorrentDownloadStatus.Downloading) row.Status = TorrentDownloadStatus.Completed;

        await using (var db = await dbFactory.CreateDbContextAsync(ct))
        {
            db.TorrentDownloads.Add(row);
            await db.SaveChangesAsync(ct);
        }

        changeNotifier.NotifyChanged();
        return new TorrentTakeoverResult(true, null, row.Id);
    }
}
