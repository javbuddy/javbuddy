using Microsoft.Extensions.Time.Testing;

namespace Javbuddy.Tests.TestSupport;

/// <summary>A <see cref="FakeTimeProvider"/> on which a wait of at most <paramref name="longestSkipped"/> is over at once,
/// for code that pauses between tries where the test is about what comes of them. The time itself stands still, and a
/// longer wait (a timeout) only ends by advancing it. To check the waiting, use <see cref="SignalingFakeTimeProvider"/>.</summary>
public sealed class SkippingTimeProvider(DateTimeOffset now, TimeSpan longestSkipped) : FakeTimeProvider(now)
{
    private static readonly TimeSpan AtOnce = TimeSpan.FromMilliseconds(1);

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period) =>
        dueTime >= TimeSpan.Zero && dueTime <= longestSkipped
            ? System.CreateTimer(callback, state, AtOnce, period > TimeSpan.Zero ? AtOnce : period)
            : base.CreateTimer(callback, state, dueTime, period);
}
