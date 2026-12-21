using System.ComponentModel.DataAnnotations;

namespace Javbuddy.Models;

/// <summary>When the scheduler first saw a task, kept across restarts: a task that has never run is first due one
/// interval after this, so an app restarted more often than the interval still gets to run it.</summary>
public class ScheduledTaskBaseline
{
    public int Id { get; set; }

    [Required]
    [StringLength(100)]
    public string TaskName { get; set; } = "";

    public DateTime FirstSeenAt { get; set; }
}
