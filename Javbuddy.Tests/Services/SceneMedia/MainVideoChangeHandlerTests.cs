using Javbuddy.Models;
using Javbuddy.Services.SceneMedia;
using Javbuddy.Services.Trickplay;
using Javbuddy.Tests.TestSupport;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;

namespace Javbuddy.Tests.Services.SceneMedia;

public sealed class MainVideoChangeHandlerTests : IDisposable
{
    private readonly TestDbContextFactory factory = new();
    private readonly ITrickplayTrigger trickplay = Substitute.For<ITrickplayTrigger>();
    private readonly ISceneMediaService scenes = Substitute.For<ISceneMediaService>();
    private readonly IHighlightMediaService highlights = Substitute.For<IHighlightMediaService>();
    private readonly IApexMediaService apexes = Substitute.For<IApexMediaService>();
    private readonly ServiceProvider services;

    public MainVideoChangeHandlerTests() =>
        services = new ServiceCollection().AddSingleton(scenes).AddSingleton(highlights).AddSingleton(apexes).BuildServiceProvider();

    public void Dispose()
    {
        services.Dispose();
        factory.Dispose();
    }

    private readonly TrickplayGenerationTracker tracker = new();

    private MainVideoChangeHandler Handler => new(factory, trickplay, tracker, services.GetRequiredService<IServiceScopeFactory>());

    private static MovieFile File(string name, bool primary = false) =>
        new() { FileName = name, IsPrimary = primary, DurationSeconds = 60, Width = 1920, Height = 1080 };

    /// <summary>A movie with one clip of each kind, each with a cached row from before files were recorded.</summary>
    private async Task<(int MovieId, ClipMediaSource Source)> SeedAsync(params MovieFile[] files)
    {
        await using var db = await factory.CreateDbContextAsync();
        var movie = new Movie { Code = "ABC-123" };
        foreach (var file in files) movie.MovieFiles.Add(file);
        db.Movies.Add(movie);
        await db.SaveChangesAsync();
        var scene = new Scene { MovieId = movie.Id, StartSeconds = 1 };
        var highlight = new MovieHighlight { MovieId = movie.Id, StartSeconds = 1, EndSeconds = 5 };
        var apex = new MovieApex { MovieId = movie.Id, Seconds = 3 };
        db.AddRange(scene, highlight, apex);
        await db.SaveChangesAsync();
        db.CachedImages.AddRange(
            new CachedImage { Code = "ABC-123", Role = SceneMediaService.Role, Index = scene.Id, Variant = "thumb" },
            new CachedImage { Code = "ABC-123", Role = HighlightMediaService.Role, Index = highlight.Id, Variant = "thumb" },
            new CachedImage { Code = "ABC-123", Role = ApexMediaService.Role, Index = apex.Id, Variant = "thumb" },
            new CachedImage { Code = "ABC-123", Role = "poster", Index = 0, Variant = "thumb" });
        await db.SaveChangesAsync();
        return (movie.Id, ClipMediaSource.From(movie.MovieFiles));
    }

    private async Task ChangeFilesAsync(int movieId, Action<Movie> change)
    {
        await using var db = await factory.CreateDbContextAsync();
        var movie = await db.Movies.Include(m => m.MovieFiles).SingleAsync(m => m.Id == movieId);
        var previous = ClipMediaSource.From(movie.MovieFiles);
        change(movie);
        await Handler.RecordPreviousFileAsync(movieId, previous, ClipMediaSource.From(movie.MovieFiles));
        await db.SaveChangesAsync();
    }

    private static void MakePrimary(Movie movie, string name)
    {
        foreach (var file in movie.MovieFiles) file.IsPrimary = file.FileName == name;
    }

