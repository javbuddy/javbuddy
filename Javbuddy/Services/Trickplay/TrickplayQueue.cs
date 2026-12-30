using System.Threading.Channels;
using Javbuddy.Services.Ffmpeg;
using Javbuddy.Services.Infrastructure;
using Javbuddy.Services.Metrics;
using Javbuddy.Services.Monitoring;

namespace Javbuddy.Services.Trickplay;

/// <summary>Background trickplay generation, fed by the new-file trigger and the
/// backfill task. A single consumer works through it one movie at a time: each job decodes a whole
/// video, possibly 8K VR, so running them serially is the throttle (as for SceneMediaQueue). A movie
/// already queued for the same file identity isn't queued twice (a changed main file is, even while
/// the old one's job runs), and one whose generation failed isn't retried for the same
/// file identity until the app restarts or a manual rescan asks for it, or for a few minutes when the file wasn't found
/// (FailureMemory). While it has work, the sidebar's task indicator shows its
/// progress (TaskActivityTracker), since a library backfill can run for days: the current movie's
/// percentage and an estimate of the time left for the whole queue. Its cancel button there first drops the
/// waiting movies and lets the current one finish; a second click stops that one too. Neither counts as a
/// failure, so those movies can be queued again.</summary>
public sealed class TrickplayQueue(IServiceScopeFactory scopeFactory, TaskActivityTracker activities, TimeProvider timeProvider, ILogger<TrickplayQueue> logger, DatabaseMaintenanceGate maintenanceGate) : BackgroundService
{
    private const string ActivityName = "Trickplay";

    /// <summary>How long the batch must have been generating before its decode speed is trusted for
    /// an estimate; ffmpeg's first seconds (opening a file on a network share) aren't representative.</summary>
    public static readonly TimeSpan MinimumSampleTime = TimeSpan.FromSeconds(30);

    private readonly Channel<Job> channel = Channel.CreateUnbounded<Job>(new UnboundedChannelOptions { SingleReader = true });
    // Under the gate. A job in the channel that isn't its key's entry here was dropped by a cancel.
    private readonly Dictionary<(int MovieId, string Identity), Job> pending = [];
    private readonly FailureMemory<(int MovieId, string Identity)> failed = new(timeProvider);
    private readonly Lock gate = new();

    /// <summary>Total video duration of the queued jobs not yet started.</summary>
    private double waitingSeconds;

    /// <summary>What the sidebar's current activity covers; null while there is none. Under the gate.</summary>
    private Batch? batch;
    private int cancelCount;

    private sealed class Job(int movieId, string code, string identity, double? durationSeconds)
    {
        public int MovieId => movieId;
        public string Code => code;
        public string Identity => identity;
        public double? DurationSeconds => durationSeconds;
        public (int MovieId, string Identity) Key => (movieId, identity);
    }

    private sealed class Batch
    {
        public long ActivityId { get; set; }
        public int Done { get; set; }
        public int Generated { get; set; }
        public int Failures { get; set; }

        /// <summary>The movie's code while the batch is about that one movie only; null once another one was started
        /// or dropped by a cancel. Under the queue's gate.</summary>
        public string? OnlyCode { get; set; }

        // The batch's decode speed so far: the video seconds of its finished generations and the time they took.
        public double DecodedSeconds { get; set; }
        public double DecodingSeconds { get; set; }

        /// <summary>The job being generated; null between two. Under the queue's gate.</summary>
        public Job? Current { get; set; }

        /// <summary>Shows the current job's progress again, after a cancel. Under the queue's gate.</summary>
        public Action? Refresh { get; set; }

        /// <summary>The first cancel: nothing more after the current job. Under the queue's gate.</summary>
        public bool Stopping { get; set; }

        /// <summary>The second cancel: stops the current job. Never disposed, so a late cancel is harmless;
        /// without a timer it holds nothing to release.</summary>
        public CancellationTokenSource StopNow { get; } = new();
    }

