namespace Javbuddy.Services.Tasks;

/// <summary>Thrown by a task without run history (<see cref="IScheduledTask.RecordRunHistory"/>) whose run failed for a reason
/// it logs itself: the run counts as failed, and <see cref="ScheduledTaskRunner"/> logs nothing. For a task that runs every
/// minute and would otherwise fill the log with the same error.</summary>
public sealed class ScheduledTaskFailureLoggedException(string message) : Exception(message);
