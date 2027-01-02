using Javbuddy.Data;
using Javbuddy.Models;
using Javbuddy.Services.Actors;
using Javbuddy.Services.Images;
using Javbuddy.Services.Infrastructure;
using Javbuddy.Services.Javinizer;
using Javbuddy.Services.Movies;
using Javbuddy.Services.Nfo;
using Javbuddy.Services.VideoRepair;
using Javbuddy.Tests.TestSupport;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;

namespace Javbuddy.Tests.Services.Movies;

public class MovieServiceTests
{
    private static (MovieService Service, NfoSyncService NfoSync) CreateServiceWithRealNfoSync(
        TestDbContextFactory factory, TempDirectory root, IJavinizerClient? javinizerClient = null, MovieChangeNotifier? movieChangeNotifier = null)
    {
        var localLibraryClient = TestLocalLibrary.Over(factory, root.Path);
        var nfoSync = new NfoSyncService(factory, localLibraryClient, NullLogger<NfoSyncService>.Instance, new DatabaseMaintenanceGate(), TimeProvider.System, Substitute.For<INfoAutoResolveQueue>());
        return (TestServices.MovieService(factory, movieChangeNotifier, nfoSync, javinizerClient), nfoSync);
    }

    private static MovieViewDto CreateScrapedMovie() => new()
    {
        Id = "ABC-100",
        Title = "New Title",
        OriginalTitle = "New Original Title",
        Description = "New overview.",
        ReleaseDate = new DateTime(2024, 6, 1),
        Director = "New Director",
        Maker = "New Studio",
        Label = "New Label",
        Series = "New Series",
        Runtime = 130,
        CoverUrl = "https://example.com/new-cover.jpg",
        Actresses = [new ActressViewDto { FirstName = "Yua", LastName = "Mikami" }],
        Genres = [new GenreViewDto { Name = "Drama" }]
    };
    [Theory]
    [InlineData(MovieStatus.Missing, MovieStatus.Got)]
    [InlineData(MovieStatus.Got, MovieStatus.Missing)]
    public async Task ToggleStatusAsync_FlipsStatus(MovieStatus initial, MovieStatus expected)
    {
        using var factory = new TestDbContextFactory();
        var movieId = (await factory.AddAsync(new Movie { Code = "ABC-123", Status = initial })).Id;

        var service = TestServices.MovieService(factory);
        await service.ToggleStatusAsync(movieId);

        await using var readDb = await factory.CreateDbContextAsync();
        var reloaded = await readDb.Movies.SingleAsync(m => m.Id == movieId);
        Assert.Equal(expected, reloaded.Status);
    }

    [Fact]
    public async Task SetPrimaryFileAsync_PinsTheVersion_AndSyncsItOntoTheMovie()
    {
        using var factory = new TestDbContextFactory();
        var movie = new Movie { Code = "ABC-123", Status = MovieStatus.Got, MediaVideoFileName = "ABC-123.mp4", MediaFrameRate = 30 };
        var original = new MovieFile { FileName = "ABC-123.mp4", IsPrimary = true, FrameRate = 30, FileSizeBytes = 100 };
        var rife = new MovieFile { FileName = "ABC-123-RIFE.mkv", VersionTag = "RIFE", FrameRate = 60, FileSizeBytes = 300 };
        movie.MovieFiles.Add(original);
        movie.MovieFiles.Add(rife);
        await factory.AddAsync(movie);
        var (movieId, originalId, rifeId) = (movie.Id, original.Id, rife.Id);

        var mainVideoChanged = Substitute.For<Javbuddy.Services.SceneMedia.IMainVideoChangeHandler>();
        // The old file's rows are recorded while the switch is still unsaved.
        bool? primarySavedWhenRecording = null;
        mainVideoChanged.When(h => h.RecordPreviousFileAsync(movieId, Arg.Any<Javbuddy.Services.SceneMedia.ClipMediaSource>(), Arg.Any<Javbuddy.Services.SceneMedia.ClipMediaSource>(), Arg.Any<CancellationToken>()))
            .Do(_ =>
            {
                using var check = factory.CreateDbContext();
                primarySavedWhenRecording = check.MovieFiles.Single(f => f.Id == rifeId).IsPrimary;
            });
        var result = await TestServices.MovieService(factory, mainVideoChanged: mainVideoChanged).SetPrimaryFileAsync(movieId, rifeId);

        Assert.True(result.Success);
        Assert.False(primarySavedWhenRecording);
        // Handed the main file from before the switch.
        await mainVideoChanged.Received(1).OnMovieFilesChangedAsync(movieId,
            Arg.Is<Javbuddy.Services.SceneMedia.ClipMediaSource>(s => s.FileId == originalId && s.MultipleVersions), true, Arg.Any<CancellationToken>());
        await using var readDb = await factory.CreateDbContextAsync();
        var reloaded = await readDb.Movies.Include(m => m.MovieFiles).SingleAsync(m => m.Id == movieId);
        var files = reloaded.MovieFiles.ToDictionary(f => f.Id);
        Assert.True(files[rifeId].IsPrimary);
        Assert.True(files[rifeId].IsPrimaryPinned);
        Assert.False(files[originalId].IsPrimary);
        Assert.False(files[originalId].IsPrimaryPinned);
        Assert.Equal("ABC-123-RIFE.mkv", reloaded.MediaVideoFileName);
        Assert.Equal(60, reloaded.MediaFrameRate);
        Assert.Equal(400, reloaded.LocalFileSizeBytes);
    }

    [Fact]
    public async Task SetPrimaryFileAsync_Fails_ForAnotherMoviesFile()
    {
        using var factory = new TestDbContextFactory();
        var movie = new Movie { Code = "ABC-123", Status = MovieStatus.Got };
        movie.MovieFiles.Add(new MovieFile { FileName = "ABC-123.mp4", IsPrimary = true });
        var other = new Movie { Code = "XYZ-999", Status = MovieStatus.Got };
        var otherFile = new MovieFile { FileName = "XYZ-999.mp4", IsPrimary = true };
        other.MovieFiles.Add(otherFile);
        await factory.AddRangeAsync(movie, other);
        var (movieId, otherFileId) = (movie.Id, otherFile.Id);

        var result = await TestServices.MovieService(factory).SetPrimaryFileAsync(movieId, otherFileId);

        Assert.False(result.Success);
        await using var readDb = await factory.CreateDbContextAsync();
        Assert.True(await readDb.MovieFiles.Where(f => f.Id == otherFileId).Select(f => f.IsPrimary).SingleAsync());
        Assert.False(await readDb.MovieFiles.AnyAsync(f => f.IsPrimaryPinned));
    }

    [Fact]
    public async Task ToggleStatusAsync_UnknownId_DoesNothing()
    {
        using var factory = new TestDbContextFactory();
        var service = TestServices.MovieService(factory);

        await service.ToggleStatusAsync(999);
        // No exception is the assertion — nothing to reload.
    }

    [Fact]
    public async Task ToggleFavoriteAsync_FavoritesThenUnfavorites()
    {
        using var factory = new TestDbContextFactory();
        var movieId = (await factory.AddAsync(new Movie { Code = "ABC-123" })).Id;

        var notifier = TestServices.MovieChangeNotifier();
        var notifications = 0;
        notifier.Changed += () => notifications++;
        var service = TestServices.MovieService(factory, notifier);

        Assert.True(await service.ToggleFavoriteAsync(movieId));
        await using (var readDb = await factory.CreateDbContextAsync())
        {
            var favorited = await readDb.Movies.SingleAsync(m => m.Id == movieId);
            Assert.True(favorited.IsFavorite);
            Assert.NotNull(favorited.FavoritedAt);
        }

        Assert.False(await service.ToggleFavoriteAsync(movieId));
        await using (var readDb = await factory.CreateDbContextAsync())
        {
            var unfavorited = await readDb.Movies.SingleAsync(m => m.Id == movieId);
            Assert.False(unfavorited.IsFavorite);
            Assert.Null(unfavorited.FavoritedAt);
        }

        Assert.Equal(2, notifications);
    }

    private static async Task<int> SeedMovieAsync(TestDbContextFactory factory, Movie movie)
    {
        await using var db = await factory.CreateDbContextAsync();
        db.Movies.Add(movie);
        await db.SaveChangesAsync();
        return movie.Id;
    }

    [Fact]
    public async Task SetStatusAsync_SetsTheStatus_AndRepeatingItChangesAndNotifiesNothing()
    {
        using var factory = new TestDbContextFactory();
        var movieId = await SeedMovieAsync(factory, new Movie { Code = "ABC-123" });
        var notifier = TestServices.MovieChangeNotifier();
        var notifications = 0;
        notifier.Changed += () => notifications++;
        var service = TestServices.MovieService(factory, notifier);

        Assert.True(await service.SetStatusAsync(movieId, MovieStatus.Got));
        Assert.True(await service.SetStatusAsync(movieId, MovieStatus.Got));

        await using (var db = await factory.CreateDbContextAsync())
        {
            Assert.Equal(MovieStatus.Got, (await db.Movies.SingleAsync(m => m.Id == movieId)).Status);
        }
        Assert.Equal(1, notifications);

        Assert.True(await service.SetStatusAsync(movieId, MovieStatus.Missing));
        await using (var db = await factory.CreateDbContextAsync())
        {
            Assert.Equal(MovieStatus.Missing, (await db.Movies.SingleAsync(m => m.Id == movieId)).Status);
        }
        Assert.Equal(2, notifications);
    }

    [Theory]
    [InlineData("toggle", MovieStatus.Missing, MovieStatus.Got)]
    [InlineData("toggle", MovieStatus.Got, MovieStatus.Missing)]
    [InlineData("set", MovieStatus.Missing, MovieStatus.Got)]
    [InlineData("set", MovieStatus.Got, MovieStatus.Missing)]
    [InlineData("bulk", MovieStatus.Missing, MovieStatus.Got)]
    [InlineData("bulk", MovieStatus.Got, MovieStatus.Missing)]
    public async Task ChangingTheStatus_EndsTheJellyfinBackOff_HoweverItIsChanged(string path, MovieStatus from, MovieStatus to)
    {
        using var factory = new TestDbContextFactory();
        var checkedAt = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        var movieId = await SeedMovieAsync(factory, new Movie { Code = "ABC-123", Status = from, JellyfinCheckedAt = checkedAt, JellyfinRetryAt = checkedAt.AddDays(7) });
        var notifier = TestServices.MovieChangeNotifier();
        var notifications = 0;
        notifier.Changed += () => notifications++;
        var service = TestServices.MovieService(factory, notifier);
        var bulk = TestServices.MovieBulkEditService(factory, TestServices.TagService(factory, Substitute.For<INfoSyncService>()), notifier);

        await (path switch
        {
            "toggle" => service.ToggleStatusAsync(movieId),
            "set" => service.SetStatusAsync(movieId, to),
            _ => bulk.ApplyAsync([movieId], new MovieBulkEdit(Status: to)),
        });

        await using var db = await factory.CreateDbContextAsync();
        var movie = await db.Movies.SingleAsync(m => m.Id == movieId);
        Assert.Equal((to, checkedAt, (DateTime?)null), (movie.Status, movie.JellyfinCheckedAt, movie.JellyfinRetryAt));
        Assert.Equal(1, notifications);
    }

    [Fact]
    public async Task SettingTheStatusAMovieAlreadyHas_KeepsTheJellyfinBackOff()
    {
        using var factory = new TestDbContextFactory();
        var retryAt = new DateTime(2026, 1, 8, 0, 0, 0, DateTimeKind.Utc);
        var movieId = await SeedMovieAsync(factory, new Movie { Code = "ABC-123", Status = MovieStatus.Got, JellyfinRetryAt = retryAt });

        await TestServices.MovieService(factory).SetStatusAsync(movieId, MovieStatus.Got);

        await using var db = await factory.CreateDbContextAsync();
        Assert.Equal(retryAt, (await db.Movies.SingleAsync(m => m.Id == movieId)).JellyfinRetryAt);
    }

    [Fact]
    public async Task SetFavoriteAsync_FavoritingAFavorite_KeepsItsFavoritedAt_AndDoesNotNotify()
    {
        using var factory = new TestDbContextFactory();
        var favoritedAt = new DateTime(2024, 1, 2, 3, 4, 5, DateTimeKind.Utc);
        var movieId = await SeedMovieAsync(factory, new Movie { Code = "ABC-123", IsFavorite = true, FavoritedAt = favoritedAt });
        var notifier = TestServices.MovieChangeNotifier();
        var notifications = 0;
        notifier.Changed += () => notifications++;
        var service = TestServices.MovieService(factory, notifier);

        Assert.True(await service.SetFavoriteAsync(movieId, true));

        await using (var db = await factory.CreateDbContextAsync())
        {
            var movie = await db.Movies.SingleAsync(m => m.Id == movieId);
            Assert.True(movie.IsFavorite);
            Assert.Equal(favoritedAt, movie.FavoritedAt);
        }
        Assert.Equal(0, notifications);

        Assert.True(await service.SetFavoriteAsync(movieId, false));
        Assert.True(await service.SetFavoriteAsync(movieId, false));
        await using (var db = await factory.CreateDbContextAsync())
        {
            var movie = await db.Movies.SingleAsync(m => m.Id == movieId);
            Assert.False(movie.IsFavorite);
            Assert.Null(movie.FavoritedAt);
        }
        Assert.Equal(1, notifications);

        Assert.True(await service.SetFavoriteAsync(movieId, true));
        await using (var db = await factory.CreateDbContextAsync())
        {
            Assert.NotNull((await db.Movies.SingleAsync(m => m.Id == movieId)).FavoritedAt);
        }
        Assert.Equal(2, notifications);
    }

