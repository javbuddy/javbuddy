namespace Javbuddy.Services.Monitoring;

/// <summary>Short-lived, user-triggered work shown alongside scheduled tasks in the sidebar.
/// Singleton so progress and completion remain visible across pages and open circuits.</summary>
public sealed class TaskActivityTracker(ScheduledTaskChangeNotifier changeNotifier, TimeProvider timeProvider)
{
    private readonly Lock gate = new();
    private readonly Dictionary<long, TrackedTaskActivity> activities = [];
    private long nextId;

    /// <summary>Every running activity, and each finished one until it expires, in the order they started.</summary>
    public IReadOnlyList<TrackedTaskActivity> GetAll()
    {
        lock (gate)
        {
            return [.. activities.Values.OrderBy(a => a.Id)];
        }
    }

    /// <summary>The newest running activity, or else the newest finished one; null when there is none.</summary>
    public TaskActivity? Current
    {
        get
        {
            lock (gate)
            {
                return activities.Values.OrderByDescending(a => a.Activity.IsRunning)
                    .ThenByDescending(a => a.Id).Select(a => a.Activity).FirstOrDefault();
            }
        }
    }

    public long Start(string name, string message)
    {
        long id;
        lock (gate)
        {
            id = ++nextId;
            activities[id] = new TrackedTaskActivity(id, timeProvider.GetUtcNow().UtcDateTime, new TaskActivity(name, message, IsRunning: true));
        }
        changeNotifier.NotifyActivityChanged();
        return id;
    }

    /// <summary>Updates the message of a still-running activity, e.g. to reflect batch progress.</summary>
    public void Update(long id, string message)
    {
        lock (gate)
        {
            if (!activities.TryGetValue(id, out var tracked) || !tracked.Activity.IsRunning) return;
            activities[id] = tracked with { Activity = tracked.Activity with { Message = message } };
        }
        changeNotifier.NotifyActivityChanged();
    }

    /// <summary>Sets what the sidebar's cancel button does for a still-running activity; null takes the button away.</summary>
    public void SetCancel(long id, TaskActivityCancel? cancel)
    {
        lock (gate)
        {
            if (!activities.TryGetValue(id, out var tracked) || !tracked.Activity.IsRunning) return;
            activities[id] = tracked with { Activity = tracked.Activity with { Cancel = cancel } };
        }
        changeNotifier.NotifyActivityChanged();
    }

    public void Complete(long id, string message, bool failed = false)
    {
        lock (gate)
        {
            if (!activities.TryGetValue(id, out var tracked) || !tracked.Activity.IsRunning) return;
            activities[id] = tracked with { Activity = tracked.Activity with { Message = message, IsRunning = false, Failed = failed, Cancel = null } };
        }
        changeNotifier.NotifyActivityChanged();
        _ = ClearCompletedAsync(id);
    }

    private async Task ClearCompletedAsync(long id)
    {
        await Task.Delay(TimeSpan.FromSeconds(5), timeProvider);
        lock (gate)
        {
            activities.Remove(id);
        }
        changeNotifier.NotifyActivityChanged();
    }
}

/// <summary>An activity with what identifies and orders it among the others.</summary>
public sealed record TrackedTaskActivity(long Id, DateTime StartedUtc, TaskActivity Activity);

public sealed record TaskActivity(string Name, string Message, bool IsRunning, bool Failed = false, TaskActivityCancel? Cancel = null);

/// <summary>An activity's cancel button: its label, and what a click does.</summary>
public sealed record TaskActivityCancel(string Label, Action Request);
