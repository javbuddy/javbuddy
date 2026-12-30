using Javbuddy.Services.Ffmpeg;
using Javbuddy.Services.Infrastructure;
using Javbuddy.Services.Monitoring;
using Javbuddy.Services.SceneRemoval;

namespace Javbuddy.Services.VideoRepair;

public interface IVideoRepairJobTracker
{
    VideoRepairJob? Get(int movieId);

    bool IsRunning(int movieId);

    /// <summary>Returns the movie's running job, or starts <paramref name="runRepair"/> as a new one
    /// on the app's BackgroundJobRunner: it gets services from a fresh DI scope of its own (not the
    /// circuit that asked, which may be gone long before a multi-GB rewrite ends) and a token that
    /// fires on Cancel or on application shutdown, which waits for the job's cleanup (killing ffmpeg,
    /// restoring the original) before the process exits.</summary>
    VideoRepairJob GetOrStart(
        int movieId,
        int? movieFileId,
        string movieCode,
        string fileName,
        Func<IServiceProvider, IProgress<FfmpegProgress>, CancellationToken, Task<VideoRepairResult>> runRepair,
        VideoFileJobKind kind = VideoFileJobKind.Repair);

    /// <summary>As above, for work that needs no services of its own.</summary>
    VideoRepairJob GetOrStart(
        int movieId,
        int? movieFileId,
        string movieCode,
        string fileName,
        Func<IProgress<FfmpegProgress>, CancellationToken, Task<VideoRepairResult>> runRepair,
        VideoFileJobKind kind = VideoFileJobKind.Repair);

    void Cancel(int movieId);
}