    [Fact]
    public async Task Setters_UnknownId_ReturnFalse()
    {
        using var factory = new TestDbContextFactory();
        var service = TestServices.MovieService(factory);

        Assert.False(await service.SetStatusAsync(999, MovieStatus.Got));
        Assert.False(await service.SetFavoriteAsync(999, true));
    }

    [Fact]
    public async Task ToggleFavoriteAsync_UnknownId_ReturnsFalse()
    {
        using var factory = new TestDbContextFactory();
        var service = TestServices.MovieService(factory);

        Assert.False(await service.ToggleFavoriteAsync(999));
    }

    [Fact]
    public async Task DeleteAsync_RemovesTheMovie()
    {
        using var factory = new TestDbContextFactory();
        var movieId = (await factory.AddAsync(new Movie { Code = "ABC-123" })).Id;

        var service = TestServices.MovieService(factory);
        await service.DeleteAsync(movieId);

        await using var readDb = await factory.CreateDbContextAsync();
        Assert.False(await readDb.Movies.AnyAsync(m => m.Id == movieId));
    }

    [Fact]
    public async Task CountDownloadsAsync_CountsExactlyTheDownloadsThatDeletingTheMovieDeletes()
    {
        using var factory = new TestDbContextFactory();
        var movie = await factory.AddAsync(new Movie { Code = "ABC-123" });
        var other = await factory.AddAsync(new Movie { Code = "XYZ-9" });
        var download = await factory.AddAsync(new TorrentDownload { MovieId = movie.Id, MovieCode = "ABC-123" });
        var sort = await factory.AddAsync(new QueuedSort { TorrentDownloadId = download.Id, Destination = "/media/jav" });
        await factory.AddAsync(new TorrentDownload { MovieId = movie.Id, MovieCode = "ABC-123", RemovedFromClientAt = DateTime.UtcNow });
        // Another movie's pack that this one is in too.
        var pack = await factory.AddAsync(new TorrentDownload { MovieId = other.Id, MovieCode = "XYZ-9" });
        await factory.AddAsync(new TorrentDownloadMovie { TorrentDownloadId = pack.Id, MovieId = movie.Id, MovieCode = "ABC-123" });
        await factory.AddAsync(new QueuedSort { TorrentDownloadId = pack.Id, Destination = "/media/jav", Stage = SortStage.Organizing });
        var service = TestServices.MovieService(factory);

        // Its own sort only waits; the running one is the other movie's.
        Assert.Equal(new MovieDownloadCount(2, 1, SortRunning: false), await service.CountDownloadsAsync(movie.Id));
        await using (var update = await factory.CreateDbContextAsync())
        {
            (await update.QueuedSorts.SingleAsync(s => s.Id == sort.Id)).Stage = SortStage.Organizing;
            await update.SaveChangesAsync();
        }
        Assert.Equal(new MovieDownloadCount(2, 1, SortRunning: true), await service.CountDownloadsAsync(movie.Id));
        await service.DeleteAsync(movie.Id);

        await using var db = await factory.CreateDbContextAsync();
        Assert.Equal(pack.Id, (await db.TorrentDownloads.SingleAsync()).Id);
        Assert.Null((await db.TorrentDownloadMovies.SingleAsync()).MovieId);
        Assert.Equal(pack.Id, (await db.QueuedSorts.SingleAsync()).TorrentDownloadId);
    }

    [Fact]
    public async Task DeleteAsync_PreservesHistoryAndRepeatedDeletionUpdatesOneRow()
    {
        using var factory = new TestDbContextFactory();
        var service = TestServices.MovieService(factory);
        var before = DateTime.UtcNow;
        for (var i = 0; i < 2; i++)
        {
            var movie = new Movie { Code = "abc-123", Title = $"Title {i}", MetaTitle = $"Metadata {i}", Status = MovieStatus.Got };
            await factory.AddAsync(movie);
            await service.DeleteAsync(movie.Id);
            await service.DeleteAsync(movie.Id);
        }

        await using var readDb = await factory.CreateDbContextAsync();
        Assert.Empty(await readDb.Movies.ToListAsync());
        var history = await readDb.DeletedMovies.SingleAsync();
        Assert.Equal("abc-123", history.Code);
        Assert.Equal("ABC123", history.NormalizedCode);
        Assert.Equal(CodeNormalization.GetCanonicalKey(history.Code), history.CanonicalKey);
        Assert.Equal("Title 1", history.Title);
        Assert.Equal("Metadata 1", history.MetaTitle);
        Assert.Equal(MovieStatus.Got, history.PreviousStatus);
        Assert.InRange(history.DeletedAt, before, DateTime.UtcNow);
    }

    private static MovieService CreateServiceWithLocalLibrary(TestDbContextFactory factory, string rootPath)
    {
        var localLibraryClient = TestLocalLibrary.Over(factory, rootPath);
        return TestServices.MovieService(factory, folderResolver: localLibraryClient, nfoStore: localLibraryClient);
    }

    private static async Task<int> AddMovieAsync(TestDbContextFactory factory, string code)
    {
        await using var db = await factory.CreateDbContextAsync();
        var movie = new Movie { Code = code, Status = MovieStatus.Got };
        db.Movies.Add(movie);
        await db.SaveChangesAsync();
        return movie.Id;
    }

    [Fact]
    public async Task DeleteAsync_WithoutDeleteFiles_LeavesTheFolderOnDisk()
    {
        using var factory = new TestDbContextFactory();
        using var root = new TempDirectory();
        var folder = root.AddMovieFolder("ABC-123");
        File.WriteAllText(Path.Combine(folder, "ABC-123.mp4"), "video");
        var movieId = await AddMovieAsync(factory, "ABC-123");

        var result = await CreateServiceWithLocalLibrary(factory, root.Path).DeleteAsync(movieId);

        Assert.True(result.Success);
        Assert.True(File.Exists(Path.Combine(folder, "ABC-123.mp4")));
        await using var readDb = await factory.CreateDbContextAsync();
        Assert.False(await readDb.Movies.AnyAsync());
    }

    [Theory]
    [InlineData(VideoFileJobKind.Repair, true, true)]
    [InlineData(VideoFileJobKind.SceneRemoval, true, true)]
    [InlineData(VideoFileJobKind.Chapters, true, true)]
    [InlineData(VideoFileJobKind.Detection, true, false)] // only reads
    [InlineData(VideoFileJobKind.Repair, false, false)] // the files stay
    public async Task DeleteAsync_WhileAJobRewritesTheVideo_KeepsTheFilesAndTheRecord(VideoFileJobKind kind, bool deleteFiles, bool refused)
    {
        using var factory = new TestDbContextFactory();
        using var root = new TempDirectory();
        var folder = root.AddMovieFolder("ABC-123");
        File.WriteAllText(Path.Combine(folder, "ABC-123.mp4"), "video");
        var movieId = await AddMovieAsync(factory, "ABC-123");
        var jobs = Substitute.For<IVideoRepairJobTracker>();
        jobs.IsRunning(movieId).Returns(true);
        jobs.Get(movieId).Returns(new VideoRepairJob { StartedAt = DateTime.UtcNow, MovieId = movieId, FileName = "ABC-123.mp4", Kind = kind });
        var localLibrary = TestLocalLibrary.Over(factory, root.Path);

        var result = await TestServices.MovieService(factory, folderResolver: localLibrary, nfoStore: localLibrary, videoJobs: jobs).DeleteAsync(movieId, deleteFiles);

        Assert.Equal(!refused, result.Success);
        Assert.Equal(refused, result.ErrorMessage?.Contains("still running") == true);
        Assert.Equal(refused || !deleteFiles, Directory.Exists(folder));
        await using var readDb = await factory.CreateDbContextAsync();
        Assert.Equal(refused, await readDb.Movies.AnyAsync());
    }

    [Fact]
    public async Task DeleteAsync_WithDeleteFiles_DeletesTheFolderAndTheRecord()
    {
        using var factory = new TestDbContextFactory();
        using var root = new TempDirectory();
        var folder = root.AddMovieFolder("ABC-123");
        File.WriteAllText(Path.Combine(folder, "ABC-123.mp4"), "video");
        Directory.CreateDirectory(Path.Combine(folder, "extrafanart"));
        File.WriteAllText(Path.Combine(folder, "extrafanart", "fanart1.jpg"), "img");
        var otherFolder = root.AddMovieFolder("ABC-124");
        var movieId = await AddMovieAsync(factory, "ABC-123");

        var result = await CreateServiceWithLocalLibrary(factory, root.Path).DeleteAsync(movieId, deleteFiles: true);

        Assert.True(result.Success);
        Assert.False(Directory.Exists(folder));
        Assert.True(Directory.Exists(otherFolder));
        await using var readDb = await factory.CreateDbContextAsync();
        Assert.False(await readDb.Movies.AnyAsync());
        Assert.Equal("ABC-123", (await readDb.DeletedMovies.SingleAsync()).Code);
    }

