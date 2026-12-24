namespace Javbuddy.Services.MovieDiscovery.Sources;

/// <summary>The date where the studios are, which their release dates are in.</summary>
internal static class JapanDate
{
    // Japan has no daylight saving time.
    private static readonly TimeSpan Offset = TimeSpan.FromHours(9);

    public static DateTime Today(TimeProvider timeProvider) => timeProvider.GetUtcNow().ToOffset(Offset).Date;
}
