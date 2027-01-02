using Javbuddy.Data;
using Javbuddy.Models;
using Javbuddy.Services.Common;
using Javbuddy.Services.VrMerge;
using Microsoft.EntityFrameworkCore;

namespace Javbuddy.Services.Torrents.SortQueue;

/// <param name="OutputPath">The merged video, as Javbuddy sees it; javinizer-go has to have looked it up under this name.</param>
/// <param name="Parts">In merge order, as Javbuddy sees them.</param>
public sealed record SortMergeRequest(string OutputPath, string ChapterName, IReadOnlyList<VrFileEntry> Parts);

/// <param name="Code">Null for files without a movie.</param>
/// <param name="Files">As javinizer-go sees them.</param>
public sealed record SortMovieRequest(string? Code, IReadOnlyList<string> Files);

/// <param name="JobId">The javinizer-go job that was reviewed.</param>
/// <param name="Merges">The merges the sort starts with.</param>
public sealed record SortRequest(int TorrentDownloadId, string? JobId, string Destination, bool DeleteAfterwards, IReadOnlyList<SortMergeRequest> Merges)
{
    /// <summary>The movies to sort. The job's others stay to be sorted later. A movie Javbuddy doesn't have is added.</summary>
    public IReadOnlyList<SortMovieRequest> Movies { get; init; } = [];

    /// <summary>What the user left out of the job, which no longer keeps the download from being deleted.</summary>
    public IReadOnlyList<SortMovieRequest> LeftOut { get; init; } = [];

    /// <summary>The merges of the movies that are sorted later.</summary>
    public IReadOnlyList<SortMergeRequest> LaterMerges { get; init; } = [];

    /// <summary>How long the download keeps seeding afterwards. The library then gets copies instead of the files.</summary>
    public SeedRule? KeepSeeding { get; init; }

    /// <summary>It was only checked; nobody reviewed it on its sort page. So a download that was sorted or removed since the
    /// check is refused, and so is one whose sort failed.</summary>
    public bool Unseen { get; init; }
}

public interface ISortQueueService
{
    /// <summary>Queues the download's reviewed javinizer-go job. Replaces a failed or finished sort of the same download, and
    /// refuses while one is waiting or running, while the download is being removed, or when it was looked up again since the
    /// review.</summary>
    Task<OperationResult> AddAsync(SortRequest request, CancellationToken ct = default);

    /// <summary>Calls a download sorted whose other movies are all left out, after some were sorted before. Nothing is moved; the
    /// queue only deletes the download if the request says so.</summary>
    Task<OperationResult> FinishAsync(SortRequest request, CancellationToken ct = default);

    Task<QueuedSort?> FindAsync(int torrentDownloadId, CancellationToken ct = default);

    /// <summary>Every sort that isn't done: waiting, running or failed.</summary>
    Task<IReadOnlyList<QueuedSort>> GetUnfinishedAsync(CancellationToken ct = default);

    /// <summary>Takes a sort that isn't running out of the queue. The download, the looked-up movie and its planned merges are
    /// left alone, so it can be added again.</summary>
    Task<OperationResult> RemoveAsync(int torrentDownloadId, CancellationToken ct = default);

    /// <summary>Moves a waiting sort up (negative) or down by this many places.</summary>
    Task<OperationResult> MoveAsync(int torrentDownloadId, int places, CancellationToken ct = default);

    /// <summary>Puts a failed sort back at the end of the queue.</summary>
    Task<OperationResult> RetryAsync(int torrentDownloadId, CancellationToken ct = default);

    /// <summary>Changes the choice for a sort that hasn't reached the deletion yet, or for a sorted download that is still
    /// seeding.</summary>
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
    private const string BeingRemoved = "This download is being removed right now.";

    internal static readonly SortStage[] RunningStages = [SortStage.Merging, SortStage.Organizing, SortStage.Deleting];

    public async Task<OperationResult> AddAsync(SortRequest request, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(request.Destination)) return OperationResult.Fail("Choose a destination folder first.");
        if (request.Merges.Any(m => m.Parts.Count < 2)) return OperationResult.Fail("At least two parts are required to merge.");

