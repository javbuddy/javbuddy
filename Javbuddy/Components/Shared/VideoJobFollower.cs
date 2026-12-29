using Javbuddy.Services.VideoRepair;

namespace Javbuddy.Components.Shared;

/// <summary>
/// Follows a background <see cref="VideoRepairJob"/> for a component: ticks while it runs
/// (progress lives on the job, written from the ffmpeg thread, so the host re-renders on a timer),
/// then reports how it ended as an error message, or null on success. Following a new job
/// abandons the previous one; the host owns the instance and disposes it. A callback that throws (a busy database, say) is
/// logged and doesn't end the following: the next tick goes on, and the final report is tried again.
/// </summary>
/// <param name="invokeAsync">The host's <c>InvokeAsync</c>, so callbacks run on its render context.</param>
/// <param name="logger">Where a callback's failure is logged.</param>
/// <param name="interval">Time between ticks; one second by default.</param>
public sealed class VideoJobFollower(Func<Func<Task>, Task> invokeAsync, ILogger logger, TimeSpan? interval = null) : IDisposable
{
    /// <summary>How often the final report is tried, one tick apart.</summary>
    public const int FinishAttempts = 5;

    private CancellationTokenSource? cts;
    private bool disposed;

    /// <summary>
    /// Starts following <paramref name="job"/>. Does nothing once disposed: the page can be left while its job is still being started.
    /// </summary>
    /// <param name="job">The job to follow.</param>
    /// <param name="activity">What the job does, capitalised ("Scene detection"), for the failure messages.</param>
    /// <param name="onTick">Runs on the host's render context once per tick while the job runs.</param>
    /// <param name="onFinished">Runs on the host's render context when the job ends, with the error message or null on success.
    /// Runs again, from the start, when it throws.</param>
    public void Follow(VideoRepairJob job, string activity, Func<Task> onTick, Func<string?, Task> onFinished)
    {
        if (disposed) return;
        cts?.Cancel();
        cts?.Dispose();
        cts = new CancellationTokenSource();
        _ = RunAsync(job, activity, onTick, onFinished, cts.Token);
    }

    private async Task RunAsync(VideoRepairJob job, string activity, Func<Task> onTick, Func<string?, Task> onFinished, CancellationToken ct)
    {
        try
        {
            using var timer = new PeriodicTimer(interval ?? TimeSpan.FromSeconds(1));
            var tickFailed = false;
            while (job.Task is { IsCompleted: false } && await timer.WaitForNextTickAsync(ct))
            {
                try
                {
                    await invokeAsync(onTick);
                    tickFailed = false;
                }
                catch (Exception ex) when (!ct.IsCancellationRequested)
                {
                    // Once per run of failures, not once a second.
                    if (!tickFailed) logger.LogWarning(ex, "{Activity}: refreshing the progress failed; trying again", activity);
                    tickFailed = true;
                }
            }
            if (ct.IsCancellationRequested || job.Task is null) return;

            var error = await ErrorOfAsync(job.Task, activity);
            for (var attempt = 1; ; attempt++)
            {
                try
                {
                    await invokeAsync(() => onFinished(error));
                    return;
                }
                catch (Exception ex) when (!ct.IsCancellationRequested && attempt < FinishAttempts)
                {
                    logger.LogWarning(ex, "{Activity}: showing the result failed; trying again", activity);
                }
                await timer.WaitForNextTickAsync(ct);
            }
        }
        // Left the page, or following another job: a callback may also fail on the component being gone.
        catch (Exception) when (ct.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "{Activity}: showing the result failed; it shows after reloading the page", activity);
        }
    }

    private static async Task<string?> ErrorOfAsync(Task<VideoRepairResult> task, string activity)
    {
        try
        {
            var result = await task;
            return result.Success ? null : result.ErrorMessage ?? $"{activity} failed.";
        }
        catch (OperationCanceledException)
        {
            return $"{activity} was cancelled.";
        }
        catch (Exception)
        {
            return $"{activity} failed; see the server log.";
        }
    }

    public void Dispose()
    {
        disposed = true;
        cts?.Cancel();
        cts?.Dispose();
    }
}
