using System.Collections.Concurrent;
using Javbuddy.Models;
using Javbuddy.Services.SceneMedia;
using Javbuddy.Services.Scenes;
using Javbuddy.Services.Trickplay;
using Javbuddy.Tests.TestSupport;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;

namespace Javbuddy.Tests.Services.SceneMedia;

public sealed class MovieClipMediaQueueServiceTests : IAsyncLifetime
{
    private const int SentinelId = int.MaxValue;

    private readonly ISceneMediaService sceneMedia = Substitute.For<ISceneMediaService>();
    private readonly IHighlightMediaService highlightMedia = Substitute.For<IHighlightMediaService>();
    private readonly IApexMediaService apexMedia = Substitute.For<IApexMediaService>();
    private readonly IHighlightTrickplayService trickplay = Substitute.For<IHighlightTrickplayService>();
    private readonly ConcurrentQueue<(MediaKind Kind, int Id)> jobs = new();
    private readonly ServiceProvider services;
    private readonly SceneMediaQueue queue;
    private readonly MovieClipMediaQueueService service;
    private TaskCompletionSource drained = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public MovieClipMediaQueueServiceTests()
    {
        sceneMedia.ServesVariant(Arg.Any<string>()).Returns(true);
        highlightMedia.ServesVariant(Arg.Any<string>()).Returns(true);
        apexMedia.ServesVariant(Arg.Any<string>()).Returns(true);
        apexMedia.ServesPreview.Returns(true);
        sceneMedia.GenerateAsync(Arg.Any<int>(), Arg.Any<CancellationToken>()).Returns(c => Record(MediaKind.Scene, c.Arg<int>()));
        highlightMedia.GenerateAsync(Arg.Any<int>(), Arg.Any<CancellationToken>()).Returns(c => Record(MediaKind.Highlight, c.Arg<int>()));
        apexMedia.GenerateAsync(Arg.Any<int>(), Arg.Any<CancellationToken>()).Returns(c => Record(MediaKind.Apex, c.Arg<int>()));
        trickplay.GenerateAsync(Arg.Any<int>(), Arg.Any<CancellationToken>()).Returns(c => Record(MediaKind.HighlightTrickplay, c.Arg<int>()));
        services = new ServiceCollection()
            .AddSingleton(sceneMedia).AddSingleton(highlightMedia).AddSingleton(apexMedia).AddSingleton(trickplay)
            .BuildServiceProvider();
        queue = TestServices.SceneMediaQueue(services.GetRequiredService<IServiceScopeFactory>(), NullLogger<SceneMediaQueue>.Instance);
        service = new MovieClipMediaQueueService(sceneMedia, highlightMedia, apexMedia, trickplay, queue);
    }

    public async Task InitializeAsync() => await queue.StartAsync(CancellationToken.None);

    public async Task DisposeAsync()
    {
        await queue.StopAsync(CancellationToken.None);
        queue.Dispose();
        await services.DisposeAsync();
    }

    private int? Record(MediaKind kind, int id)
    {
        if (id == SentinelId) drained.TrySetResult();
        else jobs.Enqueue((kind, id));
        return null;
    }

    // The queue has one consumer working in order, so once the sentinel ran, everything queued before it has too.
    private async Task<List<(MediaKind Kind, int Id)>> QueuedAsync()
    {
        drained = new(TaskCreationOptions.RunContinuationsAsynchronously);
        queue.EnqueueApex(SentinelId, 0, new SceneMediaWindow(0, 1));
        await drained.Task.WaitAsync(TimeSpan.FromSeconds(30));
        var queued = jobs.ToList();
        jobs.Clear();
        return queued;
    }

    private static Movie Movie() => new()
    {
        Id = 7,
        Code = "ABC-123",
        MovieFiles = { new MovieFile { Id = 1, MovieId = 7, FileName = "ABC-123.mp4", DurationSeconds = 3600, Width = 1920, Height = 1080 } },
    };

    private static SceneItem Scene(long? thumb, long? preview) =>
        new(1, 1, "Scene", null, 0, 10, 10) { ThumbVersion = thumb, PreviewVersion = preview };

    private static HighlightItem Highlight(long? thumb, long? preview) =>
        new(2, 1, "Highlight", null, 0, 10, false, 0) { ThumbVersion = thumb, PreviewVersion = preview };

    private static ApexItem Apex(long? thumb, long? preview) =>
        new(3, 1, 5, []) { ThumbVersion = thumb, PreviewVersion = preview };

    private async Task<List<(MediaKind Kind, int Id)>> EnsureAsync(SceneItem[] scenes, HighlightItem[] highlights, ApexItem[] apexes)
    {
        await service.EnsureQueuedAsync(Movie(), new MovieClips(scenes, highlights, apexes));
        return await QueuedAsync();
    }

    private Task TrickplayAsked(int times) => trickplay.Received(times).EnsureQueuedForHighlightsAsync(
        7, "ABC-123", Arg.Any<ClipMediaSource>(), Arg.Any<IReadOnlyList<HighlightItem>>(), Arg.Any<CancellationToken>());

    [Fact]
    public async Task EveryClipWithItsMedia_QueuesNothing()
    {
        Assert.Empty(await EnsureAsync([Scene(1, 1)], [Highlight(1, 1)], [Apex(1, 1)]));
        await TrickplayAsked(0);
    }

    [Fact]
    public async Task NoClipsAtAll_QueuesNothing()
    {
        Assert.Empty(await EnsureAsync([], [], []));
        await TrickplayAsked(0);
    }

