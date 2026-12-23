using Javbuddy.Services.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace Javbuddy.Tests.Services.Infrastructure;

public class DatabaseMaintenanceGateTests
{
    private static readonly TimeSpan Failsafe = TimeSpan.FromSeconds(30);
    private readonly DatabaseMaintenanceGate gate = new();

    [Fact]
    public async Task Exclusive_WaitsForEverySharedHolder_WithoutHoldingNewOnesBack()
    {
        var first = await gate.EnterSharedAsync();
        var exclusive = gate.EnterExclusiveAsync();

        // A waiting vacuum must not block new (or nested) work, or a long rescan would stall everything behind it.
        var second = gate.EnterSharedAsync();
        Assert.True(second.IsCompletedSuccessfully);

        first.Dispose();
        first.Dispose(); // releases only once
        Assert.False(exclusive.IsCompleted);

        (await second).Dispose();
        (await exclusive.WaitAsync(Failsafe)).Dispose();
    }

    [Fact]
    public async Task Exclusive_GetsItsTurnAsSoonAsTheLastHolderLeaves_BeforeALaterRequest()
    {
        var shared = await gate.EnterSharedAsync();
        var exclusive = gate.EnterExclusiveAsync();

        // A queue worker releases and re-enters back to back; the vacuum has to get in between.
        shared.Dispose();
        var next = gate.EnterSharedAsync();

        Assert.False(next.IsCompleted);
        (await exclusive.WaitAsync(Failsafe)).Dispose();
        (await next.WaitAsync(Failsafe)).Dispose();
    }

    [Fact]
    public async Task ACancelledExclusiveWait_LeavesTheGateOpen()
    {
        var shared = await gate.EnterSharedAsync();
        using var cts = new CancellationTokenSource();
        var exclusive = gate.EnterExclusiveAsync(cts.Token);

        await cts.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => exclusive.WaitAsync(Failsafe));
        shared.Dispose();

        Assert.True(gate.EnterSharedAsync().IsCompletedSuccessfully);
    }

    [Fact]
    public async Task ASharedWait_CanBeCancelled()
    {
        using var exclusive = await gate.EnterExclusiveAsync();
        using var cts = new CancellationTokenSource();
        var shared = gate.EnterSharedAsync(cts.Token);

        await cts.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => shared.WaitAsync(Failsafe));
    }

    [Fact]
    public async Task BackgroundJobs_WaitForExclusiveAccess_AndHoldSharedAccessWhileRunning()
    {
        using var provider = new ServiceCollection().BuildServiceProvider();
        var runner = new BackgroundJobRunner(provider.GetRequiredService<IServiceScopeFactory>(), NullLogger<BackgroundJobRunner>.Instance, gate);
        var vacuum = await gate.EnterExclusiveAsync();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var finish = new TaskCompletionSource();

        var job = runner.Enqueue("writer", (_, _) => { started.SetResult(); return finish.Task; });
        await Assert.ThrowsAsync<TimeoutException>(() => started.Task.WaitAsync(TimeSpan.FromMilliseconds(100)));

        vacuum.Dispose();
        await started.Task.WaitAsync(Failsafe);
        var nextVacuum = gate.EnterExclusiveAsync();
        Assert.False(nextVacuum.IsCompleted);

        finish.SetResult();
        await job.WaitAsync(Failsafe);
        (await nextVacuum.WaitAsync(Failsafe)).Dispose();
    }

    [Fact]
    public async Task AJobWaitingForExclusiveAccess_IsDroppedAtShutdown()
    {
        using var provider = new ServiceCollection().BuildServiceProvider();
        var runner = new BackgroundJobRunner(provider.GetRequiredService<IServiceScopeFactory>(), NullLogger<BackgroundJobRunner>.Instance, gate);
        using var vacuum = await gate.EnterExclusiveAsync();
        var ran = false;
        var job = runner.Enqueue("writer", (_, _) => { ran = true; return Task.CompletedTask; });

        await runner.StopAsync(CancellationToken.None).WaitAsync(Failsafe);

        Assert.True(job.IsCompleted);
        Assert.False(ran);
    }

    [Fact]
    public async Task EnterSharedOrThrow_IsRefusedDuringAVacuum_AndOtherwiseHoldsOneBack()
    {
        using (await gate.EnterExclusiveAsync())
        {
            Assert.Throws<DatabaseMaintenanceException>(() => gate.EnterSharedOrThrow());
        }

        var shared = gate.EnterSharedOrThrow();
        var exclusive = gate.EnterExclusiveAsync();
        Assert.False(exclusive.IsCompleted);
        shared.Dispose();
        (await exclusive.WaitAsync(Failsafe)).Dispose();
    }

    [Fact]
    public async Task WasExclusiveWithin_CoversNowAndTheGivenPeriodOnly()
    {
        Assert.False(gate.WasExclusiveWithin(TimeSpan.FromHours(1)));
        using (await gate.EnterExclusiveAsync())
        {
            Assert.True(gate.WasExclusiveWithin(TimeSpan.Zero));
        }
        await Task.Delay(50);

        Assert.True(gate.WasExclusiveWithin(TimeSpan.FromHours(1)));
        Assert.False(gate.WasExclusiveWithin(TimeSpan.FromMilliseconds(10)));
    }

    [Fact]
    public async Task ExclusiveChanged_ReportsTheVacuumItself_NotTheWaitForItsTurn()
    {
        var states = new List<bool>();
        gate.ExclusiveChanged += () => states.Add(gate.IsExclusive);

        var shared = await gate.EnterSharedAsync();
        var exclusive = gate.EnterExclusiveAsync();
        Assert.False(gate.IsExclusive);
        Assert.Empty(states);

        shared.Dispose();
        Assert.Equal([true], states);

        (await exclusive.WaitAsync(Failsafe)).Dispose();
        Assert.Equal([true, false], states);

        (await gate.EnterSharedAsync()).Dispose();
        Assert.Equal([true, false], states);
    }

    [Fact]
    public async Task ExclusiveChanged_StaysQuiet_WhenOneVacuumFollowsAnother_OrAWaitIsCancelled()
    {
        var first = await gate.EnterExclusiveAsync();
        var second = gate.EnterExclusiveAsync();
        using var cts = new CancellationTokenSource();
        var cancelled = gate.EnterExclusiveAsync(cts.Token);
        await cts.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => cancelled.WaitAsync(Failsafe));
        var states = new List<bool>();
        gate.ExclusiveChanged += () => states.Add(gate.IsExclusive);

        first.Dispose();
        Assert.True(gate.IsExclusive);
        Assert.Empty(states);

        (await second.WaitAsync(Failsafe)).Dispose();
        Assert.Equal([false], states);
    }

    [Fact]
    public async Task ExclusiveChanged_AHandlerThatThrows_DoesNotFailTheVacuum()
    {
        var reached = 0;
        gate.ExclusiveChanged += () => throw new InvalidOperationException("broken tab");
        gate.ExclusiveChanged += () => reached++;

        (await gate.EnterExclusiveAsync().WaitAsync(Failsafe)).Dispose();

        Assert.Equal(2, reached);
        Assert.False(gate.IsExclusive);
    }
}