public sealed class VideoRepairJobTracker(
    TaskActivityTracker activities,
    ILogger<VideoRepairJobTracker> logger,
    BackgroundJobRunner jobRunner,
    TimeProvider timeProvider) : IVideoRepairJobTracker
{
    private readonly Dictionary<int, VideoRepairJob> jobs = [];
    private readonly Lock gate = new();

    // One remux at a time: each writes a full-size staging copy, so repairs of several movies
    // must not saturate disk I/O or exhaust free space that the per-file check only measures once.
    private readonly SemaphoreSlim repairSlot = new(1, 1);

    public VideoRepairJob? Get(int movieId)
    {
        lock (gate)
        {
            return jobs.GetValueOrDefault(movieId);
        }
    }

    public bool IsRunning(int movieId)
    {
        lock (gate)
        {
            return jobs.TryGetValue(movieId, out var job) && job.Task is { IsCompleted: false };
        }
    }

    public VideoRepairJob GetOrStart(
        int movieId,
        int? movieFileId,
        string movieCode,
        string fileName,
        Func<IProgress<FfmpegProgress>, CancellationToken, Task<VideoRepairResult>> runRepair,
        VideoFileJobKind kind = VideoFileJobKind.Repair) =>
        GetOrStart(movieId, movieFileId, movieCode, fileName, (_, progress, ct) => runRepair(progress, ct), kind);

    public VideoRepairJob GetOrStart(
        int movieId,
        int? movieFileId,
        string movieCode,
        string fileName,
        Func<IServiceProvider, IProgress<FfmpegProgress>, CancellationToken, Task<VideoRepairResult>> runRepair,
        VideoFileJobKind kind = VideoFileJobKind.Repair)
    {
        lock (gate)
        {
            if (jobs.TryGetValue(movieId, out var existing) && existing.Task is { IsCompleted: false })
            {
                return existing;
            }

            var job = new VideoRepairJob
            {
                Kind = kind,
                MovieId = movieId,
                MovieFileId = movieFileId,
                MovieCode = movieCode,
                FileName = fileName,
                StartedAt = timeProvider.GetUtcNow().UtcDateTime,
            };

            var progress = new ImmediateProgress<FfmpegProgress>(p => job.LatestProgress = p);
            job.Task = jobRunner.RunTracked(
                $"{VideoFileJobs.Describe(kind)} ({movieCode})",
                job.Cts.Token,
                (services, ct) => RunAndRecordAsync(job, (p, token) => RunAsync(job, services, runRepair, p, token), progress, ct));
            jobs[movieId] = job;
            // Nothing reads a finished job back out of the tracker (the modal only reattaches to a
            // running one and awaits the Task it already holds), so retire it as soon as it ends
            // rather than keeping one entry per movie ever repaired. Scheduled only after the entry
            // is added, so a repair that completes synchronously is still removed.
            _ = job.Task.ContinueWith(_ => Retire(job), CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
            return job;
        }
    }

    /// <summary>Runs the job once an earlier scene removal of the movie is finished: it recognises its file by the length, so
    /// a rewrite before that would leave the clips with the times of the old file for good.</summary>
    private static async Task<VideoRepairResult> RunAsync(
        VideoRepairJob job, IServiceProvider services, Func<IServiceProvider, IProgress<FfmpegProgress>, CancellationToken, Task<VideoRepairResult>> runRepair, IProgress<FfmpegProgress> progress, CancellationToken ct)
    {
        // A removal does this itself, under the lock it keeps until it is done.
        if (job.Kind != VideoFileJobKind.SceneRemoval && services.GetService<ISceneRemovalFinisher>() is { } finisher)
        {
            using var held = await SceneRemovalLock.TakeAsync(ct);
            if (!await finisher.FinishAsync(job.MovieId, ct))
            {
                return VideoRepairResult.Failed("An earlier scene removal of this movie couldn't be finished yet, because its video file can't be found.");
            }
        }
        return await runRepair(services, progress, ct);
    }

    private void Retire(VideoRepairJob job)
    {
        lock (gate)
        {
            // A restart for the same movie may already have replaced this entry in the gap between
            // the Task completing and this continuation running; leave the newer job in place.
            if (jobs.TryGetValue(job.MovieId, out var current) && ReferenceEquals(current, job))
            {
                jobs.Remove(job.MovieId);
            }

            // Cancel() takes the same lock and can no longer find this job, so it never touches the
            // disposed source.
            job.Cts.Dispose();
        }
    }

    private async Task<VideoRepairResult> RunAndRecordAsync(
        VideoRepairJob job,
        Func<IProgress<FfmpegProgress>, CancellationToken, Task<VideoRepairResult>> runRepair,
        IProgress<FfmpegProgress> progress,
        CancellationToken ct)
    {
        long? activityId = null;
        var jobName = VideoFileJobs.Describe(job.Kind);
        try
        {
            logger.LogInformation("Starting {Job} for movie {MovieCode} (File: {FileName})", jobName, job.MovieCode, job.FileName);
            await repairSlot.WaitAsync(ct);
            VideoRepairResult result;
            try
            {
                activityId = job.Kind switch
                {
                    VideoFileJobKind.Chapters => activities.Start($"Writing chapters · {job.MovieCode}", $"Writing scene chapters into {job.FileName}…", job.MovieCode),
                    VideoFileJobKind.SceneRemoval => activities.Start($"Removing scenes · {job.MovieCode}", $"Cutting scenes out of {job.FileName}…", job.MovieCode),
                    VideoFileJobKind.Detection => activities.Start($"Detecting scenes · {job.MovieCode}", $"Scanning {job.FileName} for scene boundaries…", job.MovieCode),
                    _ => activities.Start($"Repairing · {job.MovieCode}", $"Lossless video repair of {job.FileName}…", job.MovieCode),
                };
                result = await runRepair(progress, ct);
                if (result.Success)
                {
                    CompleteActivity(activityId, job.Kind switch
                    {
                        VideoFileJobKind.Chapters => $"Wrote chapters into {job.FileName} ({job.MovieCode}).",
                        VideoFileJobKind.SceneRemoval => $"Removed scenes from {job.FileName} ({job.MovieCode}).",
                        VideoFileJobKind.Detection => $"Scanned {job.FileName} for scene boundaries ({job.MovieCode}).",
                        _ when result.NothingToRepair => $"Found no broken frame times in {job.FileName} ({job.MovieCode}), so nothing was changed.",
                        _ when result.SomeRepaired is { } some => $"Repaired {some.Repaired} of {some.Repaired + some.LeftAlone} files ({job.MovieCode}); found no broken frame times in the rest.",
                        _ => $"Repaired {job.FileName} ({job.MovieCode}).",
                    });
                    logger.LogInformation("Completed {Job} for movie {MovieCode}", jobName, job.MovieCode);
                }
                else
                {
                    CompleteActivity(activityId, result.ErrorMessage ?? $"Failed {jobName} for {job.FileName}.", failed: true);
                    logger.LogWarning("Failed {Job} for movie {MovieCode}: {Error}", jobName, job.MovieCode, result.ErrorMessage);
                }
                return result;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                CompleteActivity(activityId, $"Cancelled {jobName} for {job.MovieCode}.");
                logger.LogInformation("Cancelled {Job} for movie {MovieCode}", jobName, job.MovieCode);
                throw;
            }
            catch (Exception ex)
            {
                CompleteActivity(activityId, $"Unexpected error during {jobName} for {job.MovieCode}. Check server logs.", failed: true);
                logger.LogError(ex, "Unexpected error during {Job} for movie {MovieCode}", jobName, job.MovieCode);
                throw;
            }
            finally
            {
                repairSlot.Release();
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            logger.LogInformation("Cancelled {Job} before it started for movie {MovieCode}", jobName, job.MovieCode);
            throw;
        }
    }

    private void CompleteActivity(long? activityId, string message, bool failed = false)
    {
        if (activityId is { } id)
        {
            activities.Complete(id, message, failed);
        }
    }

    public void Cancel(int movieId)
    {
        lock (gate)
        {
            if (jobs.TryGetValue(movieId, out var job))
            {
                job.Cts.Cancel();
            }
        }
    }
}
