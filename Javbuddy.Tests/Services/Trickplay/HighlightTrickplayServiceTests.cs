using Javbuddy.Models;
using Javbuddy.Services.Infrastructure;
using Javbuddy.Services.Movies;
using Javbuddy.Services.SceneMedia;
using Javbuddy.Services.Trickplay;
using Javbuddy.Tests.TestSupport;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using NSubstitute;

namespace Javbuddy.Tests.Services.Trickplay;

public class HighlightTrickplayServiceTests : IDisposable
{
    private readonly SelectCommandCounter selects = new();
    private readonly TestDbContextFactory dbFactory;
    private readonly InMemoryObjectStoreProvider stores = new();
    private readonly ITrickplayGenerator generator = Substitute.For<ITrickplayGenerator>();
    // The queue's worker resolves workerTrickplay, so a test can see what was queued.
    private readonly IHighlightTrickplayService workerTrickplay = Substitute.For<IHighlightTrickplayService>();
    // An apex job queued after the test's own marks when the worker has got through those.
    private readonly IApexMediaService workerApex = Substitute.For<IApexMediaService>();
    private readonly TaskCompletionSource drained = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly SceneMediaQueue queue;
    private readonly string fileIdentity = TrickplayIdentity.For("ABC-123.mp4", 3600, 1920, 1080, EyeCrop.None)!;

    public HighlightTrickplayServiceTests()
    {
        dbFactory = new TestDbContextFactory(selects);
        workerApex.GenerateAsync(Arg.Any<int>(), Arg.Any<CancellationToken>()).Returns(_ =>
        {
            drained.TrySetResult();
            return (int?)null;
        });
        var workerServices = new ServiceCollection().AddSingleton(workerTrickplay).AddSingleton(workerApex).BuildServiceProvider();
        queue = TestServices.SceneMediaQueue(workerServices.GetRequiredService<IServiceScopeFactory>(), NullLogger<SceneMediaQueue>.Instance);
    }

    public void Dispose()
    {
        queue.Dispose();
        dbFactory.Dispose();
    }

    private HighlightTrickplayService Service() => new(dbFactory, new TrickplayStore(dbFactory, stores, TimeProvider.System), generator, queue);

    private async Task<(int MovieId, int HighlightId)> AddHighlightAsync(double start, double end)
    {
        await using var db = await dbFactory.CreateDbContextAsync();
        var movie = new Movie { Code = "ABC-123", Status = MovieStatus.Got, LocalFileSizeBytes = 1 };
        movie.MovieFiles.Add(new MovieFile { FileName = "ABC-123.mp4", IsPrimary = true, DurationSeconds = 3600, Width = 1920, Height = 1080 });
        db.Movies.Add(movie);
        await db.SaveChangesAsync();
        var highlight = new MovieHighlight { MovieId = movie.Id, StartSeconds = start, EndSeconds = end };
        db.MovieHighlights.Add(highlight);
        await db.SaveChangesAsync();
        return (movie.Id, highlight.Id);
    }

    private async Task WriteClipSetAsync(double start, double end)
    {
        var set = new TrickplaySet
        {
            Identity = HighlightTrickplay.Identity(fileIdentity, start, end)!,
            Width = 320,
            Height = 180,
            TileWidth = 10,
            TileHeight = 10,
            ThumbnailCount = 30,
            IntervalMs = 1000,
            DurationSeconds = end - start,
            FileName = "ABC-123.mp4",
            SourceIdentity = fileIdentity,
            StartSeconds = start,
        };
        await new TrickplayStore(dbFactory, stores, TimeProvider.System).SaveAsync("ABC-123", set, [() => new MemoryStream("tile"u8.ToArray())]);
    }

    private async Task<int[]> QueuedAsync()
    {
        // The queue's single worker takes jobs in order, so once it reaches this one, everything the
        // test queued before it was handed to workerTrickplay; no fixed wait that a slow run outlasts.
        queue.EnqueueApex(int.MaxValue, 0, new SceneMediaWindow(0, 0));
        await queue.StartAsync(CancellationToken.None);
        await drained.Task;
        await queue.StopAsync(CancellationToken.None);
        return workerTrickplay.ReceivedCalls().Select(call => (int)call.GetArguments()[0]!).ToArray();
    }

    [Fact]
    public async Task AGeneratedSet_IsTheLayout_StartingAtTheHighlight()
    {
        var (movieId, highlightId) = await AddHighlightAsync(100, 130);
        await WriteClipSetAsync(100, 130);

        var layout = await Service().GetAsync(highlightId);

        var identity = HighlightTrickplay.Identity(fileIdentity, 100, 130);
        Assert.Equal(new TrickplayLayout(320, 180, 10, 10, 30, 1000, 30, $"/trickplay/{movieId}/{identity}/{{index}}.webp", 100), layout);
        Assert.Empty(await QueuedAsync());
    }

    [Fact]
    public async Task NoSet_IsNotQueuedByPlaying()
    {
        // Generating while the highlight streams stalls it on 8K files.
        var (_, highlightId) = await AddHighlightAsync(100, 130);

        Assert.Null(await Service().GetAsync(highlightId));
        Assert.Empty(await QueuedAsync());
    }

