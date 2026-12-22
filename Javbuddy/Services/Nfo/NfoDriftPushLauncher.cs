using Javbuddy.Services.Infrastructure;
using Javbuddy.Services.Monitoring;
using Javbuddy.Services.Movies;
using Javbuddy.Services.Tasks;

namespace Javbuddy.Services.Nfo;

/// <summary>One bulk .nfo push, as it stood when read. Running until <see cref="EndedAt"/> is set; then either
/// <see cref="Result"/> or <see cref="ErrorMessage"/> says how it ended. <see cref="Processed"/> is how many of the
/// <see cref="MovieCount"/> movies it's done with.</summary>
public sealed record NfoDriftPushJob(
    string Id,
    int MovieCount,
    bool IncludeExternal,
    DateTime StartedAt,
    DateTime? EndedAt = null,
    int Processed = 0,
    NfoDriftPushResult? Result = null,
    string? ErrorMessage = null);

/// <summary>Queues the Movies page's "Write Javbuddy metadata to .nfo" bulk push on
/// <see cref="BackgroundJobRunner"/>, so it keeps running (and reporting to the sidebar via
/// <see cref="TaskActivityTracker"/>) after the user navigates away — the same pattern as
/// ActorBatchEnrichmentLauncher. One push at a time: a second request while one is running is
/// refused rather than queued, since both would race to write the same files. The last
/// <see cref="KeptJobs"/> pushes can be looked up by id (the API's POST /nfo/push hands it out); in
/// memory only, so a restart forgets them.</summary>
public sealed class NfoDriftPushLauncher(BackgroundJobRunner jobs, TaskActivityTracker activities, MovieChangeNotifier movieChanges, TimeProvider timeProvider)
{
    public const string ActivityName = "Write Javbuddy metadata to .nfo";

    /// <summary>How many pushes, the newest ones, <see cref="FindJob"/> knows.</summary>
    public const int KeptJobs = 20;

    private const string NotRunMessage = "Javbuddy is shutting down.";

    private readonly BackgroundJobRunner jobs = jobs;
    private readonly TaskActivityTracker activities = activities;
    private readonly MovieChangeNotifier movieChanges = movieChanges;
    private readonly TimeProvider timeProvider = timeProvider;
    private readonly Lock gate = new();
    private readonly List<NfoDriftPushJob> history = [];
    private int running;

    public bool IsRunning => Volatile.Read(ref running) == 1;

    /// <summary>The push with this id, or null when it's unknown, too old or from before a restart.</summary>
    public NfoDriftPushJob? FindJob(string id)
    {
        lock (gate)
        {
            return history.Find(j => string.Equals(j.Id, id, StringComparison.OrdinalIgnoreCase));
        }
    }

    /// <summary>Starts the push over <paramref name="movieIds"/> (a snapshot taken when the user
    /// confirmed) and returns the job, or null when a push is already running.</summary>
    public Task? TryQueue(IReadOnlyList<int> movieIds, bool includeExternal) => TryQueue(movieIds, includeExternal, out _);

    /// <summary><see cref="TryQueue(IReadOnlyList{int}, bool)"/>, also giving the push as it starts, whose id
    /// <see cref="FindJob"/> follows it by (null when none was started).</summary>
    public Task? TryQueue(IReadOnlyList<int> movieIds, bool includeExternal, out NfoDriftPushJob? started)
    {
        started = null;
        if (Interlocked.CompareExchange(ref running, 1, 0) != 0) return null;

        var job = new NfoDriftPushJob(Guid.NewGuid().ToString("N"), movieIds.Count, includeExternal, timeProvider.GetUtcNow().UtcDateTime);
        started = job;
        lock (gate)
        {
            history.Add(job);
            if (history.Count > KeptJobs) history.RemoveAt(0);
        }

        var activityId = activities.Start(ActivityName, "Starting…");
        var ran = false;
        var queued = jobs.Enqueue(ActivityName, async (services, ct) =>
        {
            ran = true;
            var progress = new Progress<TaskProgress>(p =>
            {
                // Reported as a movie is started, and callbacks may arrive out of order or after the end.
                Update(job.Id, j => j.EndedAt is null ? j with { Processed = Math.Max(j.Processed, p.Current - 1) } : j);
                activities.Update(activityId, p.Total is { } total ? $"Writing .nfo {p.Current} of {total}…" : "Writing .nfo files…");
            });
            NfoDriftPushResult? result = null;
            string? error = null;
            try
            {
                result = await services.GetRequiredService<INfoSyncService>()
                    .PushNfoDriftAsync(movieIds, includeExternal, progress, ct);
            }
            catch (Exception ex)
            {
                error = ex.Message;
                throw;
            }
            finally
            {
                End(job.Id, activityId, result, error);
                movieChanges.NotifyChanged();
            }
        });

        // A job the runner declined to start, or cancelled while it waited for a database vacuum (both only at shutdown),
        // never reaches the body above, so the push would read as running forever.
        return queued.ContinueWith(_ =>
        {
            if (!ran) End(job.Id, activityId, null, NotRunMessage);
        }, CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
    }

    private void End(string id, long activityId, NfoDriftPushResult? result, string? error)
    {
        // Before the job reads as ended: a client that polls until then may start the next push at once.
        Volatile.Write(ref running, 0);
        Update(id, j => j with
        {
            EndedAt = timeProvider.GetUtcNow().UtcDateTime,
            Processed = result is null ? j.Processed : j.MovieCount,
            Result = result,
            ErrorMessage = error,
        });
        activities.Complete(activityId, result is null ? $"Writing .nfo files failed: {error}" : Summary(result), failed: result is null);
    }

    private void Update(string id, Func<NfoDriftPushJob, NfoDriftPushJob> change)
    {
        lock (gate)
        {
            var index = history.FindIndex(j => j.Id == id);
            if (index >= 0) history[index] = change(history[index]);
        }
    }

    public static string Summary(NfoDriftPushResult result)
    {
        var parts = new List<string> { $"Wrote {result.Written} .nfo file(s)" };
        if (result.SkippedExternal > 0) parts.Add($"skipped {result.SkippedExternal} with outside edits");
        if (result.StillDrifting > 0) parts.Add($"{result.StillDrifting} still drifting");
        if (result.Failed > 0) parts.Add($"{result.Failed} failed");
        return string.Join("; ", parts) + ".";
    }
}
