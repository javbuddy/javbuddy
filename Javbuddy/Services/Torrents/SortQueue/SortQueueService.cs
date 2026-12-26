using Javbuddy.Data;
using Javbuddy.Models;
using Javbuddy.Services.Common;
using Javbuddy.Services.VrMerge;
using Microsoft.EntityFrameworkCore;

namespace Javbuddy.Services.Torrents.SortQueue;

/// <param name="OutputPath">The merged video, as Javbuddy sees it; javinizer-go has to have looked it up under this name.</param>
/// <param name="Parts">In merge order, as Javbuddy sees them.</param>
public sealed record SortMergeRequest(string OutputPath, string ChapterName, IReadOnlyList<VrFileEntry> Parts);

public sealed record SortRequest(int TorrentDownloadId, string Destination, bool DeleteAfterwards, IReadOnlyList<SortMergeRequest> Merges);

public interface ISortQueueService
{
    /// <summary>Queues the download's reviewed javinizer-go job. Replaces a failed or finished sort of the same download, and
    /// refuses while one is waiting or running.</summary>
    Task<OperationResult> AddAsync(SortRequest request, CancellationToken ct = default);

    /// <summary>Every sort with its download: the running one, then the waiting ones in order, then the rest, latest first.</summary>
    Task<List<QueuedSort>> GetAsync(CancellationToken ct = default);

    Task<QueuedSort?> FindAsync(int torrentDownloadId, CancellationToken ct = default);

    /// <summary>Takes a sort that isn't running out of the queue. The download itself is left alone.</summary>
    Task<OperationResult> RemoveAsync(int torrentDownloadId, CancellationToken ct = default);

    /// <summary>Moves a waiting sort up (negative) or down by this many places.</summary>
    Task<OperationResult> MoveAsync(int torrentDownloadId, int places, CancellationToken ct = default);

    /// <summary>Puts a failed sort back at the end of the queue.</summary>
    Task<OperationResult> RetryAsync(int torrentDownloadId, CancellationToken ct = default);

    /// <summary>Changes the choice for a sort that hasn't reached the deletion yet.</summary>
    Task<OperationResult> SetDeleteAfterwardsAsync(int torrentDownloadId, bool deleteAfterwards, CancellationToken ct = default);

    /// <summary>Stops the running merge and takes the sort out of the queue. The parts stay as they are. Once javinizer-go
    /// moves the files, a sort can't be cancelled.</summary>
    OperationResult CancelMerge(int torrentDownloadId);
}

