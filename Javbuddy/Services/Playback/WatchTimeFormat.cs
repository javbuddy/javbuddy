namespace Javbuddy.Services.Playback;

/// <summary>How a time watched is written out.</summary>
public static class WatchTimeFormat
{
    /// <summary>In minutes up to an hour, then in hours. 59.5 minutes round to one. The space doesn't break.</summary>
    public static string Format(double seconds) => seconds switch
    {
        0 => "0\u00a0h",
        < 3570 => $"{Math.Max(1, seconds / 60):0}\u00a0min",
        < 36000 => $"{seconds / 3600:0.#}\u00a0h",
        _ => $"{seconds / 3600:N0}\u00a0h",
    };
}
