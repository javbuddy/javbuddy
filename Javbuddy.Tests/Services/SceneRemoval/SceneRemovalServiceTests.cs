using System.Text.Json;
using Javbuddy.Models;
using Javbuddy.Services.Common;
using Javbuddy.Services.Ffmpeg;
using Javbuddy.Services.Movies;
using Javbuddy.Services.Nfo;
using Javbuddy.Services.SceneMedia;
using Javbuddy.Services.SceneRemoval;
using Javbuddy.Services.Scenes;
using Javbuddy.Services.VideoRepair;
using Javbuddy.Tests.TestSupport;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;

namespace Javbuddy.Tests.Services.SceneRemoval;

/// <summary>Removing scenes end to end through the real job tracker, file replacement and database, with ffmpeg faked: a
/// keyframe every 10 s, a frame every second and none out of order.</summary>
public sealed class SceneRemovalServiceTests : IDisposable
{
    private const double Duration = 1000;

    private readonly AfterRemovalIsRecorded afterRecorded = new();
    private readonly TestDbContextFactory factory;
    private readonly string folder = Directory.CreateTempSubdirectory("javbuddy-tests-").FullName;
    private readonly ITestLocalLibrary localLibrary = Substitute.For<ITestLocalLibrary>();
    private readonly IFfmpegClient ffmpeg = Substitute.For<IFfmpegClient>();
    private readonly INfoSyncService nfoSync = Substitute.For<INfoSyncService>();
    private readonly ISceneMediaService sceneMedia = StandIns.SceneMedia();
    private readonly VideoRepairJobTracker tracker;
    private readonly string videoPath;
    private ISceneRemovalFinisher? finisherOverride;
    private FfmpegCutRequest? cut;
    private double? frozenFrom;
    private double seeksLateBy;
    private double newFileStartsAt;
    private int extraVideoTracks;