/// <summary>What the user does with the sort queue. <see cref="SortQueueWorker"/> works it off.</summary>
public sealed class SortQueueService(
    IDbContextFactory<AppDbContext> dbFactory,
    IVrMergeJobTracker mergeJobs,
    SortQueueSignal signal,
    TorrentChangeNotifier changeNotifier,
    TimeProvider timeProvider) : ISortQueueService
{
    private const string NotQueued = "This download isn't in the sort queue.";

    internal static readonly SortStage[] RunningStages = [SortStage.Merging, SortStage.Organizing, SortStage.Deleting];

    public async Task<OperationResult> AddAsync(SortRequest request, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(request.Destination)) return OperationResult.Fail("Choose a destination folder first.");
        if (request.Merges.Any(m => m.Parts.Count < 2)) return OperationResult.Fail("At least two parts are required to merge.");

        using (await signal.LockOrderAsync(ct))
        {
            await using var db = await dbFactory.CreateDbContextAsync(ct);
            var jobId = await db.TorrentDownloads.Where(d => d.Id == request.TorrentDownloadId).Select(d => d.JavinizerBatchJobId).FirstOrDefaultAsync(ct);
            if (string.IsNullOrEmpty(jobId)) return OperationResult.Fail("Look up the movie before sorting this download.");

            var existing = await db.QueuedSorts.FirstOrDefaultAsync(s => s.TorrentDownloadId == request.TorrentDownloadId, ct);
            if (existing is not null)
            {
                if (existing.Stage is not (SortStage.Failed or SortStage.Sorted)) return OperationResult.Fail("This download is already in the sort queue.");
                db.QueuedSorts.Remove(existing);
            }

            await ReplacePlannedMergesAsync(db, request, ct);
            db.QueuedSorts.Add(new QueuedSort
            {
                TorrentDownloadId = request.TorrentDownloadId,
                JavinizerJobId = jobId,
                Position = await NextPositionAsync(db, ct),
                Destination = request.Destination.Trim(),
                DeleteAfterwards = request.DeleteAfterwards,
                AddedAt = timeProvider.GetUtcNow().UtcDateTime,
            });
            await db.SaveChangesAsync(ct);
        }

        Changed();
        return OperationResult.Ok();
    }

    /// <summary>A merge that was already made and still is where it was left (the organize after it failed) isn't made again.</summary>
    private static async Task ReplacePlannedMergesAsync(AppDbContext db, SortRequest request, CancellationToken ct)
    {
        var merges = await db.TorrentMerges.Include(m => m.Parts).AsSingleQuery()
            .Where(m => m.TorrentDownloadId == request.TorrentDownloadId)
            .ToListAsync(ct);
        db.TorrentMerges.RemoveRange(merges.Where(m => m.MergedAt is null));

        foreach (var merge in request.Merges)
        {
            if (merges.Any(m => m.MergedAt is not null
                && m.OutputPath == merge.OutputPath
                && m.ChapterName == merge.ChapterName
                && m.Parts.OrderBy(p => p.Position).Select(p => (p.Path, p.Size)).SequenceEqual(merge.Parts.Select(p => (p.Path, p.SizeBytes)))
                && new FileInfo(m.OutputPath) is { Exists: true } file && file.Length == m.MergedSize))
            {
                continue;
            }

            db.TorrentMerges.Add(new TorrentMerge
            {
                TorrentDownloadId = request.TorrentDownloadId,
                OutputPath = merge.OutputPath,
                ChapterName = merge.ChapterName,
                Parts = [.. merge.Parts.Select((p, i) => new TorrentMergePart { Position = i, Path = p.Path, Size = p.SizeBytes })],
            });
        }
    }

    public async Task<List<QueuedSort>> GetAsync(CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var sorts = await db.QueuedSorts.AsNoTracking().Include(s => s.TorrentDownload).ToListAsync(ct);
        return
        [
            .. sorts.Where(s => RunningStages.Contains(s.Stage)),
            .. sorts.Where(s => s.Stage == SortStage.Waiting).OrderBy(s => s.Position),
            .. sorts.Where(s => s.Stage is SortStage.Failed or SortStage.Sorted).OrderByDescending(s => s.FinishedAt),
        ];
    }

    public async Task<QueuedSort?> FindAsync(int torrentDownloadId, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        return await db.QueuedSorts.AsNoTracking().FirstOrDefaultAsync(s => s.TorrentDownloadId == torrentDownloadId, ct);
    }

    // The worker may start the sort at any moment, so each change below names the stage it is allowed in.

    public async Task<OperationResult> RemoveAsync(int torrentDownloadId, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var removed = await db.QueuedSorts
            .Where(s => s.TorrentDownloadId == torrentDownloadId && !RunningStages.Contains(s.Stage))
            .ExecuteDeleteAsync(ct);
        if (removed > 0) await db.TorrentMerges.Where(m => m.TorrentDownloadId == torrentDownloadId && m.MergedAt == null).ExecuteDeleteAsync(ct);
        return await ResultAsync(db, torrentDownloadId, removed, "This download is being sorted right now.", ct);
    }

    public async Task<OperationResult> MoveAsync(int torrentDownloadId, int places, CancellationToken ct = default)
    {
        using (await signal.LockOrderAsync(ct))
        {
            await using var db = await dbFactory.CreateDbContextAsync(ct);
            var waiting = await db.QueuedSorts.AsNoTracking().Where(s => s.Stage == SortStage.Waiting).OrderBy(s => s.Position)
                .Select(s => new { s.Id, s.TorrentDownloadId, s.Position }).ToListAsync(ct);
            var from = waiting.FindIndex(s => s.TorrentDownloadId == torrentDownloadId);
            if (from < 0) return OperationResult.Fail("This download isn't waiting in the sort queue.");

            var order = waiting.ToList();
            order.RemoveAt(from);
            order.Insert(Math.Clamp(from + places, 0, order.Count), waiting[from]);
            for (var i = 0; i < order.Count; i++)
            {
                if (order[i].Id == waiting[i].Id) continue;
                var (id, position) = (order[i].Id, waiting[i].Position);
                await db.QueuedSorts.Where(s => s.Id == id).ExecuteUpdateAsync(s => s.SetProperty(q => q.Position, position), ct);
            }
        }

        Changed();
        return OperationResult.Ok();
    }

    public async Task<OperationResult> RetryAsync(int torrentDownloadId, CancellationToken ct = default)
    {
        using var order = await signal.LockOrderAsync(ct);
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var position = await NextPositionAsync(db, ct);
        var updated = await db.QueuedSorts
            .Where(s => s.TorrentDownloadId == torrentDownloadId && s.Stage == SortStage.Failed)
            .ExecuteUpdateAsync(s => s
                .SetProperty(q => q.Stage, SortStage.Waiting)
                .SetProperty(q => q.Position, position)
                .SetProperty(q => q.Error, (string?)null)
                .SetProperty(q => q.StartedAt, (DateTime?)null)
                .SetProperty(q => q.FinishedAt, (DateTime?)null), ct);
        return await ResultAsync(db, torrentDownloadId, updated, "Only a sort that failed can be tried again.", ct);
    }

    public async Task<OperationResult> SetDeleteAfterwardsAsync(int torrentDownloadId, bool deleteAfterwards, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var updated = await db.QueuedSorts
            .Where(s => s.TorrentDownloadId == torrentDownloadId && s.Stage != SortStage.Deleting && s.Stage != SortStage.Sorted)
            .ExecuteUpdateAsync(s => s.SetProperty(q => q.DeleteAfterwards, deleteAfterwards), ct);
        return await ResultAsync(db, torrentDownloadId, updated, "This download has already been sorted.", ct);
    }

    public OperationResult CancelMerge(int torrentDownloadId)
    {
        if (mergeJobs.Get(torrentDownloadId) is not { Task.IsCompleted: false }) return OperationResult.Fail("No merge is running for this download.");

        signal.RequestCancel(torrentDownloadId);
        mergeJobs.Cancel(torrentDownloadId);
        return OperationResult.Ok();
    }

    private async Task<OperationResult> ResultAsync(AppDbContext db, int torrentDownloadId, int changedRows, string refusal, CancellationToken ct)
    {
        if (changedRows == 0)
        {
            return OperationResult.Fail(await db.QueuedSorts.AnyAsync(s => s.TorrentDownloadId == torrentDownloadId, ct) ? refusal : NotQueued);
        }

        Changed();
        return OperationResult.Ok();
    }

    private static async Task<int> NextPositionAsync(AppDbContext db, CancellationToken ct) =>
        (await db.QueuedSorts.MaxAsync(s => (int?)s.Position, ct) ?? 0) + 1;

    private void Changed()
    {
        signal.Wake();
        changeNotifier.NotifyChanged();
    }
}
