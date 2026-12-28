using Javbuddy.Models;
using Javbuddy.Services.Common;
using Javbuddy.Services.Ffmpeg;
using Javbuddy.Services.Torrents.SortQueue;
using Javbuddy.Services.VrMerge;

namespace Javbuddy.Services.Torrents.SortWizard;

/// <summary>Shows how far the sort queue is with the download, and takes it out again.</summary>
public sealed class QueuedSortStep(
    WizardSession session,
    ISortQueueService sortQueue,
    IVrMergeJobTracker mergeJobs,
    Func<CancellationToken, Task> onChanged)
{
    private readonly SemaphoreSlim refreshing = new(1, 1);

    public string? Error { get; private set; }

    public FfmpegProgress? MergeProgress => mergeJobs.Get(session.TorrentDownloadId)?.LatestProgress;

    /// <summary>Reads the queue entry again. When the sort ended or was taken out, the page needs the job as it is now.</summary>
    public async Task RefreshAsync(CancellationToken ct = default)
    {
        await refreshing.WaitAsync(ct);
        try
        {
            var wasLocked = session.IsLocked;
            session.Queued = await sortQueue.FindAsync(session.TorrentDownloadId, ct);
            session.NotifyStateChanged();
            if (wasLocked && !session.IsLocked) await onChanged(ct);
        }
        finally
        {
            refreshing.Release();
        }
    }

    public Task TakeOutAsync(CancellationToken ct = default) =>
        ApplyAsync(session.Queued?.Stage == SortStage.Merging
            ? Task.FromResult(sortQueue.CancelMerge(session.TorrentDownloadId))
            : sortQueue.RemoveAsync(session.TorrentDownloadId, ct), ct);

    /// <summary>Has a sort that failed run again.</summary>
    public Task RetryAsync(CancellationToken ct = default) => ApplyAsync(sortQueue.RetryAsync(session.TorrentDownloadId, ct), ct);

    public Task SetDeleteAfterwardsAsync(bool delete, CancellationToken ct = default) =>
        ApplyAsync(sortQueue.SetDeleteAfterwardsAsync(session.TorrentDownloadId, delete, ct), ct);

    private async Task ApplyAsync(Task<OperationResult> change, CancellationToken ct)
    {
        var result = await change;
        Error = result.Success ? null : result.ErrorMessage;
        await RefreshAsync(ct);
    }
}