    public SceneRemovalServiceTests()
    {
        factory = new TestDbContextFactory(afterRecorded);
        tracker = TestServices.VideoRepairJobTracker(jobRunner: TestServices.BackgroundJobRunnerFor<ISceneRemovalService>(CreateService));
        videoPath = Path.Combine(folder, "ABC-123.mp4");
        File.WriteAllText(videoPath, "the original video");
        localLibrary.ResolveMovieFolderPathAsync("ABC-123", Arg.Any<CancellationToken>()).Returns(folder);
        localLibrary.RefreshMediaInfoOnlyAsync(Arg.Any<int>(), Arg.Any<CancellationToken>()).Returns(new OperationResult(true, null));

        ffmpeg.ProbeAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(call => new FfprobeMediaInfo
        {
            DurationSeconds = call.ArgAt<string>(0).Contains(MovieVersionParser.RepairStagingMarker)
                ? cut!.Keep.Sum(k => Math.Min(k.End, Duration) - k.Start)
                : Duration,
            VideoStreamCount = 1 + extraVideoTracks,
        });
        ffmpeg.ProbeShownFrameTimesAsync(Arg.Any<string>(), Arg.Any<FfprobeMediaInfo>(), Arg.Any<double>(), Arg.Any<double>(), Arg.Any<CancellationToken>())
            .Returns([1, 2, 3]);
        ffmpeg.ProbeVideoPacketsAsync(Arg.Any<string>(), Arg.Any<FfprobeMediaInfo>(), Arg.Any<double>(), Arg.Any<double>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                var from = (int)(Math.Floor((call.ArgAt<double>(2) + seeksLateBy) / 10) * 10);
                var to = (int)Math.Ceiling(call.ArgAt<double>(3));
                return Enumerable.Range(from, Math.Max(to - from, 0)).Select(t => new VideoPacket(t, t % 10 == 0)).ToList();
            });
        ffmpeg.CutAsync(Arg.Any<FfmpegCutRequest>(), Arg.Any<IProgress<FfmpegProgress>?>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                cut = call.ArgAt<FfmpegCutRequest>(0);
                File.WriteAllText(cut.OutputPath, "shorter");
                return FfmpegRunResult.Ok();
            });
        ffmpeg.DecodeFrameTimesAsync(Arg.Any<string>(), Arg.Any<double>(), Arg.Any<double>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                var (from, to) = (call.ArgAt<double>(1), call.ArgAt<double>(2));
                return Enumerable.Range(0, (int)((to - from) * 10)).Select(i => from + (i / 10.0)).Where(t => t < (frozenFrom ?? to) && (t >= newFileStartsAt || !call.ArgAt<string>(0).Contains(MovieVersionParser.RepairStagingMarker))).ToList();
            });
    }

    public void Dispose()
    {
        factory.Dispose();
        Directory.Delete(folder, recursive: true);
    }

    /// <summary>Runs something once the pending removal is saved, which is just before the file is swapped.</summary>
    private sealed class AfterRemovalIsRecorded : SaveChangesInterceptor
    {
        public Action? Do { get; set; }

        public override ValueTask<int> SavedChangesAsync(SaveChangesCompletedEventData eventData, int result, CancellationToken cancellationToken = default)
        {
            if (Do is { } run && eventData.Context!.ChangeTracker.Entries<PendingSceneRemoval>().Any()) run();
            return ValueTask.FromResult(result);
        }
    }

    private SceneRemovalFinisher CreateFinisher() => new(
        factory, localLibrary, StandIns.DefaultApexWindow(), sceneMedia, StandIns.HighlightMedia(), Substitute.For<IApexMediaService>(),
        Substitute.For<IClipTagSyncService>(), new ClipActorRefreshSignal(), new SceneEditLock(), localLibrary, nfoSync, TestServices.MovieChangeNotifier(),
        TimeProvider.System, NullLogger<SceneRemovalFinisher>.Instance);

    private SceneRemovalService CreateService() => new(
        factory, localLibrary, ffmpeg, tracker, finisherOverride ?? CreateFinisher(), TestServices.LibraryStagingJournal(), NullLogger<SceneRemovalService>.Instance);

    // Scenes at 0-100, 100-205, 205-600 and 600-900; the rest is outside any scene.
    private async Task<int> SeedAsync(Action<Movie>? change = null)
    {
        await using var db = await factory.CreateDbContextAsync();
        var movie = new Movie { Code = "ABC-123", MediaDurationSeconds = Duration };
        movie.MovieFiles.Add(new MovieFile { FileName = "ABC-123.mp4", IsPrimary = true });
        movie.Scenes.Add(new Scene { StartSeconds = 0, Title = "One" });
        movie.Scenes.Add(new Scene { StartSeconds = 100, Title = "Two" });
        movie.Scenes.Add(new Scene { StartSeconds = 205, Title = "Three" });
        movie.Scenes.Add(new Scene { StartSeconds = 600, EndSeconds = 900, Title = "Four" });
        movie.Highlights.Add(new MovieHighlight { StartSeconds = 120, EndSeconds = 130, Title = "Gone" });
        movie.Highlights.Add(new MovieHighlight { StartSeconds = 190, EndSeconds = 230, Title = "Shortened" });
        movie.Highlights.Add(new MovieHighlight { StartSeconds = 300, EndSeconds = 320, Title = "Moved" });
        movie.Apexes.Add(new MovieApex { Seconds = 50 });
        movie.Apexes.Add(new MovieApex { Seconds = 150 });
        movie.Apexes.Add(new MovieApex { Seconds = 305 });
        change?.Invoke(movie);
        db.Movies.Add(movie);
        await db.SaveChangesAsync();
        return movie.Id;
    }

    private async Task<VideoRepairResult> RemoveAsync(int movieId, params string[] titles)
    {
        var service = CreateService();
        var overview = await service.GetOverviewAsync(movieId);
        Assert.Null(overview.ErrorMessage);
        var job = await service.StartAsync(movieId, [.. overview.Parts.Where(p => titles.Contains(p.Title))]);
        return await job.Task!;
    }

    private async Task<(string[] Scenes, string[] Highlights, double[] Apexes, int Pending)> StateAsync(int movieId)
    {
        await using var db = await factory.CreateDbContextAsync();
        return (
            [.. (await db.Scenes.Where(s => s.MovieId == movieId).OrderBy(s => s.StartSeconds).ToListAsync()).Select(s => FormattableString.Invariant($"{s.Title} {s.StartSeconds:0.#}-{s.EndSeconds:0.#}"))],
            [.. (await db.MovieHighlights.Where(h => h.MovieId == movieId).OrderBy(h => h.StartSeconds).ToListAsync()).Select(h => FormattableString.Invariant($"{h.Title} {h.StartSeconds:0.#}-{h.EndSeconds:0.#}"))],
            [.. await db.MovieApexes.Where(a => a.MovieId == movieId).OrderBy(a => a.Seconds).Select(a => a.Seconds).ToListAsync()],
            await db.PendingSceneRemovals.CountAsync());
    }

    private static readonly string[] UntouchedScenes = ["One 0-", "Two 100-", "Three 205-", "Four 600-900"];

    private async Task AssertNothingChangedAsync(int movieId)
    {
        Assert.Equal("the original video", File.ReadAllText(videoPath));
        var state = await StateAsync(movieId);
        Assert.Equal(UntouchedScenes, state.Scenes);
        Assert.Equal([50, 150, 305], state.Apexes);
        Assert.Equal(0, state.Pending);
        Assert.DoesNotContain(Directory.GetFiles(folder), f => f.Contains(VideoFileReplacer.BackupInfix) || f.Contains(MovieVersionParser.RepairStagingMarker));
    }

    [Fact]
    public async Task Overview_ListsScenesAndFootageOutsideThem()
    {
        var overview = await CreateService().GetOverviewAsync(await SeedAsync());

        Assert.Equal(["One", "Two", "Three", "Four", "No scene"], overview.Parts.Select(p => p.Title));
        Assert.Equal((900, 1000), (overview.Parts[^1].StartSeconds, overview.Parts[^1].EndSeconds));
    }

    [Fact]
    public async Task Overview_OffersToKeepScenesByWhatTheyHave()
    {
        var movieId = await SeedAsync(m =>
        {
            var (hana, sora) = (new MovieActor { Actor = new Actor { FirstName = "Hana" } }, new MovieActor { Actor = new Actor { FirstName = "Sora" } });
            m.MovieActors.Add(hana);
            m.MovieActors.Add(sora);
            m.Scenes.First().SceneActors.Add(new SceneActor { MovieActor = hana });
            m.Highlights.Single(h => h.Title == "Moved").HighlightActors.Add(new HighlightActor { MovieActor = sora });
            m.Highlights.Single(h => h.Title == "Moved").HighlightTags.Add(new HighlightTag { Tag = new Tag { Name = "Outdoor" } });
            m.Apexes.First().IsFavorite = true;
        });

        var overview = await CreateService().GetOverviewAsync(movieId);

        var titles = overview.Parts.Where(p => !p.IsGap).ToDictionary(p => p.SceneId!.Value, p => p.Title);
        Assert.Equal(
            ["Hana: One", "Sora: Three", "Favorites: One", "With highlights or apexes: One, Three, Two", "Outdoor: Three"],
            overview.Keep.Choices.Select(c => $"{c.Label}: {string.Join(", ", c.SceneIds.Select(id => titles[id]).Order())}"));
    }

    [Fact]
    public async Task Overview_CountsTheTagsASceneInheritsFromTheMovie()
    {
        var movieId = await SeedAsync(m =>
        {
            var night = new Tag { Name = "Night" };
            m.MovieTags.Add(new MovieTag { Tag = night, IsExplicit = true, PropagatesDown = true });
            m.Scenes.First().SceneTags.Add(new SceneTag { Tag = night });
        });

        var overview = await CreateService().GetOverviewAsync(movieId);

        // Every scene has it, so there is nothing to choose; going by the scene's own tag alone, the others would be removed.
        Assert.DoesNotContain(overview.Keep.Choices, c => c.Label == "Night");
    }

    [Fact]
    public async Task Overview_ApexPastTheEndOfTheFile_CountsForTheLastScene()
    {
        var movieId = await SeedAsync(m =>
        {
            m.Scenes.Last().EndSeconds = null;
            m.Apexes.Add(new MovieApex { Seconds = 100000, IsFavorite = true });
        });

        var overview = await CreateService().GetOverviewAsync(movieId);

        var favorites = overview.Keep.Choices.Single(c => c.Kind == SceneKeepKind.Favorites);
        Assert.Equal([overview.Parts.Last(p => !p.IsGap).SceneId!.Value], favorites.SceneIds);
    }

    [Fact]
    public async Task Remove_CutsTheFile_AndMovesEverythingAfterIt()
    {
        var movieId = await SeedAsync();
        var subtitle = Path.Combine(folder, "ABC-123.en.srt");
        File.WriteAllText(subtitle, "1\n00:02:00,000 --> 00:02:02,000\nGone\n\n2\n00:05:00,000 --> 00:05:02,000\nStays\n");

        var result = await RemoveAsync(movieId, "Two");

        Assert.True(result.Success, result.ErrorMessage);
        Assert.Equal("shorter", File.ReadAllText(videoPath));
        // The keyframe at least a second before 205 is at 200, so 100 s go and 5 s of "Two" stay.
        Assert.Equal([(0, 100), (200, 1_000_000)], cut!.Keep);
        var state = await StateAsync(movieId);
        Assert.Equal(["One 0-100", "Three 105-", "Four 500-800"], state.Scenes);
        Assert.Equal(["Shortened 105-130", "Moved 200-220"], state.Highlights);
        Assert.Equal([50, 205], state.Apexes);
        Assert.Equal(0, state.Pending);
        Assert.Equal("1\n00:03:20,000 --> 00:03:22,000\nStays\n", File.ReadAllText(subtitle));
        Assert.Equal([subtitle, videoPath], Directory.GetFiles(folder).Order());
        await localLibrary.Received(1).RefreshMediaInfoOnlyAsync(movieId, Arg.Any<CancellationToken>());
        await sceneMedia.Received(1).DeleteForSceneAsync(Arg.Any<int>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Remove_AnotherFileTookItsPlaceWhileCutting_KeepsThatOneAndTheClips()
    {
        var movieId = await SeedAsync();
        ffmpeg.CutAsync(Arg.Any<FfmpegCutRequest>(), Arg.Any<IProgress<FfmpegProgress>?>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                cut = call.ArgAt<FfmpegCutRequest>(0);
                File.WriteAllText(cut.OutputPath, "shorter");
                File.WriteAllText(videoPath, "a better copy of the video");
                return FfmpegRunResult.Ok();
            });

        var result = await RemoveAsync(movieId, "Two");

        Assert.False(result.Success);
        Assert.Contains("nothing was replaced", result.ErrorMessage);
        Assert.Equal("a better copy of the video", File.ReadAllText(videoPath));
        var state = await StateAsync(movieId);
        Assert.Equal(UntouchedScenes, state.Scenes);
        Assert.Equal(0, state.Pending);
        Assert.Equal([videoPath], Directory.GetFiles(folder));
    }

    [Fact]
    public async Task Overview_SymbolicLink_SaysWhyScenesCantBeRemoved()
    {
        if (OperatingSystem.IsWindows()) return;
        var movieId = await SeedAsync();
        var stored = Path.Combine(folder, "stored.bin");
        File.Move(videoPath, stored);
        File.CreateSymbolicLink(videoPath, stored);

        Assert.Contains("is a symbolic link", (await CreateService().GetOverviewAsync(movieId)).ErrorMessage);
    }

    [Fact]
    public async Task Remove_KeepsTheSubtitlesPermissions()
    {
        if (OperatingSystem.IsWindows()) return;
        const UnixFileMode shared = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead | UnixFileMode.GroupWrite;
        var movieId = await SeedAsync();
        var subtitle = Path.Combine(folder, "ABC-123.en.srt");
        File.WriteAllText(subtitle, "1\n00:05:00,000 --> 00:05:02,000\nStays\n");
        File.SetUnixFileMode(subtitle, shared);

        Assert.True((await RemoveAsync(movieId, "Two")).Success);

        Assert.Equal("1\n00:03:20,000 --> 00:03:22,000\nStays\n", File.ReadAllText(subtitle));
        Assert.Equal(shared, File.GetUnixFileMode(subtitle));
    }

    [Fact]
    public async Task Remove_KeepsWhoWasInTheRemovedClips_InTheWatchHistory()
    {
        var movieId = await SeedAsync(m =>
        {
            var (hana, sora) = (new MovieActor { Actor = new Actor { FirstName = "Hana" } }, new MovieActor { Actor = new Actor { FirstName = "Sora" } });
            m.MovieActors.Add(hana);
            m.MovieActors.Add(sora);
            var two = m.Scenes.Single(s => s.Title == "Two");
            two.SceneActors.Add(new SceneActor { MovieActor = hana });
            MoviePlayback Played(PlaybackKind kind) => new() { MovieCode = m.Code, Kind = kind, SecondsPlayed = 60 };
            var (scene, highlight, apex, kept) = (Played(PlaybackKind.Scene), Played(PlaybackKind.Highlight), Played(PlaybackKind.Apex), Played(PlaybackKind.Scene));
            scene.Scene = two;
            highlight.Highlight = m.Highlights.Single(h => h.Title == "Gone");
            apex.Apexes.Add(new MoviePlaybackApex { Apex = m.Apexes.Single(a => a.Seconds == 150) });
            kept.Scene = m.Scenes.Single(s => s.Title == "Three");
            foreach (var playback in new[] { scene, highlight, apex, kept }) m.Playbacks.Add(playback);
        });

        Assert.True((await RemoveAsync(movieId, "Two")).Success);

        await using var db = await factory.CreateDbContextAsync();
        var playbacks = await db.MoviePlaybacks.Include(p => p.Actors).ThenInclude(a => a.Actor).ToListAsync();
        Assert.All(playbacks.Where(p => p.SceneId is null), p => Assert.Equal((true, "Hana"), (p.ClipDetailsKept, Assert.Single(p.Actors).Actor.FirstName)));
        var untouched = Assert.Single(playbacks, p => p.SceneId is not null);
        Assert.False(untouched.ClipDetailsKept);
        Assert.Empty(untouched.Actors);
    }

    [Fact]
    public async Task Remove_RecordsWhatItSaved()
    {
        var movieId = await SeedAsync();

        // From the start of Four to the end of the file: 300 s of scene and 100 s outside any.
        Assert.True((await RemoveAsync(movieId, "Two", "Four", "No scene")).Success);

        await using var db = await factory.CreateDbContextAsync();
        var saved = await db.CompletedSceneRemovals.SingleAsync();
        Assert.Equal((movieId, "the original video".Length, "shorter".Length), (saved.MovieId, saved.OriginalBytes, saved.NewBytes));
        Assert.Equal((1000, 500, 400), (saved.OriginalDurationSeconds, saved.NewDurationSeconds, saved.RemovedSceneSeconds));
        Assert.Equal((2, 1, 1), (saved.RemovedScenes, saved.RemovedHighlights, saved.RemovedApexes));
    }

    [Fact]
    public async Task Remove_GivesTheMovieAndItsNfoTheNewRuntime()
    {
        var movieId = await SeedAsync(m => m.MetaRuntimeMinutes = 17);

        Assert.True((await RemoveAsync(movieId, "Three")).Success);

        // 1000 s without the 385 s between the cut at 205 and the keyframe at 590.
        await using var db = await factory.CreateDbContextAsync();
        Assert.Equal(10, (await db.Movies.SingleAsync()).MetaRuntimeMinutes);
        await nfoSync.Received(1).SyncRuntimeToNfoAsync(movieId, 10, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Remove_NfoCantBeWritten_StillFinishes_AndRecordsTheDifference()
    {
        var movieId = await SeedAsync(m => m.MetaRuntimeMinutes = 17);
        nfoSync.SyncRuntimeToNfoAsync(movieId, Arg.Any<int>(), Arg.Any<CancellationToken>()).Returns<bool>(_ => throw new IOException("share is gone"));

        Assert.True((await RemoveAsync(movieId, "Three")).Success);

        Assert.Equal(0, (await StateAsync(movieId)).Pending);
        await nfoSync.Received(1).CheckMovieNfoConflictAsync(movieId, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Remove_MovieWithoutARuntime_GetsNone_ButItsNfoIsUpdated()
    {
        var movieId = await SeedAsync();

        Assert.True((await RemoveAsync(movieId, "Three")).Success);

        await using var db = await factory.CreateDbContextAsync();
        Assert.Null((await db.Movies.SingleAsync()).MetaRuntimeMinutes);
        await nfoSync.Received(1).SyncRuntimeToNfoAsync(movieId, 10, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Remove_SeekLandingOnTheNextKeyframe_LooksFurtherBack()
    {
        var movieId = await SeedAsync();
        // As ffmpeg does in an mp4 with frames out of order: asked for 204, it starts at 210.
        seeksLateBy = 8;

        var result = await RemoveAsync(movieId, "Two");

        Assert.True(result.Success, result.ErrorMessage);
        Assert.Equal([(0, 100), (200, 1_000_000)], cut!.Keep);
    }

    [Fact]
    public async Task Remove_StartAndEnd_ClosesUpBothSides()
    {
        var movieId = await SeedAsync();

        var result = await RemoveAsync(movieId, "One", "Four", "No scene");

        Assert.True(result.Success, result.ErrorMessage);
        Assert.Equal([(90, 600)], cut!.Keep);
        Assert.Equal(["Two 10-", "Three 115-510"], (await StateAsync(movieId)).Scenes);
    }

    [Fact]
    public async Task Remove_AFrozenCut_KeepsTheOriginal()
    {
        var movieId = await SeedAsync();
        frozenFrom = 100;

        var result = await RemoveAsync(movieId, "Two");

        Assert.False(result.Success);
        Assert.Contains("doesn't play cleanly", result.ErrorMessage);
        await AssertNothingChangedAsync(movieId);
    }

    [Fact]
    public async Task Remove_NewFileStartsLater_KeepsTheOriginal()
    {
        var movieId = await SeedAsync();
        newFileStartsAt = 0.7;

        var result = await RemoveAsync(movieId, "Two");

        Assert.Contains("doesn't start with the same frame", result.ErrorMessage);
        await AssertNothingChangedAsync(movieId);
    }

    [Fact]
    public async Task Remove_LastSceneWithoutEnd_GoesEvenWhenTheMovieHasNoStoredDuration()
    {
        var movieId = await SeedAsync(m =>
        {
            m.MediaDurationSeconds = null;
            m.Scenes.Single(s => s.Title == "Four").EndSeconds = null;
        });

        Assert.True((await RemoveAsync(movieId, "Four")).Success);

        Assert.Equal(["One 0-", "Two 100-", "Three 205-600"], (await StateAsync(movieId)).Scenes);
    }

    [Theory]
    [InlineData(false)] // the file can't be seen right now
    [InlineData(true)]
    public async Task Remove_CantFinishAfterTheSwap_SaysTheTimesAreStillOld_AndFinishesLater(bool throws)
    {
        var movieId = await SeedAsync();
        var finisher = Substitute.For<ISceneRemovalFinisher>();
        // The first call is about an earlier removal.
        finisher.FinishAsync(movieId, Arg.Any<CancellationToken>()).Returns(_ => true, _ => throws ? throw new IOException("database is locked") : false);
        finisherOverride = finisher;

        var result = await RemoveAsync(movieId, "Two");

        Assert.False(result.Success);
        Assert.Contains("couldn't be updated yet", result.ErrorMessage);
        Assert.Equal("shorter", File.ReadAllText(videoPath));
        var state = await StateAsync(movieId);
        Assert.Equal(1, state.Pending);
        Assert.Equal(UntouchedScenes, state.Scenes);
        Assert.Equal(0, await CreateFinisher().FinishAllAsync());
        Assert.Equal(["One 0-100", "Three 105-", "Four 500-800"], (await StateAsync(movieId)).Scenes);
    }

    [Fact]
    public async Task Remove_FfmpegFails_KeepsTheOriginal()
    {
        var movieId = await SeedAsync();
        ffmpeg.CutAsync(Arg.Any<FfmpegCutRequest>(), Arg.Any<IProgress<FfmpegProgress>?>(), Arg.Any<CancellationToken>()).Returns(FfmpegRunResult.Failed("broken"));

        Assert.Equal("broken", (await RemoveAsync(movieId, "Two")).ErrorMessage);
        await AssertNothingChangedAsync(movieId);
    }

    [Fact]
    public async Task Remove_UnreadableSubtitle_KeepsTheOriginal()
    {
        var movieId = await SeedAsync();
        File.WriteAllText(Path.Combine(folder, "ABC-123.a.srt"), "1\n00:05:00,000 --> 00:05:02,000\nStays\n");
        // A dangling link is listed but can't be read.
        File.CreateSymbolicLink(Path.Combine(folder, "ABC-123.b.srt"), Path.Combine(folder, "missing"));

        Assert.False((await RemoveAsync(movieId, "Two")).Success);
        await AssertNothingChangedAsync(movieId);
    }

    [Fact]
    public async Task Remove_CancelledWhileCutting_KeepsTheOriginal()
    {
        var movieId = await SeedAsync();
        ffmpeg.CutAsync(Arg.Any<FfmpegCutRequest>(), Arg.Any<IProgress<FfmpegProgress>?>(), Arg.Any<CancellationToken>())
            .Returns<FfmpegRunResult>(call =>
            {
                File.WriteAllText(call.ArgAt<FfmpegCutRequest>(0).OutputPath, "half");
                tracker.Cancel(movieId);
                call.ArgAt<CancellationToken>(2).ThrowIfCancellationRequested();
                throw new InvalidOperationException("the cut must be told that the job was cancelled");
            });

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => RemoveAsync(movieId, "Two"));

        await AssertNothingChangedAsync(movieId);
        Assert.Equal([videoPath], Directory.GetFiles(folder));
    }

    /// <summary>Left behind, the recorded removal could move the clips of a file that was never cut.</summary>
    [Fact]
    public async Task Remove_CancelledOnceItIsRecorded_KeepsTheOriginal_AndForgetsTheRemoval()
    {
        var movieId = await SeedAsync();
        const string text = "1\n00:05:00,000 --> 00:05:02,000\nStays\n";
        var subtitle = Path.Combine(folder, "ABC-123.en.srt");
        File.WriteAllText(subtitle, text);
        var pendingWhenCancelled = 0;
        afterRecorded.Do = () =>
        {
            pendingWhenCancelled++;
            tracker.Cancel(movieId);
        };

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => RemoveAsync(movieId, "Two"));

        Assert.Equal(1, pendingWhenCancelled);
        await AssertNothingChangedAsync(movieId);
        Assert.Equal(text, File.ReadAllText(subtitle));
        Assert.Equal([subtitle, videoPath], Directory.GetFiles(folder).Order());
    }

    [Fact]
    public async Task Remove_CleaningUpAfterAFailureFails_SaysWhatWentWrong_AndCleansUpLater()
    {
        var movieId = await SeedAsync();
        var subtitle = Path.Combine(folder, "ABC-123.en.srt");
        File.WriteAllText(subtitle, "1\n00:05:00,000 --> 00:05:02,000\nStays\n");
        // Once the retimed subtitles' names are recorded: the subtitle can't be read any more.
        afterRecorded.Do = () => File.Delete(subtitle);
        var finisher = Substitute.For<ISceneRemovalFinisher>();
        finisher.FinishAsync(movieId, Arg.Any<CancellationToken>()).Returns(_ => true, _ => throw new IOException("database is locked"));
        finisherOverride = finisher;

        var result = await RemoveAsync(movieId, "Two");

        Assert.False(result.Success);
        Assert.StartsWith("Replacing the video file failed", result.ErrorMessage);
        Assert.Equal("the original video", File.ReadAllText(videoPath));
        Assert.Equal(1, (await StateAsync(movieId)).Pending);

        Assert.Equal(0, await CreateFinisher().FinishAllAsync());
        await AssertNothingChangedAsync(movieId);
    }

    [Fact]
    public async Task Remove_NoKeyframeInside_SaysSo()
    {
        var movieId = await SeedAsync(m => m.Scenes.Add(new Scene { StartSeconds = 910.5, EndSeconds = 919, Title = "Short" }));

        var result = await RemoveAsync(movieId, "Short");

        Assert.Contains("too short to cut", result.ErrorMessage);
        Assert.Equal("the original video", File.ReadAllText(videoPath));
    }

    [Fact]
    public async Task Start_RefusesAnEmptyFullOrOutdatedSelection()
    {
        var service = CreateService();
        var movieId = await SeedAsync();
        var parts = (await service.GetOverviewAsync(movieId)).Parts;

        await Assert.ThrowsAsync<InvalidOperationException>(() => service.StartAsync(movieId, []));
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.StartAsync(movieId, parts));
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.StartAsync(movieId, [parts[1] with { EndSeconds = 150 }]));
        await AssertNothingChangedAsync(movieId);
    }

    [Theory]
    [InlineData("versions")]
    [InlineData("unscanned version")]
    [InlineData("no scenes")]
    [InlineData("two video tracks")]
    public async Task Overview_SaysWhyScenesCantBeRemoved(string why)
    {
        var movieId = await SeedAsync(m =>
        {
            if (why == "versions") m.MovieFiles.Add(new MovieFile { FileName = "ABC-123-4K.mp4", VersionTag = "4K" });
            if (why == "no scenes") m.Scenes.Clear();
        });
        if (why == "two video tracks") extraVideoTracks = 1;
        if (why == "unscanned version") File.WriteAllText(Path.Combine(folder, "ABC-123-4K.mp4"), "");

        var overview = await CreateService().GetOverviewAsync(movieId);

        Assert.NotNull(overview.ErrorMessage);
        Assert.Empty(overview.Parts);
        Assert.Equal(why.Contains("version"), overview.ErrorMessage.Contains("several versions"));
    }

    [Theory]
    [InlineData(new[] { 0.0, 3, 1, 2, 6, 4, 5, 9, 7, 8 }, true)]
    [InlineData(new[] { 0.0, 1, 2, 3, 4, 5, 6, 7, 8, 9 }, false)] // no B-frames
    [InlineData(new[] { 5.0, 6, 7, 0, 1, 2, 3, 4, 5, 6 }, false)] // joined there
    [InlineData(null, false)] // unreadable there
    public async Task Remove_RefusesAVideoWhoseFramesAreShownInAnotherOrderThanTheirTimes(double[]? shown, bool refused)
    {
        // Only one of the places that are checked, as in a file that is broken in part.
        ffmpeg.ProbeShownFrameTimesAsync(videoPath, Arg.Any<FfprobeMediaInfo>(), Arg.Any<double>(), Arg.Any<double>(), Arg.Any<CancellationToken>())
            .Returns(call => call.ArgAt<double>(2) > Duration / 2 ? shown : [1, 2, 3]);

        var movieId = await SeedAsync();

        var result = await RemoveAsync(movieId, "Two");

        Assert.Equal(!refused, result.Success);
        Assert.Equal(refused, result.ErrorMessage?.Contains("Repair Video") == true);
        if (refused) await AssertNothingChangedAsync(movieId);
    }

    [Fact]
    public async Task Remove_RefusesAVideoWhoseFrameTimesCannotBeChecked()
    {
        ffmpeg.ProbeShownFrameTimesAsync(Arg.Any<string>(), Arg.Any<FfprobeMediaInfo>(), Arg.Any<double>(), Arg.Any<double>(), Arg.Any<CancellationToken>())
            .Returns((IReadOnlyList<double>?)null);
        var movieId = await SeedAsync();

        var result = await RemoveAsync(movieId, "Two");

        Assert.Contains("couldn't be read", result.ErrorMessage);
        await AssertNothingChangedAsync(movieId);
    }

    [Fact]
    public async Task Remove_CancelledDuringTheCheck_ChangesNothing()
    {
        var movieId = await SeedAsync();
        ffmpeg.ProbeShownFrameTimesAsync(Arg.Any<string>(), Arg.Any<FfprobeMediaInfo>(), Arg.Any<double>(), Arg.Any<double>(), Arg.Any<CancellationToken>())
            .Returns<IReadOnlyList<double>?>(call =>
            {
                tracker.Cancel(movieId);
                call.ArgAt<CancellationToken>(4).ThrowIfCancellationRequested();
                return null;
            });

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => RemoveAsync(movieId, "Two"));

        await AssertNothingChangedAsync(movieId);
    }

    [Theory]
    [InlineData(25, 2.4)]
    [InlineData(5, 12)]
    [InlineData(1, 20)]
    public async Task Remove_ChecksAboutAsManyFrames_WhateverTheFrameRate(int framesPerSecond, double seconds)
    {
        ffmpeg.ProbeVideoPacketsAsync(Arg.Any<string>(), Arg.Any<FfprobeMediaInfo>(), Arg.Any<double>(), Arg.Any<double>(), Arg.Any<CancellationToken>())
            .Returns(call => Enumerable.Range(0, 4 * framesPerSecond).Select(i => new VideoPacket(call.ArgAt<double>(2) + ((double)i / framesPerSecond), i == 0)).ToList());
        List<double> lengths = [];
        ffmpeg.ProbeShownFrameTimesAsync(Arg.Any<string>(), Arg.Any<FfprobeMediaInfo>(), Arg.Any<double>(), Arg.Any<double>(), Arg.Any<CancellationToken>())
            .Returns<IReadOnlyList<double>?>(call =>
            {
                lengths.Add(call.ArgAt<double>(3) - call.ArgAt<double>(2));
                return null;
            });

        await RemoveAsync(await SeedAsync(), "Two");

        Assert.All(lengths, l => Assert.InRange(l, seconds * 0.7, seconds * 1.01));
        Assert.Equal(4, lengths.Count);
    }

    [Fact]
    public async Task Remove_TimesOutOfFileOrder_AreFineWithoutDecoding()
    {
        ffmpeg.ProbeVideoPacketsAsync(Arg.Any<string>(), Arg.Any<FfprobeMediaInfo>(), Arg.Any<double>(), Arg.Any<double>(), Arg.Any<CancellationToken>())
            .Returns([new VideoPacket(0, true), new VideoPacket(3, false), new VideoPacket(1, false), new VideoPacket(2, false)]);

        var result = await RemoveAsync(await SeedAsync(), "Two");

        Assert.DoesNotContain("Repair Video", result.ErrorMessage ?? "");
        await ffmpeg.DidNotReceiveWithAnyArgs().ProbeShownFrameTimesAsync(default!, default!, default, default, default);
    }

    [Fact]
    public async Task Overview_DoesNotWaitForTheFrameTimesCheck()
    {
        await CreateService().GetOverviewAsync(await SeedAsync());

        await ffmpeg.DidNotReceiveWithAnyArgs().ProbeVideoPacketsAsync(default!, default!, default, default, default);
    }

    // What a crash leaves: the pending row, whichever of the two files is in place, and maybe the retimed subtitle.
    private async Task<string> SeedPendingAsync(int movieId, bool clipsMoved = false)
    {
        var subtitle = Path.Combine(folder, "ABC-123.srt");
        File.WriteAllText(subtitle, "old");
        File.WriteAllText(subtitle + ".tmp", "new");
        await using var db = await factory.CreateDbContextAsync();
        db.PendingSceneRemovals.Add(new PendingSceneRemoval
        {
            MovieId = movieId,
            FilePath = videoPath,
            OriginalLength = "the original video".Length,
            NewLength = "shorter".Length,
            ClipsMoved = clipsMoved,
            WorkJson = JsonSerializer.Serialize(new SceneRemovalWork([new SceneCut(new RemovalRange(100, 205), 100, 200)], 1000, 900, [new PendingSubtitle(subtitle, subtitle + ".tmp")])),
        });
        await db.SaveChangesAsync();
        return subtitle;
    }

    [Fact]
    public async Task FinishAll_CrashedAfterTheSwap_MovesTheClipsOnce()
    {
        var movieId = await SeedAsync();
        var subtitle = await SeedPendingAsync(movieId);
        File.WriteAllText(videoPath, "shorter");

        await CreateFinisher().FinishAllAsync();
        await CreateFinisher().FinishAllAsync();

        var state = await StateAsync(movieId);
        Assert.Equal(["One 0-100", "Three 105-", "Four 500-800"], state.Scenes);
        Assert.Equal(0, state.Pending);
        Assert.Equal("new", File.ReadAllText(subtitle));
        await using var db = await factory.CreateDbContextAsync();
        Assert.Equal(1, await db.CompletedSceneRemovals.CountAsync());
    }

    [Fact]
    public async Task FinishAll_CrashedAfterMovingTheClips_DoesntMoveThemAgain()
    {
        var movieId = await SeedAsync();
        var subtitle = await SeedPendingAsync(movieId, clipsMoved: true);
        File.WriteAllText(videoPath, "shorter");

        await CreateFinisher().FinishAllAsync();

        Assert.Equal(UntouchedScenes, (await StateAsync(movieId)).Scenes);
        Assert.Equal("new", File.ReadAllText(subtitle));
    }

    [Fact]
    public async Task FinishAll_CrashedBeforeTheSwap_LeavesEverythingAsItWas()
    {
        var movieId = await SeedAsync();
        var subtitle = await SeedPendingAsync(movieId);

        await CreateFinisher().FinishAllAsync();

        await AssertNothingChangedAsync(movieId);
        await using (var db = await factory.CreateDbContextAsync())
        {
            Assert.False(await db.CompletedSceneRemovals.AnyAsync());
        }
        Assert.Equal("old", File.ReadAllText(subtitle));
        Assert.False(File.Exists(subtitle + ".tmp"));
    }

    [Fact]
    public async Task FinishAll_FileNotReachable_WaitsForIt()
    {
        var movieId = await SeedAsync();
        await SeedPendingAsync(movieId);
        File.Delete(videoPath);

        Assert.Equal(1, await CreateFinisher().FinishAllAsync());

        var state = await StateAsync(movieId);
        Assert.Equal(1, state.Pending);
        Assert.Equal(UntouchedScenes, state.Scenes);
    }

    [Fact]
    public async Task FinishAll_FileRenamedMeanwhile_FindsIt()
    {
        var movieId = await SeedAsync();
        await SeedPendingAsync(movieId);
        File.Delete(videoPath);
        File.WriteAllText(Path.Combine(folder, "ABC-123 new name.mp4"), "shorter");

        Assert.Equal(0, await CreateFinisher().FinishAllAsync());

        Assert.Equal(["One 0-100", "Three 105-", "Four 500-800"], (await StateAsync(movieId)).Scenes);
    }

    [Fact]
    public async Task FinishAll_FailsAfterMovingTheClips_CatchesUpOnTheRest()
    {
        var movieId = await SeedAsync();
        await SeedPendingAsync(movieId);
        File.WriteAllText(videoPath, "shorter");
        sceneMedia.DeleteForSceneAsync(Arg.Any<int>(), Arg.Any<CancellationToken>()).Returns(Task.FromException(new IOException("busy")), Task.CompletedTask);

        Assert.Equal(1, await CreateFinisher().FinishAllAsync());
        Assert.Equal(0, await CreateFinisher().FinishAllAsync());

        Assert.Equal(["One 0-100", "Three 105-", "Four 500-800"], (await StateAsync(movieId)).Scenes);
        await sceneMedia.Received(2).DeleteForSceneAsync(Arg.Any<int>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task FinishAll_SubtitleCantBeReplaced_StillMovesTheClips_AndKeepsBothSubtitles()
    {
        var movieId = await SeedAsync();
        var subtitle = await SeedPendingAsync(movieId);
        File.WriteAllText(videoPath, "shorter");
        // Nothing can be moved over a folder with something in it.
        File.Delete(subtitle);
        File.WriteAllText(Path.Combine(Directory.CreateDirectory(subtitle).FullName, "kept"), "old");

        Assert.Equal(0, await CreateFinisher().FinishAllAsync());

        var state = await StateAsync(movieId);
        Assert.Equal(["One 0-100", "Three 105-", "Four 500-800"], state.Scenes);
        Assert.Equal(0, state.Pending);
        Assert.Equal("new", File.ReadAllText(subtitle + ".tmp"));
        Assert.Equal("old", File.ReadAllText(Path.Combine(subtitle, "kept")));
    }

    [Fact]
    public async Task AnotherRewriteOfTheMovie_WaitsUntilTheRemovalIsFinished()
    {
        var movieId = await SeedAsync();
        await SeedPendingAsync(movieId);
        File.WriteAllText(videoPath, "shorter");
        var jobs = TestServices.VideoRepairJobTracker(jobRunner: TestServices.BackgroundJobRunnerFor<ISceneRemovalFinisher>(CreateFinisher));

        await jobs.GetOrStart(movieId, null, "ABC-123", "ABC-123.mp4", (_, _) =>
        {
            File.WriteAllText(videoPath, "rewritten, so another length");
            return Task.FromResult(new VideoRepairResult { Success = true });
        }).Task!;

        Assert.Equal(["One 0-100", "Three 105-", "Four 500-800"], (await StateAsync(movieId)).Scenes);
    }
}
