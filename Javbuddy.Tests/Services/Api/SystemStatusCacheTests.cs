using Javbuddy.Services.Api;
using Javbuddy.Services.Monitoring;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using NSubstitute;

namespace Javbuddy.Tests.Services.Api;

public class SystemStatusCacheTests
{
    private readonly ISystemStatusService systemStatus = Substitute.For<ISystemStatusService>();
    private readonly FakeTimeProvider time = new();
    private readonly SystemStatusCache cache;

    public SystemStatusCacheTests()
    {
        systemStatus.GetHealthReportAsync(Arg.Any<CancellationToken>()).Returns(new SystemHealthReport("1", [], ConfiguredIntegrations.None));
        systemStatus.GetSubServiceHealthAsync(Arg.Any<ConfiguredIntegrations>(), Arg.Any<CancellationToken>()).Returns([]);
        var services = new ServiceCollection().AddScoped(_ => systemStatus).BuildServiceProvider();
        cache = new SystemStatusCache(services.GetRequiredService<IServiceScopeFactory>(), time);
    }

    [Fact]
    public async Task CallsWithinTheLifetime_ShareOneLiveTest_ALaterOneTestsAgain()
    {
        var first = await cache.GetAsync(CancellationToken.None);
        time.Advance(SystemStatusCache.Lifetime - TimeSpan.FromSeconds(1));
        var second = await cache.GetAsync(CancellationToken.None);

        Assert.Same(first, second);
        await systemStatus.Received(1).GetSubServiceHealthAsync(Arg.Any<ConfiguredIntegrations>(), Arg.Any<CancellationToken>());
        await systemStatus.Received(1).GetHealthReportAsync(Arg.Any<CancellationToken>());

        time.Advance(TimeSpan.FromSeconds(1));
        await cache.GetAsync(CancellationToken.None);
        await systemStatus.Received(2).GetSubServiceHealthAsync(Arg.Any<ConfiguredIntegrations>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task CallersArrivingWhileItIsWorkedOut_WaitForTheSameTest()
    {
        var pending = new TaskCompletionSource<List<SubServiceHealth>>();
        systemStatus.GetSubServiceHealthAsync(Arg.Any<ConfiguredIntegrations>(), Arg.Any<CancellationToken>()).Returns(pending.Task);

        var first = cache.GetAsync(CancellationToken.None);
        var second = cache.GetAsync(CancellationToken.None);
        pending.SetResult([]);

        Assert.Same(await first, await second);
        await systemStatus.Received(1).GetSubServiceHealthAsync(Arg.Any<ConfiguredIntegrations>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task AFailedTest_IsNotKept()
    {
        systemStatus.GetHealthReportAsync(Arg.Any<CancellationToken>()).Returns(
            _ => throw new InvalidOperationException("database gone"),
            _ => new SystemHealthReport("1", [], ConfiguredIntegrations.None));

        await Assert.ThrowsAsync<InvalidOperationException>(() => cache.GetAsync(CancellationToken.None));
        Assert.NotNull(await cache.GetAsync(CancellationToken.None));
    }

    [Fact]
    public async Task ACallerGivingUp_DoesNotCancelTheTestTheOthersWaitFor()
    {
        var pending = new TaskCompletionSource<List<SubServiceHealth>>();
        systemStatus.GetSubServiceHealthAsync(Arg.Any<ConfiguredIntegrations>(), Arg.Any<CancellationToken>()).Returns(pending.Task);
        using var cts = new CancellationTokenSource();

        var leaving = cache.GetAsync(cts.Token);
        var staying = cache.GetAsync(CancellationToken.None);
        await cts.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => leaving);
        pending.SetResult([]);

        Assert.NotNull(await staying);
        await systemStatus.Received(1).GetSubServiceHealthAsync(Arg.Any<ConfiguredIntegrations>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task TheLifetimeCounts_FromWhenTheTestFinished_NotWhenItStarted()
    {
        var pending = new TaskCompletionSource<List<SubServiceHealth>>();
        systemStatus.GetSubServiceHealthAsync(Arg.Any<ConfiguredIntegrations>(), Arg.Any<CancellationToken>()).Returns(pending.Task, Task.FromResult(new List<SubServiceHealth>()));

        // An integration that takes longer than the whole lifetime to time out.
        var slow = cache.GetAsync(CancellationToken.None);
        time.Advance(SystemStatusCache.Lifetime + TimeSpan.FromSeconds(10));
        pending.SetResult([]);
        await slow;

        time.Advance(SystemStatusCache.Lifetime - TimeSpan.FromSeconds(1));
        Assert.Same(await slow, await cache.GetAsync(CancellationToken.None));
        await systemStatus.Received(1).GetSubServiceHealthAsync(Arg.Any<ConfiguredIntegrations>(), Arg.Any<CancellationToken>());
    }
}
