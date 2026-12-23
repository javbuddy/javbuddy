using Javbuddy.Services.Infrastructure;
using Javbuddy.Services.Monitoring;

namespace Javbuddy.Services.Tasks;

/// <summary>Base of the singleton launchers behind a page's own long job (Import actors, Discover): the job runs on
/// <see cref="BackgroundJobRunner"/>, so it goes on when the user leaves the page or loses the connection, and reports
/// to the sidebar through <see cref="TaskActivityTracker"/>. The launcher keeps the running job's progress and how the
/// last one ended, so any page instance shows the current state: read the properties, and again on
/// <see cref="Changed"/>. One job at a time.</summary>
public abstract class UserJobLauncher(
    BackgroundJobRunner jobs, TaskActivityTracker activities, TimeProvider timeProvider, ILogger logger)
{
    // A scan reports once per movie; pages and the sidebar don't need to follow each one.
    private static readonly TimeSpan ProgressInterval = TimeSpan.FromMilliseconds(250);

    private readonly Lock gate = new();
    private Run? current;

    /// <summary>Raised when a job starts, ends or has progressed, on whatever thread that happened: a component
    /// marshals back through its InvokeAsync.</summary>
    public event Action? Changed;

    public bool IsRunning => Volatile.Read(ref current) is not null;

    /// <summary>The running job's latest progress; null when nothing runs.</summary>
    public TaskProgress? Progress => Volatile.Read(ref current)?.Progress;

    /// <summary>Why the last job failed; null when it didn't, and once another starts.</summary>
    public string? ErrorMessage { get; private set; }

    public string ProgressLabel => Label(Progress);

    /// <summary>The progress bar's width; full while the total isn't known.</summary>
    public int ProgressPercentage => Progress is { Total: { } total, Current: var done } && total > 0
        ? Math.Clamp((int)Math.Round((double)done / total * 100), 0, 100)
        : 100;

    public void Cancel()
    {
        // Not under the lock: cancelling runs the job's own cancellation callbacks.
        Volatile.Read(ref current)?.Cts.Cancel();
    }

    /// <summary>Forgets how the last job ended, once the user has read it: the launcher outlives every page, so its message
    /// would otherwise stay until another job starts. Does nothing while one runs.</summary>
    public void DismissOutcome()
    {
        lock (gate)
        {
            if (current is not null) return;
            ErrorMessage = null;
            OnOutcomeDismissed();
        }
        RaiseChanged();
    }

    /// <summary>Changes the launcher's own state outside a job, e.g. for a dismissed notice.</summary>
    protected void Update(Action change)
    {
        lock (gate)
        {
            change();
        }
        RaiseChanged();
    }

    /// <summary>Clears what the launcher itself keeps of the last job's outcome for its message.</summary>
    protected virtual void OnOutcomeDismissed()
    {
    }

    /// <summary>Starts the job; false when one is already running.</summary>
    /// <param name="name">What it's called in the sidebar and the log.</param>
    /// <param name="noun">"Scan" or "Import", for the sidebar's cancelled message. The page needs none: its button is back.</param>
    /// <param name="failureMessage">What failed, in front of the exception's message.</param>
    /// <param name="initial">The progress shown until the job reports its own.</param>
    /// <param name="work">The job, resolving its services from the job's own scope.</param>
    /// <param name="onStarting">Resets the launcher's own state for the new job.</param>
    /// <param name="onCompleted">Stores the result in the launcher and returns the sidebar's summary of it.</param>
    protected bool TryStart<T>(
        string name,
        string noun,
        string failureMessage,
        TaskProgress initial,
        Func<IServiceProvider, IProgress<TaskProgress>, CancellationToken, Task<T>> work,
        Action onStarting,
        Func<T, string> onCompleted)
    {
        var run = new Run { Progress = initial, LastRaised = timeProvider.GetTimestamp() };
        lock (gate)
        {
            if (current is not null) return false;
            ErrorMessage = null;
            onStarting();
            Volatile.Write(ref current, run);
        }

        run.ActivityId = activities.Start(name, Label(initial));
        var job = jobs.RunTracked(name, run.Cts.Token,
            (services, ct) => work(services, new ImmediateProgress<TaskProgress>(p => Report(run, p)), ct));
        _ = ObserveAsync(run, job, name, noun, failureMessage, onCompleted);
        RaiseChanged();
        return true;
    }

    // Outside the caller's context: the page that started the job may be gone when it ends.
    private async Task ObserveAsync<T>(Run run, Task<T> job, string name, string noun, string failureMessage, Func<T, string> onCompleted)
    {
        string summary;
        var failed = false;
        try
        {
            var result = await job.ConfigureAwait(false);
            lock (gate)
            {
                summary = onCompleted(result);
                Volatile.Write(ref current, null);
            }
        }
        catch (OperationCanceledException)
        {
            summary = $"{noun} was cancelled.";
            lock (gate)
            {
                Volatile.Write(ref current, null);
            }
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "{JobName} failed", name);
            summary = $"{failureMessage}: {ex.Message}";
            failed = true;
            lock (gate)
            {
                ErrorMessage = summary;
                Volatile.Write(ref current, null);
            }
        }

        activities.Complete(run.ActivityId, summary, failed);
        RaiseChanged();
    }

    private void Report(Run run, TaskProgress progress)
    {
        lock (gate)
        {
            if (!ReferenceEquals(current, run)) return;
            var stageChanged = progress.Stage != run.Progress.Stage;
            run.Progress = progress;
            if (!stageChanged && timeProvider.GetElapsedTime(run.LastRaised) < ProgressInterval) return;
            run.LastRaised = timeProvider.GetTimestamp();
        }
        activities.Update(run.ActivityId, Label(progress));
        RaiseChanged();
    }

    private void RaiseChanged() => SafeEvent.Raise(Changed, logger, $"{GetType().Name}.{nameof(Changed)}");

    private static string Label(TaskProgress? progress)
    {
        if (progress is not { } p) return "";
        var stage = string.IsNullOrWhiteSpace(p.Stage) ? "Working" : p.Stage;
        return p.Total is { } total && total > 0 ? $"{stage} ({p.Current}/{total})…" : $"{stage}…";
    }

    private sealed class Run
    {
        // Never disposed, so a late Cancel is harmless; without a timer it holds nothing to release.
        public CancellationTokenSource Cts { get; } = new();
        public required TaskProgress Progress { get; set; }
        public long LastRaised { get; set; }
        public long ActivityId { get; set; }
    }
}
