namespace Javbuddy.Models;

/// <summary>Single-row settings for the watch history. Overridden by the <c>WatchHistory__Enabled</c> environment
/// variable.</summary>
public sealed class WatchHistorySettings
{
    public int Id { get; set; }

    /// <summary>Records what is played, and shows it. Off keeps what was recorded before.</summary>
    public bool Enabled { get; set; } = true;
}
