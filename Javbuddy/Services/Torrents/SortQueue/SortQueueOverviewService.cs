using Javbuddy.Data;
using Javbuddy.Models;
using Javbuddy.Services.Images;
using Microsoft.EntityFrameworkCore;

namespace Javbuddy.Services.Torrents.SortQueue;

/// <summary>The headings of the Queue page, in order.</summary>
public enum SortQueueGroup
{
    /// <summary>In the sort queue: the running sort and those that wait.</summary>
    Sorting,
    NeedsYou,
    Ready,
    NotReady,

    /// <summary>Sorted, but its files have to keep seeding or couldn't be deleted yet.</summary>
    Seeding,
    SortedToday,
}

/// <summary>One download on the Queue page.</summary>
/// <param name="HasMovie">The movie is in the library already, so this is a second copy.</param>
/// <param name="SortedMovies">How many movies of a pack are sorted already while others are left.</param>
/// <param name="DeletionProblem">Why it couldn't be deleted yet although it has seeded long enough or doesn't have to. It is tried again.</param>
public sealed record SortQueueRow(TorrentDownload Download, string? Title, string? PosterVersion, QueuedSort? Sort, bool HasMovie = false, int SortedMovies = 0, string? DeletionProblem = null)
{
    public int Id => Download.Id;

    /// <summary>Downloaded completely, so it can be looked up and sorted.</summary>
    public bool IsDownloaded => IsFinished(Download);

    /// <inheritdoc cref="IsDownloaded"/>
    public static bool IsFinished(TorrentDownload download) => download.Status is TorrentDownloadStatus.Completed or TorrentDownloadStatus.Seeding;

    public SortQueueGroup GroupFor(SortReadiness? readiness) => this switch
    {
        { Sort.Stage: SortStage.Failed } => SortQueueGroup.NeedsYou,
        { Sort: { Stage: not SortStage.Sorted } } => SortQueueGroup.Sorting,
        _ when SeedGoals.IsSeeding(Download) => SortQueueGroup.Seeding,
        { Sort: not null } or { Download.SortedAt: not null } => SortQueueGroup.SortedToday,
        { IsDownloaded: false } => SortQueueGroup.NotReady,
        _ => readiness?.State switch
        {
            SortReadinessState.Ready => SortQueueGroup.Ready,
            SortReadinessState.NeedsYou => SortQueueGroup.NeedsYou,
            _ => SortQueueGroup.NotReady,
        },
    };
}

public interface ISortQueueOverviewService
{
    /// <summary>The downloads that aren't sorted yet, those that keep seeding and those sorted today: the running sort, then the waiting ones in order,
    /// then the rest, latest first.</summary>
    Task<List<SortQueueRow>> GetAsync(CancellationToken ct = default);
}

public sealed class SortQueueOverviewService(IDbContextFactory<AppDbContext> dbFactory, TorrentSyncMemory syncMemory, TimeProvider timeProvider) : ISortQueueOverviewService
{
    public async Task<List<SortQueueRow>> GetAsync(CancellationToken ct = default)
    {
        var now = timeProvider.GetLocalNow();
        var today = new DateTimeOffset(now.Date, now.Offset).UtcDateTime;

        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var sorts = await db.QueuedSorts.AsNoTracking()
            .Where(s => s.Stage != SortStage.Sorted || s.FinishedAt >= today)
            .ToDictionaryAsync(s => s.TorrentDownloadId, ct);
        var ids = sorts.Keys.ToList();
        var rows = await db.TorrentDownloads.AsNoTracking()
            .Where(d => (d.RemovedFromClientAt == null && d.SortedAt == null) || d.SortedAt >= today || ids.Contains(d.Id)
                || (d.RemovedFromClientAt == null && (d.SeedRatio != null || d.SeedDays != null || d.DeleteWhenSeeded)))
            .Select(d => new
            {
                Download = d,
                SortedMovies = d.SortedAt == null ? db.TorrentDownloadMovies.Count(m => m.TorrentDownloadId == d.Id && m.SortedAt != null) : 0,
                Movie = new Movie { Code = d.Movie!.Code, Title = d.Movie.Title, MetaTitle = d.Movie.MetaTitle, MetaCoverUrl = d.Movie.MetaCoverUrl, Status = d.Movie.Status },
            })
            .ToListAsync(ct);
        await PosterVersion.ApplyAsync(db, [.. rows.Select(r => r.Movie)], ct);

        return
        [
            .. rows.Where(r => r.Download.SortedAt is null || r.Download.SortedAt >= today || sorts.ContainsKey(r.Download.Id) || SeedGoals.IsSeeding(r.Download))
                .Select(r => new SortQueueRow(r.Download, r.Movie.MetaTitle ?? r.Movie.Title, r.Movie.PosterVersion, sorts.GetValueOrDefault(r.Download.Id), r.Movie.Status == MovieStatus.Got, r.SortedMovies,
                    r.Download.DeleteWhenSeeded ? syncMemory.GetPostponedDeletion(r.Download.Id)?.Reason : null))
                .OrderByDescending(r => r.Sort is { } sort && SortQueueService.RunningStages.Contains(sort.Stage))
                .ThenBy(r => r.Sort is { Stage: SortStage.Waiting } sort ? sort.Position : int.MaxValue)
                .ThenByDescending(r => r.Sort?.FinishedAt ?? r.Download.SortedAt ?? r.Download.CompletedAt ?? r.Download.GrabbedAt),
        ];
    }
}
