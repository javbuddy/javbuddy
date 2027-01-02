using Javbuddy.Models;
using Javbuddy.Services.Common;
using Javbuddy.Services.Infrastructure;
using Javbuddy.Services.Torrents.SortQueue;
using Javbuddy.Tests.TestSupport;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;

namespace Javbuddy.Tests.Services.Torrents.SortQueue;

/// <summary>What Javbuddy does with finished downloads by itself, and the settings for it.</summary>
public sealed class AutomaticSortTests : IDisposable
{
    private static readonly Dictionary<string, string?> Aliases = new()
    {
        ["Javinizer:DestinationAliases:0:Name"] = "jav",
        ["Javinizer:DestinationAliases:0:Path"] = "/media/jav",
        ["Javinizer:DestinationAliases:1:Name"] = "vr",
        ["Javinizer:DestinationAliases:1:Path"] = "/media/vr",
    };

    // The worker reads the settings while they are being saved.
    private readonly TestDbContextFactory factory = TestDbContextFactory.WithConnectionPerContext();
    private readonly SortReadinessTracker tracker = TestServices.SortReadinessTracker();
    private readonly ISortReadinessService readiness = Substitute.For<ISortReadinessService>();
    private readonly AutomaticSortSettingsService settings;
    private readonly AutomaticSortService service;

    public AutomaticSortTests()
    {
        settings = new AutomaticSortSettingsService(factory, TestConfig.Of(Aliases), TestServices.TorrentChangeNotifier());
        service = new AutomaticSortService(factory, settings, readiness, tracker, new AutomaticSortMemory(), NullLogger<AutomaticSortService>.Instance);
        readiness.PrepareAsync(default, default).ReturnsForAnyArgs(call => Tracked(call.Arg<int>(), new SortReadiness("job", SortReadinessState.LookingUp, [])));
        readiness.SortAsync(default, default).ReturnsForAnyArgs(OperationResult.Ok());
    }

    public void Dispose() => factory.Dispose();

    private SortReadiness Tracked(int id, SortReadiness result)
    {
        tracker.Set(id, result);
        return result;
    }

    private async Task<int> DownloadAsync(string code, string? jobId = null, Action<TorrentDownload>? configure = null)
    {
        var download = new TorrentDownload
        {
            Movie = new Movie { Code = code, Status = MovieStatus.Missing },
            MovieCode = code,
            Indexer = "Indexer A",
            Status = TorrentDownloadStatus.Completed,
            JavinizerBatchJobId = jobId,
        };
        configure?.Invoke(download);
        await using var db = factory.CreateDbContext();
        db.TorrentDownloads.Add(download);
        await db.SaveChangesAsync();
        return download.Id;
    }

    private async Task<int> ReadyAsync(string code, Action<TorrentDownload>? configure = null)
    {
        var id = await DownloadAsync(code, "job", configure);
        tracker.Set(id, new SortReadiness("job", SortReadinessState.Ready, []));
        return id;
    }

    private Task SortedAsync(int id, int times = 1) => readiness.Received(times).SortAsync(id, Arg.Any<CancellationToken>());

    [Fact]
    public async Task ByDefault_FinishedDownloadsAreLookedUp_OneAtATime_AndNothingIsSorted()
    {
        await DownloadAsync("ABCD-001", configure: d => d.Status = TorrentDownloadStatus.Downloading);
        await DownloadAsync("ABCD-002", configure: d => d.AddedOutsideJavbuddy = true);
        await ReadyAsync("ABCD-003");
        var first = await DownloadAsync("ABCD-004", configure: d => d.CompletedAt = DateTime.UtcNow.AddHours(-2));
        var second = await DownloadAsync("ABCD-005", configure: d => d.CompletedAt = DateTime.UtcNow.AddHours(-1));

        await service.RunAsync(retry: false);
        await readiness.Received(1).PrepareAsync(first, Arg.Any<CancellationToken>());
        await readiness.DidNotReceive().PrepareAsync(second, Arg.Any<CancellationToken>());

        await using (var db = factory.CreateDbContext())
        {
            await db.TorrentDownloads.Where(d => d.Id == first).ExecuteUpdateAsync(s => s.SetProperty(d => d.JavinizerBatchJobId, "job"));
        }

        tracker.Set(first, SortReadiness.NeedsYou("job", "No actresses."));
        await service.RunAsync(retry: false);
        await service.RunAsync(retry: false);

        await readiness.Received(1).PrepareAsync(second, Arg.Any<CancellationToken>());
        Assert.Equal(2, readiness.ReceivedCalls().Count());
    }