    [Fact]
    public async Task ASceneLackingEitherPiece_QueuesThatScene_AndOnlyThat()
    {
        Assert.Equal([(MediaKind.Scene, 1)], await EnsureAsync([Scene(1, null)], [Highlight(1, 1)], [Apex(1, 1)]));
    }

    [Fact]
    public async Task AHighlightLackingEitherPiece_QueuesItAndAsksForTrickplay()
    {
        Assert.Equal([(MediaKind.Highlight, 2)], await EnsureAsync([Scene(1, 1)], [Highlight(null, 1)], [Apex(1, 1)]));
        await TrickplayAsked(1);
    }

    [Fact]
    public async Task AnApexLackingMediaTheModeKeeps_QueuesIt()
    {
        Assert.Equal([(MediaKind.Apex, 3)], await EnsureAsync([Scene(1, 1)], [Highlight(1, 1)], [Apex(1, null)]));
    }

    [Fact]
    public async Task ClipsWithoutAPreviewInThumbnailsMode_AreNotQueued()
    {
        sceneMedia.ServesVariant("preview").Returns(false);
        highlightMedia.ServesVariant("preview").Returns(false);
        apexMedia.ServesPreview.Returns(false);

        Assert.Empty(await EnsureAsync([Scene(1, null)], [Highlight(1, null)], [Apex(1, null)]));
    }

    [Fact]
    public async Task HighlightsWithNoMediaWhenTheCacheIsDisabled_StillAskForTheirTrickplay()
    {
        sceneMedia.ServesVariant(Arg.Any<string>()).Returns(false);
        highlightMedia.ServesVariant(Arg.Any<string>()).Returns(false);

        Assert.Empty(await EnsureAsync([Scene(null, null)], [Highlight(null, null)], []));
        await TrickplayAsked(1);
    }

    [Fact]
    public async Task EveryKindWithGaps_QueuesEachOfThem()
    {
        Assert.Equal(
            [(MediaKind.Scene, 1), (MediaKind.Highlight, 2), (MediaKind.Apex, 3)],
            await EnsureAsync([Scene(null, null)], [Highlight(null, null)], [Apex(null, null)]));
    }

    // A job that failed isn't queued again for the same range and file, so the windows built from the loaded movie
    // and clips have to equal the ones generation builds from the database.
    [Fact]
    public async Task JobsThatFailedForTheRangeAndFileGenerationReads_AreNotQueuedAgain()
    {
        using var factory = new TestDbContextFactory();
        var (movie, clips) = await SeedAsync(factory);
        await using (var db = await factory.CreateDbContextAsync())
        {
            var source = await ClipMediaSource.LoadAsync(db, movie.Id);
            queue.MarkFailed(clips.Scenes[0].Id, SceneMediaService.Window(0, 600, source));
            queue.MarkHighlightFailed(clips.Highlights[0].Id, HighlightMediaService.Window(10, 20, source));
            queue.MarkApexFailed(clips.Apexes[0].Id, ApexMediaService.Window(30, source));
            var main = await TrickplayMainFiles.LoadAsync(db, movie.Id);
            queue.MarkHighlightTrickplayFailed(clips.Highlights[0].Id, HighlightMediaService.Window(10, 20, ClipMediaSource.From(main!)));
        }
        var real = new HighlightTrickplayService(factory, Substitute.For<ITrickplayStore>(), Substitute.For<ITrickplayGenerator>(), queue);

        await new MovieClipMediaQueueService(sceneMedia, highlightMedia, apexMedia, real, queue).EnsureQueuedAsync(movie, clips);

        Assert.Equal([(MediaKind.Scene, clips.Scenes[1].Id)], await QueuedAsync());
    }

    [Fact]
    public async Task HighlightTrickplayFromTheLoadedClips_QueuesTheSetsNotYetStored()
    {
        using var factory = new TestDbContextFactory();
        var (movie, clips) = await SeedAsync(factory);
        var real = new HighlightTrickplayService(factory, Substitute.For<ITrickplayStore>(), Substitute.For<ITrickplayGenerator>(), queue);

        var queued = await real.EnsureQueuedForHighlightsAsync(movie.Id, movie.Code!, ClipMediaSource.From(movie.MovieFiles), clips.Highlights);

        Assert.Equal(1, queued);
        Assert.Equal([(MediaKind.HighlightTrickplay, clips.Highlights[0].Id)], await QueuedAsync());
        Assert.Equal(0, await real.EnsureQueuedForHighlightsAsync(movie.Id, movie.Code!, default, clips.Highlights));
    }

    // Two scenes, a highlight and an apex, as the page loads them.
    private static async Task<(Movie Movie, MovieClips Clips)> SeedAsync(TestDbContextFactory factory)
    {
        await using var db = await factory.CreateDbContextAsync();
        var movie = new Movie { Code = "ABC-123", MediaDurationSeconds = 3600 };
        movie.MovieFiles.Add(new MovieFile { FileName = "ABC-123.mp4", DurationSeconds = 3600, Width = 1920, Height = 1080 });
        db.Movies.Add(movie);
        await db.SaveChangesAsync();
        db.Scenes.AddRange(new Scene { MovieId = movie.Id, StartSeconds = 0 }, new Scene { MovieId = movie.Id, StartSeconds = 600 });
        db.MovieHighlights.Add(new MovieHighlight { MovieId = movie.Id, StartSeconds = 10, EndSeconds = 20 });
        db.MovieApexes.Add(new MovieApex { MovieId = movie.Id, Seconds = 30 });
        await db.SaveChangesAsync();
        var clips = await new MovieClipService(factory, TestServices.MovieSceneService(factory), TestServices.MovieHighlightService(factory), TestServices.MovieApexService(factory))
            .GetClipsAsync(movie.Id);
        return (movie, clips);
    }
}