    [Fact]
    public async Task DeleteAsync_WithDeleteFiles_RecordsWhatTheFolderHeld_AndTakesItsSceneRemovals()
    {
        using var factory = new TestDbContextFactory();
        using var root = new TempDirectory();
        var folder = root.AddMovieFolder("ABC-123");
        File.WriteAllText(Path.Combine(folder, "ABC-123.mp4"), "12345");
        Directory.CreateDirectory(Path.Combine(folder, ".actors"));
        File.WriteAllText(Path.Combine(folder, ".actors", "photo.jpg"), "12");
        var removal = new CompletedSceneRemoval { Movie = new Movie { Code = "ABC-123", LocalFileSizeBytes = 999 }, OriginalBytes = 1000, NewBytes = 600 };
        await factory.AddAsync(removal);

        var result = await CreateServiceWithLocalLibrary(factory, root.Path).DeleteAsync(removal.MovieId, deleteFiles: true);

        Assert.True(result.Success);
        await using var readDb = await factory.CreateDbContextAsync();
        var deletion = await readDb.MovieFileDeletions.SingleAsync();
        Assert.Equal(("ABC-123", 7), (deletion.Code, deletion.FreedBytes));
        Assert.Equal((await readDb.DeletedMovies.SingleAsync()).DeletedAt, deletion.DeletedAt);
        Assert.False(await readDb.CompletedSceneRemovals.AnyAsync());
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public async Task DeleteAsync_ThatRemovesNoFile_RecordsNoFreedSpace(bool deleteFiles, bool hasFile)
    {
        using var factory = new TestDbContextFactory();
        using var root = new TempDirectory();
        var folder = root.AddMovieFolder("ABC-123");
        if (hasFile) File.WriteAllText(Path.Combine(folder, "ABC-123.mp4"), "video");
        var movieId = await AddMovieAsync(factory, "ABC-123");

        Assert.True((await CreateServiceWithLocalLibrary(factory, root.Path).DeleteAsync(movieId, deleteFiles)).Success);

        await using var readDb = await factory.CreateDbContextAsync();
        Assert.False(await readDb.Movies.AnyAsync());
        Assert.False(await readDb.MovieFileDeletions.AnyAsync());
    }

    [Fact]
    public async Task DeleteAsync_WhoseSaveLosesARace_StillRecordsTheFreedSpace_AndDeletesNoOtherFolder()
    {
        var race = new BeforeNextSave();
        using var factory = new TestDbContextFactory(race);
        using var root = new TempDirectory();
        File.WriteAllText(Path.Combine(root.AddMovieFolder("ABC-123"), "ABC-123.mp4"), "video");
        // The one the lookup finds once the movie's own is gone.
        var similar = root.AddMovieFolder("ABC-0123");
        File.WriteAllText(Path.Combine(similar, "ABC-0123.mp4"), "other video");
        var movieId = await AddMovieAsync(factory, "ABC-123");
        race.Do(() => throw new MovieConflictException([movieId]));

        Assert.True((await CreateServiceWithLocalLibrary(factory, root.Path).DeleteAsync(movieId, deleteFiles: true)).Success);

        Assert.True(race.Ran);
        Assert.True(Directory.Exists(similar));
        await using var readDb = await factory.CreateDbContextAsync();
        Assert.Equal(5, (await readDb.MovieFileDeletions.SingleAsync()).FreedBytes);
    }

    /// <summary>Cancels when the delete asks for the time, which it first does once the folder is gone.</summary>
    private sealed class CancellingClock(CancellationTokenSource cts) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow()
        {
            cts.Cancel();
            return base.GetUtcNow();
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)] // the save also loses to another one, so it starts over
    public async Task DeleteAsync_CancelledOnceTheFolderIsGone_StillDeletesTheRecordAndRecordsTheFreedSpace(bool losesARace)
    {
        var race = new BeforeNextSave();
        using var factory = new TestDbContextFactory(race);
        using var root = new TempDirectory();
        using var cts = new CancellationTokenSource();
        var folder = root.AddMovieFolder("ABC-123");
        File.WriteAllText(Path.Combine(folder, "ABC-123.mp4"), "video");
        var movieId = await AddMovieAsync(factory, "ABC-123");
        if (losesARace) race.Do(() => throw new MovieConflictException([movieId]));
        var localLibraryClient = TestLocalLibrary.Over(factory, root.Path);
        var service = TestServices.MovieService(factory, folderResolver: localLibraryClient, nfoStore: localLibraryClient, timeProvider: new CancellingClock(cts));

        var result = await service.DeleteAsync(movieId, deleteFiles: true, cts.Token);

        Assert.True(cts.IsCancellationRequested);
        Assert.True(result.Success, result.ErrorMessage);
        Assert.False(Directory.Exists(folder));
        await using var readDb = await factory.CreateDbContextAsync();
        Assert.False(await readDb.Movies.AnyAsync());
        Assert.Equal("ABC-123", (await readDb.DeletedMovies.SingleAsync()).Code);
        Assert.Equal(5, (await readDb.MovieFileDeletions.SingleAsync()).FreedBytes);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)] // the save also loses to another one, so it starts over
    public async Task DeleteAsync_WithoutFiles_CancelledOnceItIsBeingSaved_StillDeletesTheRecordAndThePerformersImages(bool losesARace)
    {
        var race = new BeforeNextSave();
        using var factory = new TestDbContextFactory(race);
        using var cts = new CancellationTokenSource();
        var movieId = await AddMovieAsync(factory, "ABC-123");
        var actorId = (await factory.AddAsync(new Actor { FirstName = "Unidentified 1", LastName = "ABC-123", PlaceholderMovieId = movieId })).Id;
        var photos = Substitute.For<IActorPhotoService>();
        photos.When(p => p.ListForDeletionAsync(Arg.Any<AppDbContext>(), actorId, Arg.Any<CancellationToken>())).Do(_ => cts.Cancel());
        var images = Substitute.For<IActorImageCacheService>();
        if (losesARace) race.Do(() => throw new MovieConflictException([movieId]));

        var result = await TestServices.MovieService(factory, actorImageCache: images, actorPhotos: photos).DeleteAsync(movieId, deleteFiles: false, cts.Token);

        Assert.True(cts.IsCancellationRequested);
        Assert.True(result.Success, result.ErrorMessage);
        await images.Received().RemoveAllForActorAsync(Arg.Any<AppDbContext>(), actorId, CancellationToken.None);
        await images.ReceivedWithAnyArgs(1).DeleteFilesAsync(default!);
        await using var readDb = await factory.CreateDbContextAsync();
        Assert.False(await readDb.Movies.AnyAsync());
        Assert.False(await readDb.Actors.AnyAsync());
        Assert.Equal("ABC-123", (await readDb.DeletedMovies.SingleAsync()).Code);
    }

    [Fact]
    public async Task DeleteAsync_CancelledBeforeTheFolderGoes_DeletesNothing()
    {
        using var factory = new TestDbContextFactory();
        using var root = new TempDirectory();
        var folder = root.AddMovieFolder("ABC-123");
        var movieId = await AddMovieAsync(factory, "ABC-123");

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            CreateServiceWithLocalLibrary(factory, root.Path).DeleteAsync(movieId, deleteFiles: true, new CancellationToken(canceled: true)));

        Assert.True(Directory.Exists(folder));
        await using var readDb = await factory.CreateDbContextAsync();
        Assert.True(await readDb.Movies.AnyAsync());
    }

    [Fact]
    public async Task DeleteAsync_WithDeleteFiles_AndNoLocalFolder_StillDeletesTheRecord()
    {
        using var factory = new TestDbContextFactory();
        using var root = new TempDirectory();
        var movieId = await AddMovieAsync(factory, "ABC-123");

        var result = await CreateServiceWithLocalLibrary(factory, root.Path).DeleteAsync(movieId, deleteFiles: true);

        Assert.True(result.Success);
        await using var readDb = await factory.CreateDbContextAsync();
        Assert.False(await readDb.Movies.AnyAsync());
    }

    [Fact]
    public async Task DeleteAsync_WithDeleteFiles_RefusesAFolderOutsideTheLibraryRoots()
    {
        using var factory = new TestDbContextFactory();
        using var root = new TempDirectory();
        using var elsewhere = new TempDirectory();
        var folder = elsewhere.AddMovieFolder("ABC-123");
        var localLibraryClient = Substitute.For<ITestLocalLibrary>();
        localLibraryClient.ResolveMovieFolderPathAsync("ABC-123", Arg.Any<CancellationToken>()).Returns(folder);
        localLibraryClient.GetRootPathsAsync(Arg.Any<CancellationToken>()).Returns([root.Path]);
        var movieId = await AddMovieAsync(factory, "ABC-123");
        var service = TestServices.MovieService(factory, folderResolver: localLibraryClient, nfoStore: localLibraryClient);

        var result = await service.DeleteAsync(movieId, deleteFiles: true);
        var preview = await service.GetFolderDeletePreviewAsync(movieId);

        Assert.False(result.Success);
        Assert.Contains("isn't a folder directly inside a configured local library root", result.ErrorMessage);
        Assert.True(Directory.Exists(folder));
        await using var readDb = await factory.CreateDbContextAsync();
        Assert.True(await readDb.Movies.AnyAsync(m => m.Id == movieId));
        Assert.Null(preview.FolderPath);
        Assert.NotNull(preview.ErrorMessage);
    }

    [Fact]
    public async Task GetFolderDeletePreviewAsync_ListsEveryFileRecursivelyWithTotalSize()
    {
        using var factory = new TestDbContextFactory();
        using var root = new TempDirectory();
        var folder = root.AddMovieFolder("ABC-123");
        File.WriteAllText(Path.Combine(folder, "ABC-123.mp4"), "12345");
        File.WriteAllText(Path.Combine(folder, "ABC-123.nfo"), "123");
        Directory.CreateDirectory(Path.Combine(folder, ".actors"));
        File.WriteAllText(Path.Combine(folder, ".actors", "Yua_Mikami.jpg"), "12");
        var movieId = await AddMovieAsync(factory, "ABC-123");

        var preview = await CreateServiceWithLocalLibrary(factory, root.Path).GetFolderDeletePreviewAsync(movieId);

        Assert.Null(preview.ErrorMessage);
        Assert.Equal(folder, preview.FolderPath);
        Assert.Equal(
            [Path.Combine(".actors", "Yua_Mikami.jpg"), "ABC-123.mp4", "ABC-123.nfo"],
            preview.Files.Select(f => f.RelativePath));
        Assert.Equal(10, preview.TotalBytes);
    }

    [Fact]
    public async Task GetFolderDeletePreviewAsync_NoLocalFolder_ReturnsEmptyPreview()
    {
        using var factory = new TestDbContextFactory();
        using var root = new TempDirectory();
        var movieId = await AddMovieAsync(factory, "ABC-123");

        var preview = await CreateServiceWithLocalLibrary(factory, root.Path).GetFolderDeletePreviewAsync(movieId);

        Assert.Null(preview.FolderPath);
        Assert.Null(preview.ErrorMessage);
        Assert.Empty(preview.Files);
    }

    [Fact]
    public async Task DeleteAsync_WithDeleteFiles_RefusesAnotherTrackedMoviesZeroPaddedFolder()
    {
        // "ABC-1" has no folder of its own, so the zero-padding-tolerant lookup lands on ABC-001's.
        using var factory = new TestDbContextFactory();
        using var root = new TempDirectory();
        var folder = root.AddMovieFolder("ABC-001");
        File.WriteAllText(Path.Combine(folder, "ABC-001.mp4"), "video");
        var missingId = await AddMovieAsync(factory, "ABC-1");
        await AddMovieAsync(factory, "ABC-001");
        var service = CreateServiceWithLocalLibrary(factory, root.Path);

        var result = await service.DeleteAsync(missingId, deleteFiles: true);
        var preview = await service.GetFolderDeletePreviewAsync(missingId);

        Assert.False(result.Success);
        Assert.Contains("ABC-001", result.ErrorMessage);
        Assert.True(File.Exists(Path.Combine(folder, "ABC-001.mp4")));
        Assert.Null(preview.FolderPath);
        Assert.NotNull(preview.ErrorMessage);
        await using var readDb = await factory.CreateDbContextAsync();
        Assert.Equal(2, await readDb.Movies.CountAsync());
    }

    [Theory]
    [InlineData("ABCD-123", "ABCD-123 [Studio] - Title (2024)")]
    [InlineData("ABCD-123", "ABCD-123-F")]
    [InlineData("ABCD123", "ABCD-123 [Studio]")]
    [InlineData("SAVR-1195", "SAVR-01195 [Studio]")]
    [InlineData("SAVR-1195", "SAVR-01195-F")]
    public async Task DeleteAsync_WithDeleteFiles_RefusesTheFolderAMovieSharesWithItsSecondRow(string code, string folderName)
    {
        // The second row is what a library rescan up to 0.17.0 added: its code is the whole folder name.
        using var factory = new TestDbContextFactory();
        using var root = new TempDirectory();
        var folder = root.AddMovieFolder(folderName);
        File.WriteAllText(Path.Combine(folder, "video.mp4"), "video");
        var movieId = await AddMovieAsync(factory, code);
        var extraId = await AddMovieAsync(factory, folderName);
        var service = CreateServiceWithLocalLibrary(factory, root.Path);

        var extra = await service.DeleteAsync(extraId, deleteFiles: true);
        var movie = await service.DeleteAsync(movieId, deleteFiles: true);

        Assert.Contains($"also belongs to {code}", extra.ErrorMessage);
        Assert.Contains($"also belongs to {folderName}", movie.ErrorMessage);
        Assert.NotNull((await service.GetFolderDeletePreviewAsync(extraId)).ErrorMessage);
        Assert.True(File.Exists(Path.Combine(folder, "video.mp4")));

        Assert.True((await service.DeleteAsync(extraId)).Success);
        Assert.True(File.Exists(Path.Combine(folder, "video.mp4")));
    }

    [Fact]
    public async Task DeleteAsync_WithDeleteFiles_DeletesItsExactlyNamedFolderThatAnotherMovieOnlyReachesByZeroPadding()
    {
        // "ABC-1"'s lookup lands on "ABC-001/" only through the zero-padding-tolerant key; the
        // folder is named exactly ABC-001, so it is that movie's to delete.
        using var factory = new TestDbContextFactory();
        using var root = new TempDirectory();
        var folder = root.AddMovieFolder("ABC-001");
        File.WriteAllText(Path.Combine(folder, "ABC-001.mp4"), "video");
        var gotId = await AddMovieAsync(factory, "ABC-001");
        await AddMovieAsync(factory, "ABC-1");

        var result = await CreateServiceWithLocalLibrary(factory, root.Path).DeleteAsync(gotId, deleteFiles: true);

        Assert.True(result.Success, result.ErrorMessage);
        Assert.False(Directory.Exists(folder));
    }

    [Fact]
    public async Task DeleteAsync_WithDeleteFiles_RefusesASymlinkedMovieFolder()
    {
        if (OperatingSystem.IsWindows()) return; // creating symlinks there needs elevation

        using var factory = new TestDbContextFactory();
        using var root = new TempDirectory();
        using var elsewhere = new TempDirectory();
        var real = elsewhere.AddMovieFolder("real");
        File.WriteAllText(Path.Combine(real, "ABC-123.mp4"), "video");
        var link = Path.Combine(root.Path, "ABC-123");
        Directory.CreateSymbolicLink(link, real);
        var movieId = await AddMovieAsync(factory, "ABC-123");
        var service = CreateServiceWithLocalLibrary(factory, root.Path);

        var preview = await service.GetFolderDeletePreviewAsync(movieId);
        var result = await service.DeleteAsync(movieId, deleteFiles: true);

        Assert.Null(preview.FolderPath);
        Assert.Contains("symbolic link", preview.ErrorMessage);
        Assert.False(result.Success);
        Assert.True(Directory.Exists(link));
        Assert.True(File.Exists(Path.Combine(real, "ABC-123.mp4")));
    }

    [Fact]
    public async Task DeleteAsync_WithDeleteFiles_DuringDatabaseMaintenance_KeepsTheFolder()
    {
        using var factory = new TestDbContextFactory();
        using var root = new TempDirectory();
        var folder = root.AddMovieFolder("ABC-123");
        var library = Substitute.For<ITestLocalLibrary>();
        library.ResolveMovieFolderPathAsync("ABC-123", Arg.Any<CancellationToken>()).Returns(folder);
        library.GetRootPathsAsync(Arg.Any<CancellationToken>()).Returns([root.Path]);
        var movieId = await AddMovieAsync(factory, "ABC-123");
        var gate = new DatabaseMaintenanceGate();
        var service = TestServices.MovieService(factory, folderResolver: library, nfoStore: library, maintenanceGate: gate);

        using (await gate.EnterExclusiveAsync())
        {
            await Assert.ThrowsAsync<DatabaseMaintenanceException>(() => service.DeleteAsync(movieId, deleteFiles: true));
        }
        Assert.True(Directory.Exists(folder));

        Assert.True((await service.DeleteAsync(movieId, deleteFiles: true)).Success);
        Assert.False(Directory.Exists(folder));
    }

    [Fact]
    public async Task DeleteAsync_WithDeleteFiles_RefusesAFolderNamingAnotherTrackedMovie()
    {
        using var factory = new TestDbContextFactory();
        using var root = new TempDirectory();
        var folder = root.AddMovieFolder("ABC-123 + ABC-124");
        File.WriteAllText(Path.Combine(folder, "ABC-123.mp4"), "video");
        var movieId = await AddMovieAsync(factory, "ABC-123");
        await AddMovieAsync(factory, "ABC-124");

        var result = await CreateServiceWithLocalLibrary(factory, root.Path).DeleteAsync(movieId, deleteFiles: true);

        Assert.False(result.Success);
        Assert.Contains("ABC-124", result.ErrorMessage);
        Assert.True(File.Exists(Path.Combine(folder, "ABC-123.mp4")));
    }

    [Fact]
    public async Task DeleteAsync_WithDeleteFiles_RefusesAFolderWhoseNameIsntTheMoviesCode()
    {
        using var factory = new TestDbContextFactory();
        using var root = new TempDirectory();
        var folder = root.AddMovieFolder("Some Other Movie");
        var localLibraryClient = Substitute.For<ITestLocalLibrary>();
        localLibraryClient.ResolveMovieFolderPathAsync("ABC-123", Arg.Any<CancellationToken>()).Returns(folder);
        localLibraryClient.GetRootPathsAsync(Arg.Any<CancellationToken>()).Returns([root.Path]);
        var movieId = await AddMovieAsync(factory, "ABC-123");

        var result = await TestServices.MovieService(factory, folderResolver: localLibraryClient, nfoStore: localLibraryClient).DeleteAsync(movieId, deleteFiles: true);

        Assert.False(result.Success);
        Assert.Contains("doesn't match ABC-123", result.ErrorMessage);
        Assert.True(Directory.Exists(folder));
    }

    [Fact]
    public async Task DeleteAsync_WithDeleteFiles_DeletesAZeroPaddedFolderNoOtherMovieClaims()
    {
        using var factory = new TestDbContextFactory();
        using var root = new TempDirectory();
        var folder = root.AddMovieFolder("SAVR-01195");
        File.WriteAllText(Path.Combine(folder, "SAVR-01195.mp4"), "video");
        var movieId = await AddMovieAsync(factory, "SAVR-1195");
        await AddMovieAsync(factory, "SAVR-1196");

        var result = await CreateServiceWithLocalLibrary(factory, root.Path).DeleteAsync(movieId, deleteFiles: true);

        Assert.True(result.Success, result.ErrorMessage);
        Assert.False(Directory.Exists(folder));
    }

    [Fact]
    public async Task GetFolderDeletePreviewAsync_SkipsASymlinkedSubfolder()
    {
        if (OperatingSystem.IsWindows()) return; // creating symlinks there needs elevation

        using var factory = new TestDbContextFactory();
        using var root = new TempDirectory();
        using var elsewhere = new TempDirectory();
        var folder = root.AddMovieFolder("ABC-123");
        File.WriteAllText(Path.Combine(folder, "ABC-123.mp4"), "12345");
        var outside = elsewhere.AddMovieFolder("precious");
        File.WriteAllText(Path.Combine(outside, "precious.mp4"), "keep me");
        Directory.CreateSymbolicLink(Path.Combine(folder, "extras"), outside);
        var movieId = await AddMovieAsync(factory, "ABC-123");

        var preview = await CreateServiceWithLocalLibrary(factory, root.Path).GetFolderDeletePreviewAsync(movieId);

        Assert.Null(preview.ErrorMessage);
        Assert.Equal(["ABC-123.mp4"], preview.Files.Select(f => f.RelativePath));
    }

    [Fact]
    public async Task ToggleStatusAsync_NotifiesMovieChangeNotifier()
    {
        using var factory = new TestDbContextFactory();
        var movieId = (await factory.AddAsync(new Movie { Code = "ABC-123", Status = MovieStatus.Missing })).Id;

        var notifier = TestServices.MovieChangeNotifier();
        var notified = false;
        notifier.Changed += () => notified = true;

        var service = TestServices.MovieService(factory, notifier);
        await service.ToggleStatusAsync(movieId);

        Assert.True(notified);
    }

    [Fact]
    public async Task DeleteAsync_NotifiesMovieChangeNotifier()
    {
        using var factory = new TestDbContextFactory();
        var movieId = (await factory.AddAsync(new Movie { Code = "ABC-123" })).Id;

        var notifier = TestServices.MovieChangeNotifier();
        var notified = false;
        notifier.Changed += () => notified = true;

        var service = TestServices.MovieService(factory, notifier);
        await service.DeleteAsync(movieId);

        Assert.True(notified);
    }

    [Fact]
    public async Task AddActorToMovieAsync_LinksActorAndUpdatesMetaActresses()
    {
        using var factory = new TestDbContextFactory();
        var actor = new Actor { FirstName = "Yua", LastName = "Mikami" };
        var movie = new Movie { Code = "ABC-100" };
        await factory.AddRangeAsync(actor, movie);
        var actorId = actor.Id;
        var movieId = movie.Id;

        var service = TestServices.MovieService(factory);
        var result = await service.AddActorToMovieAsync(movieId, actorId);

        Assert.True(result.Success);
        await using var verifyDb = await factory.CreateDbContextAsync();
        Assert.True(await verifyDb.MovieActors.AnyAsync(ma => ma.MovieId == movieId && ma.ActorId == actorId));
        var reloaded = await verifyDb.Movies.FindAsync(movieId);
        Assert.Equal("Mikami Yua", reloaded!.MetaActresses);
        Assert.False(reloaded.HasUnmatchedActors);
    }

    [Fact]
    public async Task AddActorToMovieAsync_RejectsAlreadyLinkedActor()
    {
        using var factory = new TestDbContextFactory();
        int actorId, movieId;
        await using (var db = await factory.CreateDbContextAsync())
        {
            var actor = new Actor { FirstName = "Yua", LastName = "Mikami" };
            var movie = new Movie { Code = "ABC-100", MetaActresses = "Mikami Yua" };
            db.AddRange(actor, movie);
            await db.SaveChangesAsync();
            db.MovieActors.Add(new MovieActor { MovieId = movie.Id, ActorId = actor.Id });
            await db.SaveChangesAsync();
            actorId = actor.Id;
            movieId = movie.Id;
        }

        var service = TestServices.MovieService(factory);
        var result = await service.AddActorToMovieAsync(movieId, actorId);

        Assert.False(result.Success);
        Assert.Contains("already on this movie", result.ErrorMessage);
    }

    [Fact]
    public async Task AddActorToMovieAsync_CorrectsAnUnmatchedNameAlreadyInMetaActresses()
    {
        using var factory = new TestDbContextFactory();
        var actor = new Actor { FirstName = "Yua", LastName = "Mikami" };
        var movie = new Movie { Code = "ABC-100", MetaActresses = "Mikami Yua", HasUnmatchedActors = true, UnmatchedActorNames = "Mikami Yua" };
        await factory.AddRangeAsync(actor, movie);
        var actorId = actor.Id;
        var movieId = movie.Id;

        var service = TestServices.MovieService(factory);
        var result = await service.AddActorToMovieAsync(movieId, actorId);

        Assert.True(result.Success);
        await using var verifyDb = await factory.CreateDbContextAsync();
        var reloaded = await verifyDb.Movies.FindAsync(movieId);
        Assert.False(reloaded!.HasUnmatchedActors);
        Assert.Null(reloaded.UnmatchedActorNames);
    }

    [Fact]
    public async Task RemoveActorFromMovieAsync_UnlinksActorAndUpdatesMetaActresses()
    {
        using var factory = new TestDbContextFactory();
        int actorId, movieId;
        await using (var db = await factory.CreateDbContextAsync())
        {
            var mikami = new Actor { FirstName = "Yua", LastName = "Mikami" };
            var hashimoto = new Actor { FirstName = "Arina", LastName = "Hashimoto" };
            var movie = new Movie { Code = "ABC-100", MetaActresses = "Mikami Yua, Hashimoto Arina" };
            db.AddRange(mikami, hashimoto, movie);
            await db.SaveChangesAsync();
            db.MovieActors.Add(new MovieActor { MovieId = movie.Id, ActorId = mikami.Id });
            db.MovieActors.Add(new MovieActor { MovieId = movie.Id, ActorId = hashimoto.Id });
            await db.SaveChangesAsync();
            actorId = mikami.Id;
            movieId = movie.Id;
        }

        var service = TestServices.MovieService(factory);
        var result = await service.RemoveActorFromMovieAsync(movieId, actorId);

        Assert.True(result.Success);
        await using var verifyDb = await factory.CreateDbContextAsync();
        Assert.False(await verifyDb.MovieActors.AnyAsync(ma => ma.MovieId == movieId && ma.ActorId == actorId));
        var reloaded = await verifyDb.Movies.FindAsync(movieId);
        Assert.Equal("Hashimoto Arina", reloaded!.MetaActresses);
    }

    [Fact]
    public async Task RemoveActorFromMovieAsync_RejectsWhenNotLinked()
    {
        using var factory = new TestDbContextFactory();
        var actor = new Actor { FirstName = "Yua", LastName = "Mikami" };
        var movie = new Movie { Code = "ABC-100" };
        await factory.AddRangeAsync(actor, movie);
        var actorId = actor.Id;
        var movieId = movie.Id;

        var service = TestServices.MovieService(factory);
        var result = await service.RemoveActorFromMovieAsync(movieId, actorId);

        Assert.False(result.Success);
        Assert.Contains("not on this movie", result.ErrorMessage);
    }

    [Fact]
    public async Task RemoveActorFromMovieAsync_ByName_RemovesUnmatchedActorAndUpdatesMetaActresses()
    {
        using var factory = new TestDbContextFactory();
        var movie = new Movie
        {
            Code = "ABC-100",
            MetaActresses = "Untracked One, Untracked Two",
            HasUnmatchedActors = true,
            UnmatchedActorNames = "Untracked One, Untracked Two"
        };
        await factory.AddAsync(movie);
        var movieId = movie.Id;

        var service = TestServices.MovieService(factory);
        var result = await service.RemoveActorFromMovieAsync(movieId, "Untracked One");

        Assert.True(result.Success);
        await using var verifyDb = await factory.CreateDbContextAsync();
        var reloaded = await verifyDb.Movies.FindAsync(movieId);
        Assert.Equal("Untracked Two", reloaded!.MetaActresses);
        Assert.True(reloaded.HasUnmatchedActors);
        Assert.Equal("Untracked Two", reloaded.UnmatchedActorNames);
    }

    [Fact]
    public async Task RemoveActorFromMovieAsync_ByName_RemovesLastActorAndClearsMetaActressesAndUnmatched()
    {
        using var factory = new TestDbContextFactory();
        var movie = new Movie
        {
            Code = "ABC-100",
            MetaActresses = "Untracked One",
            HasUnmatchedActors = true,
            UnmatchedActorNames = "Untracked One"
        };
        await factory.AddAsync(movie);
        var movieId = movie.Id;

        var service = TestServices.MovieService(factory);
        var result = await service.RemoveActorFromMovieAsync(movieId, "Untracked One");

        Assert.True(result.Success);
        await using var verifyDb = await factory.CreateDbContextAsync();
        var reloaded = await verifyDb.Movies.FindAsync(movieId);
        Assert.Null(reloaded!.MetaActresses);
        Assert.False(reloaded.HasUnmatchedActors);
        Assert.Null(reloaded.UnmatchedActorNames);
    }

    [Theory]
    [InlineData("Nonexistent", "not on this movie")]
    [InlineData("   ", "required")]
    public async Task RemoveActorFromMovieAsync_ByName_RejectsAnUnusableName(string name, string expectedError)
    {
        using var factory = new TestDbContextFactory();
        var movieId = (await factory.AddAsync(new Movie { Code = "ABC-100", MetaActresses = "Untracked One" })).Id;

        var service = TestServices.MovieService(factory);
        var result = await service.RemoveActorFromMovieAsync(movieId, name);

        Assert.False(result.Success);
        Assert.Contains(expectedError, result.ErrorMessage);
    }

    [Fact]
    public async Task RemoveActorFromMovieAsync_ByName_NotifiesChangeAndChecksNfoConflict()
    {
        using var factory = new TestDbContextFactory();
        var notifier = TestServices.MovieChangeNotifier();
        var nfoSync = Substitute.For<INfoSyncService>();
        bool notified = false;
        notifier.Changed += () => notified = true;

        var movieId = (await factory.AddAsync(new Movie { Code = "ABC-100", MetaActresses = "Untracked One" })).Id;

        var service = TestServices.MovieService(factory, movieChangeNotifier: notifier, nfoSyncService: nfoSync);
        var result = await service.RemoveActorFromMovieAsync(movieId, "Untracked One");

        Assert.True(result.Success);
        Assert.True(notified);
        await nfoSync.Received(1).CheckMovieNfoConflictAsync(movieId, Arg.Any<CancellationToken>());
    }

    [Theory]
    [InlineData("add")]
    [InlineData("remove")]
    [InlineData("remove by name")]
    public async Task ACastEdit_NotifiesOnceItIsSaved_AndThenChecksTheNfo(string edit)
    {
        using var factory = new TestDbContextFactory();
        var actor = await factory.AddAsync(new Actor { FirstName = "Yua", LastName = "Mikami" });
        var movie = await factory.AddAsync(edit == "add"
            ? new Movie { Code = "ABC-100", MetaActresses = "Untracked One" }
            : new Movie { Code = "ABC-100", MetaActresses = "Mikami Yua, Untracked One", MovieActors = { new MovieActor { ActorId = actor.Id } } });

        var steps = new List<string>();
        string? SavedCast()
        {
            using var db = factory.CreateDbContext();
            return db.Movies.Where(m => m.Id == movie.Id).Select(m => m.MetaActresses).Single();
        }
        var notifier = TestServices.MovieChangeNotifier();
        notifier.Changed += () => steps.Add($"notified: {SavedCast()}");
        var nfoSync = Substitute.For<INfoSyncService>();
        nfoSync.When(n => n.CheckMovieNfoConflictAsync(movie.Id, Arg.Any<CancellationToken>())).Do(_ => steps.Add("checked"));
        var service = TestServices.MovieService(factory, movieChangeNotifier: notifier, nfoSyncService: nfoSync);

        var result = edit switch
        {
            "add" => await service.AddActorToMovieAsync(movie.Id, actor.Id),
            "remove" => await service.RemoveActorFromMovieAsync(movie.Id, actor.Id),
            _ => await service.RemoveActorFromMovieAsync(movie.Id, "Untracked One"),
        };

        Assert.True(result.Success);
        var expected = edit switch { "add" => "Untracked One, Mikami Yua", "remove" => "Untracked One", _ => "Mikami Yua" };
        Assert.Equal([$"notified: {expected}", "checked"], steps);
    }

    [Fact]
    public async Task AddActorToMovieAsync_ImmediatelyFlagsNfoConflict_WithoutWaitingForRescan()
    {
        using var factory = new TestDbContextFactory();
        using var root = new TempDirectory();

        var folder = root.AddMovieFolder("ACT-001");
        await File.WriteAllTextAsync(Path.Combine(folder, "ACT-001.nfo"), "<movie><actor><name>Hashimoto Arina</name></actor></movie>");

        var actor = new Actor { FirstName = "Yua", LastName = "Mikami" };
        var movie = new Movie { Code = "ACT-001", Status = MovieStatus.Got };
        await factory.AddRangeAsync(actor, movie);
        var actorId = actor.Id;
        var movieId = movie.Id;

        var (service, _) = CreateServiceWithRealNfoSync(factory, root);
        var result = await service.AddActorToMovieAsync(movieId, actorId);
        Assert.True(result.Success);

        // Linking Yua Mikami makes the canonical cast ["Yua Mikami"] vs. the .nfo's
        // ["Hashimoto Arina"] — a real mismatch, expected to be flagged immediately rather than on
        // the next rescan.
        await using var verifyDb = await factory.CreateDbContextAsync();
        var reloadedMovie = await verifyDb.Movies.FindAsync(movieId);
        Assert.NotNull(reloadedMovie);
        Assert.NotEqual(NfoDriftKind.None, reloadedMovie!.NfoDriftKind);
    }

    [Fact]
    public async Task AddActorToMovieAsync_NotifiesMovieChangeNotifier()
    {
        using var factory = new TestDbContextFactory();
        var actor = new Actor { FirstName = "Yua", LastName = "Mikami" };
        var movie = new Movie { Code = "ABC-100" };
        await factory.AddRangeAsync(actor, movie);
        var actorId = actor.Id;
        var movieId = movie.Id;

        var notifier = TestServices.MovieChangeNotifier();
        var notified = false;
        notifier.Changed += () => notified = true;

        var service = TestServices.MovieService(factory, notifier);
        await service.AddActorToMovieAsync(movieId, actorId);

        Assert.True(notified);
    }

    [Fact]
    public async Task UpdateMetadataAsync_UpdatesAllFields()
    {
        using var factory = new TestDbContextFactory();
        var movieId = (await factory.AddAsync(new Movie { Code = "ABC-100", MetaRuntimeMinutes = 120 })).Id;

        var releaseDate = new DateTime(2024, 3, 15, 0, 0, 0, DateTimeKind.Utc);
        var update = new MovieMetadataUpdate(
            Title: " Manual Title ",
            MetaTitle: "Display Title",
            MetaOriginalTitle: "Original Title",
            MetaReleaseDate: releaseDate,
            MetaStudio: "Studio",
            MetaLabel: "Label",
            MetaSeries: "Series",
            MetaDirector: "Director",
            MetaDescription: "Overview text.");

        var service = TestServices.MovieService(factory);
        var result = await service.UpdateMetadataAsync(movieId, update);

        Assert.True(result.Success);
        await using var verifyDb = await factory.CreateDbContextAsync();
        var reloaded = await verifyDb.Movies.SingleAsync(m => m.Id == movieId);
        Assert.Equal("Manual Title", reloaded.Title);
        Assert.Equal("Display Title", reloaded.MetaTitle);
        Assert.Equal("Original Title", reloaded.MetaOriginalTitle);
        Assert.Equal(releaseDate, reloaded.MetaReleaseDate);
        Assert.Equal("Studio", reloaded.MetaStudio);
        Assert.Equal("Label", reloaded.MetaLabel);
        Assert.Equal("Series", reloaded.MetaSeries);
        Assert.Equal("Director", reloaded.MetaDirector);
        // Runtime isn't editable here — saving leaves the stored value as it was.
        Assert.Equal(120, reloaded.MetaRuntimeMinutes);
        Assert.Equal("Overview text.", reloaded.MetaDescription);
    }

    private static MovieMetadataUpdate TitleOnlyUpdate(string title) =>
        new(null, title, null, null, null, null, null, null, null, null);

    [Fact]
    public async Task UpdateMetadataAsync_FolderWithoutNfo_CreatesItAndMarksTheSourceLocal()
    {
        using var factory = new TestDbContextFactory();
        var movieId = await AddMovieAsync(factory, "ABC-100");
        var library = Substitute.For<ITestLocalLibrary>();
        library.ResolveNfoFilePathAsync("ABC-100", Arg.Any<CancellationToken>()).Returns((string?)null);
        library.ResolveMovieFolderPathAsync("ABC-100", Arg.Any<CancellationToken>()).Returns("/library/ABC-100");
        library.CreateNfoAsync("ABC-100", Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(true);

        var result = await TestServices.MovieService(factory, folderResolver: library, nfoStore: library).UpdateMetadataAsync(movieId, TitleOnlyUpdate("Edited"));

        Assert.True(result.Success);
        Assert.Null(result.ErrorMessage);
        await library.Received(1).CreateNfoAsync("ABC-100", Arg.Is<string>(nfo => nfo.Contains("<title>Edited</title>")), Arg.Any<CancellationToken>());
        await using var db = await factory.CreateDbContextAsync();
        Assert.Equal("Local", (await db.Movies.SingleAsync(m => m.Id == movieId)).MetaSourceName);
    }

    [Fact]
    public async Task UpdateMetadataAsync_FolderWithoutNfo_WithoutCreateMissingNfo_SavesButWritesNoFile()
    {
        using var factory = new TestDbContextFactory();
        var movieId = await AddMovieAsync(factory, "ABC-100");
        var library = Substitute.For<ITestLocalLibrary>();
        library.ResolveNfoFilePathAsync("ABC-100", Arg.Any<CancellationToken>()).Returns((string?)null);
        library.ResolveMovieFolderPathAsync("ABC-100", Arg.Any<CancellationToken>()).Returns("/library/ABC-100");

        var result = await TestServices.MovieService(factory, folderResolver: library, nfoStore: library)
            .UpdateMetadataAsync(movieId, TitleOnlyUpdate("Edited"), createMissingNfo: false);

        Assert.True(result.Success);
        Assert.Null(result.ErrorMessage);
        await library.DidNotReceiveWithAnyArgs().CreateNfoAsync(default!, default!, default);
        await using var db = await factory.CreateDbContextAsync();
        Assert.Equal("Edited", (await db.Movies.SingleAsync(m => m.Id == movieId)).MetaTitle);
    }

    [Fact]
    public async Task UpdateMetadataAsync_NfoCannotBeCreated_StillSavesTheEditsAndReturnsAWarning()
    {
        using var factory = new TestDbContextFactory();
        var movieId = await AddMovieAsync(factory, "ABC-100");
        var library = Substitute.For<ITestLocalLibrary>();
        library.ResolveNfoFilePathAsync("ABC-100", Arg.Any<CancellationToken>()).Returns((string?)null);
        library.ResolveMovieFolderPathAsync("ABC-100", Arg.Any<CancellationToken>()).Returns("/library/ABC-100");
        library.CreateNfoAsync("ABC-100", Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(false);

        var result = await TestServices.MovieService(factory, folderResolver: library, nfoStore: library).UpdateMetadataAsync(movieId, TitleOnlyUpdate("Edited"));

        Assert.True(result.Success);
        Assert.False(string.IsNullOrWhiteSpace(result.ErrorMessage));
        await using var db = await factory.CreateDbContextAsync();
        Assert.Equal("Edited", (await db.Movies.SingleAsync(m => m.Id == movieId)).MetaTitle);
    }

    [Fact]
    public async Task UpdateMetadataAsync_ExistingNfo_IsNotTouched()
    {
        using var factory = new TestDbContextFactory();
        var movieId = await AddMovieAsync(factory, "ABC-100");
        var library = Substitute.For<ITestLocalLibrary>();
        library.ResolveNfoFilePathAsync("ABC-100", Arg.Any<CancellationToken>()).Returns("/library/ABC-100/ABC-100.nfo");

        var result = await TestServices.MovieService(factory, folderResolver: library, nfoStore: library).UpdateMetadataAsync(movieId, TitleOnlyUpdate("Edited"));

        Assert.Null(result.ErrorMessage);
        await library.DidNotReceiveWithAnyArgs().CreateNfoAsync(default!, default!, default);
    }

    [Fact]
    public async Task UpdateMetadataAsync_SetsTheContentType_AndNullLeavesItUnchanged()
    {
        using var factory = new TestDbContextFactory();
        var movieId = await AddMovieAsync(factory, "ABC-100");
        var service = TestServices.MovieService(factory);

        await service.UpdateMetadataAsync(movieId, TitleOnlyUpdate("A") with { ContentType = MovieContentType.Decensored });
        await using (var db = await factory.CreateDbContextAsync())
        {
            Assert.Equal(MovieContentType.Decensored, (await db.Movies.SingleAsync(m => m.Id == movieId)).ContentType);
        }

        await service.UpdateMetadataAsync(movieId, TitleOnlyUpdate("B"));
        await using var verifyDb = await factory.CreateDbContextAsync();
        Assert.Equal(MovieContentType.Decensored, (await verifyDb.Movies.SingleAsync(m => m.Id == movieId)).ContentType);
    }

    [Fact]
    public async Task UpdateMetadataAsync_BlankStringsAreStoredAsNull()
    {
        using var factory = new TestDbContextFactory();
        var movieId = (await factory.AddAsync(new Movie { Code = "ABC-100", MetaStudio = "Old Studio", Notes = "Old notes" })).Id;

        var update = new MovieMetadataUpdate(null, null, null, null, "   ", null, null, null, null);

        var service = TestServices.MovieService(factory);
        var result = await service.UpdateMetadataAsync(movieId, update);

        Assert.True(result.Success);
        await using var verifyDb = await factory.CreateDbContextAsync();
        var reloaded = await verifyDb.Movies.SingleAsync(m => m.Id == movieId);
        Assert.Null(reloaded.MetaStudio);
        // Notes isn't part of the metadata editor — saving leaves it as it was.
        Assert.Equal("Old notes", reloaded.Notes);
    }

    [Fact]
    public async Task UpdateMetadataAsync_UnknownMovie_Fails()
    {
        using var factory = new TestDbContextFactory();
        var service = TestServices.MovieService(factory);

        var update = new MovieMetadataUpdate(null, null, null, null, null, null, null, null, null);
        var result = await service.UpdateMetadataAsync(999, update);

        Assert.False(result.Success);
    }

    [Fact]
    public async Task UpdateMetadataAsync_NotifiesMovieChangeNotifier()
    {
        using var factory = new TestDbContextFactory();
        var movieId = (await factory.AddAsync(new Movie { Code = "ABC-100" })).Id;

        var notifier = TestServices.MovieChangeNotifier();
        var notified = false;
        notifier.Changed += () => notified = true;

        var service = TestServices.MovieService(factory, notifier);
        var update = new MovieMetadataUpdate(null, null, null, null, null, null, null, null, null);
        await service.UpdateMetadataAsync(movieId, update);

        Assert.True(notified);
    }

    [Fact]
    public async Task UpdateMetadataAsync_NeverWritesToDisk_ButFlagsConflictForAnyFieldThatNowDiffers()
    {
        using var factory = new TestDbContextFactory();
        using var root = new TempDirectory();

        // The metadata editor modal only ever updates the DB — Save must never
        // touch the .nfo file itself, even for a field whose element already has a value.
        var folder = root.AddMovieFolder("MET-001");
        var nfoPath = Path.Combine(folder, "MET-001.nfo");
        await File.WriteAllTextAsync(nfoPath, """
            <?xml version="1.0" encoding="UTF-8"?>
            <movie>
              <title>Old Title</title>
              <runtime>90</runtime>
              <releasedate>2020-01-01</releasedate>
            </movie>
            """);
        var originalXml = await File.ReadAllTextAsync(nfoPath);

        var movieId = (await factory.AddAsync(new Movie { Code = "MET-001", Status = MovieStatus.Got, MetaRuntimeMinutes = 105 })).Id;

        var (service, _) = CreateServiceWithRealNfoSync(factory, root);
        var update = new MovieMetadataUpdate(
            Title: "Javbuddy-only manual title",
            MetaTitle: "New Title",
            MetaOriginalTitle: null,
            MetaReleaseDate: new DateTime(2024, 6, 1),
            MetaStudio: null,
            MetaLabel: null,
            MetaSeries: null,
            MetaDirector: null,
            MetaDescription: null);

        var result = await service.UpdateMetadataAsync(movieId, update);
        Assert.True(result.Success);

        Assert.Equal(originalXml, await File.ReadAllTextAsync(nfoPath));

        await using var verifyDb = await factory.CreateDbContextAsync();
        var reloaded = await verifyDb.Movies.SingleAsync(m => m.Id == movieId);
        Assert.Null(reloaded.MediaNfoLastWriteUtc);
        Assert.NotEqual(NfoDriftKind.None, reloaded.NfoDriftKind);
        Assert.Contains("Title: .nfo has 'Old Title', canonical is 'New Title'", reloaded.NfoConflictDetails);
        Assert.Contains("Release date: .nfo has '2020-01-01', canonical is '2024-06-01'", reloaded.NfoConflictDetails);
        Assert.Contains("Runtime: .nfo has '90' minutes, canonical is '105' minutes", reloaded.NfoConflictDetails);
        // Title has no .nfo counterpart at all — never mentioned in a conflict message.
        Assert.DoesNotContain("Javbuddy-only manual title", reloaded.NfoConflictDetails);
    }

    [Fact]
    public async Task UpdateMetadataAsync_NoLocalNfo_StillUpdatesDatabase()
    {
        using var factory = new TestDbContextFactory();
        using var root = new TempDirectory();

        var movieId = (await factory.AddAsync(new Movie { Code = "MET-002", Status = MovieStatus.Missing })).Id;

        var (service, _) = CreateServiceWithRealNfoSync(factory, root);
        var update = new MovieMetadataUpdate(null, "New Title", null, null, null, null, null, null, null);

        var result = await service.UpdateMetadataAsync(movieId, update);

        Assert.True(result.Success);
        await using var verifyDb = await factory.CreateDbContextAsync();
        var reloaded = await verifyDb.Movies.SingleAsync(m => m.Id == movieId);
        Assert.Equal("New Title", reloaded.MetaTitle);
    }

    [Fact]
    public async Task UpdateMetadataAsync_EditedFieldHasNoExistingNfoElementValue_FlagsNfoConflict()
    {
        using var factory = new TestDbContextFactory();
        using var root = new TempDirectory();

        // <director></director> exists but is blank. The modal never writes to the .nfo, so
        // this must surface as a conflict rather than silently vanish.
        var folder = root.AddMovieFolder("MET-003");
        await File.WriteAllTextAsync(Path.Combine(folder, "MET-003.nfo"), "<movie><director></director></movie>");

        var movieId = (await factory.AddAsync(new Movie { Code = "MET-003", Status = MovieStatus.Got })).Id;

        var (service, _) = CreateServiceWithRealNfoSync(factory, root);
        var update = new MovieMetadataUpdate(null, null, null, null, null, null, null, "New Director", null);

        var result = await service.UpdateMetadataAsync(movieId, update);
        Assert.True(result.Success);

        await using var verifyDb = await factory.CreateDbContextAsync();
        var reloaded = await verifyDb.Movies.SingleAsync(m => m.Id == movieId);
        Assert.Equal("New Director", reloaded.MetaDirector);
        Assert.NotEqual(NfoDriftKind.None, reloaded.NfoDriftKind);
        Assert.Contains("Director", reloaded.NfoConflictDetails);

        // The .nfo itself was never touched.
        var nfoXml = await File.ReadAllTextAsync(Path.Combine(folder, "MET-003.nfo"));
        Assert.Equal("<movie><director></director></movie>", nfoXml);
    }

    [Fact]
    public async Task UpdateMetadataAsync_FieldWithNoNfoElementAtAll_FlagsNfoConflict()
    {
        using var factory = new TestDbContextFactory();
        using var root = new TempDirectory();

        var folder = root.AddMovieFolder("MET-004");
        await File.WriteAllTextAsync(Path.Combine(folder, "MET-004.nfo"), "<movie><title>T</title></movie>");

        var movieId = (await factory.AddAsync(new Movie { Code = "MET-004", Status = MovieStatus.Got })).Id;

        var (service, _) = CreateServiceWithRealNfoSync(factory, root);
        var update = new MovieMetadataUpdate(null, null, null, null, null, "New Label", null, null, null);

        var result = await service.UpdateMetadataAsync(movieId, update);
        Assert.True(result.Success);

        await using var verifyDb = await factory.CreateDbContextAsync();
        var reloaded = await verifyDb.Movies.SingleAsync(m => m.Id == movieId);
        Assert.NotEqual(NfoDriftKind.None, reloaded.NfoDriftKind);
        Assert.Contains("Label", reloaded.NfoConflictDetails);
    }

    [Fact]
    public async Task UpdateMetadataAsync_FieldNowMatchesNfo_ClearsPriorConflictForThatField()
    {
        using var factory = new TestDbContextFactory();
        using var root = new TempDirectory();

        var folder = root.AddMovieFolder("MET-005");
        await File.WriteAllTextAsync(Path.Combine(folder, "MET-005.nfo"), "<movie><label>Matching</label></movie>");

        var movie = new Movie
        {
            Code = "MET-005",
            Status = MovieStatus.Got,
            MetaLabel = "Stale",
            NfoDriftKind = NfoDriftKind.ExternalEdit,
            NfoConflictDetails = "Label: .nfo has 'Matching', canonical is 'Stale'",
        };
        await factory.AddAsync(movie);
        var movieId = movie.Id;

        var (service, _) = CreateServiceWithRealNfoSync(factory, root);
        var update = new MovieMetadataUpdate(null, null, null, null, null, "Matching", null, null, null);

        var result = await service.UpdateMetadataAsync(movieId, update);
        Assert.True(result.Success);

        await using var verifyDb = await factory.CreateDbContextAsync();
        var reloaded = await verifyDb.Movies.SingleAsync(m => m.Id == movieId);
        Assert.Equal(NfoDriftKind.None, reloaded.NfoDriftKind);
        Assert.Null(reloaded.NfoConflictDetails);
    }

    [Fact]
    public async Task UpdateMetadataAsync_PreservesUnrelatedActorConflict()
    {
        using var factory = new TestDbContextFactory();
        using var root = new TempDirectory();

        var folder = root.AddMovieFolder("MET-006");
        await File.WriteAllTextAsync(Path.Combine(folder, "MET-006.nfo"), "<movie><title>Old</title><actor><name>Someone Else</name></actor></movie>");

        int movieId;
        await using (var db = await factory.CreateDbContextAsync())
        {
            var actor = new Actor { FirstName = "Yua", LastName = "Mikami" };
            var movie = new Movie
            {
                Code = "MET-006",
                Status = MovieStatus.Got,
                MetaActresses = "Mikami Yua",
                NfoDriftKind = NfoDriftKind.ExternalEdit,
                NfoConflictDetails = "pre-existing actor drift",
            };
            db.AddRange(actor, movie);
            await db.SaveChangesAsync();
            db.MovieActors.Add(new MovieActor { MovieId = movie.Id, ActorId = actor.Id });
            await db.SaveChangesAsync();
            movieId = movie.Id;
        }

        var (service, _) = CreateServiceWithRealNfoSync(factory, root);
        // Title now matches the .nfo's existing (non-blank) value, so it contributes no new
        // conflict — but the real, pre-existing actor mismatch (Yua Mikami vs. "Someone Else")
        // must still be recomputed and reported, not silently dropped.
        var update = new MovieMetadataUpdate(null, "Old", null, null, null, null, null, null, null);

        var result = await service.UpdateMetadataAsync(movieId, update);
        Assert.True(result.Success);

        await using var verifyDb = await factory.CreateDbContextAsync();
        var reloaded = await verifyDb.Movies.SingleAsync(m => m.Id == movieId);
        Assert.NotEqual(NfoDriftKind.None, reloaded.NfoDriftKind);
        Assert.Contains("Someone Else", reloaded.NfoConflictDetails);
    }

    [Fact]
    public async Task FetchJavinizerMetadataAsync_NotConfigured_Fails()
    {
        using var factory = new TestDbContextFactory();
        var movieId = (await factory.AddAsync(new Movie { Code = "ABC-100" })).Id;

        var service = TestServices.MovieService(factory);
        var result = await service.FetchJavinizerMetadataAsync(movieId);

        Assert.False(result.Success);
        Assert.Equal(JavinizerScrapeFailure.NotConfigured, result.Failure);
        Assert.Null(result.Scraped);
    }

    [Fact]
    public async Task FetchJavinizerMetadataAsync_ClientWithoutSettings_IsNotConfigured_AndScrapesNothing()
    {
        using var factory = new TestDbContextFactory();
        var movieId = await SeedMovieAsync(factory, new Movie { Code = "ABC-100" });
        var javinizerClient = Substitute.For<IJavinizerClient>();
        javinizerClient.GetBaseUrlAsync(Arg.Any<CancellationToken>()).Returns((string?)null);

        var result = await TestServices.MovieService(factory, javinizerClient: javinizerClient).FetchJavinizerMetadataAsync(movieId);

        Assert.False(result.Success);
        Assert.Equal(JavinizerScrapeFailure.NotConfigured, result.Failure);
        await javinizerClient.DidNotReceive().ScrapeAsync(Arg.Any<string>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task FetchJavinizerMetadataAsync_UnknownMovie_Fails()
    {
        using var factory = new TestDbContextFactory();
        var javinizerClient = Substitute.For<IJavinizerClient>();
        var service = TestServices.MovieService(factory, javinizerClient: javinizerClient);

        var result = await service.FetchJavinizerMetadataAsync(999);

        Assert.False(result.Success);
        Assert.Equal("Movie not found.", result.ErrorMessage);
    }

    [Fact]
    public async Task FetchJavinizerMetadataAsync_ScrapeSucceeds_ReturnsScrapedMetadataWithoutTouchingTheDb()
    {
        using var factory = new TestDbContextFactory();
        var movieId = (await factory.AddAsync(new Movie { Code = "ABC-100" })).Id;

        var scraped = CreateScrapedMovie();
        var javinizerClient = Substitute.For<IJavinizerClient>();
        javinizerClient.ScrapeAsync("ABC-100", Arg.Any<CancellationToken>())
            .Returns(new JavinizerScrapeResult(true, scraped, null));

        var service = TestServices.MovieService(factory, javinizerClient: javinizerClient);
        var result = await service.FetchJavinizerMetadataAsync(movieId);

        Assert.True(result.Success);
        Assert.Same(scraped, result.Scraped);

        await using var verifyDb = await factory.CreateDbContextAsync();
        var reloaded = await verifyDb.Movies.SingleAsync(m => m.Id == movieId);
        Assert.Null(reloaded.MetaTitle);
    }

    [Fact]
    public async Task FetchJavinizerMetadataAsync_ReturnsTheScrapedCastAsApplyingItWouldStoreIt()
    {
        using var factory = new TestDbContextFactory();
        var actor = new Actor { FirstName = "Yua", LastName = "Mikami" };
        actor.Aliases.Add(new ActorAlias { Name = "Minami Riona" });
        var movie = new Movie { Code = "ABC-100", MetaActresses = "Mikami Yua" };
        await factory.AddRangeAsync(actor, movie);
        var movieId = movie.Id;

        var scraped = CreateScrapedMovie();
        scraped.Actresses = [new ActressViewDto { FirstName = "Yua", LastName = "Mikami" }, new ActressViewDto { FirstName = "Riona", LastName = "Minami" }];
        var javinizerClient = Substitute.For<IJavinizerClient>();
        javinizerClient.ScrapeAsync("ABC-100", Arg.Any<CancellationToken>())
            .Returns(new JavinizerScrapeResult(true, scraped, null));

        var result = await TestServices.MovieService(factory, javinizerClient: javinizerClient).FetchJavinizerMetadataAsync(movieId);

        Assert.Equal("Mikami Yua", result.Actresses);
    }

    [Theory]
    [InlineData(5700.0, true)]
    [InlineData(7200.0, false)] // downloaded again, at full length
    public async Task FetchJavinizerMetadataAsync_SaysWhetherTheMoviesVideoIsAShortenedOne(double durationSeconds, bool expected)
    {
        using var factory = new TestDbContextFactory();
        var movie = await factory.AddAsync(new Movie { Code = "ABC-100", LocalFileSizeBytes = 1000, MediaDurationSeconds = durationSeconds });
        await factory.AddAsync(new CompletedSceneRemoval { MovieId = movie.Id, OriginalDurationSeconds = 7200, NewDurationSeconds = 5700, RemovedAt = DateTime.UtcNow });
        var javinizerClient = Substitute.For<IJavinizerClient>();
        javinizerClient.ScrapeAsync("ABC-100", Arg.Any<CancellationToken>()).Returns(new JavinizerScrapeResult(true, CreateScrapedMovie(), null));

        var result = await TestServices.MovieService(factory, javinizerClient: javinizerClient).FetchJavinizerMetadataAsync(movie.Id);

        Assert.True(result.Success);
        Assert.Equal(expected, result.IsShortened);
    }

    [Theory]
    [InlineData(0, 120)] // javinizer-go doesn't know it
    [InlineData(150, 150)]
    public async Task ApplyJavinizerMetadataAsync_ImportRuntime_NeverStoresAnUnknownOne(int scrapedRuntime, int expected)
    {
        using var factory = new TestDbContextFactory();
        var movie = await factory.AddAsync(new Movie { Code = "ABC-100", MetaRuntimeMinutes = 120 });

        var result = await TestServices.MovieService(factory).ApplyJavinizerMetadataAsync(
            movie.Id, new MovieViewDto { Runtime = scrapedRuntime }, new MovieMetadataImportOptions { ImportRuntime = true });

        Assert.True(result.Success);
        await using var db = await factory.CreateDbContextAsync();
        Assert.Equal(expected, (await db.Movies.SingleAsync()).MetaRuntimeMinutes);
    }

    [Fact]
    public async Task FetchJavinizerMetadataAsync_ScrapeFails_ReturnsError()
    {
        using var factory = new TestDbContextFactory();
        var movieId = (await factory.AddAsync(new Movie { Code = "ABC-100" })).Id;

        var javinizerClient = Substitute.For<IJavinizerClient>();
        javinizerClient.ScrapeAsync("ABC-100", Arg.Any<CancellationToken>())
            .Returns(new JavinizerScrapeResult(false, null, "code not found", JavinizerScrapeFailure.NotFound));

        var service = TestServices.MovieService(factory, javinizerClient: javinizerClient);
        var result = await service.FetchJavinizerMetadataAsync(movieId);

        Assert.False(result.Success);
        Assert.Equal("code not found", result.ErrorMessage);
        Assert.Equal(JavinizerScrapeFailure.NotFound, result.Failure);
    }

    [Fact]
    public async Task ApplyJavinizerMetadataAsync_AppliesOnlySelectedFields()
    {
        using var factory = new TestDbContextFactory();
        var movieId = (await factory.AddAsync(new Movie { Code = "ABC-100", MetaStudio = "Old Studio", MetaDirector = "Old Director" })).Id;

        var scraped = CreateScrapedMovie();
        var options = new MovieMetadataImportOptions { ImportTitle = true, ImportStudio = true };

        var service = TestServices.MovieService(factory);
        var result = await service.ApplyJavinizerMetadataAsync(movieId, scraped, options);

        Assert.True(result.Success);
        await using var verifyDb = await factory.CreateDbContextAsync();
        var reloaded = await verifyDb.Movies.SingleAsync(m => m.Id == movieId);
        Assert.Equal("ABC-100 New Title", reloaded.MetaTitle);
        Assert.Equal("New Studio", reloaded.MetaStudio);
        // Not selected — left untouched even though the scrape carried a different value.
        Assert.Equal("Old Director", reloaded.MetaDirector);
        Assert.Null(reloaded.MetaOriginalTitle);
        Assert.Null(reloaded.MetaGenres);
    }

    [Fact]
    public async Task ApplyJavinizerMetadataAsync_ImportActresses_SynchronizesMovieActorAssociation()
    {
        using var factory = new TestDbContextFactory();
        var actor = new Actor { FirstName = "Yua", LastName = "Mikami" };
        var movie = new Movie { Code = "ABC-100" };
        await factory.AddRangeAsync(actor, movie);
        var movieId = movie.Id;

        var scraped = CreateScrapedMovie();
        var options = new MovieMetadataImportOptions { ImportActresses = true };

        var service = TestServices.MovieService(factory);
        var result = await service.ApplyJavinizerMetadataAsync(movieId, scraped, options);

        Assert.True(result.Success);
        await using var verifyDb = await factory.CreateDbContextAsync();
        var reloaded = await verifyDb.Movies.SingleAsync(m => m.Id == movieId);
        Assert.Equal("Mikami Yua", reloaded.MetaActresses);
        Assert.True(await verifyDb.MovieActors.AnyAsync(ma => ma.MovieId == movieId));
    }

    [Fact]
    public async Task ApplyJavinizerMetadataAsync_ImportGenres_ReplacesTheTags_AndKeepsAGenreWithACommaWhole()
    {
        using var factory = new TestDbContextFactory();
        var movie = new Movie { Code = "ABC-100", MetaGenres = "Old" };
        var drama = new Tag { Name = "Drama" };
        await factory.AddRangeAsync(drama, new MovieTag { Movie = movie, Tag = new Tag { Name = "Old" } });
        var scraped = CreateScrapedMovie();
        scraped.Genres = [new GenreViewDto { Name = "drama" }, new GenreViewDto { Name = "Big, Bold" }];

        var result = await TestServices.MovieService(factory).ApplyJavinizerMetadataAsync(movie.Id, scraped, new MovieMetadataImportOptions { ImportGenres = true });

        Assert.True(result.Success);
        await using var verifyDb = await factory.CreateDbContextAsync();
        var reloaded = await verifyDb.Movies.SingleAsync();
        Assert.Equal("Big, Bold, Drama", reloaded.MetaGenres);
        Assert.Null(reloaded.MetaTitle);
        var tags = await verifyDb.MovieTags.Where(mt => mt.MovieId == movie.Id).Select(mt => mt.Tag!).ToListAsync();
        Assert.Equal([("Big, Bold", true), ("Drama", false)], tags.Select(t => (t.Name, t.NeedsReview)).OrderBy(t => t.Name, StringComparer.Ordinal));
        Assert.Contains(tags, t => t.Id == drama.Id);
    }

    [Fact]
    public async Task ApplyJavinizerMetadataAsync_ActressesNotSelected_DoesNotSynchronize()
    {
        using var factory = new TestDbContextFactory();
        var actor = new Actor { FirstName = "Yua", LastName = "Mikami" };
        var movie = new Movie { Code = "ABC-100" };
        await factory.AddRangeAsync(actor, movie);
        var movieId = movie.Id;

        var scraped = CreateScrapedMovie();
        var options = new MovieMetadataImportOptions { ImportTitle = true };

        var service = TestServices.MovieService(factory);
        var result = await service.ApplyJavinizerMetadataAsync(movieId, scraped, options);

        Assert.True(result.Success);
        await using var verifyDb = await factory.CreateDbContextAsync();
        var reloaded = await verifyDb.Movies.SingleAsync(m => m.Id == movieId);
        Assert.Null(reloaded.MetaActresses);
        Assert.False(await verifyDb.MovieActors.AnyAsync(ma => ma.MovieId == movieId));
    }

    [Fact]
    public async Task ApplyJavinizerMetadataAsync_ImportCover_SetsCoverAndBackdrop()
    {
        using var factory = new TestDbContextFactory();
        var movieId = (await factory.AddAsync(new Movie { Code = "ABC-100" })).Id;

        var scraped = CreateScrapedMovie();
        var options = new MovieMetadataImportOptions { ImportCover = true };

        var service = TestServices.MovieService(factory);
        var result = await service.ApplyJavinizerMetadataAsync(movieId, scraped, options);

        Assert.True(result.Success);
        await using var verifyDb = await factory.CreateDbContextAsync();
        var reloaded = await verifyDb.Movies.SingleAsync(m => m.Id == movieId);
        Assert.Equal("https://example.com/new-cover.jpg", reloaded.MetaCoverUrl);
        Assert.Equal("https://example.com/new-cover.jpg", reloaded.MetaBackdropUrl);
    }

    private static readonly MovieMetadataImportOptions EveryField = new()
    {
        ImportTitle = true,
        ImportOriginalTitle = true,
        ImportReleaseDate = true,
        ImportStudio = true,
        ImportLabel = true,
        ImportSeries = true,
        ImportDirector = true,
        ImportRuntime = true,
        ImportDescription = true,
        ImportActresses = true,
        ImportGenres = true,
        ImportCover = true,
    };

    private static async Task<(MovieMetadataApplied Result, Movie Movie)> ApplyAsync(TestDbContextFactory factory, int movieId, MovieViewDto scraped, MovieMetadataImportOptions options)
    {
        var result = await TestServices.MovieService(factory).ApplyJavinizerMetadataAsync(movieId, scraped, options);
        await using var db = await factory.CreateDbContextAsync();
        return (Assert.IsType<MovieMetadataApplied>(result), await db.Movies.Include(m => m.MovieTags).Include(m => m.MovieActors).AsSingleQuery().SingleAsync(m => m.Id == movieId));
    }

    [Fact]
    public async Task ApplyJavinizerMetadataAsync_SaysWhichFieldsChanged_AndNoneTheSecondTime()
    {
        using var factory = new TestDbContextFactory();
        var movieId = (await factory.AddAsync(new Movie { Code = "ABC-100", MetaStudio = "New Studio", MetaRuntimeMinutes = 130 })).Id;

        var (first, _) = await ApplyAsync(factory, movieId, CreateScrapedMovie(), EveryField);
        var (second, movie) = await ApplyAsync(factory, movieId, CreateScrapedMovie(), EveryField);

        MovieMetadataField[] same = [MovieMetadataField.Studio, MovieMetadataField.Runtime];
        Assert.Equal(same.Order(), first.Unchanged.Order());
        Assert.Equal(Enum.GetValues<MovieMetadataField>().Except(same).Order(), first.Applied.Order());
        Assert.Empty(second.Applied);
        Assert.Equal(Enum.GetValues<MovieMetadataField>().Order(), second.Unchanged.Order());
        Assert.Equal(("ABC-100 New Title", "Drama"), (movie.MetaTitle, movie.MetaGenres));
    }

    /// <summary>A scrape can have nothing for a field, or only blanks: the field keeps its value.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ApplyJavinizerMetadataAsync_NothingIncoming_KeepsEveryField(bool blanks)
    {
        using var factory = new TestDbContextFactory();
        var movieId = (await factory.AddAsync(new Movie { Code = "ABC-100" })).Id;
        var (_, before) = await ApplyAsync(factory, movieId, CreateScrapedMovie(), EveryField);

        var (result, after) = await ApplyAsync(
            factory,
            movieId,
            blanks
                ? new MovieViewDto
                {
                    Title = " ",
                    OriginalTitle = "",
                    Description = " ",
                    Director = "",
                    Maker = " ",
                    Label = "",
                    Series = " ",
                    CoverUrl = "",
                    Actresses = [new ActressViewDto { FirstName = " ", LastName = "" }],
                    Genres = [new GenreViewDto { Name = " " }],
                }
                : new MovieViewDto(),
            EveryField);

        Assert.Empty(result.Applied);
        Assert.Equal(Enum.GetValues<MovieMetadataField>().Order(), result.Unchanged.Order());
        static object?[] Values(Movie m) =>
            [m.MetaTitle, m.MetaOriginalTitle, m.MetaReleaseDate, m.MetaStudio, m.MetaLabel, m.MetaSeries, m.MetaDirector, m.MetaRuntimeMinutes, m.MetaDescription, m.MetaActresses, m.MetaGenres, m.MetaCoverUrl, m.MetaBackdropUrl, m.MovieTags.Count, m.MovieActors.Count];
        Assert.DoesNotContain(null, Values(before));
        Assert.Equal(Values(before), Values(after));
    }

    /// <summary>Another save stores the same studio just before this one: only what this one changed
    /// counts.</summary>
    [Fact]
    public async Task ApplyJavinizerMetadataAsync_DoesNotCountWhatAnotherSaveChangedFirst()
    {
        var race = new BeforeNextSave();
        using var factory = new TestDbContextFactory(race);
        var movieId = (await factory.AddAsync(new Movie { Code = "ABC-100", MetaTitle = "Old", MetaStudio = "Old" })).Id;
        race.Do(async () =>
        {
            await using var db = await factory.CreateDbContextAsync();
            (await db.Movies.SingleAsync()).MetaStudio = "New Studio";
            await db.SaveChangesAsync();
        });

        var (result, movie) = await ApplyAsync(factory, movieId, CreateScrapedMovie(), new MovieMetadataImportOptions { ImportTitle = true, ImportStudio = true });

        Assert.Equal([MovieMetadataField.Title], result.Applied);
        Assert.Equal([MovieMetadataField.Studio], result.Unchanged);
        Assert.Equal(("ABC-100 New Title", "New Studio"), (movie.MetaTitle, movie.MetaStudio));
    }

    [Fact]
    public async Task ApplyJavinizerMetadataAsync_UnknownMovie_Fails()
    {
        using var factory = new TestDbContextFactory();
        var service = TestServices.MovieService(factory);

        var result = await service.ApplyJavinizerMetadataAsync(999, CreateScrapedMovie(), new MovieMetadataImportOptions());

        Assert.False(result.Success);
    }

    [Fact]
    public async Task ApplyJavinizerMetadataAsync_NotifiesMovieChangeNotifier()
    {
        using var factory = new TestDbContextFactory();
        var movieId = (await factory.AddAsync(new Movie { Code = "ABC-100" })).Id;

        var notifier = TestServices.MovieChangeNotifier();
        var notified = false;
        notifier.Changed += () => notified = true;

        var service = TestServices.MovieService(factory, notifier);
        await service.ApplyJavinizerMetadataAsync(movieId, CreateScrapedMovie(), new MovieMetadataImportOptions { ImportTitle = true });

        Assert.True(notified);
    }

    [Fact]
    public async Task ApplyJavinizerMetadataAsync_ExistingNfoDiffers_FlagsNfoConflictWithoutModifyingDisk()
    {
        using var factory = new TestDbContextFactory();
        using var root = new TempDirectory();

        var folder = root.AddMovieFolder("ABC-100");
        var nfoPath = Path.Combine(folder, "ABC-100.nfo");
        await File.WriteAllTextAsync(nfoPath, "<movie><title>Old Title</title></movie>");

        var movieId = (await factory.AddAsync(new Movie { Code = "ABC-100", Status = MovieStatus.Got })).Id;

        var (service, _) = CreateServiceWithRealNfoSync(factory, root);
        var options = new MovieMetadataImportOptions { ImportTitle = true };

        var result = await service.ApplyJavinizerMetadataAsync(movieId, CreateScrapedMovie(), options);
        Assert.True(result.Success);

        // The .nfo file on disk was never touched.
        var nfoXml = await File.ReadAllTextAsync(nfoPath);
        Assert.Equal("<movie><title>Old Title</title></movie>", nfoXml);

        await using var verifyDb = await factory.CreateDbContextAsync();
        var reloaded = await verifyDb.Movies.SingleAsync(m => m.Id == movieId);
        Assert.Equal("ABC-100 New Title", reloaded.MetaTitle);
        Assert.NotEqual(NfoDriftKind.None, reloaded.NfoDriftKind);
        Assert.Contains("Title: .nfo has 'Old Title', canonical is 'ABC-100 New Title'", reloaded.NfoConflictDetails);
        Assert.Null(reloaded.MediaNfoLastWriteUtc);
    }

    [Fact]
    public async Task ApplyJavinizerMetadataAsync_FieldMissingFromNfo_FlagsConflict()
    {
        using var factory = new TestDbContextFactory();
        using var root = new TempDirectory();

        var folder = root.AddMovieFolder("ABC-100");
        var nfoPath = Path.Combine(folder, "ABC-100.nfo");
        // NFO only has title matching the canonical title; director element is absent entirely.
        await File.WriteAllTextAsync(nfoPath, "<movie><title>ABC-100 New Title</title></movie>");

        var movieId = (await factory.AddAsync(new Movie { Code = "ABC-100", Status = MovieStatus.Got })).Id;

        var (service, _) = CreateServiceWithRealNfoSync(factory, root);
        var options = new MovieMetadataImportOptions { ImportTitle = true, ImportDirector = true };

        var result = await service.ApplyJavinizerMetadataAsync(movieId, CreateScrapedMovie(), options);
        Assert.True(result.Success);

        await using var verifyDb = await factory.CreateDbContextAsync();
        var reloaded = await verifyDb.Movies.SingleAsync(m => m.Id == movieId);
        Assert.NotEqual(NfoDriftKind.None, reloaded.NfoDriftKind);
        Assert.Contains("Director: .nfo has '(none)', canonical is 'New Director'", reloaded.NfoConflictDetails);
    }

    [Fact]
    public async Task ApplyJavinizerMetadataAsync_MatchesExistingNfo_DoesNotFlagConflict()
    {
        using var factory = new TestDbContextFactory();
        using var root = new TempDirectory();

        var folder = root.AddMovieFolder("ABC-100");
        var nfoPath = Path.Combine(folder, "ABC-100.nfo");
        await File.WriteAllTextAsync(nfoPath, "<movie><title>ABC-100 New Title</title></movie>");

        var movieId = (await factory.AddAsync(new Movie { Code = "ABC-100", Status = MovieStatus.Got })).Id;

        var (service, _) = CreateServiceWithRealNfoSync(factory, root);
        var options = new MovieMetadataImportOptions { ImportTitle = true };

        var result = await service.ApplyJavinizerMetadataAsync(movieId, CreateScrapedMovie(), options);
        Assert.True(result.Success);

        await using var verifyDb = await factory.CreateDbContextAsync();
        var reloaded = await verifyDb.Movies.SingleAsync(m => m.Id == movieId);
        Assert.Equal(NfoDriftKind.None, reloaded.NfoDriftKind);
        Assert.Null(reloaded.NfoConflictDetails);
    }

    [Fact]
    public async Task ApplyJavinizerMetadataAsync_NoLocalNfo_StillUpdatesDatabase()
    {
        using var factory = new TestDbContextFactory();
        using var root = new TempDirectory();

        var movieId = (await factory.AddAsync(new Movie { Code = "ABC-100", Status = MovieStatus.Missing })).Id;

        var (service, _) = CreateServiceWithRealNfoSync(factory, root);
        var result = await service.ApplyJavinizerMetadataAsync(movieId, CreateScrapedMovie(), new MovieMetadataImportOptions { ImportTitle = true });

        Assert.True(result.Success);
        await using var verifyDb = await factory.CreateDbContextAsync();
        var reloaded = await verifyDb.Movies.SingleAsync(m => m.Id == movieId);
        Assert.Equal("ABC-100 New Title", reloaded.MetaTitle);
        Assert.Null(reloaded.MediaNfoLastWriteUtc);
    }

    [Theory]
    [InlineData("Clean Movie Title", "XYZ-999 Clean Movie Title")]
    [InlineData("XYZ-999 Already Prefixed Title", "XYZ-999 Already Prefixed Title")]
    public async Task ApplyJavinizerMetadataAsync_StartsTheTitleWithTheDvdIdExactlyOnce(string scrapedTitle, string expected)
    {
        using var factory = new TestDbContextFactory();
        var movieId = (await factory.AddAsync(new Movie { Code = "XYZ-999" })).Id;

        var scraped = new MovieViewDto { Id = "XYZ-999", Title = scrapedTitle };
        var service = TestServices.MovieService(factory);
        var result = await service.ApplyJavinizerMetadataAsync(movieId, scraped, new MovieMetadataImportOptions { ImportTitle = true });

        Assert.True(result.Success);
        await using var verifyDb = await factory.CreateDbContextAsync();
        var reloaded = await verifyDb.Movies.SingleAsync(m => m.Id == movieId);
        Assert.Equal(expected, reloaded.MetaTitle);
    }

    private static async Task<(int MovieId, int PrimaryId, int OtherId)> SeedVrMovieAsync(TestDbContextFactory factory)
    {
        await using var db = await factory.CreateDbContextAsync();
        var movie = new Movie { Code = "SIVR-059", Status = MovieStatus.Got, VrType = "VR180 SBS" };
        var primary = new MovieFile { FileName = "SIVR-059.mp4", IsPrimary = true, Width = 3840, Height = 1920, VrType = "VR180 SBS" };
        var other = new MovieFile { FileName = "SIVR-059-2D.mp4", VersionTag = "2D", Width = 1920, Height = 1080 };
        movie.MovieFiles.Add(primary);
        movie.MovieFiles.Add(other);
        db.Movies.Add(movie);
        await db.SaveChangesAsync();
        return (movie.Id, primary.Id, other.Id);
    }

    [Fact]
    public async Task UpdateFileAsync_VrFormat_PinsTheChosenFormat_AndThePrimarysBecomesTheMovies()
    {
        using var factory = new TestDbContextFactory();
        var (movieId, primaryId, otherId) = await SeedVrMovieAsync(factory);
        var service = TestServices.MovieService(factory);

        Assert.True((await service.UpdateFileAsync(movieId, primaryId, new MovieFileEdit(SetVrType: true, VrType: "VR180 TB"))).Success);
        Assert.True((await service.UpdateFileAsync(movieId, otherId, new MovieFileEdit(SetVrType: true, VrType: null))).Success);

        await using var readDb = await factory.CreateDbContextAsync();
        var movie = await readDb.Movies.Include(m => m.MovieFiles).SingleAsync(m => m.Id == movieId);
        var files = movie.MovieFiles.ToDictionary(f => f.Id);
        Assert.Equal(("VR180 TB", true), (files[primaryId].VrType, files[primaryId].VrTypePinned));
        Assert.Equal((null, true), (files[otherId].VrType, files[otherId].VrTypePinned));
        Assert.Equal("VR180 TB", movie.VrType);
    }

    [Theory]
    [InlineData("VR360", true, false, true)]
    [InlineData("VR360", true, true, true)]
    [InlineData("Fisheye SBS", true, false, false)] // the same eye
    [InlineData("VR360", false, false, false)]      // not the main file
    public async Task AVrFormatThatShowsAnotherEye_ReplacesTheMainFilesPictures(string format, bool primary, bool fromTheEditor, bool replaced)
    {
        using var factory = new TestDbContextFactory();
        var (movieId, primaryId, otherId) = await SeedVrMovieAsync(factory);
        await using (var db = await factory.CreateDbContextAsync())
        {
            await db.MovieFiles.ExecuteUpdateAsync(u => u.SetProperty(f => f.DurationSeconds, 60));
        }
        var handler = Substitute.For<Javbuddy.Services.SceneMedia.IMainVideoChangeHandler>();
        var service = TestServices.MovieService(factory, mainVideoChanged: handler);
        var fileId = primary ? primaryId : otherId;

        var result = fromTheEditor
            ? await service.UpdateMetadataAsync(movieId, new MovieMetadataUpdate(null, null, null, null, null, null, null, null, null) { Versions = [new MovieVersionPick(fileId, "", MovieContentType.Censored, true, format)] }, createMissingNfo: false)
            : await service.UpdateFileAsync(movieId, fileId, new MovieFileEdit(SetVrType: true, VrType: format));

        Assert.True(result.Success);
        await handler.Received(replaced ? 1 : 0).RecordPreviousFileAsync(movieId, Arg.Any<Javbuddy.Services.SceneMedia.ClipMediaSource>(),
            Arg.Any<Javbuddy.Services.SceneMedia.ClipMediaSource>(), Arg.Any<CancellationToken>());
        // Not a version the user picked: whether its timeline is generated is up to the setting.
        await handler.Received(replaced ? 1 : 0).OnMovieFilesChangedAsync(movieId,
            Arg.Is<Javbuddy.Services.SceneMedia.ClipMediaSource>(s => s.VrType == "VR180 SBS"), false, Arg.Any<CancellationToken>());
    }

    // Naming the main version again along with a new format isn't picking another version, which generates its timeline
    // even with "Generate trickplay for new movie files" off.
    [Fact]
    public async Task UpdateFileAsync_TheMainVersionAgainWithAnotherFormat_IsNotAPickedVersion()
    {
        using var factory = new TestDbContextFactory();
        var (movieId, primaryId, _) = await SeedVrMovieAsync(factory);
        var handler = Substitute.For<Javbuddy.Services.SceneMedia.IMainVideoChangeHandler>();

        await TestServices.MovieService(factory, mainVideoChanged: handler)
            .UpdateFileAsync(movieId, primaryId, new MovieFileEdit(SetPrimary: true, SetVrType: true, VrType: "VR360 TB"));

        await handler.Received(1).OnMovieFilesChangedAsync(movieId, Arg.Any<Javbuddy.Services.SceneMedia.ClipMediaSource>(), false, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task UpdateFileAsync_VrFormat_Detect_UnpinsAndDetectsAgain()
    {
        using var factory = new TestDbContextFactory();
        var (movieId, primaryId, _) = await SeedVrMovieAsync(factory);
        var service = TestServices.MovieService(factory);
        await service.UpdateFileAsync(movieId, primaryId, new MovieFileEdit(SetVrType: true, VrType: null));

        Assert.True((await service.UpdateFileAsync(movieId, primaryId, new MovieFileEdit(DetectVr: true))).Success);

        await using var readDb = await factory.CreateDbContextAsync();
        var movie = await readDb.Movies.Include(m => m.MovieFiles).SingleAsync(m => m.Id == movieId);
        var primary = movie.MovieFiles.Single(f => f.Id == primaryId);
        Assert.Equal(("VR180 SBS", false), (primary.VrType, primary.VrTypePinned));
        Assert.Equal("VR180 SBS", movie.VrType);
    }

    [Fact]
    public async Task UpdateFileAsync_VrFormat_RejectsAnUnknownFormat_AndAnotherMoviesFile()
    {
        using var factory = new TestDbContextFactory();
        var (movieId, primaryId, _) = await SeedVrMovieAsync(factory);
        var service = TestServices.MovieService(factory);

        Assert.False((await service.UpdateFileAsync(movieId, primaryId, new MovieFileEdit(SetVrType: true, VrType: "VR720"))).Success);
        Assert.False((await service.UpdateFileAsync(movieId + 1, primaryId, new MovieFileEdit(SetVrType: true, VrType: "VR"))).Success);
    }

    [Fact]
    public async Task UpdateFileAsync_ContentType_SetsTheVersion_AndOnlyThePrimarysBecomesTheMovies()
    {
        using var factory = new TestDbContextFactory();
        var (movieId, primaryId, otherId) = await SeedVrMovieAsync(factory);
        var service = TestServices.MovieService(factory);

        Assert.True((await service.UpdateFileAsync(movieId, otherId, new MovieFileEdit(ContentType: MovieContentType.Decensored))).Success);

        await using (var db = await factory.CreateDbContextAsync())
        {
            var movie = await db.Movies.Include(m => m.MovieFiles).SingleAsync(m => m.Id == movieId);
            Assert.Equal(MovieContentType.Decensored, movie.MovieFiles.Single(f => f.Id == otherId).ContentType);
            Assert.Equal(MovieContentType.Censored, movie.ContentType);
        }

        Assert.True((await service.UpdateFileAsync(movieId, primaryId, new MovieFileEdit(ContentType: MovieContentType.Uncensored))).Success);

        await using var readDb = await factory.CreateDbContextAsync();
        Assert.Equal(MovieContentType.Uncensored, (await readDb.Movies.SingleAsync(m => m.Id == movieId)).ContentType);
    }

    [Fact]
    public async Task UpdateFileAsync_ContentType_RejectsAnUndefinedType_AndAnotherMoviesFile()
    {
        using var factory = new TestDbContextFactory();
        var (movieId, primaryId, _) = await SeedVrMovieAsync(factory);
        var service = TestServices.MovieService(factory);

        Assert.False((await service.UpdateFileAsync(movieId, primaryId, new MovieFileEdit(ContentType: (MovieContentType)99))).Success);
        Assert.False((await service.UpdateFileAsync(movieId + 1, primaryId, new MovieFileEdit(ContentType: MovieContentType.Decensored))).Success);
    }

    [Fact]
    public async Task SetPrimaryFileAsync_CopiesTheNewPrimarysContentTypeOntoTheMovie()
    {
        using var factory = new TestDbContextFactory();
        var (movieId, _, otherId) = await SeedVrMovieAsync(factory);
        var service = TestServices.MovieService(factory);
        await service.UpdateFileAsync(movieId, otherId, new MovieFileEdit(ContentType: MovieContentType.Decensored));

        Assert.True((await service.SetPrimaryFileAsync(movieId, otherId)).Success);

        await using var db = await factory.CreateDbContextAsync();
        Assert.Equal(MovieContentType.Decensored, (await db.Movies.SingleAsync(m => m.Id == movieId)).ContentType);
    }

    [Fact]
    public async Task UpdateMetadataAsync_ContentType_WritesThroughToThePrimaryVersion()
    {
        using var factory = new TestDbContextFactory();
        var (movieId, primaryId, otherId) = await SeedVrMovieAsync(factory);
        var service = TestServices.MovieService(factory);

        await service.UpdateMetadataAsync(movieId, TitleOnlyUpdate("A") with { ContentType = MovieContentType.Uncensored });

        await using var db = await factory.CreateDbContextAsync();
        var files = (await db.Movies.Include(m => m.MovieFiles).SingleAsync(m => m.Id == movieId)).MovieFiles.ToDictionary(f => f.Id);
        Assert.Equal(MovieContentType.Uncensored, files[primaryId].ContentType);
        Assert.Equal(MovieContentType.Censored, files[otherId].ContentType);
    }
}
