using Javbuddy.Models;
using Javbuddy.Services.Infrastructure;
using Javbuddy.Services.Monitoring;
using Javbuddy.Services.Movies;
using Javbuddy.Services.SceneMedia;
using Javbuddy.Services.Tasks;
using Javbuddy.Services.Trickplay;
using Javbuddy.Tests.TestSupport;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using NSubstitute;

namespace Javbuddy.Tests.Services.Tasks;

public class TrickplayBackfillTaskTests : IDisposable
{
    private readonly string root = Directory.CreateTempSubdirectory("javbuddy-trickplay-backfill-test-").FullName;
    private readonly SelectCommandCounter selects = new();
    private readonly TestDbContextFactory dbFactory;
    private readonly TrickplayStore store;
    private readonly TrickplayQueue queue = new(
        new ServiceCollection().BuildServiceProvider().GetRequiredService<IServiceScopeFactory>(),
        new TaskActivityTracker(TestServices.ScheduledTaskChangeNotifier(), TimeProvider.System),
        TimeProvider.System,
        NullLogger<TrickplayQueue>.Instance,
        new DatabaseMaintenanceGate());

    public TrickplayBackfillTaskTests()
    {
        dbFactory = new TestDbContextFactory(selects);
        store = new TrickplayStore(dbFactory, new ObjectStoreProvider(new FileSystemObjectStore(root), root), TimeProvider.System);
    }