    [Fact]
    public async Task ADownloadWhoseSortPageIsOpen_IsLeftAlone()
    {
        await settings.SaveAsync(new AutomaticSortSettings { SortWhenReady = true });
        var open = await ReadyAsync("ABCD-001");
        tracker.Open(open);
        await service.RunAsync(retry: false);
        await SortedAsync(open, 0);

        tracker.Close(open);
        await service.RunAsync(retry: false);
        await SortedAsync(open);
    }

    [Fact]
    public async Task WhileJavinizerIsDown_NothingIsTriedUntilTheNextRetry()
    {
        var id = await DownloadAsync("ABCD-001");
        await DownloadAsync("ABCD-002");
        readiness.PrepareAsync(default, default).ReturnsForAnyArgs(call => Tracked(call.Arg<int>(), new SortReadiness(null, SortReadinessState.Unavailable, ["refused"])));

        await service.RunAsync(retry: false);
        await service.RunAsync(retry: false);
        await readiness.ReceivedWithAnyArgs(1).PrepareAsync(default, default);

        await service.RunAsync(retry: true);
        await readiness.Received(2).PrepareAsync(id, Arg.Any<CancellationToken>());
        await readiness.ReceivedWithAnyArgs(2).PrepareAsync(default, default);
    }

    [Fact]
    public async Task SortWhenReady_SortsOnlyWhatIsLeftToJavbuddy()
    {
        await settings.SaveAsync(new AutomaticSortSettings { SortWhenReady = true, ExcludedIndexers = ["indexer b"] });
        var ready = await ReadyAsync("ABCD-001");
        var secondCopy = await ReadyAsync("ABCD-002", d => d.Movie!.Status = MovieStatus.Got);
        List<int> kept =
        [
            await ReadyAsync("ABCD-003", d => d.Indexer = "Indexer B"),
            await ReadyAsync("ABCD-004", d => d.AddedOutsideJavbuddy = true),
            await ReadyAsync("ABCD-005", d => d.SortByHand = true),
            await DownloadAsync("ABCD-006", "job"),
        ];
        tracker.Set(kept[^1], SortReadiness.NeedsYou("job", "No actresses."));

        await service.RunAsync(retry: false);

        await SortedAsync(ready);
        await SortedAsync(secondCopy, 0);
        foreach (var id in kept) await SortedAsync(id, 0);

        await settings.SaveAsync(new AutomaticSortSettings { SortWhenReady = true, OnlyMissingMovies = false, ExcludedIndexers = ["indexer b"] });
        await service.RunAsync(retry: false);
        await SortedAsync(secondCopy);
        foreach (var id in kept) await SortedAsync(id, 0);
    }

    /// <summary>The one place for the rules: the automatic sorting, the deletion and the warning over MCP all go by it.</summary>
    [Fact]
    public void FindReservations_NamesEverythingThatSpeaksAgainstSortingUnattended()
    {
        var excluding = new AutomaticSortSettings { ExcludedIndexers = ["indexer b"] };

        Assert.Empty(AutomaticSortSettingsService.FindReservations(new TorrentDownload { Indexer = "Indexer A" }, hasMovie: false, excluding));
        Assert.Equal(
            [SortReservation.Owned, SortReservation.ExcludedIndexer, SortReservation.AddedByHand, SortReservation.TakenOut],
            AutomaticSortSettingsService.FindReservations(new TorrentDownload { Indexer = "Indexer B", AddedOutsideJavbuddy = true, SortByHand = true }, hasMovie: true, excluding));
    }

    [Fact]
    public async Task ASortTheQueueRefuses_IsNotTriedAgain()
    {
        await settings.SaveAsync(new AutomaticSortSettings { SortWhenReady = true });
        var id = await ReadyAsync("ABCD-001");
        readiness.SortAsync(default, default).ReturnsForAnyArgs(OperationResult.Fail("already in the queue"));

        await service.RunAsync(retry: false);
        await service.RunAsync(retry: false);

        await SortedAsync(id);
    }

