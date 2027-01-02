using Javbuddy.Data;
using Javbuddy.Models;
using Javbuddy.Services.Api;
using Javbuddy.Services.Common;
using Javbuddy.Services.Javinizer;
using Javbuddy.Services.Jellyfin;
using Javbuddy.Services.LocalLibrary;
using Javbuddy.Services.MediaServer;
using Javbuddy.Services.Monitoring;
using Javbuddy.Services.Movies;
using Javbuddy.Services.Nfo;
using Javbuddy.Services.Trickplay;
using Javbuddy.Tests.TestSupport;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using NSubstitute;
using SkiaSharp;

namespace Javbuddy.Tests.Services.Movies;

public class MovieRescanServiceTests
{
    private static MovieRescanService CreateService(
        TestDbContextFactory factory,
        ITestLocalLibrary? localLibraryClient = null,
        IJavinizerClient? javinizerClient = null,
        IJellyfinClient? jellyfinClient = null,
        INfoSyncService? nfoSyncService = null,
        ITrickplayTrigger? trickplayTrigger = null,
        MovieChangeNotifier? movieChangeNotifier = null,
        TaskActivityTracker? activities = null)
    {
        if (localLibraryClient is null)
        {
            localLibraryClient = Substitute.For<ITestLocalLibrary>();
            localLibraryClient.TryGetMetadataAsync(Arg.Any<string>(), Arg.Any<CancellationToken>(), false)
                .Returns(new LocalLookupResult(false, null, null, null));
            localLibraryClient.RefreshMediaInfoOnlyAsync(Arg.Any<int>(), Arg.Any<CancellationToken>())
                .Returns(new OperationResult(true, null));
            localLibraryClient.SyncImagesSignatureAsync(Arg.Any<int>(), Arg.Any<CancellationToken>())
                .Returns(new OperationResult(true, null));
            localLibraryClient.AnyRootReachableAsync(Arg.Any<CancellationToken>())
                .Returns(true);
            localLibraryClient.SetUnreachableFolders();
        }

        if (javinizerClient is null)
        {
            javinizerClient = Substitute.For<IJavinizerClient>();
            javinizerClient.GetBaseUrlAsync(Arg.Any<CancellationToken>())
                .Returns((string?)null);
            javinizerClient.ScrapeAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
                .Returns(new JavinizerScrapeResult(false, null, "not configured"));
        }

        if (jellyfinClient is null)
        {
            jellyfinClient = Substitute.For<IJellyfinClient>();
            jellyfinClient.IsEnabledAsync(Arg.Any<CancellationToken>())
                .Returns(false);
            jellyfinClient.LookupMovieAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
                .Returns(new MediaServerLookupResult(true, new List<MediaServerItemDto>(), null));
        }

        if (nfoSyncService is null)
        {
            nfoSyncService = Substitute.For<INfoSyncService>();
            nfoSyncService.CheckMovieNfoConflictAsync(Arg.Any<int>(), Arg.Any<CancellationToken>())
                .Returns(ci => new ActorNfoConflictCheckResult(ci.ArgAt<int>(0), "", false, null));
        }

        return new MovieRescanService(
            factory,
            localLibraryClient,
            localLibraryClient,
            localLibraryClient,
            localLibraryClient,
            javinizerClient,
            jellyfinClient,
            nfoSyncService,
            trickplayTrigger ?? Substitute.For<ITrickplayTrigger>(),
            movieChangeNotifier ?? TestServices.MovieChangeNotifier(),
            NullLogger<MovieRescanService>.Instance,
            activities ?? TestServices.TaskActivityTracker(),
            TimeProvider.System);
    }

    [Fact]
    public async Task RescanAsync_UnknownMovieId_ReturnsFailure()
    {
        using var factory = new TestDbContextFactory();
        var service = CreateService(factory);

        var result = await service.RescanAsync(999);

        Assert.False(result.Success);
        Assert.Equal("Movie not found.", result.Message);
    }

    [Fact]
    public async Task RescanAsync_LocalFound_ProbesMediaInfoAndUpdatesStatusGot()
    {
        using var factory = new TestDbContextFactory();
        var movieId = (await factory.AddAsync(new Movie { Code = "ABC-123", Status = MovieStatus.Missing })).Id;

        var localLibraryClient = Substitute.For<ITestLocalLibrary>();
        localLibraryClient.TryGetMetadataAsync("ABC-123", Arg.Any<CancellationToken>(), false)
            .Returns(new LocalLookupResult(true, "/media/ABC-123", new LocalMovieMetadata { VideoFileName = "ABC-123.mp4", VideoFileSizeBytes = 1000 }, null));
        localLibraryClient.RefreshMediaInfoOnlyAsync(movieId, Arg.Any<CancellationToken>())
            .Returns(async callInfo =>
            {
                await using var db = await factory.CreateDbContextAsync();
                var m = await db.Movies.FindAsync([movieId]);
                if (m is not null)
                {
                    m.LocalFileSizeBytes = 1000;
                    m.MediaVideoFileName = "ABC-123.mp4";
                    await db.SaveChangesAsync();
                }
                return new OperationResult(true, null);
            });
        localLibraryClient.SyncImagesSignatureAsync(movieId, Arg.Any<CancellationToken>())
            .Returns(new OperationResult(true, null));

        var activities = TestServices.TaskActivityTracker(timeProvider: new FakeTimeProvider());
        var service = CreateService(factory, localLibraryClient: localLibraryClient, activities: activities);
        var result = await service.RescanAsync(movieId);

        Assert.True(result.Success);
        Assert.True(result.LocalFound);
        Assert.True(result.MediaInfoProbed);
        Assert.Equal("ABC-123", activities.Current?.MovieCode);

        await using var verifyDb = await factory.CreateDbContextAsync();
        var updated = await verifyDb.Movies.SingleAsync(m => m.Id == movieId);
        Assert.Equal(MovieStatus.Got, updated.Status);
        Assert.Equal(1000, updated.LocalFileSizeBytes);
        Assert.Equal("ABC-123.mp4", updated.MediaVideoFileName);
    }

