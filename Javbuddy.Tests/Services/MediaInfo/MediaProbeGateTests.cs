using Javbuddy.Models;
using Javbuddy.Services.MediaInfo;
using Javbuddy.Services.Metrics;
using Javbuddy.Tests.TestSupport;

namespace Javbuddy.Tests.Services.MediaInfo;

public class MediaProbeGateTests
{
    private static readonly TimeSpan Short = TimeSpan.FromMilliseconds(80);

    private static MediaProbeResult Ok() => new() { Success = true, ContainerFormat = "MPEG-4" };

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        for (var i = 0; i < 1000 && !condition(); i++) await Task.Delay(10);
        Assert.True(condition());
    }

    [Fact]
    public async Task RunAsync_NormalProbe_ReturnsItsResultAndFreesTheSlot()
    {
        var gate = TestServices.MediaProbeGate(2);

        var result = await gate.RunAsync("a.mp4", Ok, TimeSpan.FromSeconds(5), CancellationToken.None);

        Assert.True(result.Success);
        await WaitUntilAsync(() => gate.Outstanding == 0);
    }

    [Fact]
    public async Task RunAsync_TimedOutProbe_KeepsItsSlotUntilTheNativeCallReturns()
    {
        var gate = TestServices.MediaProbeGate(2);
        using var release = new ManualResetEventSlim();

        var result = await gate.RunAsync("hung.mp4", () => { release.Wait(); return Ok(); }, Short, CancellationToken.None);

        Assert.False(result.Success);
        Assert.Contains("timed out", result.ErrorMessage);
        Assert.Equal(1, gate.Outstanding);

        release.Set();
        await WaitUntilAsync(() => gate.Outstanding == 0);
    }

    [Fact]
    public async Task RunAsync_RepeatedRetriesOfAHungFile_JoinTheRunningProbeInsteadOfStartingMore()
    {
        var gate = TestServices.MediaProbeGate(4);
        using var release = new ManualResetEventSlim();
        var starts = 0;
        MediaProbeResult Work()
        {
            Interlocked.Increment(ref starts);
            release.Wait();
            return Ok();
        }

        for (var i = 0; i < 5; i++)
        {
            var result = await gate.RunAsync("hung.mp4", Work, Short, CancellationToken.None);
            Assert.False(result.Success);
        }

        Assert.Equal(1, starts);
        Assert.Equal(1, gate.Outstanding);

        release.Set();
        await WaitUntilAsync(() => gate.Outstanding == 0);
        var after = await gate.RunAsync("hung.mp4", Work, TimeSpan.FromSeconds(5), CancellationToken.None);
        Assert.True(after.Success);
        Assert.Equal(2, starts);
    }

    [Fact]
    public async Task RunAsync_WhenEverySlotIsHeldByHungProbes_FailsFastWithoutStartingMoreNativeWork()
    {
        var gate = TestServices.MediaProbeGate(2);
        using var release = new ManualResetEventSlim();
        var starts = 0;
        MediaProbeResult Work()
        {
            Interlocked.Increment(ref starts);
            release.Wait();
            return Ok();
        }

        try
        {
            await gate.RunAsync("a.mp4", Work, Short, CancellationToken.None);
            await gate.RunAsync("b.mp4", Work, Short, CancellationToken.None);
            await WaitUntilAsync(() => Volatile.Read(ref starts) == 2);
            var third = await gate.RunAsync("c.mp4", Work, Short, CancellationToken.None);

            Assert.False(third.Success);
            Assert.Contains("Too many MediaInfo probes", third.ErrorMessage);
            Assert.Equal(2, Volatile.Read(ref starts));
            Assert.Equal(2, gate.Outstanding);
        }
        finally
        {
            release.Set();
            await WaitUntilAsync(() => gate.Outstanding == 0);
        }

        Assert.True((await gate.RunAsync("c.mp4", Ok, TimeSpan.FromSeconds(5), CancellationToken.None)).Success);
    }

    [Fact]
    public async Task RunAsync_NeverRunsMoreProbesAtOnceThanTheLimit_AndLetsTheRestWait()
    {
        var gate = TestServices.MediaProbeGate(3);
        var running = 0;
        var peak = 0;
        var probed = 0;
        using var limitReached = new ManualResetEventSlim();
        MediaProbeResult Work()
        {
            var now = Interlocked.Increment(ref running);
            InterlockedMax(ref peak, now);
            // Hold every probe until the limit's worth are running at once, so the overlap is certain rather than
            // left to a sleep; a gate that let in a fourth would show as a higher peak.
            if (now >= 3) limitReached.Set();
            Assert.True(limitReached.Wait(TimeSpan.FromSeconds(30)), "the gate never let three probes run together");
            // Absence can only be observed by waiting: give a fourth probe, if the gate wrongly admitted one, a
            // moment to show up. Only the first wave pays for it; the rest of the probes run straight through.
            if (Interlocked.Exchange(ref probed, 1) == 0) SpinWait.SpinUntil(() => Volatile.Read(ref running) > 3, TimeSpan.FromMilliseconds(100));
            Interlocked.Decrement(ref running);
            return Ok();
        }

        var results = await Task.WhenAll(Enumerable.Range(0, 12)
            .Select(i => gate.RunAsync($"f{i}.mp4", Work, TimeSpan.FromSeconds(10), CancellationToken.None)));

        Assert.All(results, r => Assert.True(r.Success));
        Assert.True(peak <= 3, $"peak concurrent probes was {peak}");
    }

    [Fact]
    public async Task RunAsync_CallerCancellation_Throws_AndTheProbeStillReleasesItsSlotWhenItReturns()
    {
        var gate = TestServices.MediaProbeGate(2);
        using var release = new ManualResetEventSlim();
        using var cts = new CancellationTokenSource(Short);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            gate.RunAsync("hung.mp4", () => { release.Wait(); return Ok(); }, TimeSpan.FromSeconds(30), cts.Token));

        Assert.Equal(1, gate.Outstanding);
        release.Set();
        await WaitUntilAsync(() => gate.Outstanding == 0);
    }

    [Fact]
    public async Task Prober_UsesTheGate_ATimedOutNativeProbeIsAFailedResult()
    {
        using var factory = new TestDbContextFactory();
        var gate = TestServices.MediaProbeGate(2);
        using var release = new ManualResetEventSlim();
        var prober = new MediaInfoProber(factory, gate, _ => { release.Wait(); return Ok(); }, Short);

        var result = await prober.ProbeAsync("/media/hung.mp4");

        Assert.False(result.Success);
        Assert.Contains("timed out", result.ErrorMessage);
        Assert.Equal(1, gate.Outstanding);
        release.Set();
        await WaitUntilAsync(() => gate.Outstanding == 0);
    }

    [Fact]
    public async Task Prober_WhenMediaInfoIsDisabled_SkipsWithoutTouchingTheNativeLibrary()
    {
        using var factory = new TestDbContextFactory();
        await using (var db = await factory.CreateDbContextAsync())
        {
            db.MediaInfoSettings.Add(new MediaInfoSettings { Enabled = false });
            await db.SaveChangesAsync();
        }
        var called = false;
        var prober = new MediaInfoProber(factory, TestServices.MediaProbeGate(2), _ => { called = true; return Ok(); });

        var result = await prober.ProbeAsync("/media/a.mp4");

        Assert.True(result.Skipped);
        Assert.False(called);
    }

    private static void InterlockedMax(ref int target, int value)
    {
        int current;
        while (value > (current = Volatile.Read(ref target)))
        {
            if (Interlocked.CompareExchange(ref target, value, current) == current) return;
        }
    }

    [Fact]
    public async Task RunAsync_RecordsOneProbeSpan_WithTheOutcome()
    {
        var gate = TestServices.MediaProbeGate(2);
        using var capture = new TraceCapture(JavbuddyTracing.SourceName);

        await gate.RunAsync("ok.mp4", Ok, TimeSpan.FromSeconds(5), CancellationToken.None);
        await gate.RunAsync("bad.mp4", () => MediaProbeResult.Failed("unreadable"), TimeSpan.FromSeconds(5), CancellationToken.None);

        Assert.Equal(["success", "failure"], capture.Spans.Select(s => (string?)s.GetTagItem("javbuddy.outcome")));
        Assert.All(capture.Spans, s => Assert.Equal("mediainfo probe", s.DisplayName));
        Assert.Equal(System.Diagnostics.ActivityStatusCode.Error, capture.Spans[1].Status);
    }

    [Fact]
    public async Task RunAsync_TimedOutProbe_EndsItsSpanAsATimeout()
    {
        var gate = TestServices.MediaProbeGate(2);
        using var release = new ManualResetEventSlim();
        using var capture = new TraceCapture(JavbuddyTracing.SourceName);

        await gate.RunAsync("hung.mp4", () => { release.Wait(); return Ok(); }, Short, CancellationToken.None);
        release.Set();

        Assert.Equal("timeout", Assert.Single(capture.Spans).GetTagItem("javbuddy.outcome"));
    }
}