        using (await signal.LockOrderAsync(ct))
        {
            await using var db = await dbFactory.CreateDbContextAsync(ct);
            var (download, refusal) = await TakeForAsync(db, request, ct);
            if (download is null) return OperationResult.Fail(refusal!);

            download.SortByHand = false;
            (download.SeedRatio, download.SeedDays, download.DeleteWhenSeeded) = (request.KeepSeeding?.Ratio, request.KeepSeeding?.Days, false);
            await ReplacePlannedMergesAsync(db, request, ct);
            await ReplaceMoviesAsync(db, request, ct);
            db.QueuedSorts.Add(new QueuedSort
            {
                TorrentDownloadId = request.TorrentDownloadId,
                JavinizerJobId = request.JobId!,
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

    /// <summary>The request's download, without the failed or finished sort it had; or why it can't be sorted now.</summary>
    private async Task<(TorrentDownload? Download, string? Refusal)> TakeForAsync(AppDbContext db, SortRequest request, CancellationToken ct)
    {
        if (signal.IsBeingRemoved(request.TorrentDownloadId)) return (null, BeingRemoved);

        var download = await db.TorrentDownloads.FirstOrDefaultAsync(d => d.Id == request.TorrentDownloadId, ct);
        if (download?.JavinizerBatchJobId is not { Length: > 0 } jobId) return (null, "Look up the movie before sorting this download.");
        if (request.Unseen && download.SortedAt is not null) return (null, "This download has already been sorted.");
        if (request.Unseen && download.RemovedFromClientAt is not null) return (null, "This download is no longer in the queue.");
        if (request.JobId != jobId) return (null, "This download was looked up again in the meantime. Check the result before you sort it.");

        var existing = await db.QueuedSorts.FirstOrDefaultAsync(s => s.TorrentDownloadId == request.TorrentDownloadId, ct);
        if (existing is not null)
        {
            if (existing.Stage is not (SortStage.Failed or SortStage.Sorted)) return (null, "This download is already in the sort queue.");
            if (request.Unseen && existing.Stage == SortStage.Failed) return (null, "Sorting this download failed before. Look at the reason before you try again.");
            db.QueuedSorts.Remove(existing);
        }

        return (download, null);
    }

    public async Task<OperationResult> FinishAsync(SortRequest request, CancellationToken ct = default)
    {
        using (await signal.LockOrderAsync(ct))
        {
            await using var db = await dbFactory.CreateDbContextAsync(ct);
            var (download, refusal) = await TakeForAsync(db, request, ct);
            if (download is null) return OperationResult.Fail(refusal!);
            if (download.SortedAt is not null) return OperationResult.Fail("This download has already been sorted.");
            if (request.Movies.Count > 0 || !await db.TorrentDownloadMovies.AnyAsync(m => m.TorrentDownloadId == download.Id && m.SortedAt != null, ct))
            {
                return OperationResult.Fail("No movie of this download has been sorted yet.");
            }

            var now = timeProvider.GetUtcNow().UtcDateTime;
            (download.SortedAt, download.SortByHand, download.DeleteWhenSorted, download.DeleteWhenSeeded) = (now, false, null, false);
            // What was chosen with the sorted movies still counts.
            if (!SeedGoals.HasGoal(download)) (download.SeedRatio, download.SeedDays) = (request.KeepSeeding?.Ratio, request.KeepSeeding?.Days);
            await ReplacePlannedMergesAsync(db, request, ct);
            await ReplaceMoviesAsync(db, request, ct);
            db.QueuedSorts.Add(new QueuedSort
            {
                TorrentDownloadId = download.Id,
                JavinizerJobId = request.JobId!,
                Position = await NextPositionAsync(db, ct),
                Destination = request.Destination.Trim(),
                DeleteAfterwards = request.DeleteAfterwards,
                AddedAt = now,
                // The worker goes on from there, with its checks.
                Stage = request.DeleteAfterwards ? SortStage.Deleting : SortStage.Sorted,
                FinishedAt = request.DeleteAfterwards ? null : now,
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

        foreach (var (merge, later) in request.Merges.Select(m => (m, false)).Concat(request.LaterMerges.Select(m => (m, true))))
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
                Later = later,
                Parts = [.. merge.Parts.Select((p, i) => new TorrentMergePart { Position = i, Path = p.Path, Size = p.SizeBytes })],
            });
        }
    }

    /// <summary>Keeps the movies that were sorted before, and what was left out then.</summary>
    private static async Task ReplaceMoviesAsync(AppDbContext db, SortRequest request, CancellationToken ct)
    {
        var id = request.TorrentDownloadId;
        var leftOut = request.LeftOut.SelectMany(m => m.Files).ToHashSet();
        var known = await db.TorrentDownloadMovies.Where(m => m.TorrentDownloadId == id && m.SortedAt == null).ToListAsync(ct);
        db.TorrentDownloadMovies.RemoveRange(known.Where(m => !m.LeftOut || m.Files.Any(leftOut.Contains)));
        db.TorrentDownloadMovies.AddRange(request.Movies.Select(m => Row(m, false)).Concat(request.LeftOut.Select(m => Row(m, true))));

        TorrentDownloadMovie Row(SortMovieRequest movie, bool isLeftOut) =>
            new() { TorrentDownloadId = id, MovieCode = movie.Code ?? "", Files = [.. movie.Files], LeftOut = isLeftOut };
    }

    public async Task<QueuedSort?> FindAsync(int torrentDownloadId, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        return await db.QueuedSorts.AsNoTracking().FirstOrDefaultAsync(s => s.TorrentDownloadId == torrentDownloadId, ct);
    }

    public async Task<IReadOnlyList<QueuedSort>> GetUnfinishedAsync(CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        return await db.QueuedSorts.AsNoTracking().Where(s => s.Stage != SortStage.Sorted).ToListAsync(ct);
    }

    internal static Task ForgetWaitingMoviesAsync(AppDbContext db, int torrentDownloadId, CancellationToken ct) =>
        db.TorrentDownloadMovies.Where(m => m.TorrentDownloadId == torrentDownloadId && !m.LeftOut && m.SortedAt == null).ExecuteDeleteAsync(ct);

    // The worker may start the sort at any moment, so each change below names the stage it is allowed in.

    public async Task<OperationResult> RemoveAsync(int torrentDownloadId, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        // First, so that it isn't added again unattended in between.
        var marked = await db.TorrentDownloads
            .Where(d => d.Id == torrentDownloadId && db.QueuedSorts.Any(s => s.TorrentDownloadId == d.Id && !RunningStages.Contains(s.Stage)))
            .ExecuteUpdateAsync(s => s.SetProperty(d => d.SortByHand, true), ct);
        var removed = await db.QueuedSorts
            .Where(s => s.TorrentDownloadId == torrentDownloadId && !RunningStages.Contains(s.Stage))
            .ExecuteDeleteAsync(ct);
        if (removed > 0)
        {
            await ForgetWaitingMoviesAsync(db, torrentDownloadId, ct);
        }
        else if (marked > 0)
        {
            // The worker started it in between, so it stays in the queue.
            await db.TorrentDownloads.Where(d => d.Id == torrentDownloadId).ExecuteUpdateAsync(s => s.SetProperty(d => d.SortByHand, false), ct);
        }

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
        if (signal.IsBeingRemoved(torrentDownloadId)) return OperationResult.Fail(BeingRemoved);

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
        if (updated > 0 && !deleteAfterwards)
        {
            // The worker may have passed the choice on already, just before it finishes the sort.
            await db.TorrentDownloads.Where(d => d.Id == torrentDownloadId && d.DeleteWhenSeeded)
                .ExecuteUpdateAsync(s => s.SetProperty(d => d.DeleteWhenSeeded, false), ct);
        }

        if (updated == 0)
        {
            updated = await db.TorrentDownloads
                .Where(d => d.Id == torrentDownloadId && d.SortedAt != null && d.RemovedFromClientAt == null && (d.SeedRatio != null || d.SeedDays != null || d.DeleteWhenSeeded)
                    && !db.QueuedSorts.Any(s => s.TorrentDownloadId == d.Id && s.Stage != SortStage.Sorted))
                .ExecuteUpdateAsync(s => s.SetProperty(d => d.DeleteWhenSeeded, deleteAfterwards), ct);
        }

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