    [Fact]
    public async Task EnsureQueued_QueuesOnlyHighlightsThatNeedASetAndLackOne()
    {
        var (movieId, stale) = await AddHighlightAsync(100, 130);
        // One for the highlight's range before it was edited.
        await WriteClipSetAsync(90, 130);
        await dbFactory.AddRangeAsync(
            new MovieHighlight { MovieId = movieId, StartSeconds = 200, EndSeconds = 230 },
            // Long enough for the movie's own set.
            new MovieHighlight { MovieId = movieId, StartSeconds = 0, EndSeconds = 1800 });
        await WriteClipSetAsync(200, 230);

        Assert.Equal(1, await Service().EnsureQueuedAsync(movieId));
        Assert.Equal([stale], await QueuedAsync());
    }

    [Fact]
    public async Task EnsureQueued_SkipsAMovieWhoseFileIsntProbed()
    {
        var (movieId, _) = await AddHighlightAsync(100, 130);
        await using (var db = await dbFactory.CreateDbContextAsync())
        {
            await db.MovieFiles.ExecuteUpdateAsync(s => s.SetProperty(f => f.DurationSeconds, (double?)null));
        }

        Assert.Equal(0, await Service().EnsureQueuedAsync(movieId));
        Assert.Empty(await QueuedAsync());
    }

    [Theory]
    [InlineData(TrickplayGenerateResult.Generated, true, false)]
    [InlineData(TrickplayGenerateResult.Failed, false, true)]
    [InlineData(TrickplayGenerateResult.NoFile, false, true)]
    [InlineData(TrickplayGenerateResult.NotNeeded, false, false)]
    public async Task Generate_ReportsTheMovie_AndDoesntRetryAFailure(TrickplayGenerateResult result, bool reportsMovie, bool markedFailed)
    {
        var (movieId, highlightId) = await AddHighlightAsync(100, 130);
        generator.GenerateClipAsync(movieId, 100, 130, Arg.Any<CancellationToken>()).Returns(result);

        Assert.Equal(reportsMovie ? movieId : null, await Service().GenerateAsync(highlightId));

        // A failed range isn't queued again until the app restarts.
        await Service().EnsureQueuedAsync(movieId);
        Assert.Equal(markedFailed ? [] : [highlightId], await QueuedAsync());
    }

    private async Task AddHighlightsAsync(int movieId, int count)
    {
        await using var db = await dbFactory.CreateDbContextAsync();
        db.MovieHighlights.AddRange(Enumerable.Range(0, count).Select(i => new MovieHighlight { MovieId = movieId, StartSeconds = 200 + i * 40, EndSeconds = 230 + i * 40 }));
        await db.SaveChangesAsync();
    }

    [Fact]
    public async Task GetForMovie_HasTheSameLayoutPerHighlightAsGet_AndLeavesOutThoseWithoutASet()
    {
        var (movieId, first) = await AddHighlightAsync(100, 130);
        await AddHighlightsAsync(movieId, 2);
        await WriteClipSetAsync(100, 130);
        await WriteClipSetAsync(240, 270);
        int[] ids;
        await using (var db = await dbFactory.CreateDbContextAsync())
        {
            db.MovieHighlights.Add(new MovieHighlight { MovieId = movieId, StartSeconds = 0, EndSeconds = 1800 });
            await db.SaveChangesAsync();
            ids = await db.MovieHighlights.OrderBy(h => h.Id).Select(h => h.Id).ToArrayAsync();
        }

        var sets = await Service().GetForMovieAsync(movieId);

        Assert.Equal([first, ids[2]], sets.Keys.Order());
        foreach (var id in ids) Assert.Equal(await Service().GetAsync(id), sets.GetValueOrDefault(id));
        Assert.Empty(await Service().GetForMovieAsync(movieId + 1));
    }

    [Theory]
    [InlineData(3)]
    [InlineData(40)]
    public async Task TheQueries_DontGrowWithTheHighlights(int count)
    {
        var (movieId, _) = await AddHighlightAsync(100, 130);
        await AddHighlightsAsync(movieId, count - 1);
        await WriteClipSetAsync(100, 130);

        selects.Reset();
        Assert.Single(await Service().GetForMovieAsync(movieId));
        Assert.Equal(3, selects.Count);

        selects.Reset();
        Assert.Equal(count - 1, await Service().EnsureQueuedAsync(movieId));
        Assert.Equal(3, selects.Count);
    }

    [Theory]
    [InlineData(TrickplayGenerateResult.NoFile, 1)]
    [InlineData(TrickplayGenerateResult.Failed, 0)]
    public async Task Generate_AFileNotFound_IsTriedAgainAfterTheExpiry_AFailedRunIsNot(TrickplayGenerateResult result, int queuedAgain)
    {
        var clock = new FakeTimeProvider();
        using var timedQueue = TestServices.SceneMediaQueue(Substitute.For<IServiceScopeFactory>(), NullLogger<SceneMediaQueue>.Instance, clock);
        var service = new HighlightTrickplayService(dbFactory, new TrickplayStore(dbFactory, stores, TimeProvider.System), generator, timedQueue);
        var (movieId, highlightId) = await AddHighlightAsync(100, 130);
        generator.GenerateClipAsync(movieId, 100, 130, Arg.Any<CancellationToken>()).Returns(result);
        await service.GenerateAsync(highlightId);

        Assert.Equal(0, await service.EnsureQueuedAsync(movieId));
        clock.Advance(FailureMemory<int>.NotFoundExpiry);

        Assert.Equal(queuedAgain, await service.EnsureQueuedAsync(movieId));
    }
}