    [Fact]
    public async Task ALookedUpDownload_IsCheckedAfterARestart()
    {
        var id = await DownloadAsync("ABCD-001", "job");

        await service.RunAsync(retry: false);

        Assert.Equal(id, (await tracker.NextAsync(new CancellationTokenSource(TimeSpan.FromSeconds(5)).Token)).Id);
        await readiness.DidNotReceiveWithAnyArgs().PrepareAsync(default, default);
    }

    [Fact]
    public async Task TheWorker_AppliesNewSettings_ToDownloadsThatAreAlreadyReady()
    {
        var id = await ReadyAsync("ABCD-001");
        var notifier = TestServices.TorrentChangeNotifier();
        var saving = new AutomaticSortSettingsService(factory, TestConfig.Of(Aliases), notifier);
        var sorted = new TaskCompletionSource();
        readiness.SortAsync(id, Arg.Any<CancellationToken>()).Returns(OperationResult.Ok()).AndDoes(_ => sorted.TrySetResult());
        await using var services = new ServiceCollection().AddSingleton<IAutomaticSortService>(service).BuildServiceProvider();
        using var worker = new AutomaticSortWorker(services.GetRequiredService<IServiceScopeFactory>(), notifier, tracker, new DatabaseMaintenanceGate(), NullLogger<AutomaticSortWorker>.Instance, TimeProvider.System);
        await worker.StartAsync(CancellationToken.None);

        await saving.SaveAsync(new AutomaticSortSettings { SortWhenReady = true });

        await sorted.Task.WaitAsync(TimeSpan.FromSeconds(10));
        await worker.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task Settings_AreSaved_AndAnEnvironmentVariableWinsForItsOwnField()
    {
        Assert.True((await settings.GetEffectiveAsync()).PrepareFinished);
        Assert.Equal("/media/jav", await settings.GetDestinationAsync());

        await settings.SaveAsync(new AutomaticSortSettings { PrepareFinished = false, SortWhenReady = true, Destination = "/media/vr", ExcludedIndexers = ["Indexer B"] });
        await settings.SaveAsync(new AutomaticSortSettings { PrepareFinished = false, SortWhenReady = true, Destination = "/media/vr", ExcludedIndexers = ["Indexer B", "Indexer C"] });

        var locked = new AutomaticSortSettingsService(factory, TestConfig.Of(new Dictionary<string, string?>(Aliases) { ["AutomaticSorting:SortWhenReady"] = "false" }), TestServices.TorrentChangeNotifier());
        var effective = await locked.GetEffectiveAsync();
        Assert.Equal((false, false), (effective.PrepareFinished, effective.SortWhenReady));
        Assert.Equal(["Indexer B", "Indexer C"], effective.ExcludedIndexers);
        Assert.True(locked.IsSetByEnvironment(nameof(AutomaticSortSettings.SortWhenReady)));
        Assert.False(locked.IsSetByEnvironment(nameof(AutomaticSortSettings.PrepareFinished)));
        Assert.Equal("/media/vr", await locked.GetDestinationAsync());

        await DownloadAsync("ABCD-001");
        await DownloadAsync("ABCD-002");
        Assert.Equal(["Indexer A", "Indexer B", "Indexer C"], await locked.GetKnownIndexersAsync());

        // The saved destination was taken out of the configuration.
        var fewer = new AutomaticSortSettingsService(factory, TestConfig.Of(Aliases.Take(2).ToDictionary()), TestServices.TorrentChangeNotifier());
        Assert.Equal("/media/jav", await fewer.GetDestinationAsync());
    }

    [Fact]
    public async Task DeleteAfterSorting_SkipsDownloadsThatMayHaveToKeepSeeding()
    {
        var download = new TorrentDownload { MovieCode = "ABCD-001", Indexer = "Indexer A" };
        Assert.False(await settings.DeletesAfterSortingAsync(download));

        await settings.SaveAsync(new AutomaticSortSettings { DeleteAfterSorting = true, ExcludedIndexers = ["Indexer B"] });
        Assert.True(await settings.DeletesAfterSortingAsync(download));

        download.Indexer = "Indexer B";
        Assert.False(await settings.DeletesAfterSortingAsync(download));
        download.Indexer = null;
        download.AddedOutsideJavbuddy = true;
        Assert.False(await settings.DeletesAfterSortingAsync(download));
    }
}