    /// <summary>Queues a movie's generation; false when it's already queued or a failure for
    /// this identity is still remembered. <paramref name="durationSeconds"/> is the main file's probed duration, for the
    /// queue's time-left estimate.</summary>
    public bool Enqueue(int movieId, string code, string identity, double? durationSeconds)
    {
        if (failed.Contains((movieId, identity))) return false;
        var job = new Job(movieId, code, identity, durationSeconds);
        lock (gate)
        {
            if (!pending.TryAdd(job.Key, job)) return false;
            waitingSeconds += durationSeconds ?? 0;
        }
        channel.Writer.TryWrite(job);
        return true;
    }

    public bool HasFailed(int movieId, string identity) => failed.Contains((movieId, identity));

    /// <summary>Lets a failed generation be queued again, for a manual rescan.</summary>
    public void ForgetFailure(int movieId, string identity) => failed.Forget((movieId, identity));

    /// <summary>Movies waiting or being generated.</summary>
    public int Count
    {
        get
        {
            lock (gate)
            {
                return pending.Count;
            }
        }
    }

    /// <summary>How often generation was cancelled, for a caller queueing many movies to notice that it was meanwhile.</summary>
    public int CancelCount => Volatile.Read(ref cancelCount);

    /// <summary>One of the button's two steps. The step comes from the button clicked, not from how often it was: a
    /// second tab still showing the first step must not stop a movie that may have been decoding for hours.</summary>
    private void Cancel(Batch target, bool stopCurrent)
    {
        Action? refresh;
        lock (gate)
        {
            // The batch the button was for is over.
            if (batch != target || (target.Stopping && !stopCurrent)) return;
            var waiting = pending.Values.Where(j => j != target.Current).ToList();
            // What was queued since the first cancel isn't part of this batch.
            if (!target.Stopping && waiting.Any(j => j.Code != target.OnlyCode)) target.OnlyCode = null;
            target.Stopping = true;
            Interlocked.Increment(ref cancelCount);
            foreach (var job in waiting)
            {
                pending.Remove(job.Key);
            }
            waitingSeconds = 0;
            refresh = target.Refresh;
        }

        // Not awaited: it runs the job's own cancellation callbacks, which kill ffmpeg.
        if (stopCurrent) _ = target.StopNow.CancelAsync();
        // The message before the button: the sidebar announces it when the button changes.
        refresh?.Invoke();
        activities.SetCancel(target.ActivityId, stopCurrent ? null : new TaskActivityCancel("Stop the current movie too", () => Cancel(target, stopCurrent: true)));
    }

    private void Complete(Batch finished)
    {
        var failures = finished.Failures > 0 ? $", {finished.Failures} failed" : "";
        var summary = finished.Stopping
            ? finished.OnlyCode is { } code
                ? StoppedMessage(code, finished.Generated > 0, finished.Failures > 0)
                : $"Stopped. Generated trickplay for {finished.Generated} {(finished.Generated == 1 ? "movie" : "movies")}{failures}"
            : finished.Done == 0
                ? "No trickplay left to generate"
                : $"Generated trickplay for {finished.Generated} of {finished.Done} {(finished.Done == 1 ? "movie" : "movies")}{failures}";
        activities.Complete(finished.ActivityId, summary, failed: finished.Generated == 0 && finished.Failures > 0);
    }

    /// <summary>How a cancelled batch of a single movie ended: the first cancel lets that movie finish.</summary>
    private static string StoppedMessage(string code, bool generated, bool failed) =>
        generated ? $"Stopped. Generated trickplay for {code}"
        : failed ? $"Stopped. Generating trickplay for {code} failed"
        : $"Stopped. No trickplay generated for {code}";

