using Javbuddy.Components.Shared;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;

namespace Javbuddy.Tests.Components.Shared;

public class UiGuardTests
{
    private static Task RunInline(Func<Task> work) => work();

    [Fact]
    public async Task RunAsync_Failure_IsReportedNotThrown()
    {
        string? error = "stale";

        var completed = await UiGuard.RunAsync(() => throw new InvalidOperationException("database is locked"),
            NullLogger.Instance, e => error = e, "Could not snooze the movie");

        Assert.False(completed);
        Assert.Equal("Could not snooze the movie: database is locked", error);
    }

    [Fact]
    public async Task RunAsync_Success_ClearsThePreviousError()
    {
        string? error = "stale";

        var completed = await UiGuard.RunAsync(() => Task.CompletedTask, NullLogger.Instance, e => error = e, "Could not save");

        Assert.True(completed);
        Assert.Null(error);
    }

    [Fact]
    public async Task RunAsync_Cancellation_IsNotAnError_ButAnHttpTimeoutIs()
    {
        string? error = null;

        await UiGuard.RunAsync(() => throw new OperationCanceledException(), NullLogger.Instance, e => error = e, "Could not save");
        Assert.Null(error);

        await UiGuard.RunAsync(() => throw new TaskCanceledException("timed out", new TimeoutException()), NullLogger.Instance, e => error = e, "Could not test the connection");
        Assert.Equal("Could not test the connection: timed out", error);
    }

    [Fact]
    public async Task RunAsync_NavigationException_IsRethrownForTheFrameworkToRedirect()
    {
        string? error = null;

        await Assert.ThrowsAsync<NavigationException>(() => UiGuard.RunAsync(() => throw new NavigationException("/actors"),
            NullLogger.Instance, e => error = e, "Could not delete the actor"));

        Assert.Null(error);
    }

    [Fact]
    public async Task DispatchAsync_SwallowsAndLogsAFailure()
    {
        var logger = new ListLogger();

        await UiGuard.DispatchAsync(RunInline, () => throw new InvalidOperationException("reload failed"), logger, "Refreshing the queue");

        var entry = Assert.Single(logger.Entries);
        Assert.Equal(LogLevel.Error, entry.Level);
        Assert.IsType<InvalidOperationException>(entry.Exception);
    }

    [Fact]
    public async Task PollAsync_KeepsPollingAfterAFailedTick()
    {
        var clock = new FakeTimeProvider();
        var logger = new ListLogger();
        using var cts = new CancellationTokenSource();
        var ticks = 0;
        var thirdTick = new TaskCompletionSource();

        var loop = UiGuard.PollAsync(TimeSpan.FromSeconds(2), _ =>
        {
            Interlocked.Increment(ref ticks);
            if (ticks == 3) thirdTick.TrySetResult();
            return ticks <= 2 ? throw new InvalidOperationException($"tick {ticks} failed") : Task.FromResult(true);
        }, logger, "Polling", cts.Token, clock);

        // Advance until the third tick ran: the loop registers each wait only once the previous tick is done.
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (!thirdTick.Task.IsCompleted && DateTime.UtcNow < deadline)
        {
            clock.Advance(TimeSpan.FromSeconds(2));
            await Task.Delay(1);
        }

        cts.Cancel();
        await loop.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.True(thirdTick.Task.IsCompleted);
        // The first failure of a run is a warning, a repeat only Debug.
        Assert.Equal([LogLevel.Warning, LogLevel.Debug], logger.Entries.Select(e => e.Level));
    }

    [Fact]
    public async Task PollAsync_StopsWhenTheTickSaysSo()
    {
        var clock = new FakeTimeProvider();
        var ticks = 0;

        var loop = UiGuard.PollAsync(TimeSpan.FromSeconds(2), _ => Task.FromResult(++ticks < 2), NullLogger.Instance, "Polling",
            CancellationToken.None, clock);

        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (!loop.IsCompleted && DateTime.UtcNow < deadline)
        {
            clock.Advance(TimeSpan.FromSeconds(2));
            await Task.Delay(1);
        }

        await loop.WaitAsync(TimeSpan.FromSeconds(1));
        Assert.Equal(2, ticks);
    }

    [Fact]
    public async Task PollAsync_CancelledWhileWaiting_EndsQuietlyWithoutAnotherTick()
    {
        var clock = new FakeTimeProvider();
        var logger = new ListLogger();
        using var cts = new CancellationTokenSource();
        var ticks = 0;

        var loop = UiGuard.PollAsync(TimeSpan.FromSeconds(2), _ =>
        {
            ticks++;
            return Task.FromResult(true);
        }, logger, "Polling", cts.Token, clock);

        // What a page's Dispose does.
        cts.Cancel();
        await loop.WaitAsync(TimeSpan.FromSeconds(10));
        clock.Advance(TimeSpan.FromSeconds(10));

        Assert.Equal(0, ticks);
        Assert.Empty(logger.Entries);
    }

    private sealed class ListLogger : ILogger
    {
        public List<(LogLevel Level, Exception? Exception)> Entries { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            lock (Entries) Entries.Add((logLevel, exception));
        }
    }
}
