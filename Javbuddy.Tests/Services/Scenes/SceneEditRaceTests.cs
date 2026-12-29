using System.Text.Json;
using Javbuddy.Models;
using Javbuddy.Services.Common;
using Javbuddy.Services.Ffmpeg;
using Javbuddy.Services.Nfo;
using Javbuddy.Services.SceneMedia;
using Javbuddy.Services.SceneRemoval;
using Javbuddy.Services.Scenes;
using Javbuddy.Tests.TestSupport;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;

namespace Javbuddy.Tests.Services.Scenes;

/// <summary>Two edits of a movie's scenes at the same moment: the second starts when the first has checked the other
/// scenes and is about to save. Each fits on its own, but not both.</summary>
public sealed class SceneEditRaceTests : IDisposable
{
    private readonly BeforeNextSave race = new();
    private readonly SceneEditLock editLock = new();
    private readonly TestDbContextFactory factory;
    private readonly MovieSceneService service;
    private readonly string folder = Directory.CreateTempSubdirectory("javbuddy-tests-").FullName;

    public SceneEditRaceTests()
    {
        factory = TestDbContextFactory.WithConnectionPerContext(race);
        service = TestServices.MovieSceneService(factory, editLock: editLock);
    }

    public void Dispose()
    {
        factory.Dispose();
        Directory.Delete(folder, recursive: true);
    }

    private async Task<int> SeedMovieAsync()
    {
        var movie = new Movie { Code = "ABC-123", MediaDurationSeconds = 900 };
        movie.MovieFiles.Add(new MovieFile { FileName = "ABC-123.mp4", IsPrimary = true });
        await factory.AddAsync(movie);
        return movie.Id;
    }

    private async Task<(T1 First, T2 Second)> RaceAsync<T1, T2>(Func<Task<T1>> first, Func<Task<T2>> second)
    {
        Task<T2>? other = null;
        race.Do(async () =>
        {
            other = Task.Run(second);
            // It has to wait for the first edit's save, so give it time to get ahead rather than wait for it.
            await Task.WhenAny(other, Task.Delay(500));
        });
        var result = await first();
        return (result, await other!);
    }

    private async Task<List<double>> StartsAsync()
    {
        await using var db = await factory.CreateDbContextAsync();
        return await db.Scenes.OrderBy(s => s.StartSeconds).Select(s => s.StartSeconds).ToListAsync();
    }

    [Fact]
    public async Task TwoOverlappingScenesAddedAtOnce_KeepTheFirst()
    {
        var movieId = await SeedMovieAsync();

        var (first, second) = await RaceAsync(
            () => service.AddSceneAsync(movieId, 0, 100, "First"),
            () => service.AddSceneAsync(movieId, 50, 150, "Second"));

        Assert.True(first.Success);
        Assert.Equal("Overlaps \"First\".", second.ErrorMessage);
        Assert.Equal([0], await StartsAsync());
    }

    [Fact]
    public async Task ASceneMovedWhereAnotherIsBeingAdded_StaysWhereItIs()
    {
        var movieId = await SeedMovieAsync();
        var moved = (await service.AddSceneAsync(movieId, 300, 400, "Moved")).SceneId!.Value;

        var (first, second) = await RaceAsync(
            () => service.AddSceneAsync(movieId, 0, 100, "First"),
            () => service.UpdateSceneAsync(moved, 50, 150, "Moved"));

        Assert.True(first.Success);
        Assert.Equal("Overlaps \"First\".", second.ErrorMessage);
        Assert.Equal([0, 300], await StartsAsync());
    }

    [Fact]
    public async Task ChaptersImportedTwiceAtOnce_AreImportedOnce()
    {
        var movieId = await SeedMovieAsync();
        var path = Path.Combine(folder, "ABC-123.mp4");
        await File.WriteAllTextAsync(path, "");
        var library = Substitute.For<ITestLocalLibrary>();
        library.ResolveMovieFolderPathAsync("ABC-123", Arg.Any<CancellationToken>()).Returns(folder);
        var ffmpeg = Substitute.For<IFfmpegClient>();
        ffmpeg.ProbeAsync(path, Arg.Any<CancellationToken>())
            .Returns(new FfprobeMediaInfo { DurationSeconds = 900, ChapterCount = 2, Chapters = [new(0, 400, "A"), new(400, 900, "B")] });
        var import = new SceneChapterImportService(factory, library, ffmpeg, editLock, TimeProvider.System);

        var (first, second) = await RaceAsync(() => import.ImportFileChaptersAsync(movieId), () => import.ImportFileChaptersAsync(movieId));

        Assert.Equal(2, first.ImportedCount);
        Assert.Equal("This movie already has scenes.", second.ErrorMessage);
        Assert.Equal([0, 400], await StartsAsync());
    }

    [Fact]
    public async Task ASceneAddedWhileScenesAreRemovedFromTheFile_MovesWithTheOthers()
    {
        var movieId = await SeedMovieAsync();
        await service.AddSceneAsync(movieId, 500, 600, "Later");
        var path = Path.Combine(folder, "ABC-123.mp4");
        await File.WriteAllTextAsync(path, "shorter");
        // The file already lost 100-200, and its clips haven't moved yet.
        await factory.AddAsync(new PendingSceneRemoval
        {
            MovieId = movieId,
            FilePath = path,
            OriginalLength = "the original video".Length,
            NewLength = "shorter".Length,
            WorkJson = JsonSerializer.Serialize(new SceneRemovalWork([new SceneCut(new RemovalRange(100, 200), 100, 200)], 900, 800, [])),
        });
        var library = Substitute.For<ITestLocalLibrary>();
        library.ResolveMovieFolderPathAsync("ABC-123", Arg.Any<CancellationToken>()).Returns(folder);
        library.RefreshMediaInfoOnlyAsync(Arg.Any<int>(), Arg.Any<CancellationToken>()).Returns(new OperationResult(true, null));
        var finisher = new SceneRemovalFinisher(
            factory, library, StandIns.DefaultApexWindow(), StandIns.SceneMedia(), StandIns.HighlightMedia(), Substitute.For<IApexMediaService>(),
            Substitute.For<IClipTagSyncService>(), new ClipActorRefreshSignal(), editLock, library, Substitute.For<INfoSyncService>(), TestServices.MovieChangeNotifier(),
            TimeProvider.System, NullLogger<SceneRemovalFinisher>.Instance);

        await RaceAsync(() => service.AddSceneAsync(movieId, 400, 500, "First"), () => finisher.FinishAllAsync());

        Assert.Equal([300, 400], await StartsAsync());
    }
}
