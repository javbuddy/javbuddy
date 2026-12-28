using Javbuddy.Services.Javinizer;

namespace Javbuddy.Services.Torrents.SortWizard;

/// <summary>Follows javinizer-go while it looks up the movies. Owns the poll loop and its activity.</summary>
public sealed class LookupStep(
    WizardSession session,
    ITorrentSortService torrentSortService,
    TimeProvider timeProvider,
    Func<CancellationToken, Task> onMatched) : IAsyncDisposable
{
    private CancellationTokenSource? pollCts;
    private long? activityId;

    public string? Error { get; private set; }

    /// <summary>Picks up the job of an earlier visit. False when there is none to go on with, also after its files were moved back in
    /// javinizer-go, which doesn't organize such a job again.</summary>
    public async Task<bool> ResumeAsync(CancellationToken ct = default)
    {
        var poll = await torrentSortService.PollJobAsync(session.TorrentDownloadId, includeData: true, ct);
        if (!poll.Success || poll.Data is null)
        {
            if (poll.NotFound) return false;
            // The job is most likely fine and javinizer-go just can't be reached: choosing files again would throw it away.
            session.Phase = SortPhase.LookingUp;
            Error = poll.ErrorMessage ?? "Lost contact with javinizer-go.";
            session.NotifyStateChanged();
            return true;
        }

        if (poll.Data.Status == JavinizerJobStatus.Reverted) return false;

        session.JobData = poll.Data;
        session.JobDataOutdated = false;
        if (!string.IsNullOrWhiteSpace(poll.Data.Destination)) session.Destination = poll.Data.Destination;
        session.Phase = poll.Data.Status switch
        {
            JavinizerJobStatus.Organized => SortPhase.Organized,
            // Finished without the movies that were left out, which javinizer-go doesn't know.
            JavinizerJobStatus.Completed or JavinizerJobStatus.Failed or JavinizerJobStatus.Cancelled when session is { IsNothingLeft: true, Torrent.SortedAt: not null } => SortPhase.Organized,
            JavinizerJobStatus.Completed or JavinizerJobStatus.Failed or JavinizerJobStatus.Cancelled => SortPhase.Matched,
            _ => SortPhase.LookingUp
        };

        if (session.Phase == SortPhase.Matched && !session.IsLocked)
        {
            session.ActorConflicts = await torrentSortService.SettleActorConflictsAsync(session.TorrentDownloadId, ct);
            session.NotifyStateChanged();
            await onMatched(ct);
        }

        session.NotifyStateChanged();
        // While javinizer-go organizes, the sort queue follows the job.
        if (session.Phase == SortPhase.LookingUp && !session.IsLocked) StartPolling();
        return true;
    }

    public async Task RetryAsync(CancellationToken ct = default)
    {
        Error = null;
        session.NotifyStateChanged();
        if (await ResumeAsync(ct)) return;
        Error = "javinizer-go no longer has this lookup, or its files were moved back. Reload the page to choose the files again.";
        session.NotifyStateChanged();
    }

    public void StartPolling()
    {
        Error = null;
        activityId ??= session.StartActivity("Looking up the movie…");
        pollCts?.Cancel();
        var newPollCts = new CancellationTokenSource();
        pollCts = newPollCts;
        _ = PollLoopAsync(newPollCts);
    }

    private async Task PollLoopAsync(CancellationTokenSource source)
    {
        var ct = source.Token;
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(2), timeProvider);
        try
        {
            do
            {
                var poll = await torrentSortService.PollJobAsync(session.TorrentDownloadId, includeData: false, ct);
                if (!poll.Success || poll.Data is null)
                {
                    Error = poll.ErrorMessage ?? "Lost contact with javinizer-go.";
                    CompleteActivity(source, "Looking up the movie failed. Check the server logs for details.", failed: true);
                    session.NotifyStateChanged();
                    return;
                }

                session.JobData = poll.Data;

                if (poll.Data.Status is JavinizerJobStatus.Completed or JavinizerJobStatus.Failed or JavinizerJobStatus.Cancelled)
                {
                    // Before reading the results, whose cast this can change.
                    session.ActorConflicts = await torrentSortService.SettleActorConflictsAsync(session.TorrentDownloadId, ct);
                    var full = await torrentSortService.PollJobAsync(session.TorrentDownloadId, includeData: true, ct);
                    if (full.Success && full.Data is not null) session.JobData = full.Data;

                    session.Phase = SortPhase.Matched;
                    CompleteActivity(source, poll.Data.Status switch
                    {
                        JavinizerJobStatus.Completed => "The movie is looked up.",
                        JavinizerJobStatus.Cancelled => "Looking up the movie was cancelled.",
                        _ => "Looking up the movie finished with errors."
                    }, poll.Data.Status == JavinizerJobStatus.Failed);
                    session.NotifyStateChanged();
                    await onMatched(ct);
                    return;
                }

                session.NotifyStateChanged();
            }
            while (await timer.WaitForNextTickAsync(ct));
        }
        catch (OperationCanceledException)
        {
            CompleteActivity(source, "Stopped following the lookup.");
        }
    }

    private void CompleteActivity(CancellationTokenSource source, string message, bool failed = false)
    {
        if (!ReferenceEquals(pollCts, source) || activityId is not { } id) return;
        session.CompleteActivity(id, message, failed);
        activityId = null;
    }

    public async ValueTask DisposeAsync()
    {
        if (pollCts is null) return;
        CompleteActivity(pollCts, "Stopped following the lookup.");
        await pollCts.CancelAsync();
        pollCts.Dispose();
        pollCts = null;
    }
}