    public void Dispose()
    {
        queue.Dispose();
        dbFactory.Dispose();
        try
        {
            Directory.Delete(root, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    private async Task<int> AddMovieAsync(string code, double? duration, bool hasLocalVideo = true)
    {
        await using var db = await dbFactory.CreateDbContextAsync();
        var movie = new Movie { Code = code, Status = MovieStatus.Got, LocalFileSizeBytes = hasLocalVideo ? 1 : null };
        movie.MovieFiles.Add(new MovieFile { FileName = code + ".mp4", IsPrimary = true, DurationSeconds = duration, Width = 1920, Height = 1080 });
        db.Movies.Add(movie);
        await db.SaveChangesAsync();
        return movie.Id;
    }

    private async Task<string> WriteSetAsync(string code, string identity, string? sourceIdentity = null)
    {
        var set = new TrickplaySet
        {
            Identity = identity,
            Width = 320,
            Height = 180,
            TileWidth = 10,
            TileHeight = 10,
            ThumbnailCount = 6,
            IntervalMs = 10000,
            DurationSeconds = 60,
            FileName = "x.mp4",
            SourceIdentity = sourceIdentity,
        };
        await store.SaveAsync(code, set, [() => new MemoryStream([1])]);
        return Path.Combine(root, "trickplay", code, identity);
    }

    private readonly IHighlightTrickplayService highlightTrickplay = Substitute.For<IHighlightTrickplayService>();

    private Task<string?> RunAsync() =>
        new TrickplayBackfillTask(dbFactory, store, queue, highlightTrickplay).RunAsync(CancellationToken.None, new Progress<TaskProgress>());

    [Fact]
    public async Task QueuesEveryMovieWithoutTrickplay_WithoutWaitingForIt()
    {
        await AddMovieAsync("HAS-1", 60);
        await WriteSetAsync("HAS-1", TrickplayIdentity.For("HAS-1.mp4", 60, 1920, 1080, EyeCrop.None)!);
        await AddMovieAsync("NEW-1", 60);
        await AddMovieAsync("NEW-2", 90);
        await AddMovieAsync("UNPROBED-1", null);
        await AddMovieAsync("MISSING-1", 60, hasLocalVideo: false);

        var summary = await RunAsync();

        Assert.Equal(2, queue.Count);
        Assert.Equal("queued 2 movies, 1 already had trickplay, 1 not probed yet", summary);
    }

    /// <summary>A queue whose jobs run until they're cancelled.</summary>
    private static (TrickplayQueue Queue, TaskActivityTracker Activities) RunningQueue()
    {
        var generator = Substitute.For<ITrickplayGenerator>();
        generator.GenerateAsync(default).ReturnsForAnyArgs(call => new TaskCompletionSource<TrickplayGenerateResult>().Task.WaitAsync(call.ArgAt<CancellationToken>(3)));
        var activities = new TaskActivityTracker(TestServices.ScheduledTaskChangeNotifier(), TimeProvider.System);
        var running = TestServices.TrickplayQueue(
            new ServiceCollection().AddSingleton(generator).BuildServiceProvider().GetRequiredService<IServiceScopeFactory>(),
            activities, TimeProvider.System, NullLogger<TrickplayQueue>.Instance);
        return (running, activities);
    }

    private static async Task CancelAsync(TaskActivityTracker activities)
    {
        await Poll.UntilAsync(() => activities.Current?.Cancel is not null);
        activities.Current!.Cancel!.Request();
    }

    [Fact]
    public async Task TrickplayCancelledWhileCheckingMovies_QueuesNoMore()
    {
        var (running, activities) = RunningQueue();
        using var _ = running;
        await running.StartAsync(CancellationToken.None);
        await AddMovieAsync("NEW-1", 60);
        await AddMovieAsync("NEW-2", 60);
        // Between the first movie and the second.
        var progress = Substitute.For<IProgress<TaskProgress>>();
        progress.When(p => p.Report(Arg.Is<TaskProgress>(t => t.Current == 1))).Do(_ => Task.Run(() => CancelAsync(activities)).Wait());

        var summary = await new TrickplayBackfillTask(dbFactory, store, running, highlightTrickplay).RunAsync(CancellationToken.None, progress);

        Assert.Equal("queued 1 movie, 0 already had trickplay, 1 not queued because trickplay was stopped", summary);
        await running.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task TrickplayCancelledWhileLoadingMovies_QueuesNone()
    {
        var (running, activities) = RunningQueue();
        using var _ = running;
        await running.StartAsync(CancellationToken.None);
        running.Enqueue(999, "OLD-1", "0000000000000999", 60);
        await AddMovieAsync("NEW-1", 60);
        // The last thing the task reads before it goes through the movies.
        var loading = Substitute.For<ITrickplayStore>();
        loading.ListSetsAsync(Arg.Any<CancellationToken>()).Returns(async _ =>
        {
            if (running.CancelCount == 0) await CancelAsync(activities);
            return [];
        });

        var summary = await new TrickplayBackfillTask(dbFactory, loading, running, highlightTrickplay).RunAsync(CancellationToken.None, new Progress<TaskProgress>());

        Assert.Equal("queued 0 movies, 0 already had trickplay, 1 not queued because trickplay was stopped", summary);
        await running.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task QueuesHighlightSets_ForProbedMoviesWithHighlights()
    {
        // Highlights made before trickplay existed, or never viewed since, get theirs here.
        var withHighlight = await AddMovieAsync("HL-1", 3600);
        await AddMovieAsync("PLAIN-1", 3600);
        var unprobed = await AddMovieAsync("UNPROBED-1", null);
        var offline = await AddMovieAsync("OFFLINE-1", 3600, hasLocalVideo: false);
        await using (var db = await dbFactory.CreateDbContextAsync())
        {
            foreach (var movieId in new[] { withHighlight, unprobed, offline })
            {
                db.MovieHighlights.Add(new MovieHighlight { MovieId = movieId, StartSeconds = 100, EndSeconds = 130 });
            }
            await db.SaveChangesAsync();
        }
        highlightTrickplay.EnsureQueuedForMoviesAsync(Arg.Is<IReadOnlyCollection<int>>(ids => ids.SequenceEqual(new[] { withHighlight })), Arg.Any<CancellationToken>()).Returns(1);

        var summary = await RunAsync();

        await highlightTrickplay.ReceivedWithAnyArgs(1).EnsureQueuedForMoviesAsync(default!, default);
        Assert.Equal("queued 2 movies, 0 already had trickplay, 1 not probed yet, queued 1 highlight", summary);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(6)]
    public async Task LooksForHighlightsWithoutASet_InAFixedNumberOfReads(int movieCount)
    {
        for (var i = 0; i < movieCount; i++)
        {
            var movieId = await AddMovieAsync($"HL-{i}", 3600);
            await dbFactory.AddAsync(new MovieHighlight { MovieId = movieId, StartSeconds = 100, EndSeconds = 130 });
        }
        using var clips = TestServices.SceneMediaQueue(Substitute.For<IServiceScopeFactory>(), NullLogger<SceneMediaQueue>.Instance);
        var highlights = new HighlightTrickplayService(dbFactory, store, Substitute.For<ITrickplayGenerator>(), clips);
        selects.Reset();

        var summary = await new TrickplayBackfillTask(dbFactory, store, queue, highlights).RunAsync(CancellationToken.None, new Progress<TaskProgress>());

        Assert.EndsWith(movieCount == 1 ? "queued 1 highlight" : $"queued {movieCount} highlights", summary);
        // Three of them for the highlights: these, their movies' main files and the stored sets.
        Assert.Equal(7, selects.Count);
    }

    [Fact]
    public async Task DeletesSetsOfGoneMoviesAndReplacedFiles_ButKeepsOnesWhoseFileIsUnreachable()
    {
        await AddMovieAsync("KEEP-1", 60);
        var current = await WriteSetAsync("KEEP-1", TrickplayIdentity.For("KEEP-1.mp4", 60, 1920, 1080, EyeCrop.None)!);
        var replaced = await WriteSetAsync("KEEP-1", "00000000000000aa");
        var gone = await WriteSetAsync("GONE-1", "00000000000000bb");
        await AddMovieAsync("OFFLINE-1", 60, hasLocalVideo: false);
        var offline = await WriteSetAsync("OFFLINE-1", "00000000000000cc");

        var summary = await RunAsync();

        Assert.True(Directory.Exists(current));
        Assert.False(Directory.Exists(replaced));
        Assert.False(Directory.Exists(gone));
        Assert.False(Directory.Exists(Path.Combine(root, "trickplay", "GONE-1")));
        Assert.True(Directory.Exists(offline));
        Assert.EndsWith("deleted 2 unused trickplay sets", summary);
    }

    [Fact]
    public async Task KeepsTheSetOfTheEyeTheVrFormatNames_AndDeletesTheOneOfTheWholeFrame()
    {
        var movieId = await AddMovieAsync("VR-1", 60);
        await using (var db = await dbFactory.CreateDbContextAsync())
        {
            await db.MovieFiles.Where(f => f.MovieId == movieId).ExecuteUpdateAsync(u => u.SetProperty(f => f.VrType, "3D HTAB"));
        }
        var current = await WriteSetAsync("VR-1", TrickplayIdentity.For("VR-1.mp4", 60, 1920, 1080, EyeCrop.TopHalfHeight)!);
        var wholeFrame = await WriteSetAsync("VR-1", TrickplayIdentity.For("VR-1.mp4", 60, 1920, 1080, EyeCrop.None)!);

        await RunAsync();

        Assert.True(Directory.Exists(current));
        Assert.False(Directory.Exists(wholeFrame));
    }

    [Fact]
    public async Task AHighlightsSet_IsKeptWhileAHighlightMatchesIt_AndDeletedOnceNoneDoes()
    {
        var movieId = await AddMovieAsync("ABC-123", 3600, hasLocalVideo: false);
        var fileIdentity = TrickplayIdentity.For("ABC-123.mp4", 3600, 1920, 1080, EyeCrop.None)!;
        await dbFactory.AddAsync(new MovieHighlight { MovieId = movieId, StartSeconds = 100, EndSeconds = 130 });
        var current = await WriteSetAsync("ABC-123", HighlightTrickplay.Identity(fileIdentity, 100, 130)!, fileIdentity);
        // The highlight's range before it was edited: stale even though the file isn't reachable.
        var moved = await WriteSetAsync("ABC-123", HighlightTrickplay.Identity(fileIdentity, 90, 130)!, fileIdentity);

        var summary = await RunAsync();

        Assert.True(Directory.Exists(current));
        Assert.False(Directory.Exists(moved));
        Assert.Contains("deleted 1 unused trickplay set", summary);
    }

    [Fact]
    public async Task AMovieWhoseFileWasNotFound_IsQueuedAgainByALaterRun()
    {
        var movieId = await AddMovieAsync("AWAY-1", 60);
        var identity = TrickplayIdentity.For("AWAY-1.mp4", 60, 1920, 1080, EyeCrop.None)!;
        var clock = new FakeTimeProvider();
        var generator = Substitute.For<ITrickplayGenerator>();
        generator.GenerateAsync(default).ReturnsForAnyArgs(TrickplayGenerateResult.NoFile);
        using var away = TestServices.TrickplayQueue(
            new ServiceCollection().AddSingleton(generator).BuildServiceProvider().GetRequiredService<IServiceScopeFactory>(),
            new TaskActivityTracker(TestServices.ScheduledTaskChangeNotifier(), TimeProvider.System), clock, NullLogger<TrickplayQueue>.Instance);
        var task = new TrickplayBackfillTask(dbFactory, store, away, highlightTrickplay);
        await away.StartAsync(CancellationToken.None);
        await task.RunAsync(CancellationToken.None, new Progress<TaskProgress>());
        await Poll.UntilAsync(() => away.HasFailed(movieId, identity) && away.Count == 0);
        await away.StopAsync(CancellationToken.None);

        Assert.Equal("queued 0 movies, 0 already had trickplay, 1 skipped after failing earlier", await task.RunAsync(CancellationToken.None, new Progress<TaskProgress>()));
        clock.Advance(TimeSpan.FromHours(24));

        Assert.Equal("queued 1 movie, 0 already had trickplay", await task.RunAsync(CancellationToken.None, new Progress<TaskProgress>()));
    }
}
