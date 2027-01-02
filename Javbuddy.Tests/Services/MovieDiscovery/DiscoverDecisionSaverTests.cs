using Javbuddy.Models;
using Javbuddy.Services.Infrastructure;
using Javbuddy.Services.MovieDiscovery;
using Javbuddy.Services.Movies;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using NSubstitute;

namespace Javbuddy.Tests.Services.MovieDiscovery;

public sealed class DiscoverDecisionSaverTests : IAsyncDisposable
{
    private readonly IMovieDiscoveryService discovery = Substitute.For<IMovieDiscoveryService>();
    private readonly ServiceProvider services;
    private readonly DiscoverDecisionSaver saver;

    public DiscoverDecisionSaverTests()
    {
        discovery.IsUndecidedAsync(Arg.Any<int>(), Arg.Any<CancellationToken>()).Returns(true);
        services = new ServiceCollection()
            .AddLogging()
            .AddSingleton(TimeProvider.System)
            .AddSingleton<DatabaseMaintenanceGate>()
            .AddSingleton<BackgroundJobRunner>()
            .AddSingleton<DiscoverDecisionSaver>()
            .AddScoped(_ => discovery)
            .BuildServiceProvider();
        saver = services.GetRequiredService<DiscoverDecisionSaver>();
    }

    public ValueTask DisposeAsync() => services.DisposeAsync();

    [Fact]
    public async Task Decisions_AreSavedOneAfterTheOther_InOrder()
    {
        var first = new TaskCompletionSource<MovieAddOutcome>();
        discovery.AddCandidateAsync(1, Arg.Any<CancellationToken>()).Returns(first.Task);

        var add = saver.AddAsync(1);
        var dismiss = saver.DismissAsync(2);
        Assert.Equal([1, 2], saver.Saving.Order());
        await Task.Delay(50);
        await discovery.DidNotReceive().DismissCandidateAsync(Arg.Any<int>(), Arg.Any<CancellationToken>());

        var outcome = new MovieAddOutcome(null, new Movie { Code = "SIVR-501" });
        first.SetResult(outcome);
        Assert.Same(outcome, await add.WaitAsync(TimeSpan.FromSeconds(10)));
        await dismiss.WaitAsync(TimeSpan.FromSeconds(10));

        await discovery.Received(1).DismissCandidateAsync(2, Arg.Any<CancellationToken>());
        Assert.Empty(saver.Saving);
    }

    [Fact]
    public async Task ADecisionMadeElsewhereMeanwhile_Stays()
    {
        discovery.IsUndecidedAsync(Arg.Any<int>(), Arg.Any<CancellationToken>()).Returns(false);

        Assert.Null(await saver.AddAsync(1).WaitAsync(TimeSpan.FromSeconds(10)));
        await saver.DismissAsync(2).WaitAsync(TimeSpan.FromSeconds(10));

        await discovery.DidNotReceive().AddCandidateAsync(Arg.Any<int>(), Arg.Any<CancellationToken>());
        await discovery.DidNotReceive().DismissCandidateAsync(Arg.Any<int>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task AFailure_IsTheCallers_AndTheNextOneIsStillSaved()
    {
        discovery.AddCandidateAsync(1, Arg.Any<CancellationToken>())
            .Returns<MovieAddOutcome>(_ => throw new InvalidOperationException("no metadata today"));

        var add = saver.AddAsync(1);
        var dismiss = saver.DismissAsync(2);

        Assert.Equal("no metadata today", (await Assert.ThrowsAsync<InvalidOperationException>(() => add)).Message);
        await dismiss.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Empty(saver.Saving);
    }

    [Fact]
    public async Task AShutdown_SavesTheHeldDismissal_ButNotOneTakenBackOrSaved()
    {
        saver.HoldDismissal(1);
        saver.HoldDismissal(2);
        saver.ForgetHeldDismissal(2);
        await saver.DismissAsync(3).WaitAsync(TimeSpan.FromSeconds(10));
        discovery.ClearReceivedCalls();

        await saver.StopAsync(CancellationToken.None);

        await discovery.Received(1).DismissCandidateAsync(1, Arg.Any<CancellationToken>());
        await discovery.DidNotReceive().DismissCandidateAsync(Arg.Is<int>(id => id != 1), Arg.Any<CancellationToken>());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AShutdown_SavesADismissalThatWaitsForASlowAdd(bool saverFirst)
    {
        discovery.AddCandidateAsync(1, Arg.Any<CancellationToken>()).Returns(async call =>
        {
            await Task.Delay(Timeout.Infinite, call.Arg<CancellationToken>());
            return new MovieAddOutcome(null, null);
        });
        var add = saver.AddAsync(1);
        var dismiss = saver.DismissAsync(2);

        // The host stops both at once.
        IHostedService runner = services.GetRequiredService<BackgroundJobRunner>();
        foreach (var service in saverFirst ? [saver, runner] : new[] { runner, saver })
        {
            await service.StopAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(10));
        }
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => add);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => dismiss);

        await discovery.Received(1).DismissCandidateAsync(2, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task AShutdown_LeavesADecisionMadeElsewhere_AndOneFailureDoesntKeepTheOthersFromBeingSaved()
    {
        discovery.IsUndecidedAsync(1, Arg.Any<CancellationToken>()).Returns(false);
        discovery.DismissCandidateAsync(2, Arg.Any<CancellationToken>()).Returns(Task.FromException(new InvalidOperationException("the database is busy")));
        saver.HoldDismissal(1);
        saver.HoldDismissal(2);
        saver.HoldDismissal(3);

        await saver.StopAsync(CancellationToken.None);

        await discovery.DidNotReceive().DismissCandidateAsync(1, Arg.Any<CancellationToken>());
        await discovery.Received(1).DismissCandidateAsync(3, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task AShutdown_DoesntHoldTheOtherServicesUp_WhileTheDatabaseIsLocked()
    {
        using var unlocked = new ManualResetEventSlim();
        discovery.DismissCandidateAsync(1, Arg.Any<CancellationToken>()).Returns(_ =>
        {
            unlocked.Wait(TimeSpan.FromSeconds(10));
            return Task.CompletedTask;
        });
        saver.HoldDismissal(1);

        var stop = saver.StopAsync(CancellationToken.None);

        Assert.False(stop.IsCompleted);
        unlocked.Set();
        await stop.WaitAsync(TimeSpan.FromSeconds(10));
        await discovery.Received(1).DismissCandidateAsync(1, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task AShutdownDuringAVacuum_SavesOnceTheVacuumIsOver()
    {
        var vacuum = await services.GetRequiredService<DatabaseMaintenanceGate>().EnterExclusiveAsync();
        saver.HoldDismissal(1);

        var stop = saver.StopAsync(CancellationToken.None);
        await Task.Delay(50);
        await discovery.DidNotReceive().DismissCandidateAsync(Arg.Any<int>(), Arg.Any<CancellationToken>());
        vacuum.Dispose();
        await stop.WaitAsync(TimeSpan.FromSeconds(10));

        await discovery.Received(1).DismissCandidateAsync(1, Arg.Any<CancellationToken>());
    }
}