    /// <summary>Starts the job unless a cancel dropped it, in the current batch or a new one. Null when it was dropped.</summary>
    private Batch? TryStart(Job job)
    {
        Batch? cancelled = null;
        Batch? started = null;
        var isNew = false;
        lock (gate)
        {
            // Cancelled between two jobs, so nothing was running to end it.
            if (batch is { Stopping: true })
            {
                cancelled = batch;
                batch = null;
            }
            if (pending.TryGetValue(job.Key, out var queued) && queued == job)
            {
                waitingSeconds = Math.Max(0, waitingSeconds - (job.DurationSeconds ?? 0));
                isNew = batch is null;
                started = batch ??= new Batch();
                started.OnlyCode = isNew || started.OnlyCode == job.Code ? job.Code : null;
                started.Current = job;
            }
        }

        if (cancelled is not null) Complete(cancelled);
        if (started is not null && isNew)
        {
            started.ActivityId = activities.Start(ActivityName, "Generating trickplay…");
            activities.SetCancel(started.ActivityId, new TaskActivityCancel("Stop after the current movie", () => Cancel(started, stopCurrent: false)));
        }
        return started;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await foreach (var job in channel.Reader.ReadAllAsync(stoppingToken))
        {
            if (TryStart(job) is not { } current) continue;

            // Timed from ffmpeg's first progress report, not from the job's start: the job can first wait
            // its turn at the FfmpegGate behind other ffmpeg work, and that wait isn't decode time.
            long? decodeStarted = null;
            string? lastMessage = null;
            FfmpegProgress? lastProgress = null;
            var reporting = new Lock();

            // Called on ffmpeg's stderr reader, one report at a time, while this job runs.
            void Report(FfmpegProgress progress)
            {
                lock (reporting)
                {
                    lastProgress = progress;
                    decodeStarted ??= timeProvider.GetTimestamp();
                    ShowProgress();
                }
            }

            // Also called by a cancel, whose click can come at any time.
            void Refresh()
            {
                lock (reporting)
                {
                    ShowProgress();
                }
            }

            void ShowProgress()
            {
                var videoDone = lastProgress?.Elapsed.TotalSeconds ?? 0;
                double waiting;
                int total;
                bool stopping;
                lock (gate)
                {
                    stopping = current.Stopping;
                    // What was queued since a cancel isn't part of this batch.
                    waiting = stopping ? 0 : waitingSeconds;
                    total = current.Done + pending.Count;
                }
                var remaining = EstimateRemaining(
                    current.DecodedSeconds + videoDone,
                    current.DecodingSeconds + DecodeElapsedSeconds(),
                    Math.Max(0, (job.DurationSeconds ?? 0) - videoDone) + waiting);
                var message = current.StopNow.IsCancellationRequested ? $"Stopping {job.Code}…"
                    : stopping ? StoppingMessage(job.Code, lastProgress?.PercentComplete, remaining)
                    : ProgressMessage(current.Done + 1, total, job.Code, lastProgress?.PercentComplete, remaining);
                // ffmpeg reports several times a second; the sidebar only needs the visible changes.
                if (message == lastMessage) return;
                lastMessage = message;
                activities.Update(current.ActivityId, message, job.Code);
            }

            double DecodeElapsedSeconds() => decodeStarted is { } t ? timeProvider.GetElapsedTime(t).TotalSeconds : 0;

            lock (gate)
            {
                current.Refresh = Refresh;
            }
            Refresh();
            using var jobCts = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken, current.StopNow.Token);
            var counts = true;
            using var span = JavbuddyTracing.StartRoot("trickplay generate", new KeyValuePair<string, object?>("javbuddy.movie.code", job.Code));
            try
            {
                using var access = await maintenanceGate.EnterSharedAsync(jobCts.Token);
                await using var scope = scopeFactory.CreateAsyncScope();
                var result = await scope.ServiceProvider.GetRequiredService<ITrickplayGenerator>()
                    .GenerateAsync(job.MovieId, new ImmediateProgress<FfmpegProgress>(Report), job.Identity, jobCts.Token);
                // A job for a file that's no longer the main one isn't a movie of the batch.
                counts = result != TrickplayGenerateResult.Superseded;
                span.SetOutcome(TraceOutcome(result));
                if (result == TrickplayGenerateResult.Generated)
                {
                    current.Generated++;
                    if (job.DurationSeconds is { } duration)
                    {
                        current.DecodedSeconds += duration;
                        current.DecodingSeconds += DecodeElapsedSeconds();
                    }
                }
                else if (result is TrickplayGenerateResult.Failed or TrickplayGenerateResult.NoFile or TrickplayGenerateResult.NotProbed)
                {
                    current.Failures++;
                    failed.Remember(job.Key, fileNotFound: result == TrickplayGenerateResult.NoFile);
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (OperationCanceledException) when (current.StopNow.IsCancellationRequested)
            {
                counts = false;
                span.SetOutcome("cancelled");
            }
            catch (Exception ex)
            {
                span.SetOutcome("failure", ex);
                current.Failures++;
                failed.Remember(job.Key, fileNotFound: false);
                logger.LogWarning(ex, "Generating trickplay for {Code} failed", job.Code);
            }

            if (counts) current.Done++;
            bool over;
            lock (gate)
            {
                pending.Remove(job.Key);
                current.Current = null;
                current.Refresh = null;
                over = current.Stopping || pending.Count == 0;
                if (over) batch = null;
            }
            if (over) Complete(current);
        }
    }

    /// <summary>A generation result as a trace outcome. The same results the batch counts as failed are failures;
    /// one with nothing to do is skipped.</summary>
    public static string TraceOutcome(TrickplayGenerateResult result) => result switch
    {
        TrickplayGenerateResult.Generated => "success",
        TrickplayGenerateResult.AlreadyCurrent or TrickplayGenerateResult.NotNeeded or TrickplayGenerateResult.Superseded => "skipped",
        _ => "failure",
    };

    /// <summary>The time left for <paramref name="remainingSeconds"/> of video at the batch's decode
    /// speed so far, or null until it has been generating for <see cref="MinimumSampleTime"/>.</summary>
    public static TimeSpan? EstimateRemaining(double decodedSeconds, double decodingSeconds, double remainingSeconds)
    {
        if (decodedSeconds <= 0 || decodingSeconds < MinimumSampleTime.TotalSeconds) return null;
        return TimeSpan.FromSeconds(remainingSeconds * decodingSeconds / decodedSeconds);
    }

    /// <summary>The sidebar line, e.g. "Generating trickplay 1 of 3: ABC-123 (42%, about 25 min left)".</summary>
    public static string ProgressMessage(int position, int total, string code, double? percent, TimeSpan? remaining) =>
        WithDetails($"Generating trickplay {position} of {total}: {code}", percent, remaining);

    /// <summary>The sidebar line after the first cancel, e.g. "Stopping after ABC-123 (42%, about 5 min left)".</summary>
    public static string StoppingMessage(string code, double? percent, TimeSpan? remaining) =>
        WithDetails($"Stopping after {code}", percent, remaining);

    private static string WithDetails(string message, double? percent, TimeSpan? remaining)
    {
        var details = new List<string>(2);
        if (percent is { } p) details.Add($"{(int)p}%");
        if (remaining is { } r) details.Add(FormatRemaining(r));
        return details.Count == 0 ? message : $"{message} ({string.Join(", ", details)})";
    }

    /// <summary>Rounded to the minute, since the estimate is rough anyway; days once a backfill
    /// goes past one.</summary>
    public static string FormatRemaining(TimeSpan remaining)
    {
        var minutes = (int)Math.Round(remaining.TotalMinutes);
        if (minutes < 1) return "less than a minute left";
        if (minutes < 60) return $"about {minutes} min left";
        var hours = minutes / 60;
        if (hours < 24) return minutes % 60 == 0 ? $"about {hours} h left" : $"about {hours} h {minutes % 60} min left";
        return hours % 24 == 0 ? $"about {hours / 24} d left" : $"about {hours / 24} d {hours % 24} h left";
    }
}
