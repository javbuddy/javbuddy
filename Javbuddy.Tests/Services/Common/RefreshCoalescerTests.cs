using Javbuddy.Services.Common;
using Microsoft.Extensions.Time.Testing;

namespace Javbuddy.Tests.Services.Common;

public class RefreshCoalescerTests
{
    [Fact]
    public async Task RequestsDuringARefresh_AreFoldedIntoOneMorePass()
    {
        using var coalescer = new RefreshCoalescer();
        var gate = new TaskCompletionSource();
        var passes = 0;

        async Task Refresh()
        {
            passes++;
            if (passes == 1) await gate.Task;
        }

        var first = coalescer.RunAsync(Refresh);
        await coalescer.RunAsync(Refresh);
        await coalescer.RunAsync(Refresh);
        await coalescer.RunAsync(Refresh);
        Assert.Equal(1, passes);

        gate.SetResult();
        await first;
        Assert.Equal(2, passes);
    }

    [Fact]
    public async Task ARequestAfterTheRefreshFinished_StartsANewOne()
    {
        using var coalescer = new RefreshCoalescer();
        var passes = 0;

        await coalescer.RunAsync(() => { passes++; return Task.CompletedTask; });
        await coalescer.RunAsync(() => { passes++; return Task.CompletedTask; });

        Assert.Equal(2, passes);
    }

    [Fact]
    public async Task WithAMinimumInterval_TheFirstRunsAtOnce_AndLaterOnesWaitOutTheRestOfIt()
    {
        var time = new FakeTimeProvider();
        using var coalescer = new RefreshCoalescer(TimeSpan.FromSeconds(1), time);
        var passes = 0;
        Task Refresh() { passes++; return Task.CompletedTask; }

        await coalescer.RunAsync(Refresh);
        Assert.Equal(1, passes);

        time.Advance(TimeSpan.FromMilliseconds(400));
        var second = coalescer.RunAsync(Refresh);
        await coalescer.RunAsync(Refresh);
        await coalescer.RunAsync(Refresh);
        time.Advance(TimeSpan.FromMilliseconds(599));
        Assert.Equal(1, passes);

        time.Advance(TimeSpan.FromMilliseconds(1));
        await second;
        // The requests made while it waited are covered by that one pass.
        Assert.Equal(2, passes);
    }

    [Fact]
    public async Task Dispose_DropsARefreshStillWaitingOutTheInterval()
    {
        var time = new FakeTimeProvider();
        var coalescer = new RefreshCoalescer(TimeSpan.FromSeconds(1), time);
        var passes = 0;
        Task Refresh() { passes++; return Task.CompletedTask; }

        await coalescer.RunAsync(Refresh);
        var waiting = coalescer.RunAsync(Refresh);
        coalescer.Dispose();
        await waiting;
        time.Advance(TimeSpan.FromSeconds(5));
        await coalescer.RunAsync(Refresh);

        Assert.Equal(1, passes);
    }

    [Fact]
    public async Task AFailedRefresh_IsTriedAgainAfterTheRetryDelay()
    {
        var time = new FakeTimeProvider();
        using var coalescer = new RefreshCoalescer(time);
        var attempts = 0;

        var run = coalescer.RunAsync(() => ++attempts == 1 ? throw new InvalidOperationException("database is locked") : Task.CompletedTask);
        Assert.Equal(1, attempts);
        time.Advance(RefreshCoalescer.RetryDelay - TimeSpan.FromMilliseconds(1));
        Assert.Equal(1, attempts);

        time.Advance(TimeSpan.FromMilliseconds(1));
        await run;
        Assert.Equal(2, attempts);
    }

    [Fact]
    public async Task AFailureThatOutlastsTheRetries_PropagatesToItsCaller_AndTheNextRequestStartsAfresh()
    {
        var time = new FakeTimeProvider();
        using var coalescer = new RefreshCoalescer(time);
        var attempts = 0;

        var run = coalescer.RunAsync(() => { attempts++; throw new InvalidOperationException(); });
        for (var i = 0; i < RefreshCoalescer.MaxRetries; i++) time.Advance(RefreshCoalescer.RetryDelay);

        await Assert.ThrowsAsync<InvalidOperationException>(() => run);
        Assert.Equal(1 + RefreshCoalescer.MaxRetries, attempts);
        var ran = false;
        await coalescer.RunAsync(() => { ran = true; return Task.CompletedTask; });
        Assert.True(ran);
    }
}
