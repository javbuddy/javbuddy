using System.Net;
using Javbuddy.Services.Infrastructure;
using Javbuddy.Services.MinnanoAv;
using Javbuddy.Tests.TestSupport;

namespace Javbuddy.Tests.Services.Infrastructure;

public class ScrapeThrottleTests
{
    private static readonly TimeSpan Delay = TimeSpan.FromMilliseconds(750);
    private readonly SignalingFakeTimeProvider time = new();

    [Fact]
    public async Task RequestsToOneSource_AreSpacedOut_WhoeverMakesThem()
    {
        var throttle = new ScrapeThrottle(time);
        await throttle.WaitAsync("site", Delay, default);

        var second = throttle.WaitAsync("site", Delay, default);
        var third = throttle.WaitAsync("site", Delay, default);
        time.Advance(Delay - TimeSpan.FromMilliseconds(1));
        Assert.False(second.IsCompleted);

        time.Advance(TimeSpan.FromMilliseconds(1));
        await second.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.False(third.IsCompleted);
    }

    [Fact]
    public async Task AnotherSource_AnElapsedDelay_AndNoDelay_DontWait()
    {
        var throttle = new ScrapeThrottle(time);
        await throttle.WaitAsync("site", Delay, default);

        Assert.True(throttle.WaitAsync("other", Delay, default).IsCompletedSuccessfully);
        Assert.True(throttle.WaitAsync("site", TimeSpan.Zero, default).IsCompletedSuccessfully);
        time.Advance(Delay);
        Assert.True(throttle.WaitAsync("site", Delay, default).IsCompletedSuccessfully);
    }

    [Fact]
    public async Task ACancelledWait_FreesItsTurn()
    {
        var throttle = new ScrapeThrottle(time);
        await throttle.WaitAsync("site", Delay, default);
        using var cancelled = new CancellationTokenSource();
        var waiting = throttle.WaitAsync("site", Delay, cancelled.Token);

        await cancelled.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => waiting);

        time.Advance(Delay);
        await throttle.WaitAsync("site", Delay, default).WaitAsync(TimeSpan.FromSeconds(10));
    }

    [Fact]
    public async Task TwoClients_AsTwoCircuitsHave_ShareTheDelay()
    {
        var requests = 0;
        var handler = new FakeHttpMessageHandler((_, _) =>
        {
            Interlocked.Increment(ref requests);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("<title>AV女優の検索結果</title><h1>AV女優の検索結果 <span>0 件</span></h1>") });
        });
        using var dbFactory = new TestDbContextFactory();
        var throttle = new ScrapeThrottle(time);
        MinnanoAvClient Client() => TestServices.MinnanoAvClient(new FakeHttpClientFactory(handler), dbFactory, throttle: throttle);

        await Client().SearchPerformersAsync("first");
        var second = Client().SearchPerformersAsync("second");
        Assert.Equal(1, Volatile.Read(ref requests));
        Assert.False(second.IsCompleted);

        // Only once the second client waits is there a timer for the clock to run out.
        while (!second.IsCompleted)
        {
            time.Advance(Delay);
            await Task.Delay(10);
        }
        await second;
        Assert.Equal(2, requests);
    }
}
