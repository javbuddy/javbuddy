using Javbuddy.Services.Movies;
using Javbuddy.Models;
using Javbuddy.Services.Ffmpeg;
using Javbuddy.Services.Images;
using Javbuddy.Services.SceneMedia;
using Javbuddy.Tests.TestSupport;
using Microsoft.EntityFrameworkCore;
using NSubstitute;

namespace Javbuddy.Tests.Services.SceneMedia;

public sealed class ClipMediaGeneratorTests : IDisposable
{
    private static readonly SceneMediaWindow Window = new(10_000, 20_000);

    private readonly TestDbContextFactory factory = new();
    private readonly string root = Path.Combine(Path.GetTempPath(), "javbuddy-clipgen-" + Guid.NewGuid().ToString("N"));
    private readonly TempImageCache imageCache;
    private readonly ITestLocalLibrary localLibrary = Substitute.For<ITestLocalLibrary>();
    private readonly IFfmpegClient ffmpeg = Substitute.For<IFfmpegClient>();
    private readonly IImageCacheMaintenanceService maintenance = Substitute.For<IImageCacheMaintenanceService>();
    private readonly string videoPath;
    private readonly List<(string Kind, double At, double Duration, bool LeftEye)> calls = [];
    private int movieId;

    public ClipMediaGeneratorTests()
    {
        var folder = Path.Combine(root, "library", "ABC-123");
        Directory.CreateDirectory(folder);
        videoPath = Path.Combine(folder, "ABC-123.mp4");
        File.WriteAllText(videoPath, "");
        imageCache = new TempImageCache(Path.Combine(root, "cache"));
        localLibrary.ResolveMovieFolderPathAsync("ABC-123", Arg.Any<CancellationToken>()).Returns(folder);
        ffmpeg.ProbeAsync(videoPath, Arg.Any<CancellationToken>()).Returns(new FfprobeMediaInfo { DurationSeconds = 3600, Width = 1920, Height = 1080 });
        ffmpeg.ExtractStillWebpAsync(Arg.Any<string>(), Arg.Any<double>(), Arg.Any<EyeCrop>(), Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                calls.Add(("still", call.ArgAt<double>(1), 0, call.ArgAt<EyeCrop>(2) != EyeCrop.None));
                File.WriteAllText(call.ArgAt<string>(3), "still");
                return FfmpegRunResult.Ok();
            });
        ffmpeg.ExtractPreviewVideoAsync(Arg.Any<string>(), Arg.Any<double>(), Arg.Any<double>(), Arg.Any<EyeCrop>(), Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                calls.Add(("preview", call.ArgAt<double>(1), call.ArgAt<double>(2), call.ArgAt<EyeCrop>(3) != EyeCrop.None));
                File.WriteAllText(call.ArgAt<string>(4), "preview");
                return FfmpegRunResult.Ok();
            });
    }

    public void Dispose()
    {
        factory.Dispose();
        if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
    }

    private ClipMediaGenerator Create() => new(factory, localLibrary, ffmpeg, imageCache, maintenance, TimeProvider.System);

    private async Task SeedMovieAsync()
    {
        await using var db = await factory.CreateDbContextAsync();
        var movie = new Movie { Code = "ABC-123" };
        db.Movies.Add(movie);
        await db.SaveChangesAsync();
        movieId = movie.Id;
    }

    private async Task<List<CachedImage>> RowsAsync()
    {
        await using var db = await factory.CreateDbContextAsync();
        return await db.CachedImages.OrderBy(c => c.Variant).ToListAsync();
    }

    [Fact]
    public void EnabledVariants_FollowTheCacheMode()
    {
        var generator = Create();
        Assert.Equal([SceneMediaService.VariantThumb, SceneMediaService.VariantPreview], generator.EnabledVariants);

        imageCache.Settings = new ImageCacheSettings(ImageCacheMode.Thumbnails, null, null);
        Assert.Equal([SceneMediaService.VariantThumb], generator.EnabledVariants);

        imageCache.Settings = new ImageCacheSettings(ImageCacheMode.Disabled, null, null);
        Assert.Empty(generator.EnabledVariants);
    }

    [Fact]
    public async Task GenerateAsync_WritesBothVariantsStampedWithTheWindow()
    {
        await SeedMovieAsync();

        var outcome = await Create().GenerateAsync("scene", 5, movieId, 10, 20, Window, [], CancellationToken.None);

        Assert.Equal(new ClipGenerateOutcome(true, false), outcome);
        var rows = await RowsAsync();
        Assert.Equal(["preview", "thumb"], rows.Select(r => r.Variant));
        Assert.All(rows, r =>
        {
            Assert.Equal("scene", r.Role);
            Assert.Equal(5, r.Index);
            Assert.Equal("ABC-123", r.Code);
            Assert.Equal(10_000, r.SceneStartMs);
            Assert.Equal(20_000, r.SceneEndMs);
            Assert.True(File.Exists(((ILocalImageCache)imageCache).GetStoragePath(r)));
        });
        maintenance.Received(1).ReportWritten(Arg.Is<long>(n => n > 0));
    }

    [Fact]
    public async Task GenerateAsync_UnknownEnd_SamplesWithTheProbedDuration()
    {
        await SeedMovieAsync();

        await Create().GenerateAsync("highlight", 1, movieId, 100, null, new SceneMediaWindow(100_000, null), [], CancellationToken.None);

        var expected = SceneMediaService.SampleWindow(100, 3600);
        Assert.Contains(calls, c => c.Kind == "preview" && c.At == expected.PreviewAt && c.Duration == expected.PreviewSeconds);
    }

    [Fact]
    public async Task GenerateAsync_SideBySideVideo_UsesLeftEyeOnly()
    {
        await SeedMovieAsync();
        ffmpeg.ProbeAsync(videoPath, Arg.Any<CancellationToken>()).Returns(new FfprobeMediaInfo { DurationSeconds = 3600, Width = 3840, Height = 1080 });

        await Create().GenerateAsync("scene", 1, movieId, 10, 20, Window, [], CancellationToken.None);

        Assert.Equal(2, calls.Count);
        Assert.All(calls, c => Assert.True(c.LeftEye));
    }

    [Fact]
    public async Task GenerateAsync_TheVrFormat_PicksTheEye()
    {
        await SeedMovieAsync();

        await Create().GenerateAsync("scene", 1, movieId, 10, 20, Window with { Source = Window.Source with { VrType = "3D FTAB" } }, [], CancellationToken.None);

        await ffmpeg.Received(1).ExtractStillWebpAsync(videoPath, Arg.Any<double>(), EyeCrop.Top, Arg.Any<string>(), Arg.Any<CancellationToken>());
        await ffmpeg.Received(1).ExtractPreviewVideoAsync(videoPath, Arg.Any<double>(), Arg.Any<double>(), EyeCrop.Top, Arg.Any<string>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task GenerateAsync_RegularVideo_UsesTheWholeFrame()
    {
        await SeedMovieAsync();

        await Create().GenerateAsync("scene", 1, movieId, 10, 20, Window, [], CancellationToken.None);

        Assert.Equal(2, calls.Count);
        Assert.All(calls, c => Assert.False(c.LeftEye));
    }

    [Fact]
    public async Task GenerateAsync_CurrentRows_DoNothing()
    {
        await SeedMovieAsync();
        var generator = Create();
        await generator.GenerateAsync("scene", 1, movieId, 10, 20, Window, [], CancellationToken.None);
        var rows = await RowsAsync();
        calls.Clear();

        var outcome = await generator.GenerateAsync("scene", 1, movieId, 10, 20, Window, rows, CancellationToken.None);

        Assert.Equal(ClipGenerateOutcome.NothingToDo, outcome);
        Assert.Empty(calls);
    }

    [Fact]
    public async Task GenerateAsync_WindowChanged_RegeneratesOverTheSameStorageId()
    {
        await SeedMovieAsync();
        var generator = Create();
        await generator.GenerateAsync("scene", 1, movieId, 10, 20, Window, [], CancellationToken.None);
        var before = await RowsAsync();

        var outcome = await generator.GenerateAsync("scene", 1, movieId, 30, 40, new SceneMediaWindow(30_000, 40_000), before, CancellationToken.None);

        Assert.True(outcome.WroteAny);
        var after = await RowsAsync();
        Assert.Equal(before.Select(r => r.StorageId).Order(), after.Select(r => r.StorageId).Order());
        Assert.All(after, r => Assert.Equal(30_000, r.SceneStartMs));
    }

    [Fact]
    public async Task GenerateAsync_StampsOnlyThePreviewWithItsCodec()
    {
        await SeedMovieAsync();

        await Create().GenerateAsync("scene", 1, movieId, 10, 20, Window, [], CancellationToken.None);

        var rows = await RowsAsync();
        Assert.Equal(ClipMediaGenerator.PreviewCodec, rows.Single(r => r.Variant == SceneMediaService.VariantPreview).PreviewCodec);
        Assert.Null(rows.Single(r => r.Variant == SceneMediaService.VariantThumb).PreviewCodec);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("vp9")]
    public async Task GenerateAsync_PreviewFromAnotherCodec_RegeneratesOnlyThePreviewOverTheSameStorageId(string? oldCodec)
    {
        await SeedMovieAsync();
        var generator = Create();
        await generator.GenerateAsync("scene", 1, movieId, 10, 20, Window, [], CancellationToken.None);
        await using (var db = await factory.CreateDbContextAsync())
        {
            await db.CachedImages.Where(r => r.Variant == SceneMediaService.VariantPreview)
                .ExecuteUpdateAsync(s => s.SetProperty(r => r.PreviewCodec, oldCodec));
        }
        var before = await RowsAsync();
        Assert.False(generator.IsCurrent(before.Single(r => r.Variant == SceneMediaService.VariantPreview), Window));
        Assert.True(generator.IsCurrent(before.Single(r => r.Variant == SceneMediaService.VariantThumb), Window));
        calls.Clear();

        var outcome = await generator.GenerateAsync("scene", 1, movieId, 10, 20, Window, before, CancellationToken.None);

        Assert.True(outcome.WroteAny);
        Assert.Equal(["preview"], calls.Select(c => c.Kind));
        var after = await RowsAsync();
        Assert.Equal(before.Select(r => r.StorageId).Order(), after.Select(r => r.StorageId).Order());
        Assert.All(after, r => Assert.True(generator.IsCurrent(r, Window)));
    }

    [Fact]
    public async Task GenerateAsync_InThumbnailsMode_MakesNoPreview()
    {
        await SeedMovieAsync();
        imageCache.Settings = new ImageCacheSettings(ImageCacheMode.Thumbnails, null, null);

        await Create().GenerateAsync("scene", 1, movieId, 10, 20, Window, [], CancellationToken.None);

        Assert.Equal(["thumb"], (await RowsAsync()).Select(r => r.Variant));
        Assert.DoesNotContain(calls, c => c.Kind == "preview");
    }

    [Fact]
    public async Task GenerateAsync_ExpiredRow_IsRegenerated()
    {
        await SeedMovieAsync();
        var generator = Create();
        await generator.GenerateAsync("scene", 1, movieId, 10, 20, Window, [], CancellationToken.None);
        var rows = await RowsAsync();
        foreach (var row in rows) row.UpdatedAt = DateTime.UtcNow.AddHours(-5);
        imageCache.Settings = new ImageCacheSettings(ImageCacheMode.LocalMovies, TimeSpan.FromHours(1), null);
        calls.Clear();

        var outcome = await generator.GenerateAsync("scene", 1, movieId, 10, 20, Window, rows, CancellationToken.None);

        Assert.True(outcome.WroteAny);
        Assert.Equal(2, calls.Count);
    }

    [Fact]
    public async Task GenerateAsync_NoVideoFile_IsNotFound()
    {
        await SeedMovieAsync();
        File.Delete(videoPath);

        var outcome = await Create().GenerateAsync("scene", 1, movieId, 10, 20, Window, [], CancellationToken.None);

        Assert.Equal(ClipGenerateOutcome.NotFound, outcome);
        Assert.Empty(await RowsAsync());
    }

    [Fact]
    public async Task GenerateAsync_ProbeFails_Fails()
    {
        await SeedMovieAsync();
        ffmpeg.ProbeAsync(videoPath, Arg.Any<CancellationToken>()).Returns((FfprobeMediaInfo?)null);

        var outcome = await Create().GenerateAsync("scene", 1, movieId, 10, 20, Window, [], CancellationToken.None);

        Assert.Equal(ClipGenerateOutcome.Failed, outcome);
    }

    [Fact]
    public async Task GenerateAsync_OneVariantFails_StillWritesTheOtherAndReportsFailure()
    {
        await SeedMovieAsync();
        ffmpeg.ExtractPreviewVideoAsync(Arg.Any<string>(), Arg.Any<double>(), Arg.Any<double>(), Arg.Any<EyeCrop>(), Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(FfmpegRunResult.Failed("boom"));

        var outcome = await Create().GenerateAsync("scene", 1, movieId, 10, 20, Window, [], CancellationToken.None);

        Assert.Equal(new ClipGenerateOutcome(true, true), outcome);
        Assert.Equal(["thumb"], (await RowsAsync()).Select(r => r.Variant));
    }

    [Fact]
    public async Task GenerateAsync_EmptyOutputFile_CountsAsFailedAndLeavesNoTempFile()
    {
        await SeedMovieAsync();
        imageCache.Settings = new ImageCacheSettings(ImageCacheMode.Thumbnails, null, null);
        string? tempPath = null;
        ffmpeg.ExtractStillWebpAsync(Arg.Any<string>(), Arg.Any<double>(), Arg.Any<EyeCrop>(), Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                tempPath = call.ArgAt<string>(3);
                File.WriteAllText(tempPath, "");
                return FfmpegRunResult.Ok();
            });

        var outcome = await Create().GenerateAsync("scene", 1, movieId, 10, 20, Window, [], CancellationToken.None);

        Assert.Equal(ClipGenerateOutcome.Failed, outcome);
        Assert.NotNull(tempPath); // ffmpeg was asked to write somewhere
        Assert.False(File.Exists(tempPath));
        maintenance.DidNotReceive().ReportWritten(Arg.Any<long>());
    }

    private async Task<ClipMediaSource> SeedVersionsAsync(string primary)
    {
        await using var db = await factory.CreateDbContextAsync();
        var movie = await db.Movies.Include(m => m.MovieFiles).SingleAsync(m => m.Id == movieId);
        if (movie.MovieFiles.Count == 0)
        {
            foreach (var name in new[] { "ABC-123.mp4", "ABC-123-RIFE.mp4" })
            {
                movie.MovieFiles.Add(new MovieFile { FileName = name, DurationSeconds = 3600, Width = 1920, Height = 1080 });
            }
        }
        foreach (var file in movie.MovieFiles) file.IsPrimary = file.FileName == primary;
        await db.SaveChangesAsync();
        return ClipMediaSource.From(movie.MovieFiles);
    }

    [Fact]
    public async Task IsCurrent_MediaFromAnotherMainFile_IsStale()
    {
        await SeedMovieAsync();
        var original = Window with { Source = await SeedVersionsAsync("ABC-123.mp4") };
        var generator = Create();
        await generator.GenerateAsync("scene", 1, movieId, 10, 20, original, [], CancellationToken.None);
        var rows = await RowsAsync();

        var switched = Window with { Source = await SeedVersionsAsync("ABC-123-RIFE.mp4") };

        Assert.All(rows, r => Assert.Equal(original.Source.Key, r.SourceIdentity));
        Assert.All(rows, r => Assert.True(generator.IsCurrent(r, original)));
        Assert.All(rows, r => Assert.False(generator.IsCurrent(r, switched)));
    }

    [Fact]
    public async Task GenerateAsync_MainFileMissing_DoesNotSampleAnotherVideoInTheFolder()
    {
        await SeedMovieAsync();
        var window = Window with { Source = await SeedVersionsAsync("ABC-123-RIFE.mp4") }; // not on disk

        var outcome = await Create().GenerateAsync("scene", 1, movieId, 10, 20, window, [], CancellationToken.None);

        Assert.Equal(ClipGenerateOutcome.NotFound, outcome);
        Assert.Empty(calls);
    }

    [Fact]
    public async Task DeleteAsync_RemovesRowsAndFilesOfThatClipOnly()
    {
        await SeedMovieAsync();
        var generator = Create();
        await generator.GenerateAsync("scene", 1, movieId, 10, 20, Window, [], CancellationToken.None);
        await generator.GenerateAsync("scene", 2, movieId, 10, 20, Window, [], CancellationToken.None);
        var doomed = (await RowsAsync()).Where(r => r.Index == 1).ToList();

        await generator.DeleteAsync("scene", 1, CancellationToken.None);

        var remaining = await RowsAsync();
        Assert.All(remaining, r => Assert.Equal(2, r.Index));
        Assert.Equal(2, remaining.Count);
        Assert.All(doomed, r => Assert.False(File.Exists(((ILocalImageCache)imageCache).GetStoragePath(r))));
    }

    [Fact]
    public async Task GenerateAsync_CancelledEncode_LeavesNoTempFile()
    {
        await SeedMovieAsync();
        ffmpeg.ExtractPreviewVideoAsync(Arg.Any<string>(), Arg.Any<double>(), Arg.Any<double>(), Arg.Any<EyeCrop>(), Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns<FfmpegRunResult>(call =>
            {
                File.WriteAllText(call.ArgAt<string>(4), "half a video");
                throw new OperationCanceledException();
            });

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            Create().GenerateAsync("scene", 5, movieId, 10, 20, Window, [], CancellationToken.None));

        // Only the still, finished before the preview was cancelled.
        var still = Assert.Single(await RowsAsync());
        Assert.Equal(SceneMediaService.VariantThumb, still.Variant);
        Assert.Equal([((ILocalImageCache)imageCache).GetStoragePath(still)], Directory.EnumerateFiles(imageCache.RootPath, "*", SearchOption.AllDirectories));
    }

    // The drive went offline while ffmpeg read the file.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task GenerateAsync_TheFileGoesAwayMeanwhile_CountsAsNotFound(bool whileProbing)
    {
        await SeedMovieAsync();
        if (whileProbing)
        {
            ffmpeg.ProbeAsync(videoPath, Arg.Any<CancellationToken>()).Returns(_ =>
            {
                File.Delete(videoPath);
                return (FfprobeMediaInfo?)null;
            });
        }
        else
        {
            ffmpeg.ExtractPreviewVideoAsync(Arg.Any<string>(), Arg.Any<double>(), Arg.Any<double>(), Arg.Any<EyeCrop>(), Arg.Any<string>(), Arg.Any<CancellationToken>())
                .Returns(_ =>
                {
                    File.Delete(videoPath);
                    return FfmpegRunResult.Failed("Input/output error");
                });
        }

        var outcome = await Create().GenerateAsync("scene", 1, movieId, 10, 20, Window, [], CancellationToken.None);

        Assert.Equal(new ClipGenerateOutcome(WroteAny: !whileProbing, FailedAny: true, FileNotFound: true), outcome);
    }
}
