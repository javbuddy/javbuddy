using Javbuddy.Services.Infrastructure;
using Microsoft.Extensions.Logging.Abstractions;

namespace Javbuddy.Services.Monitoring;

/// <summary>A recorded run's latest progress, as <c>ScheduledTaskRunner</c> just wrote it to the run's row.</summary>
public sealed record ScheduledTaskProgressUpdate(int RunId, int Current, int? Total, string? Stage);

/// <summary>Lightweight in-process pub/sub so the sidebar's active-task indicator and System &gt; Tasks (any open
/// circuit) learn that a ScheduledTaskRun or user-triggered TaskActivity changed — without polling. Singleton, same
/// shape as TorrentChangeNotifier/MovieChangeNotifier.
/// <para>Three events, so a subscriber only reads what changed: <see cref="Changed"/> when a run row is added, starts,
/// ends or is cancelled (re-read the runs); <see cref="ProgressChanged"/> when a running run's progress is written,
/// carrying the new values (no re-read needed, about once a second per running task); <see cref="ActivityChanged"/>
/// when an in-memory TaskActivity changes (read <c>TaskActivityTracker.Current</c>, no database involved).</para>
/// Handlers run on whatever thread raised the event — a Blazor component handling one must marshal back onto its own
/// circuit via InvokeAsync before touching its state or calling StateHasChanged. Each subscriber runs in its own
/// try/catch, so one that throws neither skips the rest nor fails the caller (often a background job mid-run).</summary>
public class ScheduledTaskChangeNotifier(ILogger<ScheduledTaskChangeNotifier>? logger = null)
{
    private ILogger Logger => logger ?? NullLogger<ScheduledTaskChangeNotifier>.Instance;

    /// <summary>Raised after a scheduled run row is added, starts, ends or is cancelled.</summary>
    public event Action? Changed;

    /// <summary>Raised after a running run's progress was written to its row.</summary>
    public event Action<ScheduledTaskProgressUpdate>? ProgressChanged;

    /// <summary>Raised after a transient TaskActivity starts, updates, completes or expires.</summary>
    public event Action? ActivityChanged;

    public void NotifyChanged() => SafeEvent.Raise(Changed, Logger, "ScheduledTaskChangeNotifier.Changed");

    public void NotifyProgress(ScheduledTaskProgressUpdate update) =>
        SafeEvent.Raise(ProgressChanged, update, Logger, "ScheduledTaskChangeNotifier.ProgressChanged");

    public void NotifyActivityChanged() => SafeEvent.Raise(ActivityChanged, Logger, "ScheduledTaskChangeNotifier.ActivityChanged");
}
