using Javbuddy.Models;
using Javbuddy.Services.Infrastructure;
using Javbuddy.Services.MovieDiscovery;
using Javbuddy.Services.Movies;
using Microsoft.Extensions.DependencyInjection;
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
}
