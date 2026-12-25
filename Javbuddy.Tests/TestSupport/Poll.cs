using System.Runtime.CompilerServices;

namespace Javbuddy.Tests.TestSupport;

/// <summary>Waits for something that finishes on another thread and gives a test nothing to await.</summary>
public static class Poll
{
    /// <summary>Returns at the first true answer, without asking again, and fails the test after <paramref name="timeout"/>
    /// (10 seconds unless given). Only the pauses between two checks count towards it, so a busy machine gets more time,
    /// never less.</summary>
    public static Task UntilAsync(
        Func<bool> condition, TimeSpan? timeout = null, int intervalMs = 10,
        [CallerArgumentExpression(nameof(condition))] string? description = null) =>
        UntilAsync(() => Task.FromResult(condition()), timeout, intervalMs, description);

    /// <inheritdoc cref="UntilAsync(Func{bool}, TimeSpan?, int, string?)"/>
    public static async Task UntilAsync(
        Func<Task<bool>> condition, TimeSpan? timeout = null, int intervalMs = 10,
        [CallerArgumentExpression(nameof(condition))] string? description = null)
    {
        var limit = timeout ?? TimeSpan.FromSeconds(10);
        var interval = TimeSpan.FromMilliseconds(intervalMs);
        for (var waited = TimeSpan.Zero; !await condition(); waited += interval)
        {
            if (waited >= limit) Assert.Fail($"Timed out after {limit.TotalSeconds} s waiting for: {description}");
            await Task.Delay(interval);
        }
    }
}
