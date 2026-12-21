namespace Javbuddy.Models;

/// <summary>How a finished <see cref="ScheduledTaskRun"/> ended. Stored as its name; null while the run is queued or
/// running, and on a finished row written before the column existed (see <see cref="ScheduledTaskOutcomes.Of"/>).</summary>
public enum ScheduledTaskOutcome
{
    /// <summary>The task ran to the end.</summary>
    Succeeded,

    /// <summary>The task threw, or the run was marked as failed from System &gt; Tasks.</summary>
    Failed,

    /// <summary>Cancelled from System &gt; Tasks while the app kept running.</summary>
    Cancelled,

    /// <summary>Cut off by the app stopping (a graceful shutdown, or a crash/kill found at the next start).</summary>
    Interrupted,
}

public static class ScheduledTaskOutcomes
{
    /// <summary>The error a run cut off by the app stopping is recorded with.</summary>
    public const string InterruptedMessage = "Interrupted by application restart/shutdown";

    /// <summary>The error a run cancelled from System &gt; Tasks is recorded with.</summary>
    public const string CancelledMessage = "Task was cancelled.";

    /// <summary>A run's outcome; null while it hasn't ended. A finished row without a stored outcome (one restored from
    /// a backup taken before the column was filled in) is read from its success flag and error message, as the
    /// migration that added the column backfilled the rows it found.</summary>
    public static ScheduledTaskOutcome? Of(ScheduledTaskRun run) =>
        run.EndedAt is null ? null
        : run.Outcome is { } outcome ? outcome
        : run.Success ? ScheduledTaskOutcome.Succeeded
        : run.ErrorMessage == InterruptedMessage ? ScheduledTaskOutcome.Interrupted
        : run.ErrorMessage == CancelledMessage ? ScheduledTaskOutcome.Cancelled
        : ScheduledTaskOutcome.Failed;
}
