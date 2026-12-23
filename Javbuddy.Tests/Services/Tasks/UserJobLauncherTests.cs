using Javbuddy.Services.Actors;
using Javbuddy.Services.Infrastructure;
using Javbuddy.Services.Monitoring;
using Javbuddy.Services.MovieDiscovery;
using Javbuddy.Services.Tasks;
using Javbuddy.Tests.TestSupport;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;

namespace Javbuddy.Tests.Services.Tasks;

/// <summary><see cref="UserJobLauncher"/> through the two launchers built on it.</summary>
public class UserJobLauncherTests
{
    private readonly IMovieDiscoveryService movies = Substitute.For<IMovieDiscoveryService>();
    private readonly IActorDiscoveryService actors = Substitute.For<IActorDiscoveryService>();
    private readonly BackgroundJobRunner runner;
    private readonly TaskActivityTracker tracker = new(TestServices.ScheduledTaskChangeNotifier(), TimeProvider.System);
    private readonly MovieDiscoveryLauncher discover;
    private readonly ActorDiscoveryLauncher import;

    public UserJobLauncherTests()
    {
        var provider = new ServiceCollection().AddSingleton(movies).AddSingleton(actors).BuildServiceProvider();
        runner = TestServices.BackgroundJobRunner(provider.GetRequiredService<IServiceScopeFactory>(), NullLogger<BackgroundJobRunner>.Instance);
        discover = new MovieDiscoveryLauncher(runner, tracker, TimeProvider.System, NullLogger<MovieDiscoveryLauncher>.Instance);
        import = new ActorDiscoveryLauncher(runner, tracker, TimeProvider.System, NullLogger<ActorDiscoveryLauncher>.Instance);
    }

    // Completes when the launcher's running job has ended and been announced.
    private static Task Ended(UserJobLauncher launcher)
    {
        var ended = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        launcher.Changed += () => { if (!launcher.IsRunning) ended.TrySetResult(); };
        return ended.Task.WaitAsync(TimeSpan.FromSeconds(10));
    }

    [Fact]
    public async Task AJob_ReportsItsProgress_RefusesASecond_AndKeepsItsResult()
    {
        var scan = new TaskCompletionSource<MovieDiscoveryScanResult>();
        var reported = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        movies.RunScanAsync(Arg.Any<IProgress<TaskProgress>>(), Arg.Any<CancellationToken>()).Returns(call =>
        {
            call.Arg<IProgress<TaskProgress>>().Report(new TaskProgress(1, 4, "Scanning S1"));
            reported.SetResult();
            return scan.Task;
        });
        var ended = Ended(discover);

        Assert.True(discover.TryScan());
        Assert.False(discover.TryScan());
        await reported.Task.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Equal("Scanning S1 (1/4)…", discover.ProgressLabel);
        Assert.Equal(25, discover.ProgressPercentage);
        Assert.Equal(new TaskActivity("Discover scan", "Scanning S1 (1/4)…", IsRunning: true), tracker.Current);

        scan.SetResult(new MovieDiscoveryScanResult(5, 1, 4));
        await ended;
        Assert.Equal(1, discover.LastResult!.NewCount);
        Assert.Equal(1, discover.CompletedScans);
        Assert.Equal(new TaskActivity("Discover scan", "Found 1 new release.", IsRunning: false), tracker.Current);
    }

    [Fact]
    public async Task AFailedJob_KeepsItsError_UntilTheNextStarts()
    {
        movies.RunScanAsync(Arg.Any<IProgress<TaskProgress>>(), Arg.Any<CancellationToken>())
            .Returns<MovieDiscoveryScanResult>(_ => throw new InvalidOperationException("boom"));
        var ended = Ended(discover);

        discover.TryScan();
        await ended;

        Assert.Equal("Failed to scan for new releases: boom", discover.ErrorMessage);
        Assert.Equal(0, discover.CompletedScans);
        Assert.True(tracker.Current!.Failed);

        discover.DismissOutcome();
        Assert.Null(discover.ErrorMessage);
        ended = Ended(discover);
        discover.TryScan();
        await ended;
        Assert.NotNull(discover.ErrorMessage);

        movies.RunScanAsync(Arg.Any<IProgress<TaskProgress>>(), Arg.Any<CancellationToken>()).Returns(new TaskCompletionSource<MovieDiscoveryScanResult>().Task);
        Assert.True(discover.TryScan());
        Assert.Null(discover.ErrorMessage);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CancelAndShutdown_BothStopTheJob_AndKeepTheCandidates(bool shutdown)
    {
        actors.ScanAsync(Arg.Any<ActorDiscoverySource>(), Arg.Any<IProgress<TaskProgress>>(), Arg.Any<CancellationToken>())
            .Returns(new ActorScanResult(1, 0, [DiscoveredActorCandidate.FromName("Araki Noa", "SIVR-505")]));
        actors.ImportCandidatesAsync(Arg.Any<IReadOnlyList<DiscoveredActorCandidate>>(), Arg.Any<IProgress<TaskProgress>>(), Arg.Any<CancellationToken>())
            .Returns(async call =>
            {
                await Task.Delay(Timeout.Infinite, call.Arg<CancellationToken>());
                return new ActorImportResult(0, 0, [], []);
            });
        var scanned = Ended(import);
        import.TryScan(ActorDiscoverySource.LocalLibrary);
        await scanned;
        // Only Candidates holds them, so an imported one's thumbnail isn't kept.
        Assert.Equal(1, import.ScanResult!.TotalFound);
        Assert.Empty(import.ScanResult.Candidates);
        var ended = Ended(import);
        Assert.True(import.TryImport(import.Candidates));
        Assert.True(import.IsImporting);

        if (shutdown) await runner.StopAsync(CancellationToken.None);
        else import.Cancel();
        await ended;

        Assert.Equal("Import was cancelled.", tracker.Current!.Message);
        Assert.Null(import.ErrorMessage);
        Assert.Single(import.Candidates);
        Assert.False(tracker.Current!.Failed);

        // Once the application is stopping the runner drops the job, which must not leave the launcher busy.
        if (!shutdown) return;
        var dropped = Ended(import);
        Assert.True(import.TryScan(ActorDiscoverySource.LocalLibrary));
        await dropped;
        Assert.False(import.IsRunning);
    }
}
