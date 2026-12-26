using System.ComponentModel.DataAnnotations;

namespace Javbuddy.Models;

/// <summary>When the scheduler first saw a task, kept across restarts: a task that has never run is first due one
/// interval after this, so an app restarted more often than the interval still gets to run it. Tasks first seen together
/// get times a little apart (<c>ScheduledTaskSchedule.NewBaselines</c>), so they don't all run at once.</summary>
public sealed class ScheduledTaskBaseline
{
    public int Id { get; set; }

    [Required]
    [StringLength(100)]
    public string TaskName { get; set; } = "";

    public DateTime FirstSeenAt { get; set; }
}
