using Javbuddy.Data;
using Javbuddy.Models;
using Microsoft.EntityFrameworkCore;

namespace Javbuddy.Services.Torrents;

/// <summary>One page of Activity &gt; History. <see cref="Page"/> is the page actually returned (1-based), which
/// may differ from the one asked for when that was outside the current range.</summary>
public sealed record TorrentHistoryPage(IReadOnlyList<TorrentDownload> Rows, int Page, int PageSize, int TotalCount)
{
    public int TotalPages => Math.Max(1, (int)Math.Ceiling(TotalCount / (double)PageSize));
}

/// <summary>A run of history rows from an offset, and how many rows the history (with its filter) holds in all.</summary>
public sealed record TorrentHistoryRange(IReadOnlyList<TorrentDownload> Rows, int TotalCount);

public interface ITorrentHistoryService
{
    Task<TorrentHistoryPage> GetPageAsync(int page, int pageSize, CancellationToken ct = default);

    /// <summary>Up to <paramref name="take"/> history rows after the first <paramref name="skip"/>, in the page's
    /// order. With <paramref name="since"/> (UTC), only rows that left the queue after it, that is whose
    /// <see cref="TorrentDownload.SortedAt"/> or <see cref="TorrentDownload.RemovedFromClientAt"/> is later (a row
    /// exactly at <paramref name="since"/> is left out), so a caller can poll for what changed.</summary>
    Task<TorrentHistoryRange> GetRangeAsync(int skip, int take, DateTime? since = null, CancellationToken ct = default);
}

/// <summary>Activity &gt; History's read: every finished (removed or sorted) download stays reachable, newest grab
/// first with the Id as tiebreaker so equal timestamps page deterministically, read untracked one page at a time.</summary>
public sealed class TorrentHistoryService(IDbContextFactory<AppDbContext> dbFactory) : ITorrentHistoryService
{
    private static IQueryable<TorrentDownload> History(AppDbContext db, DateTime? since)
    {
        var history = db.TorrentDownloads
            .AsNoTracking()
            .Where(d => d.RemovedFromClientAt != null || d.SortedAt != null);
        return since is { } after
            ? history.Where(d => d.SortedAt > after || d.RemovedFromClientAt > after)
            : history;
    }

    private static IQueryable<TorrentDownload> Ordered(IQueryable<TorrentDownload> history) =>
        history.OrderByDescending(d => d.GrabbedAt).ThenByDescending(d => d.Id);

    public async Task<TorrentHistoryPage> GetPageAsync(int page, int pageSize, CancellationToken ct = default)
    {
        pageSize = Math.Max(1, pageSize);

        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var history = History(db, since: null);

        var total = await history.CountAsync(ct);
        var lastPage = Math.Max(1, (int)Math.Ceiling(total / (double)pageSize));
        var current = Math.Clamp(page, 1, lastPage);

        var rows = await Ordered(history)
            .Skip((current - 1) * pageSize)
            .Take(pageSize)
            .ToListAsync(ct);

        return new TorrentHistoryPage(rows, current, pageSize, total);
    }

    public async Task<TorrentHistoryRange> GetRangeAsync(int skip, int take, DateTime? since = null, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var history = History(db, since);

        var total = await history.CountAsync(ct);
        var rows = await Ordered(history)
            .Skip(Math.Max(0, skip))
            .Take(Math.Max(0, take))
            .ToListAsync(ct);

        return new TorrentHistoryRange(rows, total);
    }
}