    [Fact]
    public async Task RescanAsync_LocalFound_QueuesMissingTrickplay()
    {
        using var factory = new TestDbContextFactory();
        var movieId = (await factory.AddAsync(new Movie { Code = "ABC-123", Status = MovieStatus.Got, LocalFileSizeBytes = 1000 })).Id;

        var localLibraryClient = Substitute.For<ITestLocalLibrary>();
        localLibraryClient.TryGetMetadataAsync("ABC-123", Arg.Any<CancellationToken>(), false)
            .Returns(new LocalLookupResult(true, "/media/ABC-123", new LocalMovieMetadata { VideoFileName = "ABC-123.mp4", VideoFileSizeBytes = 1000 }, null));
        localLibraryClient.RefreshMediaInfoOnlyAsync(movieId, Arg.Any<CancellationToken>())
            .Returns(new OperationResult(true, null));
        localLibraryClient.SyncImagesSignatureAsync(movieId, Arg.Any<CancellationToken>())
            .Returns(new OperationResult(true, null));
        var trickplayTrigger = Substitute.For<ITrickplayTrigger>();
        trickplayTrigger.OnRescanAsync(movieId, Arg.Any<CancellationToken>()).Returns(true);

        var service = CreateService(factory, localLibraryClient: localLibraryClient, trickplayTrigger: trickplayTrigger);
        var result = await service.RescanAsync(movieId);

        Assert.True(result.Success);
        Assert.True(result.TrickplayQueued);
        await trickplayTrigger.Received(1).OnRescanAsync(movieId, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task RescanAsync_NoLocalFile_DoesNotQueueTrickplay()
    {
        using var factory = new TestDbContextFactory();
        var movieId = (await factory.AddAsync(new Movie { Code = "ABC-123", Status = MovieStatus.Missing })).Id;
        var trickplayTrigger = Substitute.For<ITrickplayTrigger>();

        var result = await CreateService(factory, trickplayTrigger: trickplayTrigger).RescanAsync(movieId);

        Assert.True(result.Success);
        Assert.False(result.TrickplayQueued);
        await trickplayTrigger.DidNotReceive().OnRescanAsync(Arg.Any<int>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task RescanAsync_UnpopulatedMovie_AppliesDescriptiveMetadataFromLocalNfo()
    {
        using var factory = new TestDbContextFactory();
        var movieId = (await factory.AddAsync(new Movie { Code = "ABC-123", Status = MovieStatus.Missing })).Id;

        var localMetadata = new LocalMovieMetadata
        {
            Title = "Local Title",
            Plot = "Local Plot",
            Actresses = ["Yua Mikami"],
            VideoFileName = "ABC-123.mp4",
            VideoFileSizeBytes = 5000
        };

        var localLibraryClient = Substitute.For<ITestLocalLibrary>();
        localLibraryClient.TryGetMetadataAsync("ABC-123", Arg.Any<CancellationToken>(), false)
            .Returns(new LocalLookupResult(true, "/media/ABC-123", localMetadata, null));
        localLibraryClient.RefreshMediaInfoOnlyAsync(movieId, Arg.Any<CancellationToken>())
            .Returns(new OperationResult(true, null));
        localLibraryClient.SyncImagesSignatureAsync(movieId, Arg.Any<CancellationToken>())
            .Returns(new OperationResult(true, null));

        var service = CreateService(factory, localLibraryClient: localLibraryClient);
        var result = await service.RescanAsync(movieId);

        Assert.True(result.Success);
        Assert.True(result.NfoApplied);

        await using var verifyDb = await factory.CreateDbContextAsync();
        var updated = await verifyDb.Movies.SingleAsync(m => m.Id == movieId);
        Assert.Equal("Local Title", updated.MetaTitle);
        Assert.Equal("Local Plot", updated.MetaDescription);
        Assert.Equal("Local", updated.MetaSourceName);
        Assert.Equal("Yua Mikami", updated.MetaActresses);
    }

    [Fact]
    public async Task RescanAsync_MissingMovieTransitionsToGot_NfoWithoutRuntime_FillsRuntimeFromVideoDuration()
    {
        using var factory = new TestDbContextFactory();
        // The mocked MediaInfo refresh stores nothing, so the duration it would have probed is preset.
        var movieId = (await factory.AddAsync(new Movie { Code = "ABC-123", Status = MovieStatus.Missing, MediaDurationSeconds = 5400 })).Id;

        var localMetadata = new LocalMovieMetadata { Title = "Local Title", VideoFileName = "ABC-123.mp4", VideoFileSizeBytes = 5000 };
        var localLibraryClient = Substitute.For<ITestLocalLibrary>();
        localLibraryClient.TryGetMetadataAsync("ABC-123", Arg.Any<CancellationToken>(), false)
            .Returns(new LocalLookupResult(true, "/media/ABC-123", localMetadata, null));
        localLibraryClient.RefreshMediaInfoOnlyAsync(movieId, Arg.Any<CancellationToken>())
            .Returns(new OperationResult(true, null));
        localLibraryClient.SyncImagesSignatureAsync(movieId, Arg.Any<CancellationToken>())
            .Returns(new OperationResult(true, null));

        await CreateService(factory, localLibraryClient: localLibraryClient).RescanAsync(movieId);

        await using var verifyDb = await factory.CreateDbContextAsync();
        Assert.Equal(90, (await verifyDb.Movies.SingleAsync(m => m.Id == movieId)).MetaRuntimeMinutes);
    }

    [Fact]
    public async Task RescanAsync_MissingMovieTransitionsToGot_OverwritesExistingMetadataFromNfo()
    {
        using var factory = new TestDbContextFactory();
        var movie = new Movie
        {
            Code = "ABC-123",
            Status = MovieStatus.Missing,
            MetaTitle = "ABC-123 Old Javinizer Title",
            MetaSourceName = "javinizer-go",
            MetaActresses = "Old Actress"
        };
        await factory.AddAsync(movie);
        var movieId = movie.Id;

        var localMetadata = new LocalMovieMetadata
        {
            Title = "Clean Nfo Title",
            Plot = "Nfo Plot",
            Actresses = ["New Actress"],
            VideoFileName = "ABC-123.mp4",
            VideoFileSizeBytes = 5000
        };

        var localLibraryClient = Substitute.For<ITestLocalLibrary>();
        localLibraryClient.TryGetMetadataAsync("ABC-123", Arg.Any<CancellationToken>(), false)
            .Returns(new LocalLookupResult(true, "/media/ABC-123", localMetadata, null));
        localLibraryClient.RefreshMediaInfoOnlyAsync(movieId, Arg.Any<CancellationToken>())
            .Returns(async callInfo =>
            {
                await using var db = await factory.CreateDbContextAsync();
                var m = await db.Movies.FindAsync([movieId]);
                if (m is not null)
                {
                    m.LocalFileSizeBytes = 5000;
                    m.MediaVideoFileName = "ABC-123.mp4";
                    await db.SaveChangesAsync();
                }
                return new OperationResult(true, null);
            });
        localLibraryClient.SyncImagesSignatureAsync(movieId, Arg.Any<CancellationToken>())
            .Returns(new OperationResult(true, null));

        var service = CreateService(factory, localLibraryClient: localLibraryClient);
        var result = await service.RescanAsync(movieId);

        Assert.True(result.Success);
        Assert.True(result.NfoApplied);

        await using var verifyDb = await factory.CreateDbContextAsync();
        var updated = await verifyDb.Movies.SingleAsync(m => m.Id == movieId);
        Assert.Equal(MovieStatus.Got, updated.Status);
        Assert.Equal("Clean Nfo Title", updated.MetaTitle);
        Assert.Equal("Nfo Plot", updated.MetaDescription);
        Assert.Equal("New Actress", updated.MetaActresses);
        Assert.Equal("Local", updated.MetaSourceName);
    }

    [Fact]
    public async Task RescanAsync_AuthoritativeJavbuddyMetadata_PreservesExistingMetadataWhenNfoExists()
    {
        using var factory = new TestDbContextFactory();
        var movie = new Movie
        {
            Code = "ABC-123",
            Status = MovieStatus.Got,
            MetaTitle = "Authoritative In Javbuddy",
            MetaSourceName = "javinizer-go",
            MetaActresses = "Original Actress"
        };
        await factory.AddAsync(movie);
        var movieId = movie.Id;

        var localMetadata = new LocalMovieMetadata
        {
            Title = "Different Title From Nfo",
            Plot = "Different Plot",
            Actresses = ["Different Actress"]
        };

        var localLibraryClient = Substitute.For<ITestLocalLibrary>();
        localLibraryClient.TryGetMetadataAsync("ABC-123", Arg.Any<CancellationToken>(), false)
            .Returns(new LocalLookupResult(true, "/media/ABC-123", localMetadata, null));
        localLibraryClient.RefreshMediaInfoOnlyAsync(movieId, Arg.Any<CancellationToken>())
            .Returns(new OperationResult(true, null));
        localLibraryClient.SyncImagesSignatureAsync(movieId, Arg.Any<CancellationToken>())
            .Returns(new OperationResult(true, null));

        var actorNfoSync = Substitute.For<INfoSyncService>();
        var service = CreateService(factory, localLibraryClient: localLibraryClient, nfoSyncService: actorNfoSync);
        var result = await service.RescanAsync(movieId);

        Assert.True(result.Success);
        Assert.False(result.NfoApplied);

        await using var verifyDb = await factory.CreateDbContextAsync();
        var updated = await verifyDb.Movies.SingleAsync(m => m.Id == movieId);
        Assert.Equal("Authoritative In Javbuddy", updated.MetaTitle);
        Assert.Equal("Original Actress", updated.MetaActresses);
        await actorNfoSync.Received(1).CheckMovieNfoConflictAsync(movieId, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task RescanAsync_MissingLocalFolder_WhenRootReachable_RevertsGotMovieToMissingAndClearsFileData()
    {
        using var factory = new TestDbContextFactory();
        var movie = new Movie
        {
            Code = "ABC-123",
            Status = MovieStatus.Got,
            LocalFileSizeBytes = 9999,
            MediaVideoFileName = "old.mp4"
        };
        await factory.AddAsync(movie);
        var movieId = movie.Id;

        var localLibraryClient = Substitute.For<ITestLocalLibrary>();
        localLibraryClient.TryGetMetadataAsync("ABC-123", Arg.Any<CancellationToken>(), false)
            .Returns(new LocalLookupResult(false, null, null, null));
        localLibraryClient.AnyRootReachableAsync(Arg.Any<CancellationToken>())
            .Returns(true);
        localLibraryClient.SetUnreachableFolders();

        var service = CreateService(factory, localLibraryClient: localLibraryClient);
        var result = await service.RescanAsync(movieId);

        Assert.True(result.Success);
        Assert.False(result.LocalFound);

        await using var verifyDb = await factory.CreateDbContextAsync();
        var updated = await verifyDb.Movies.SingleAsync(m => m.Id == movieId);
        Assert.Equal(MovieStatus.Missing, updated.Status);
        Assert.Null(updated.LocalFileSizeBytes);
        Assert.Null(updated.MediaVideoFileName);
    }

    [Fact]
    public async Task RescanAsync_MissingLocalFolder_WhenRootReachable_RevertsALinkedGotMovieToMissingAndKeepsTheLink()
    {
        using var factory = new TestDbContextFactory();
        var movie = new Movie
        {
            Code = "ABC-123",
            Status = MovieStatus.Got,
            LocalFileSizeBytes = 9999,
            MediaVideoFileName = "old.mp4",
            JellyfinItemId = "jf-1"
        };
        await factory.AddAsync(movie);
        var movieId = movie.Id;

        var localLibraryClient = Substitute.For<ITestLocalLibrary>();
        localLibraryClient.TryGetMetadataAsync("ABC-123", Arg.Any<CancellationToken>(), false)
            .Returns(new LocalLookupResult(false, null, null, null));
        localLibraryClient.AnyRootReachableAsync(Arg.Any<CancellationToken>())
            .Returns(true);
        localLibraryClient.SetUnreachableFolders();

        var service = CreateService(factory, localLibraryClient: localLibraryClient);
        var result = await service.RescanAsync(movieId);

        Assert.True(result.Success);
        Assert.False(result.LocalFound);

        await using var verifyDb = await factory.CreateDbContextAsync();
        var updated = await verifyDb.Movies.SingleAsync(m => m.Id == movieId);
        Assert.Equal(MovieStatus.Missing, updated.Status);
        Assert.Null(updated.LocalFileSizeBytes);
        Assert.Null(updated.MediaVideoFileName);
        await using var checkDb = await factory.CreateDbContextAsync();
        var after = await checkDb.Movies.SingleAsync(m => m.Id == movieId);
        Assert.Equal(MovieStatus.Missing, after.Status);
        Assert.Equal("jf-1", after.JellyfinItemId);
    }

    [Theory]
    [InlineData("/offline", MovieStatus.Got)]
    [InlineData("/online", MovieStatus.Missing)]
    [InlineData(null, MovieStatus.Got)]
    public async Task RescanAsync_MissingLocalFolder_WithOneRootOffline_OnlyRevertsAMovieItCouldHaveSeen(string? localRootPath, MovieStatus expected)
    {
        using var factory = new TestDbContextFactory();
        var movieId = (await factory.AddAsync(new Movie { Code = "ABC-123", Status = MovieStatus.Got, LocalFileSizeBytes = 9999, LocalRootPath = localRootPath })).Id;

        var localLibraryClient = Substitute.For<ITestLocalLibrary>();
        localLibraryClient.TryGetMetadataAsync("ABC-123", Arg.Any<CancellationToken>(), false)
            .Returns(new LocalLookupResult(false, null, null, null));
        localLibraryClient.AnyRootReachableAsync(Arg.Any<CancellationToken>()).Returns(true);
        localLibraryClient.SetUnreachableFolders("/offline");

        var result = await CreateService(factory, localLibraryClient: localLibraryClient).RescanAsync(movieId);

        await using var verifyDb = await factory.CreateDbContextAsync();
        var updated = await verifyDb.Movies.SingleAsync(m => m.Id == movieId);
        Assert.Equal(expected, updated.Status);
        Assert.Equal(expected == MovieStatus.Got ? 9999 : null, updated.LocalFileSizeBytes);
        Assert.Equal(expected == MovieStatus.Got, result.LibraryUnreachable);
        Assert.Equal(expected == MovieStatus.Got, result.Message!.Contains("missing, or empty although Javbuddy has movies in it"));
    }

    [Fact]
    public async Task RescanAsync_DriveMountedBetweenTheLookupAndTheCheck_LeavesTheMovieAlone()
    {
        using var factory = new TestDbContextFactory();
        var movieId = (await factory.AddAsync(new Movie { Code = "ABC-123", Status = MovieStatus.Got, LocalFileSizeBytes = 9999, LocalRootPath = "/media" })).Id;
        var library = Substitute.For<ITestLocalLibrary>();
        library.TryGetMetadataAsync("ABC-123", Arg.Any<CancellationToken>(), false).Returns(new LocalLookupResult(false, null, null, null));
        library.AnyRootReachableAsync(Arg.Any<CancellationToken>()).Returns(true);
        library.SetUnreachableFolders();
        library.ResolveMovieFolderPathAsync("ABC-123", Arg.Any<CancellationToken>()).Returns("/media/ABC-123");

        await CreateService(factory, localLibraryClient: library).RescanAsync(movieId);

        await using var verifyDb = await factory.CreateDbContextAsync();
        var kept = await verifyDb.Movies.SingleAsync(m => m.Id == movieId);
        Assert.Equal((MovieStatus.Got, 9999L), (kept.Status, kept.LocalFileSizeBytes));
    }

    // MOVIES-1: the movie's only library root is the empty mount folder of an unmounted drive.
    [Fact]
    public async Task RescanAsync_OnlyRootIsAnEmptyMountFolder_LeavesTheMovieAlone_AndSaysWhy()
    {
        using var factory = new TestDbContextFactory();
        var root = Directory.CreateTempSubdirectory("javbuddy-rescan-").FullName;
        var movieId = (await factory.AddAsync(new Movie { Code = "ABC-123", Status = MovieStatus.Got, LocalFileSizeBytes = 9999, LocalRootPath = root })).Id;
        var library = TestLocalLibrary.Over(factory, root);

        var result = await CreateService(factory, localLibraryClient: library).RescanAsync(movieId);
        Directory.Delete(root);

        Assert.True(result.LibraryUnreachable);
        Assert.Contains("a library folder isn't reachable", result.Message);
        await using var verifyDb = await factory.CreateDbContextAsync();
        var kept = await verifyDb.Movies.SingleAsync(m => m.Id == movieId);
        Assert.Equal((MovieStatus.Got, 9999L, root), (kept.Status, kept.LocalFileSizeBytes, kept.LocalRootPath));
    }

    [Fact]
    public async Task RescanAsync_CropsALandscapePoster()
    {
        using var factory = new TestDbContextFactory();
        using var library = new TempDirectory();
        var posterPath = Path.Combine(library.AddMovieFolder("ABC-123"), "poster.jpg");
        await File.WriteAllBytesAsync(posterPath, TestImages.Jpeg(800, 538, SKColors.Teal));
        var movieId = (await factory.AddAsync(new Movie { Code = "ABC-123", Status = MovieStatus.Got })).Id;

        var result = await CreateService(factory, localLibraryClient: TestLocalLibrary.Over(factory, library.Path)).RescanAsync(movieId);

        Assert.True(result.LocalFound);
        using var poster = SKBitmap.Decode(posterPath);
        Assert.True(poster.Width < poster.Height, $"{poster.Width}x{poster.Height}");
        Assert.Equal([posterPath], Directory.GetFileSystemEntries(Path.GetDirectoryName(posterPath)!));
    }

    /// <summary>The movie's own folder, the one above it, or one it was moved into since.</summary>
    [Theory]
    [InlineData("Studio/ABC-123", "Studio", "Studio/ABC-123", false)]
    [InlineData("Studio/ABC-123", "Studio", "Studio", true)]
    [InlineData("Studio/ABC-123", "", "Studio", true)]
    [InlineData("My Studio/ABC-123", "My Studio", "My Studio", true)]
    public async Task RescanAsync_FolderCannotBeRead_LeavesTheMovieAlone_AndSaysSo(string onDisk, string recordedGroup, string restricted, bool filesNotFound)
    {
        if (!RestrictedFolder.Applies) return;
        using var factory = new TestDbContextFactory();
        using var library = new TempDirectory();
        library.AddMovieFolder("ABC-999");
        library.AddMovieFolder(onDisk);
        File.WriteAllText(Path.Combine(library.Path, onDisk, "ABC-123.mp4"), "video");
        var movieId = (await factory.AddAsync(new Movie
        {
            Code = "ABC-123",
            Status = MovieStatus.Got,
            LocalFileSizeBytes = 9999,
            LocalRootPath = library.Path,
            LocalGroupFolder = recordedGroup,
            MediaImagesSignature = "poster:5:1",
            MovieFiles = { new MovieFile { FileName = "ABC-123.mp4", IsPrimary = true } },
        })).Id;

        MovieRescanResult result;
        using (new RestrictedFolder(Path.Combine(library.Path, restricted), UnixFileMode.None))
        {
            result = await CreateService(factory, localLibraryClient: TestLocalLibrary.Over(factory, library.Path)).RescanAsync(movieId);
        }

        Assert.Contains("couldn't be read", result.Message);
        Assert.DoesNotContain("missing, or empty", result.Message);
        // Over the API and MCP no part of a folder is shown, also of one with spaces.
        Assert.DoesNotContain(library.Path, ApiMappers.ToMovieRescan(movieId, result).Message);
        Assert.DoesNotContain("Studio", ApiMappers.ToMovieRescan(movieId, result).Message);
        Assert.Equal(filesNotFound, result.Message!.Contains("Mark as Wanted", StringComparison.Ordinal));
        Assert.True(result.LibraryUnreachable);
        await using var db = await factory.CreateDbContextAsync();
        var movie = await db.Movies.Include(m => m.MovieFiles).SingleAsync();
        Assert.Equal((MovieStatus.Got, 9999L, "poster:5:1"), (movie.Status, movie.LocalFileSizeBytes, movie.MediaImagesSignature));
        Assert.Single(movie.MovieFiles);
    }

    // MOVIES-1: the drive is mounted at "vr" inside the root, where another movie is still found.
    [Theory]
    [InlineData("vr", "vr", MovieStatus.Got)]
    [InlineData(null, "vr", MovieStatus.Got)]                  // not rescanned since the group folder is recorded
    [InlineData("vr", "vr/XYZ-001", MovieStatus.Missing)]      // the drive is there, the movie isn't
    [InlineData("vr", "other/XYZ-001", MovieStatus.Missing)]   // the whole group folder was deleted
    public async Task RescanAsync_MovieGoneFromAGroupFolder_StaysGotOnlyWhenTheFolderIsEmpty(string? recorded, string onDisk, MovieStatus expected)
    {
        using var factory = new TestDbContextFactory();
        var root = Directory.CreateTempSubdirectory("javbuddy-rescan-").FullName;
        Directory.CreateDirectory(Path.Combine(root, "flat", "ABC-999"));
        Directory.CreateDirectory(Path.Combine(root, onDisk));
        var movie = new Movie { Code = "ABC-123", Status = MovieStatus.Got, LocalFileSizeBytes = 9999, LocalRootPath = root, LocalGroupFolder = recorded };
        await factory.AddAsync(movie);
        var movieId = movie.Id;
        var library = TestLocalLibrary.Over(factory, root);

        var result = await CreateService(factory, localLibraryClient: library).RescanAsync(movieId);
        Directory.Delete(root, recursive: true);

        Assert.Equal(expected == MovieStatus.Got, result.LibraryUnreachable);
        Assert.Equal(expected == MovieStatus.Got, result.Message!.Contains("a library folder isn't reachable"));
        await using var verifyDb = await factory.CreateDbContextAsync();
        var movieNow = await verifyDb.Movies.SingleAsync(m => m.Id == movieId);
        Assert.Equal((expected, expected == MovieStatus.Got ? recorded : null), (movieNow.Status, movieNow.LocalGroupFolder));
    }

    // Rescanning the Wanted movies one by one would otherwise walk the whole library for each.
    [Fact]
    public async Task RescanAsync_WantedMovieWithoutFiles_DoesNotLookThroughTheLibraryAgain()
    {
        using var factory = new TestDbContextFactory();
        var movieId = (await factory.AddAsync(new Movie { Code = "ABC-123", Status = MovieStatus.Missing })).Id;
        var library = Substitute.For<ITestLocalLibrary>();
        library.TryGetMetadataAsync("ABC-123", Arg.Any<CancellationToken>(), false).Returns(new LocalLookupResult(false, null, null, null));
        library.AnyRootReachableAsync(Arg.Any<CancellationToken>()).Returns(true);
        library.SetUnreachableFolders();

        await CreateService(factory, localLibraryClient: library).RescanAsync(movieId);

        library.DidNotReceive().ForgetFolderIndexes();
        await library.DidNotReceive().GetUnreachableFoldersAsync(Arg.Any<IReadOnlyCollection<MovieLocation>>(), Arg.Any<CancellationToken>());
    }

    // Another movie's folder keeps the listing from before the mount in use.
    [Fact]
    public async Task RescanAsync_DriveMountedInAGroupFolderSinceTheFolderListing_LeavesTheMovieAlone()
    {
        using var factory = new TestDbContextFactory();
        var root = Directory.CreateTempSubdirectory("javbuddy-rescan-").FullName;
        Directory.CreateDirectory(Path.Combine(root, "flat", "ABC-999"));
        Directory.CreateDirectory(Path.Combine(root, "vr"));
        var movie = new Movie { Code = "ABC-123", Status = MovieStatus.Got, LocalFileSizeBytes = 9999, LocalRootPath = root, LocalGroupFolder = "vr" };
        await factory.AddAsync(movie);
        var movieId = movie.Id;
        var library = TestLocalLibrary.Over(factory, root);
        Assert.Null(await library.ResolveMovieFolderPathAsync("ABC-123"));
        Directory.CreateDirectory(Path.Combine(root, "vr", "ABC-123"));

        await CreateService(factory, localLibraryClient: library).RescanAsync(movieId);
        Directory.Delete(root, recursive: true);

        await using var verifyDb = await factory.CreateDbContextAsync();
        var kept = await verifyDb.Movies.SingleAsync(m => m.Id == movieId);
        Assert.Equal((MovieStatus.Got, 9999L), (kept.Status, kept.LocalFileSizeBytes));
    }

    // The folder listing is kept for a while, so it can still name the folders of a drive that was unmounted just now.
    [Fact]
    public async Task RescanAsync_DriveUnmountedSinceTheFolderListing_KeepsTheMoviesFiles()
    {
        using var factory = new TestDbContextFactory();
        var root = Directory.CreateTempSubdirectory("javbuddy-rescan-").FullName;
        var folder = Directory.CreateDirectory(Path.Combine(root, "ABC-123 [Studio]")).FullName;
        await File.WriteAllTextAsync(Path.Combine(folder, "ABC-123.mkv"), "video");
        var movie = new Movie { Code = "ABC-123", Status = MovieStatus.Got, LocalFileSizeBytes = 9999, LocalRootPath = root };
        movie.MovieFiles.Add(new MovieFile { FileName = "ABC-123.mkv", IsPrimary = true });
        await factory.AddAsync(movie);
        var movieId = movie.Id;
        var library = TestLocalLibrary.Over(factory, root);
        Assert.Equal(folder, await library.ResolveMovieFolderPathAsync("ABC-123"));
        Directory.Delete(folder, recursive: true);

        var result = await CreateService(factory, localLibraryClient: library).RescanAsync(movieId);
        Directory.Delete(root);

        Assert.True(result.LibraryUnreachable);
        await using var verifyDb = await factory.CreateDbContextAsync();
        var kept = await verifyDb.Movies.Include(m => m.MovieFiles).SingleAsync(m => m.Id == movieId);
        Assert.Equal((MovieStatus.Got, 9999L), (kept.Status, kept.LocalFileSizeBytes));
        Assert.Single(kept.MovieFiles);
    }

    [Fact]
    public async Task RescanAsync_LocalMetadataPresent_DoesNotQueryJavinizerGo()
    {
        using var factory = new TestDbContextFactory();
        var movie = new Movie
        {
            Code = "ABC-123",
            Status = MovieStatus.Got,
            MetaTitle = "Local Title",
            MetaSourceName = "Local"
        };
        await factory.AddAsync(movie);
        var movieId = movie.Id;

        var javinizerClient = Substitute.For<IJavinizerClient>();
        javinizerClient.GetBaseUrlAsync(Arg.Any<CancellationToken>())
            .Returns("http://javinizer:8080");

        var service = CreateService(factory, javinizerClient: javinizerClient);
        var result = await service.RescanAsync(movieId);

        Assert.True(result.Success);
        Assert.False(result.ExternalMetadataApplied);
        Assert.Equal(MovieRescanService.SkippedForLibraryMetadata, result.MetadataSkipped);
        await javinizerClient.DidNotReceive().ScrapeAsync(Arg.Any<string>(), Arg.Any<CancellationToken>());
    }

    [Theory]
    [InlineData(null, MovieRescanService.SkippedAsNotConfigured)]
    [InlineData("http://javinizer:8080", null)] // asked, although it finds nothing
    public async Task RescanAsync_SaysWhenJavinizerGoIsNotConfigured(string? baseUrl, string? skipped)
    {
        using var factory = new TestDbContextFactory();
        var movieId = (await factory.AddAsync(new Movie { Code = "ABC-123", Status = MovieStatus.Missing })).Id;
        var javinizerClient = Substitute.For<IJavinizerClient>();
        javinizerClient.GetBaseUrlAsync(Arg.Any<CancellationToken>()).Returns(baseUrl);
        javinizerClient.ScrapeAsync("ABC-123", Arg.Any<CancellationToken>()).Returns(new JavinizerScrapeResult(false, null, "Not found."));

        var result = await CreateService(factory, javinizerClient: javinizerClient).RescanAsync(movieId);

        Assert.Equal(skipped, result.MetadataSkipped);
        Assert.False(result.ExternalMetadataApplied);
    }

    [Fact]
    public async Task RescanAsync_NonLocalMetadata_JavinizerConfigured_QueriesAndAppliesJavinizerMetadata()
    {
        using var factory = new TestDbContextFactory();
        var movie = new Movie
        {
            Code = "ABC-123",
            Status = MovieStatus.Missing,
            MetaSourceName = "javinizer-go"
        };
        await factory.AddAsync(movie);
        var movieId = movie.Id;

        var javinizerClient = Substitute.For<IJavinizerClient>();
        javinizerClient.GetBaseUrlAsync(Arg.Any<CancellationToken>())
            .Returns("http://javinizer:8080");
        javinizerClient.ScrapeAsync("ABC-123", Arg.Any<CancellationToken>())
            .Returns(new JavinizerScrapeResult(true, new MovieViewDto
            {
                Title = "Scraped Title",
                Description = "Scraped Plot",
                Maker = "Scraped Maker",
                SourceName = "javinizer-go",
                Actresses = [new ActressViewDto { FirstName = "Yua", LastName = "Mikami" }]
            }, null));

        var service = CreateService(factory, javinizerClient: javinizerClient);
        var result = await service.RescanAsync(movieId);

        Assert.True(result.Success);
        Assert.True(result.ExternalMetadataApplied);
        Assert.Null(result.MetadataSkipped);

        await using var verifyDb = await factory.CreateDbContextAsync();
        var updated = await verifyDb.Movies.SingleAsync(m => m.Id == movieId);
        Assert.Equal("Scraped Title", updated.MetaTitle);
        Assert.Equal("Scraped Plot", updated.MetaDescription);
        Assert.Equal("Scraped Maker", updated.MetaStudio);
        Assert.Equal("Mikami Yua", updated.MetaActresses);
    }

    [Theory]
    [InlineData(null, 120)]
    [InlineData(95, 95)] // e.g. the shortened length a scene removal stored
    public async Task RescanAsync_JavinizerRuntime_FillsOnlyAnEmptyRuntime(int? stored, int expected)
    {
        using var factory = new TestDbContextFactory();
        var movieId = (await factory.AddAsync(new Movie { Code = "ABC-123", MetaTitle = "Old Title", MetaRuntimeMinutes = stored, MetaSourceName = "javinizer-go" })).Id;

        var javinizerClient = Substitute.For<IJavinizerClient>();
        javinizerClient.GetBaseUrlAsync(Arg.Any<CancellationToken>())
            .Returns("http://javinizer:8080");
        javinizerClient.ScrapeAsync("ABC-123", Arg.Any<CancellationToken>())
            .Returns(new JavinizerScrapeResult(true, new MovieViewDto { Title = "Scraped Title", Runtime = 120, SourceName = "javinizer-go" }, null));

        var result = await CreateService(factory, javinizerClient: javinizerClient).RescanAsync(movieId);

        Assert.True(result.Success);
        Assert.Equal(expected != stored, result.ExternalMetadataApplied);
        await using var verifyDb = await factory.CreateDbContextAsync();
        Assert.Equal(expected, (await verifyDb.Movies.SingleAsync()).MetaRuntimeMinutes);
    }

    [Theory]
    [InlineData(true, 5700.0, null)]
    [InlineData(true, null, null)] // length unknown: may well be the shortened file
    [InlineData(true, 7200.0, 120)] // downloaded again, at full length
    [InlineData(false, 5700.0, 120)] // the shortened file is gone
    public async Task RescanAsync_JavinizerRuntime_IsNotFilledInWhileTheFileIsTheShortenedOne(bool hasFile, double? durationSeconds, int? expected)
    {
        using var factory = new TestDbContextFactory();
        var movieId = (await factory.AddAsync(new Movie
        {
            Code = "ABC-123",
            Status = MovieStatus.Got,
            MetaTitle = "Old Title",
            MetaSourceName = "javinizer-go",
            LocalFileSizeBytes = 1000,
            MediaVideoFileName = "ABC-123.mp4",
            MediaDurationSeconds = durationSeconds,
        })).Id;
        await using (var db = await factory.CreateDbContextAsync())
        {
            db.CompletedSceneRemovals.Add(new CompletedSceneRemoval { MovieId = movieId, OriginalDurationSeconds = 7200, NewDurationSeconds = 5700, RemovedAt = DateTime.UtcNow });
            await db.SaveChangesAsync();
        }

        ITestLocalLibrary? localLibraryClient = null;
        if (hasFile)
        {
            localLibraryClient = Substitute.For<ITestLocalLibrary>();
            localLibraryClient.TryGetMetadataAsync("ABC-123", Arg.Any<CancellationToken>(), false)
                .Returns(new LocalLookupResult(true, null, null, null));
            localLibraryClient.RefreshMediaInfoOnlyAsync(movieId, Arg.Any<CancellationToken>())
                .Returns(new OperationResult(true, null));
        }
        var javinizerClient = Substitute.For<IJavinizerClient>();
        javinizerClient.GetBaseUrlAsync(Arg.Any<CancellationToken>())
            .Returns("http://javinizer:8080");
        javinizerClient.ScrapeAsync("ABC-123", Arg.Any<CancellationToken>())
            .Returns(new JavinizerScrapeResult(true, new MovieViewDto { Title = "Scraped Title", Runtime = 120, SourceName = "javinizer-go" }, null));

        var result = await CreateService(factory, localLibraryClient, javinizerClient).RescanAsync(movieId);

        Assert.True(result.Success);
        Assert.Equal(expected != null, result.ExternalMetadataApplied);
        await using var verifyDb = await factory.CreateDbContextAsync();
        Assert.Equal(expected, (await verifyDb.Movies.SingleAsync()).MetaRuntimeMinutes);
    }

    [Fact]
    public async Task RescanAsync_JavinizerGenreNameContainsAComma_ResolvesToOneTag()
    {
        using var factory = new TestDbContextFactory();
        var movie = new Movie
        {
            Code = "ABC-123",
            Status = MovieStatus.Missing,
            MetaSourceName = "javinizer-go"
        };
        await factory.AddAsync(movie);
        var movieId = movie.Id;

        var javinizerClient = Substitute.For<IJavinizerClient>();
        javinizerClient.GetBaseUrlAsync(Arg.Any<CancellationToken>())
            .Returns("http://javinizer:8080");
        javinizerClient.ScrapeAsync("ABC-123", Arg.Any<CancellationToken>())
            .Returns(new JavinizerScrapeResult(true, new MovieViewDto
            {
                Title = "Scraped Title",
                SourceName = "javinizer-go",
                Genres = [new GenreViewDto { Name = "Nasty, hardcore" }, new GenreViewDto { Name = "VR" }]
            }, null));

        var service = CreateService(factory, javinizerClient: javinizerClient);
        var result = await service.RescanAsync(movieId);

        Assert.True(result.Success);
        Assert.True(result.ExternalMetadataApplied);

        await using var verifyDb = await factory.CreateDbContextAsync();
        var tags = await verifyDb.Tags.OrderBy(t => t.Name).ToListAsync();
        Assert.Equal(["Nasty, hardcore", "VR"], tags.Select(t => t.Name).ToArray());
    }

    [Theory]
    [InlineData("Local")]
    [InlineData("javinizer-go")]
    public async Task RescanAsync_KeepsATagWithACommaInItsName(string source)
    {
        using var factory = new TestDbContextFactory();
        var movie = new Movie { Code = "ABC-123", MetaTitle = "Title", MetaGenres = "Nasty, hardcore, VR", MetaSourceName = source };
        movie.MovieTags.Add(new MovieTag { Tag = new Tag { Name = "Nasty, hardcore" } });
        movie.MovieTags.Add(new MovieTag { Tag = new Tag { Name = "VR" } });
        await factory.AddAsync(movie);

        Assert.True((await CreateService(factory).RescanAsync(movie.Id)).Success);

        await using var db = await factory.CreateDbContextAsync();
        Assert.Equal("Nasty, hardcore, VR", (await db.Movies.SingleAsync()).MetaGenres);
        Assert.Equal(["Nasty, hardcore", "VR"], await db.Tags.OrderBy(t => t.Name).Select(t => t.Name).ToListAsync());
        Assert.Equal(2, await db.MovieTags.CountAsync());
    }

    private static IJavinizerClient Javinizer(MovieViewDto scraped)
    {
        var client = Substitute.For<IJavinizerClient>();
        client.GetBaseUrlAsync(Arg.Any<CancellationToken>()).Returns("http://javinizer:8080");
        client.ScrapeAsync("ABC-123", Arg.Any<CancellationToken>()).Returns(new JavinizerScrapeResult(true, scraped, null));
        return client;
    }

    private static MovieViewDto FullScrape() => new()
    {
        Title = "Scraped Title",
        OriginalTitle = "Scraped Original",
        Description = "Scraped Plot",
        ReleaseDate = new DateTime(2024, 2, 2),
        Runtime = 120,
        Director = "Scraped Director",
        Maker = "Scraped Maker",
        Label = "Scraped Label",
        Series = "Scraped Series",
        RatingScore = 4.5,
        RatingVotes = 10,
        CoverUrl = "https://example.test/scraped.jpg",
        SourceName = "scraper",
        SourceUrl = "https://example.test/scraped",
        Actresses = [new ActressViewDto { FirstName = "Hana", LastName = "Scraped" }],
        Genres = [new GenreViewDto { Name = "Scraped, genre" }],
    };

    private static async Task<int> AddEditedMovieAsync(TestDbContextFactory factory)
    {
        var movie = new Movie
        {
            Code = "ABC-123",
            Status = MovieStatus.Missing,
            MetaTitle = "My Title",
            MetaOriginalTitle = "My Original",
            MetaDescription = "My Plot",
            MetaReleaseDate = new DateTime(2020, 1, 1),
            MetaRuntimeMinutes = 90,
            MetaDirector = "My Director",
            MetaStudio = "My Studio",
            MetaLabel = "My Label",
            MetaSeries = "My Series",
            MetaRatingScore = 3,
            MetaRatingVotes = 5,
            MetaCoverUrl = "https://example.test/mine.jpg",
            MetaBackdropUrl = "https://example.test/mine-back.jpg",
            MetaActresses = "Mine Aoi",
            MetaGenres = "My tag",
            MetaSourceName = "javinizer-go",
            MetaSourceUrl = "https://example.test/mine",
            MetaFetchedAt = new DateTime(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc),
        };
        movie.MovieTags.Add(new MovieTag { Tag = new Tag { Name = "My tag" } });
        movie.MovieActors.Add(new MovieActor { Actor = new Actor { FirstName = "Aoi", LastName = "Mine" } });
        await factory.AddAsync(movie);
        return movie.Id;
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)] // the scrapers found next to nothing that day
    public async Task RescanAsync_JavinizerMetadata_ReplacesNothingThatIsThere(bool full)
    {
        using var factory = new TestDbContextFactory();
        var movieId = await AddEditedMovieAsync(factory);

        var result = await CreateService(factory, javinizerClient: Javinizer(full ? FullScrape() : new MovieViewDto { Genres = [], Actresses = [] })).RescanAsync(movieId);

        Assert.True(result.Success);
        await using var db = await factory.CreateDbContextAsync();
        var movie = await db.Movies.Include(m => m.MovieTags).ThenInclude(t => t.Tag).Include(m => m.MovieActors).AsSingleQuery().SingleAsync();
        Assert.Equal(("My Title", "My Original", "My Plot"), (movie.MetaTitle, movie.MetaOriginalTitle, movie.MetaDescription));
        Assert.Equal((new DateTime(2020, 1, 1), 90, "My Director"), (movie.MetaReleaseDate, movie.MetaRuntimeMinutes, movie.MetaDirector));
        Assert.Equal(("My Studio", "My Label", "My Series"), (movie.MetaStudio, movie.MetaLabel, movie.MetaSeries));
        Assert.Equal((3, 5), (movie.MetaRatingScore, movie.MetaRatingVotes));
        Assert.Equal(("https://example.test/mine.jpg", "https://example.test/mine-back.jpg"), (movie.MetaCoverUrl, movie.MetaBackdropUrl));
        Assert.Equal(("javinizer-go", "https://example.test/mine"), (movie.MetaSourceName, movie.MetaSourceUrl));
        Assert.Equal(("Mine Aoi", "My tag"), (movie.MetaActresses, movie.MetaGenres));
        Assert.Equal("My tag", Assert.Single(movie.MovieTags).Tag.Name);
        Assert.Single(movie.MovieActors);
        // Nothing was taken over, so the details are as old as they were.
        Assert.False(result.ExternalMetadataApplied);
        Assert.Equal(new DateTime(2025, 1, 1), movie.MetaFetchedAt);
    }

    [Fact]
    public async Task RescanAsync_JavinizerMetadata_FillsEveryEmptyField()
    {
        using var factory = new TestDbContextFactory();
        var movieId = (await factory.AddAsync(new Movie { Code = "ABC-123", MetaTitle = "My Title", MetaStudio = " " })).Id;

        var result = await CreateService(factory, javinizerClient: Javinizer(FullScrape())).RescanAsync(movieId);

        Assert.True(result.ExternalMetadataApplied);
        await using var db = await factory.CreateDbContextAsync();
        var movie = await db.Movies.Include(m => m.MovieTags).ThenInclude(t => t.Tag).SingleAsync();
        Assert.Equal(("My Title", "Scraped Original", "Scraped Plot"), (movie.MetaTitle, movie.MetaOriginalTitle, movie.MetaDescription));
        Assert.Equal((new DateTime(2024, 2, 2), 120, "Scraped Director"), (movie.MetaReleaseDate, movie.MetaRuntimeMinutes, movie.MetaDirector));
        Assert.Equal(("Scraped Maker", "Scraped Label", "Scraped Series"), (movie.MetaStudio, movie.MetaLabel, movie.MetaSeries));
        Assert.Equal((4.5, 10), (movie.MetaRatingScore, movie.MetaRatingVotes));
        Assert.Equal(("https://example.test/scraped.jpg", "https://example.test/scraped.jpg"), (movie.MetaCoverUrl, movie.MetaBackdropUrl));
        Assert.Equal(("scraper", "https://example.test/scraped"), (movie.MetaSourceName, movie.MetaSourceUrl));
        Assert.Equal(("Scraped Hana", "Scraped, genre"), (movie.MetaActresses, movie.MetaGenres));
        Assert.Equal("Scraped, genre", Assert.Single(movie.MovieTags).Tag.Name);
        Assert.NotNull(movie.MetaFetchedAt);
    }

    [Fact]
    public async Task RescanAsync_JavinizerGenres_AreAddedToAMovieThatOnlyHasItsClipsTags()
    {
        using var factory = new TestDbContextFactory();
        var movie = new Movie { Code = "ABC-123", MetaTitle = "My Title", MetaGenres = "Clip tag" };
        movie.MovieTags.Add(new MovieTag { Tag = new Tag { Name = "Clip tag" }, IsExplicit = false, FromClips = true });
        await factory.AddAsync(movie);

        await CreateService(factory, javinizerClient: Javinizer(FullScrape())).RescanAsync(movie.Id);

        await using var db = await factory.CreateDbContextAsync();
        Assert.Equal("Clip tag, Scraped, genre", (await db.Movies.SingleAsync()).MetaGenres);
        var links = await db.MovieTags.OrderBy(t => t.Tag.Name).Select(t => new { t.IsExplicit, t.FromClips }).ToListAsync();
        Assert.Equal([(false, true), (true, false)], links.Select(t => (t.IsExplicit, t.FromClips)));
    }

    [Theory]
    [InlineData(true)] // the ignore list drops the only genre found
    [InlineData(false)] // the only genre found is a tag the movie has through a clip
    public async Task RescanAsync_JavinizerGenresThatChangeNothing_AreNotReportedAsApplied(bool ignored)
    {
        using var factory = new TestDbContextFactory();
        var movie = new Movie { Code = "ABC-123", MetaTitle = "My Title", MetaSourceName = "javinizer-go", MetaGenres = ignored ? null : "Drama" };
        if (!ignored) movie.MovieTags.Add(new MovieTag { Tag = new Tag { Name = "Drama" }, IsExplicit = false, FromClips = true });
        await factory.AddAsync(movie);
        if (ignored) await factory.AddAsync(new IgnoredTag { Value = "Drama", MatchMode = TagMatchMode.CaseInsensitive });

        var result = await CreateService(factory, javinizerClient: Javinizer(new MovieViewDto { Genres = [new GenreViewDto { Name = "Drama" }] })).RescanAsync(movie.Id);

        Assert.True(result.Success);
        Assert.False(result.ExternalMetadataApplied);
        await using var db = await factory.CreateDbContextAsync();
        Assert.Equal(ignored ? null : "Drama", (await db.Movies.SingleAsync()).MetaGenres);
        Assert.Equal(ignored ? 0 : 1, await db.MovieTags.CountAsync());
        Assert.False(await db.MovieTags.AnyAsync(t => t.IsExplicit));
    }

    [Fact]
    public async Task RescanAsync_OnlyGenresFilledIn_IsReportedAsApplied_Once()
    {
        using var factory = new TestDbContextFactory();
        var movieId = (await factory.AddAsync(new Movie { Code = "ABC-123", MetaTitle = "My Title", MetaSourceName = "javinizer-go" })).Id;
        var service = CreateService(factory, javinizerClient: Javinizer(new MovieViewDto { Genres = [new GenreViewDto { Name = "Drama" }] }));

        Assert.True((await service.RescanAsync(movieId)).ExternalMetadataApplied);
        Assert.False((await service.RescanAsync(movieId)).ExternalMetadataApplied);
    }

    [Fact]
    public async Task RescanAsync_EditedWhileJavinizerIsAsked_KeepsTheEdits()
    {
        using var factory = new TestDbContextFactory();
        var movieId = (await factory.AddAsync(new Movie { Code = "ABC-123" })).Id;
        var client = Javinizer(FullScrape());
        client.ScrapeAsync("ABC-123", Arg.Any<CancellationToken>()).Returns(async _ =>
        {
            await using var db = await factory.CreateDbContextAsync();
            var edited = await db.Movies.SingleAsync();
            edited.MetaTitle = "My Title";
            edited.MetaGenres = "My tag";
            db.MovieTags.Add(new MovieTag { MovieId = movieId, Tag = new Tag { Name = "My tag" } });
            await db.SaveChangesAsync();
            return new JavinizerScrapeResult(true, FullScrape(), null);
        });

        Assert.True((await CreateService(factory, javinizerClient: client).RescanAsync(movieId)).Success);

        await using var verifyDb = await factory.CreateDbContextAsync();
        var movie = await verifyDb.Movies.SingleAsync();
        Assert.Equal(("My Title", "My tag", "Scraped Plot"), (movie.MetaTitle, movie.MetaGenres, movie.MetaDescription));
        await client.Received(1).ScrapeAsync("ABC-123", Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task RescanAsync_SynchronizesActorRelationships()
    {
        using var factory = new TestDbContextFactory();
        var actor = new Actor { FirstName = "Yua", LastName = "Mikami" };

        var movie = new Movie
        {
            Code = "ABC-123",
            Status = MovieStatus.Missing,
            MetaActresses = "Yua Mikami",
            MetaSourceName = "Local"
        };
        await factory.AddRangeAsync(actor, movie);
        var movieId = movie.Id;
        var actorId = actor.Id;

        var service = CreateService(factory);
        var result = await service.RescanAsync(movieId);

        Assert.True(result.Success);
        Assert.True(result.ActorsSynchronized);

        await using var verifyDb = await factory.CreateDbContextAsync();
        var link = await verifyDb.MovieActors.FirstOrDefaultAsync(ma => ma.MovieId == movieId && ma.ActorId == actorId);
        Assert.NotNull(link);
    }

    [Fact]
    public async Task RescanAsync_JellyfinEnabledAndMatched_LinksMovieWithoutMarkingItGot()
    {
        using var factory = new TestDbContextFactory();
        var movie = new Movie
        {
            Code = "ABC-123",
            Status = MovieStatus.Missing
        };
        await factory.AddAsync(movie);
        var movieId = movie.Id;

        var jellyfinClient = Substitute.For<IJellyfinClient>();
        jellyfinClient.IsEnabledAsync(Arg.Any<CancellationToken>())
            .Returns(true);
        jellyfinClient.LookupMovieAsync("ABC-123", Arg.Any<CancellationToken>())
            .Returns(new MediaServerLookupResult(true, new List<MediaServerItemDto>
            {
                new JellyfinItemDto { Id = "wrong", ServerId = "srv-456", Name = "ABC-1234" },
                new JellyfinItemDto { Id = "jf-123", ServerId = "srv-456", Name = "ABC-123" }
            }, null));

        var service = CreateService(factory, jellyfinClient: jellyfinClient);
        var result = await service.RescanAsync(movieId);

        Assert.True(result.Success);
        Assert.True(result.JellyfinLinked);

        await using var verifyDb = await factory.CreateDbContextAsync();
        var updated = await verifyDb.Movies.SingleAsync(m => m.Id == movieId);
        Assert.Equal(MovieStatus.Missing, updated.Status);
        Assert.Equal("jf-123", updated.JellyfinItemId);
        Assert.Equal("srv-456", updated.JellyfinServerId);
        Assert.NotNull(updated.JellyfinCheckedAt);
    }

    [Theory]
    [InlineData("movie", "tags")]
    [InlineData("actor", "tags")]
    [InlineData("movie", "jellyfin")]
    public async Task RescanAsync_SomethingDeletedJustBeforeASave_IsLeftOut(string deleted, string step)
    {
        var before = new BeforeNextSave();
        using var factory = new TestDbContextFactory(before);
        var actor = await factory.AddAsync(new Actor { FirstName = "Yui", LastName = "Hatano" });
        var movie = await factory.AddAsync(new Movie { Code = "ABC-123", Status = MovieStatus.Missing, MetaActresses = "Hatano Yui", MetaGenres = "Drama" });
        before.Do(async () =>
        {
            await using var db = await factory.CreateDbContextAsync();
            if (deleted == "movie") await db.Movies.ExecuteDeleteAsync();
            else await db.Actors.ExecuteDeleteAsync();
        }, db => step == "tags"
            ? db.ChangeTracker.Entries<MovieActor>().Any(link => link.State == EntityState.Added)
            : db.ChangeTracker.Entries<Movie>().Any(entry => entry.Property(m => m.JellyfinItemId).IsModified));
        var jellyfin = Substitute.For<IJellyfinClient>();
        jellyfin.IsEnabledAsync(Arg.Any<CancellationToken>()).Returns(true);
        jellyfin.LookupMovieAsync("ABC-123", Arg.Any<CancellationToken>())
            .Returns(new MediaServerLookupResult(true, [new JellyfinItemDto { Id = "jf-123", ServerId = "srv-456", Name = "ABC-123" }], null));

        var result = await CreateService(factory, jellyfinClient: jellyfin).RescanAsync(movie.Id);

        Assert.True(before.Ran);
        Assert.True(result.Success, result.Message);
        Assert.Equal(deleted == "actor", result.JellyfinLinked);
        await using var verifyDb = await factory.CreateDbContextAsync();
        Assert.False(await verifyDb.MovieActors.AnyAsync());
        if (deleted == "movie") return;
        var rescanned = await verifyDb.Movies.Include(m => m.MovieTags).SingleAsync();
        Assert.Equal(("Hatano Yui", 1), (rescanned.UnmatchedActorNames, rescanned.MovieTags.Count));
    }

    [Fact]
    public async Task RescanAsync_ASaveThatKeepsMissingARow_FailsWithAClearMessage()
    {
        var failing = new MissingReferenceSaves();
        using var factory = new TestDbContextFactory(failing);
        var movie = await factory.AddAsync(new Movie { Code = "ABC-123", Status = MovieStatus.Missing, MetaGenres = "Drama" });
        failing.On = true;

        var result = await CreateService(factory).RescanAsync(movie.Id);

        Assert.False(result.Success);
        Assert.Equal("Rescan failed: the movie, or an actor or tag of it, was changed or deleted in the meantime. Try again.", result.Message);
        Assert.Equal(MovieConcurrency.MaxAttempts, failing.Count);
    }

    private sealed class MissingReferenceSaves : SaveChangesInterceptor
    {
        public bool On { get; set; }

        public int Count { get; private set; }

        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (!On) return ValueTask.FromResult(result);
            Count++;
            throw new DbUpdateException("See the inner exception.", new SqliteException("FOREIGN KEY constraint failed", 19, 787));
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RescanAsync_NoVerifiedJellyfinMatch_LinksNothing_AndCountsAsACheckOnlyWhenJellyfinAnswered(bool answered)
    {
        using var factory = new TestDbContextFactory();
        var checkedAt = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        var movie = new Movie { Code = "ABC-123", Status = MovieStatus.Got, JellyfinCheckedAt = checkedAt, JellyfinRetryAt = checkedAt.AddDays(7) };
        await factory.AddAsync(movie);
        var movieId = movie.Id;
        var jellyfinClient = Substitute.For<IJellyfinClient>();
        jellyfinClient.IsEnabledAsync(Arg.Any<CancellationToken>()).Returns(true);
        jellyfinClient.LookupMovieAsync("ABC-123", Arg.Any<CancellationToken>())
            .Returns(answered
                ? new MediaServerLookupResult(true, [new JellyfinItemDto { Id = "wrong", Name = "ABC-1234" }], null)
                : new MediaServerLookupResult(false, null, "timed out"));

        var result = await CreateService(factory, jellyfinClient: jellyfinClient).RescanAsync(movieId);

        Assert.False(result.JellyfinLinked);
        await using var verifyDb = await factory.CreateDbContextAsync();
        var updated = await verifyDb.Movies.SingleAsync(m => m.Id == movieId);
        Assert.Null(updated.JellyfinItemId);
        Assert.Null(updated.JellyfinRetryAt);
        Assert.Equal(answered, updated.JellyfinCheckedAt > checkedAt);
    }

    [Fact]
    public async Task RescanAsync_NotifiesMovieChangeNotifier()
    {
        using var factory = new TestDbContextFactory();
        var movieId = (await factory.AddAsync(new Movie { Code = "ABC-123", Status = MovieStatus.Missing })).Id;

        var notifier = TestServices.MovieChangeNotifier();
        var notified = false;
        notifier.Changed += () => notified = true;

        var service = CreateService(factory, movieChangeNotifier: notifier);
        var result = await service.RescanAsync(movieId);

        Assert.True(result.Success);
        Assert.True(notified);
    }
}