    private async Task<Dictionary<string, string?>> StampsAsync()
    {
        await using var db = await factory.CreateDbContextAsync();
        return await db.CachedImages.ToDictionaryAsync(c => c.Role, c => c.SourceIdentity);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task NewMainFile_QueuesTheClipMediaAndTheTimeline(bool pickedByUser)
    {
        var (movieId, previous) = await SeedAsync(File("a.mp4", primary: true), File("b.mp4"));
        await ChangeFilesAsync(movieId, m => MakePrimary(m, "b.mp4"));

        await Handler.OnMovieFilesChangedAsync(movieId, previous, pickedByUser);

        await trickplay.Received(pickedByUser ? 1 : 0).OnRescanAsync(movieId, Arg.Any<CancellationToken>());
        await trickplay.Received(pickedByUser ? 0 : 1).OnVideoFilesChangedAsync(movieId, Arg.Any<CancellationToken>());
        await scenes.Received(1).EnsureQueuedAsync(movieId, Arg.Any<CancellationToken>());
        await highlights.Received(1).EnsureQueuedAsync(movieId, Arg.Any<CancellationToken>());
        await apexes.Received(1).EnsureQueuedAsync(movieId, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task UnrecordedRows_AreRecordedBeforeTheNewFilesAreSaved()
    {
        var (movieId, previous) = await SeedAsync(File("a.mp4", primary: true));
        var next = ClipMediaSource.From([File("b.mp4", primary: true)]);

        await Handler.RecordPreviousFileAsync(movieId, previous, next);

        // Recorded as the old file's: still current until the change is saved, stale from then on.
        var stamp = (await StampsAsync())[SceneMediaService.Role];
        Assert.True(previous.Matches(stamp));
        Assert.False(next.Matches(stamp));
        Assert.Empty(scenes.ReceivedCalls());
    }

    [Fact]
    public async Task NewMainFile_HidesTheProgressOfARunOnTheOldOne()
    {
        var (movieId, previous) = await SeedAsync(File("a.mp4", primary: true), File("b.mp4"));
        using var run = tracker.Start(new TrickplayTarget(movieId), previous.Identity);
        await ChangeFilesAsync(movieId, m => MakePrimary(m, "b.mp4"));

        await Handler.OnMovieFilesChangedAsync(movieId, previous, pickedByUser: true);

        Assert.Null(tracker.Get(new TrickplayTarget(movieId)));
    }

    [Fact]
    public async Task SameMainFile_QueuesNothing()
    {
        var (movieId, previous) = await SeedAsync(File("a.mp4", primary: true));

        await Handler.OnMovieFilesChangedAsync(movieId, previous, pickedByUser: true);

        Assert.Empty(trickplay.ReceivedCalls());
        Assert.Empty(scenes.ReceivedCalls());
        Assert.All((await StampsAsync()).Values, Assert.Null);
    }

    [Fact]
    public async Task ReplacedOnlyVersion_RecordsThatUnrecordedRowsCameFromIt()
    {
        var (movieId, previous) = await SeedAsync(File("a.mp4", primary: true));
        await ChangeFilesAsync(movieId, m => m.MovieFiles.Single().FileName = "b.mp4");

        await Handler.OnMovieFilesChangedAsync(movieId, previous, pickedByUser: false);

        var stamps = await StampsAsync();
        Assert.Equal(previous.Key, stamps[SceneMediaService.Role]);
        Assert.Equal(previous.Key, stamps[HighlightMediaService.Role]);
        Assert.Equal(previous.Key, stamps[ApexMediaService.Role]);
        Assert.Null(stamps["poster"]);
    }

    [Fact]
    public async Task UnrecordedRows_ThatShowTheWrongEye_AreNotRecordedAsRight()
    {
        var file = File("a.mp4", primary: true);
        file.VrType = "VR360 TB";
        var (movieId, _) = await SeedAsync(file);

        await ChangeFilesAsync(movieId, m => m.MovieFiles.Add(File("b.mp4")));

        Assert.Equal(ClipMediaSource.UnknownKey, (await StampsAsync())[SceneMediaService.Role]);
    }

    [Fact]
    public async Task RemovingTheOldMainOfSeveral_LeavesUnrecordedRowsStale()
    {
        var (movieId, previous) = await SeedAsync(File("a.mp4", primary: true), File("b.mp4"));
        await ChangeFilesAsync(movieId, m =>
        {
            m.MovieFiles.Remove(m.MovieFiles.Single(f => f.FileName == "a.mp4"));
            MakePrimary(m, "b.mp4");
        });

        await Handler.OnMovieFilesChangedAsync(movieId, previous, pickedByUser: false);

        Assert.Equal(ClipMediaSource.UnknownKey, (await StampsAsync())[SceneMediaService.Role]);
    }

    [Fact]
    public async Task AFileAppearingWhereThereWasNone_QueuesTheClipMedia_AndDistrustsUnrecordedRows()
    {
        var (movieId, _) = await SeedAsync();
        await ChangeFilesAsync(movieId, m => m.MovieFiles.Add(File("b.mp4", primary: true)));

        await Handler.OnMovieFilesChangedAsync(movieId, default, pickedByUser: false);

        Assert.Equal(ClipMediaSource.UnknownKey, (await StampsAsync())[SceneMediaService.Role]);
        await scenes.Received(1).EnsureQueuedAsync(movieId, Arg.Any<CancellationToken>());
        await highlights.Received(1).EnsureQueuedAsync(movieId, Arg.Any<CancellationToken>());
        await apexes.Received(1).EnsureQueuedAsync(movieId, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task AFirstProbe_RecordsTheContentOnRowsSampledByName()
    {
        var unprobed = File("a.mp4", primary: true);
        unprobed.DurationSeconds = null;
        var (movieId, previous) = await SeedAsync(unprobed);
        await using (var db = await factory.CreateDbContextAsync())
        {
            await db.CachedImages.Where(c => c.Role == SceneMediaService.Role)
                .ExecuteUpdateAsync(s => s.SetProperty(c => c.SourceIdentity, previous.Key));
        }
        await ChangeFilesAsync(movieId, m => m.MovieFiles.Single().DurationSeconds = 60);

        await Handler.OnMovieFilesChangedAsync(movieId, previous, pickedByUser: false);

        await using var read = await factory.CreateDbContextAsync();
        var current = await ClipMediaSource.LoadAsync(read, movieId);
        Assert.NotEqual(previous.Key, current.Key);
        Assert.Equal(current.Key, (await StampsAsync())[SceneMediaService.Role]);
        await scenes.Received(1).EnsureQueuedAsync(movieId, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task AddingAVersion_KeepsTheMainFilesUnrecordedRowsCurrent()
    {
        var (movieId, previous) = await SeedAsync(File("a.mp4", primary: true));
        await ChangeFilesAsync(movieId, m => m.MovieFiles.Add(File("b.mp4")));

        await Handler.OnMovieFilesChangedAsync(movieId, previous, pickedByUser: false);

        Assert.Equal(previous.Key, (await StampsAsync())[SceneMediaService.Role]);
        Assert.Empty(scenes.ReceivedCalls());
    }
}
