using Javbuddy.Models;
using Javbuddy.Services.Common;
using Javbuddy.Services.Images;
using Javbuddy.Services.Infrastructure;
using Javbuddy.Services.Javinizer;
using Javbuddy.Services.LocalLibrary;
using Javbuddy.Services.Movies;
using Javbuddy.Services.Nfo;
using Javbuddy.Services.QBittorrent;
using Javbuddy.Services.R18Dev;
using Javbuddy.Services.Torrents;
using Javbuddy.Services.Torrents.SortQueue;
using Javbuddy.Services.VrMerge;
using Javbuddy.Tests.Services.Movies;
using Javbuddy.Tests.TestSupport;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using NSubstitute;

namespace Javbuddy.Tests.Services.Torrents;

public sealed class TorrentSortServiceTests : IDisposable
{
    private readonly DirectoryInfo library = Directory.CreateTempSubdirectory("javbuddy-library-");

    public void Dispose() => library.Delete(recursive: true);

    /// <summary>A movie folder that exists, for a cleanup that gets as far as reading it.</summary>
    private string MovieFolderOnDisk()
    {
        var folder = library.CreateSubdirectory("ABC-123").FullName;
        File.WriteAllBytes(Path.Combine(folder, "ABC-123.mp4"), new byte[TorrentVideoSize]);
        return folder;
    }

    private static TorrentSortService CreateService(
        TestDbContextFactory factory,
        IJavinizerClient javinizerClient,
        ITestLocalLibrary? localLibraryClient = null,
        TorrentChangeNotifier? changeNotifier = null,
        IQBittorrentClient? qBittorrentClient = null,
        MovieChangeNotifier? movieChangeNotifier = null,
        DatabaseMaintenanceGate? maintenanceGate = null,
        IJavinizerLayoutProfileService? layoutProfile = null,
        IJavinizerDestinationAccessService? destinationAccess = null,
        ISortActorConflictService? actorConflicts = null,
        TimeProvider? timeProvider = null,
        IMovieAddService? movieAdd = null,
        TorrentSyncMemory? syncMemory = null,
        INfoSyncService? nfoSync = null,
        params (string Key, string Value)[] pathMapping) =>
        new(
            javinizerClient,
            layoutProfile ?? Substitute.For<IJavinizerLayoutProfileService>(),
            destinationAccess ?? Substitute.For<IJavinizerDestinationAccessService>(),
            actorConflicts ?? Substitute.For<ISortActorConflictService>(),
            movieAdd ?? Substitute.For<IMovieAddService>(),
            new LibraryCodeMatcher(new R18DevLibrarySnapshotCache(factory, TimeProvider.System, TestServices.MovieChangeNotifier())),
            localLibraryClient ??= Substitute.For<ITestLocalLibrary>(),
            localLibraryClient,
            localLibraryClient,
            nfoSync ?? Substitute.For<INfoSyncService>(),
            new PathMappingService(
                factory,
                TestConfig.Of(pathMapping.Select(p => KeyValuePair.Create(p.Key, (string?)p.Value))),
                qBittorrentClient ??= Substitute.For<IQBittorrentClient>()),
            qBittorrentClient,
            factory,
            changeNotifier ?? TestServices.TorrentChangeNotifier(),
            syncMemory ?? new TorrentSyncMemory(),
            movieChangeNotifier ?? TestServices.MovieChangeNotifier(),
            maintenanceGate ?? new DatabaseMaintenanceGate(),
            NullLogger<TorrentSortService>.Instance,
            // Skips the 2 seconds between the checks on an organize, and the second before reading the library again.
            timeProvider ?? new SkippingTimeProvider(DateTimeOffset.UtcNow, TimeSpan.FromSeconds(2)));

    private static (IJavinizerClient JavinizerClient, ITestLocalLibrary LocalLibraryClient) SetUpOrganizedJob(string jobId, int movieId, bool localMatchFound)
    {
        var javinizerClient = Substitute.For<IJavinizerClient>();
        javinizerClient.OrganizeAsync(jobId, Arg.Any<OrganizePreviewRequestDto>(), Arg.Any<CancellationToken>())
            .Returns(new OperationResult(true, null));
        javinizerClient.GetBatchJobAsync(jobId, true, Arg.Any<CancellationToken>())
            .Returns(new JavinizerBatchJobResult(true, new BatchJobResponseDto(), null));
        javinizerClient.GetBatchJobAsync(jobId, false, Arg.Any<CancellationToken>())
            .Returns(new JavinizerBatchJobResult(true, new BatchJobResponseDto { Status = JavinizerJobStatus.Organized }, null));
        SetUpOperations(javinizerClient, jobId, JavinizerJobStatus.Organized, "applied");

        var localLibraryClient = Substitute.For<ITestLocalLibrary>();
        localLibraryClient.RefreshLocalMetadataAsync(movieId, Arg.Any<CancellationToken>())
            .Returns(new OperationResult(localMatchFound, localMatchFound ? null : "No local folder found for this code."));

        return (javinizerClient, localLibraryClient);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task OrganizeAsync_ChecksTheNfoDrift_OnceTheMovieWasReadFromTheLibrary(bool localMatchFound)
    {
        using var factory = TestDbContextFactory.WithConnectionPerContext();
        var (movieId, torrentId) = await SetUpOrganizedTorrentAsync(factory);
        var (javinizerClient, localLibraryClient) = SetUpOrganizedJob("job-1", movieId, localMatchFound);
        javinizerClient.GetBatchJobAsync("job-1", true, Arg.Any<CancellationToken>()).Returns(Job(JavinizerJobStatus.Organized));
        var nfoSync = Substitute.For<INfoSyncService>();
        MovieStatus? statusThen = null;
        nfoSync.CheckMovieNfoConflictAsync(movieId, Arg.Any<CancellationToken>()).Returns(async _ =>
        {
            await using var db = await factory.CreateDbContextAsync();
            statusThen = (await db.Movies.FindAsync(movieId))!.Status;
            return null!;
        });

        await CreateService(factory, javinizerClient, localLibraryClient, nfoSync: nfoSync).OrganizeAsync(torrentId, "/media/dest", "job-1");

        await nfoSync.Received(localMatchFound ? 1 : 0).CheckMovieNfoConflictAsync(movieId, Arg.Any<CancellationToken>());
        // Only a Got movie's drift is recorded.
        Assert.Equal(localMatchFound ? MovieStatus.Got : null, statusThen);
    }

    [Fact]
    public async Task OrganizeAsync_OnSuccessWithLocalMatch_SetsSortedAtAndMarksMovieGot_AndNotifiesChange()
    {
        using var factory = new TestDbContextFactory();
        int movieId, torrentId;
        await using (var db = await factory.CreateDbContextAsync())
        {
            var movie = new Movie { Code = "ABC-123", Status = MovieStatus.Missing };
            db.Movies.Add(movie);
            await db.SaveChangesAsync();
            movieId = movie.Id;

            var torrent = new TorrentDownload { MovieId = movieId, MovieCode = "ABC-123", JavinizerBatchJobId = "job-1" };
            db.TorrentDownloads.Add(torrent);
            await db.SaveChangesAsync();
            torrentId = torrent.Id;
        }

        var (javinizerClient, localLibraryClient) = SetUpOrganizedJob("job-1", movieId, localMatchFound: true);
        var changeNotifier = TestServices.TorrentChangeNotifier();
        var torrentNotified = false;
        changeNotifier.Changed += () => torrentNotified = true;

        var movieChangeNotifier = TestServices.MovieChangeNotifier();
        var movieNotified = false;
        movieChangeNotifier.Changed += () => movieNotified = true;

        var service = CreateService(factory, javinizerClient, localLibraryClient, changeNotifier, movieChangeNotifier: movieChangeNotifier);
        var result = await service.OrganizeAsync(torrentId, "/media/dest", "job-1");

        Assert.True(result.Success);
        Assert.True(torrentNotified);
        Assert.True(movieNotified);
        // Otherwise a folder index from just before wouldn't have the movie's new folder.
        localLibraryClient.Received().ForgetFolderIndexes();

        await using var readDb = await factory.CreateDbContextAsync();
        var updatedTorrent = await readDb.TorrentDownloads.FindAsync(torrentId);
        Assert.NotNull(updatedTorrent!.SortedAt);
        var updatedMovie = await readDb.Movies.FindAsync(movieId);
        Assert.Equal(MovieStatus.Got, updatedMovie!.Status);
    }

    [Fact]
    public async Task OrganizeAsync_OnSuccessWithoutLocalMatch_SetsSortedAt_ButLeavesMovieStatusUnchanged()
    {
        using var factory = new TestDbContextFactory();
        int movieId, torrentId;
        await using (var db = await factory.CreateDbContextAsync())
        {
            var movie = new Movie { Code = "ABC-123", Status = MovieStatus.Missing };
            db.Movies.Add(movie);
            await db.SaveChangesAsync();
            movieId = movie.Id;

            var torrent = new TorrentDownload { MovieId = movieId, MovieCode = "ABC-123", JavinizerBatchJobId = "job-1" };
            db.TorrentDownloads.Add(torrent);
            await db.SaveChangesAsync();
            torrentId = torrent.Id;
        }

        var (javinizerClient, localLibraryClient) = SetUpOrganizedJob("job-1", movieId, localMatchFound: false);

        var service = CreateService(factory, javinizerClient, localLibraryClient);
        var result = await service.OrganizeAsync(torrentId, "/media/dest", "job-1");

        Assert.True(result.Success);

        await using var readDb = await factory.CreateDbContextAsync();
        var updatedTorrent = await readDb.TorrentDownloads.FindAsync(torrentId);
        Assert.NotNull(updatedTorrent!.SortedAt);
        var updatedMovie = await readDb.Movies.FindAsync(movieId);
        Assert.Equal(MovieStatus.Missing, updatedMovie!.Status);
    }

    private static async Task<(int MovieId, int TorrentId)> SetUpOrganizedTorrentAsync(TestDbContextFactory factory, string jobId = "job-1")
    {
        var movie = new Movie { Code = "ABC-123", Status = MovieStatus.Missing };
        TorrentDownload torrent;
        await using (var db = await factory.CreateDbContextAsync())
        {
            db.Movies.Add(movie);
            await db.SaveChangesAsync();

            torrent = new TorrentDownload { MovieId = movie.Id, MovieCode = "ABC-123", JavinizerBatchJobId = jobId };
            db.TorrentDownloads.Add(torrent);
            await db.SaveChangesAsync();
        }

        return (movie.Id, torrent.Id);
    }

    [Fact]
    public async Task OrganizeAsync_JobReturnsToCompleted_StopsPollingAndReportsFileErrors()
    {
        // javinizer-go ends an apply phase with any per-file failure back in "completed", not
        // "failed" — polling must stop there instead of waiting out the 45-minute timeout.
        using var factory = new TestDbContextFactory();
        var (movieId, torrentId) = await SetUpOrganizedTorrentAsync(factory);
        var (javinizerClient, localLibraryClient) = SetUpOrganizedJob("job-1", movieId, localMatchFound: true);
        javinizerClient.GetBatchJobAsync("job-1", false, Arg.Any<CancellationToken>())
            .Returns(new JavinizerBatchJobResult(true, new BatchJobResponseDto { Status = JavinizerJobStatus.Completed }, null));
        var movie = new MovieViewDto { Id = "ABC-123" };
        javinizerClient.GetBatchJobAsync("job-1", true, Arg.Any<CancellationToken>())
            .Returns(new JavinizerBatchJobResult(true, new BatchJobResponseDto
            {
                Results = new Dictionary<string, BatchFileResultDto>
                {
                    ["res-1"] = new() { ResultId = "res-1", FilePath = "/dl/ABC-123.mp4", Movie = movie, Status = JavinizerJobStatus.Failed, Error = "destination exists" },
                    ["res-2"] = new() { ResultId = "res-2", FilePath = "/dl/other.mp4", Movie = movie, Status = JavinizerJobStatus.Failed, Error = "excluded failure" },
                    ["res-3"] = new() { ResultId = "res-3", FilePath = "/dl/ok.mp4", Movie = movie, Status = JavinizerJobStatus.Completed }
                },
                Excluded = new Dictionary<string, bool> { ["res-2"] = true }
            }, null));

        var service = CreateService(factory, javinizerClient, localLibraryClient);
        var result = await service.OrganizeAsync(torrentId, "/media/dest", "job-1").WaitAsync(TimeSpan.FromSeconds(30));

        Assert.False(result.Success);
        Assert.Contains("ABC-123.mp4: destination exists", result.ErrorMessage);
        Assert.DoesNotContain("excluded failure", result.ErrorMessage);
        await localLibraryClient.DidNotReceive().RefreshLocalMetadataAsync(Arg.Any<int>(), Arg.Any<CancellationToken>());
        await using var db = await factory.CreateDbContextAsync();
        Assert.Null((await db.TorrentDownloads.FindAsync(torrentId))!.SortedAt);
    }

    private static JavinizerBatchJobResult FailedJob() => new(true, new BatchJobResponseDto
    {
        Status = JavinizerJobStatus.Completed,
        Results = new()
        {
            ["moved"] = FileResult("moved", JavinizerJobStatus.Completed),
            ["rescraped"] = FileResult("rescraped", JavinizerJobStatus.Completed),
            ["blocked"] = FileResult("blocked", JavinizerJobStatus.Failed),
            ["excluded"] = FileResult("excluded", JavinizerJobStatus.Failed)
        },
        Excluded = new() { ["excluded"] = true }
    }, null);

    private static BatchFileResultDto FileResult(string id, string status) =>
        new() { ResultId = id, FilePath = $"/dl/{id}.mp4", Movie = new MovieViewDto { Id = id }, Status = status };

    [Fact]
    public async Task OrganizeAsync_AfterAFailedAttempt_NamesEveryFileThatIsNotOrganizedYet()
    {
        using var factory = new TestDbContextFactory();
        var (movieId, torrentId) = await SetUpOrganizedTorrentAsync(factory);
        var (javinizerClient, localLibraryClient) = SetUpOrganizedJob("job-1", movieId, localMatchFound: true);
        javinizerClient.GetBatchJobAsync("job-1", true, Arg.Any<CancellationToken>()).Returns(FailedJob());
        javinizerClient.GetJobOperationsAsync("job-1", Arg.Any<CancellationToken>()).Returns(new JavinizerJobOperationsResult(true, new JobOperationsResponseDto
        {
            JobStatus = JavinizerJobStatus.Organized,
            Operations = [new() { Id = 1, OriginalPath = "/dl/moved.mp4", RevertStatus = "applied" }]
        }, null));

        await CreateService(factory, javinizerClient, localLibraryClient).OrganizeAsync(torrentId, "/media/dest", "job-1").WaitAsync(TimeSpan.FromSeconds(30));

        await javinizerClient.Received(1).OrganizeAsync("job-1",
            Arg.Is<OrganizePreviewRequestDto>(r => r.RetryFilePaths!.Order().SequenceEqual(new[] { "/dl/blocked.mp4", "/dl/rescraped.mp4" })), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task OrganizeAsync_AfterAFailedAttempt_DoesNotStartWithoutKnowingWhatIsOrganized()
    {
        using var factory = new TestDbContextFactory();
        var (movieId, torrentId) = await SetUpOrganizedTorrentAsync(factory);
        var (javinizerClient, localLibraryClient) = SetUpOrganizedJob("job-1", movieId, localMatchFound: true);
        javinizerClient.GetBatchJobAsync("job-1", true, Arg.Any<CancellationToken>()).Returns(FailedJob());
        javinizerClient.GetJobOperationsAsync("job-1", Arg.Any<CancellationToken>()).Returns(new JavinizerJobOperationsResult(false, null, "down"));

        var result = await CreateService(factory, javinizerClient, localLibraryClient).OrganizeAsync(torrentId, "/media/dest", "job-1");

        Assert.Equal((false, "down"), (result.Success, result.ErrorMessage));
        await javinizerClient.DidNotReceiveWithAnyArgs().OrganizeAsync(default!, default!, default);
    }

    [Fact]
    public async Task OrganizeAsync_WithAnOpenActorConflict_DoesNotStart()
    {
        using var factory = new TestDbContextFactory();
        var (movieId, torrentId) = await SetUpOrganizedTorrentAsync(factory);
        var (javinizerClient, localLibraryClient) = SetUpOrganizedJob("job-1", movieId, localMatchFound: true);
        var conflicts = Substitute.For<ISortActorConflictService>();
        conflicts.SettleAsync(Arg.Any<BatchJobResponseDto>(), Arg.Any<CancellationToken>())
            .Returns([new SortActorConflict(1, "abc00123", "ABC-123", false, "Somebody New", "Somebody Else", [])]);

        var result = await CreateService(factory, javinizerClient, localLibraryClient, actorConflicts: conflicts).OrganizeAsync(torrentId, "/media/dest", "job-1");

        Assert.False(result.Success);
        Assert.Contains("\"Somebody New\" in ABC-123", result.ErrorMessage);
        await javinizerClient.DidNotReceiveWithAnyArgs().OrganizeAsync(default!, default!, default);
    }

    /// <summary>What <c>GET /jobs/{id}/operations</c> lists: one operation per status, all for the same file.</summary>
    private static void SetUpOperations(IJavinizerClient javinizerClient, string jobId, string jobStatus, params string[] revertStatuses) =>
        javinizerClient.GetJobOperationsAsync(jobId, Arg.Any<CancellationToken>()).Returns(new JavinizerJobOperationsResult(true, new JobOperationsResponseDto
        {
            JobStatus = jobStatus,
            Operations = [.. revertStatuses.Select((status, i) => new JobOperationDto { Id = i + 1, OriginalPath = "/dl/ABC-123.mp4", RevertStatus = status })]
        }, null));

    private static JavinizerBatchJobResult Job(string status) => new(true, new BatchJobResponseDto { Status = status }, null);

    private static async Task<(DateTime? SortedAt, MovieStatus Status)> ReadStateAsync(TestDbContextFactory factory, int torrentId)
    {
        await using var db = await factory.CreateDbContextAsync();
        var row = (await db.TorrentDownloads.FindAsync(torrentId))!;
        return (row.SortedAt, (await db.Movies.FindAsync(row.MovieId))!.Status);
    }

    [Fact]
    public async Task OrganizeAsync_AFewFailedStatusChecks_KeepsWaitingAndMarksSorted()
    {
        using var factory = new TestDbContextFactory();
        var (movieId, torrentId) = await SetUpOrganizedTorrentAsync(factory);
        var (javinizerClient, localLibraryClient) = SetUpOrganizedJob("job-1", movieId, localMatchFound: true);
        var down = new JavinizerBatchJobResult(false, null, "Could not reach javinizer-go");
        javinizerClient.GetBatchJobAsync("job-1", false, Arg.Any<CancellationToken>()).Returns(down, down, Job(JavinizerJobStatus.Organized));

        var result = await CreateService(factory, javinizerClient, localLibraryClient).OrganizeAsync(torrentId, "/media/dest", "job-1").WaitAsync(TimeSpan.FromSeconds(30));

        Assert.True(result.Success, result.ErrorMessage);
        var (sortedAt, status) = await ReadStateAsync(factory, torrentId);
        Assert.NotNull(sortedAt);
        Assert.Equal(MovieStatus.Got, status);
    }

    [Theory]
    [InlineData(false, 5, "may still be moving")]
    [InlineData(true, 1, "no longer has this sorting job")]
    public async Task OrganizeAsync_JobStaysUnreadable_GivesUpWithoutMarkingSorted(bool notFound, int checks, string expected)
    {
        using var factory = new TestDbContextFactory();
        var (movieId, torrentId) = await SetUpOrganizedTorrentAsync(factory);
        var (javinizerClient, localLibraryClient) = SetUpOrganizedJob("job-1", movieId, localMatchFound: true);
        javinizerClient.GetBatchJobAsync("job-1", false, Arg.Any<CancellationToken>()).Returns(new JavinizerBatchJobResult(false, null, "nope", notFound));

        var result = await CreateService(factory, javinizerClient, localLibraryClient).OrganizeAsync(torrentId, "/media/dest", "job-1").WaitAsync(TimeSpan.FromSeconds(60));

        Assert.False(result.Success);
        Assert.Contains(expected, result.ErrorMessage);
        await javinizerClient.Received(checks).GetBatchJobAsync("job-1", false, Arg.Any<CancellationToken>());
        Assert.Null((await ReadStateAsync(factory, torrentId)).SortedAt);
    }

    [Fact]
    public async Task OrganizeAsync_JobNeverFinishes_TimesOutAfter12Hours()
    {
        using var factory = new TestDbContextFactory();
        var (movieId, torrentId) = await SetUpOrganizedTorrentAsync(factory);
        var (javinizerClient, localLibraryClient) = SetUpOrganizedJob("job-1", movieId, localMatchFound: true);
        javinizerClient.GetBatchJobAsync("job-1", false, Arg.Any<CancellationToken>()).Returns(Job(JavinizerJobStatus.Running));
        var time = new SignalingFakeTimeProvider();

        var organizing = CreateService(factory, javinizerClient, localLibraryClient, timeProvider: time).OrganizeAsync(torrentId, "/media/dest", "job-1");
        // The timeout and the poll interval.
        await time.WaitForTimerAsync();
        await time.WaitForTimerAsync();
        time.Advance(TimeSpan.FromHours(12) - TimeSpan.FromSeconds(1));
        Assert.False(organizing.IsCompleted);
        time.Advance(TimeSpan.FromSeconds(1));
        var result = await organizing.WaitAsync(TimeSpan.FromSeconds(30));

        Assert.False(result.Success);
        Assert.Contains("Timed out", result.ErrorMessage);
        Assert.Null((await ReadStateAsync(factory, torrentId)).SortedAt);
    }

    [Theory]
    [InlineData(JavinizerJobStatus.Organized)]
    [InlineData(JavinizerJobStatus.Running)]
    public async Task OrganizeAsync_RetryOnAJobAlreadyStarted_MarksSortedWithoutOrganizingAgain(string statusAtRetry)
    {
        using var factory = new TestDbContextFactory();
        var (movieId, torrentId) = await SetUpOrganizedTorrentAsync(factory);
        var (javinizerClient, localLibraryClient) = SetUpOrganizedJob("job-1", movieId, localMatchFound: true);
        javinizerClient.GetBatchJobAsync("job-1", true, Arg.Any<CancellationToken>()).Returns(Job(statusAtRetry));

        var result = await CreateService(factory, javinizerClient, localLibraryClient).OrganizeAsync(torrentId, "/media/dest", "job-1").WaitAsync(TimeSpan.FromSeconds(30));

        Assert.True(result.Success, result.ErrorMessage);
        await javinizerClient.DidNotReceiveWithAnyArgs().OrganizeAsync(default!, default!, default);
        var (sortedAt, status) = await ReadStateAsync(factory, torrentId);
        Assert.NotNull(sortedAt);
        Assert.Equal(MovieStatus.Got, status);
    }

    [Fact]
    public async Task OrganizeAsync_RetryAfterFilesWereReverted_FailsWithoutMarkingSorted()
    {
        using var factory = new TestDbContextFactory();
        var (movieId, torrentId) = await SetUpOrganizedTorrentAsync(factory);
        var (javinizerClient, localLibraryClient) = SetUpOrganizedJob("job-1", movieId, localMatchFound: true);
        javinizerClient.GetBatchJobAsync("job-1", true, Arg.Any<CancellationToken>()).Returns(Job(JavinizerJobStatus.Organized));
        SetUpOperations(javinizerClient, "job-1", JavinizerJobStatus.Organized, "reverted");

        var result = await CreateService(factory, javinizerClient, localLibraryClient).OrganizeAsync(torrentId, "/media/dest", "job-1").WaitAsync(TimeSpan.FromSeconds(30));

        Assert.False(result.Success);
        Assert.Contains("moved back", result.ErrorMessage);
        Assert.Null((await ReadStateAsync(factory, torrentId)).SortedAt);
    }

    [Theory]
    [InlineData(JavinizerJobStatus.Organized, JavinizerJobStatus.Organized, new[] { "applied" }, true)]
    [InlineData(JavinizerJobStatus.Organized, JavinizerJobStatus.Organized, new string[0], false)]                   // nothing recorded
    [InlineData(JavinizerJobStatus.Organized, JavinizerJobStatus.Organized, new[] { "failed", "applied" }, true)]     // organized on the second attempt
    [InlineData(JavinizerJobStatus.Organized, JavinizerJobStatus.Organized, new[] { "applied", "reverted" }, false)]
    [InlineData(JavinizerJobStatus.Organized, JavinizerJobStatus.Organized, new[] { "failed" }, false)]               // a revert that failed halfway
    [InlineData(JavinizerJobStatus.Organized, JavinizerJobStatus.Reverted, new[] { "applied" }, false)]               // reverted with its command line
    [InlineData(JavinizerJobStatus.Reverted, JavinizerJobStatus.Reverted, new[] { "applied" }, false)]
    [InlineData(JavinizerJobStatus.Completed, JavinizerJobStatus.Completed, new[] { "applied" }, false)]              // scraped only, or partly failed
    [InlineData(JavinizerJobStatus.Failed, JavinizerJobStatus.Failed, new[] { "applied" }, false)]
    [InlineData(JavinizerJobStatus.Cancelled, JavinizerJobStatus.Cancelled, new[] { "applied" }, false)]
    [InlineData(JavinizerJobStatus.Running, JavinizerJobStatus.Running, new[] { "applied" }, false)]
    public async Task OnlyAJobThatIsStillOrganized_MarksTheTorrentSorted(string status, string storedStatus, string[] revertStatuses, bool sorted)
    {
        foreach (var fromWizard in new[] { true, false })
        {
            using var factory = new TestDbContextFactory();
            var (movieId, torrentId) = await SetUpOrganizedTorrentAsync(factory);
            var (javinizerClient, localLibraryClient) = SetUpOrganizedJob("job-1", movieId, localMatchFound: true);
            javinizerClient.GetBatchJobAsync("job-1", Arg.Any<bool>(), Arg.Any<CancellationToken>()).Returns(Job(status));
            SetUpOperations(javinizerClient, "job-1", storedStatus, revertStatuses);
            var service = CreateService(factory, javinizerClient, localLibraryClient);

            if (fromWizard) Assert.True((await service.PollJobAsync(torrentId, includeData: true)).Success);
            else await service.MarkOrganizedTorrentsSortedAsync();

            var state = await ReadStateAsync(factory, torrentId);
            Assert.Equal(sorted, state.SortedAt is not null);
            Assert.Equal(sorted ? MovieStatus.Got : MovieStatus.Missing, state.Status);
        }
    }

    [Theory]
    [InlineData("failed", true)]
    [InlineData("reverted", false)]
    public async Task ExcludedFile_ThatFailedToOrganize_DoesNotKeepTheRestFromCounting(string excludedFileStatus, bool sorted)
    {
        using var factory = new TestDbContextFactory();
        var (movieId, torrentId) = await SetUpOrganizedTorrentAsync(factory);
        var (javinizerClient, localLibraryClient) = SetUpOrganizedJob("job-1", movieId, localMatchFound: true);
        SetUpOperations(javinizerClient, "job-1", JavinizerJobStatus.Organized, excludedFileStatus);
        javinizerClient.GetBatchJobAsync("job-1", false, Arg.Any<CancellationToken>()).Returns(new JavinizerBatchJobResult(true,
            new BatchJobResponseDto { Status = JavinizerJobStatus.Organized, Excluded = new() { ["/dl/ABC-123.mp4"] = true } }, null));

        await CreateService(factory, javinizerClient, localLibraryClient).MarkOrganizedTorrentsSortedAsync();

        Assert.Equal(sorted, (await ReadStateAsync(factory, torrentId)).SortedAt is not null);
    }

    [Fact]
    public async Task MarkingSortedAgain_KeepsTheFirstSortedAt()
    {
        using var factory = new TestDbContextFactory();
        var (movieId, torrentId) = await SetUpOrganizedTorrentAsync(factory);
        var first = new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc);
        await using (var db = await factory.CreateDbContextAsync())
        {
            (await db.TorrentDownloads.FindAsync(torrentId))!.SortedAt = first;
            await db.SaveChangesAsync();
        }
        var (javinizerClient, localLibraryClient) = SetUpOrganizedJob("job-1", movieId, localMatchFound: true);
        var service = CreateService(factory, javinizerClient, localLibraryClient);

        Assert.True((await service.OrganizeAsync(torrentId, "/media/dest", "job-1").WaitAsync(TimeSpan.FromSeconds(30))).Success);
        await service.PollJobAsync(torrentId);
        await service.MarkOrganizedTorrentsSortedAsync();

        Assert.Equal(first, (await ReadStateAsync(factory, torrentId)).SortedAt);
    }

    [Fact]
    public async Task WizardSyncAndRetryAtOnce_ReadTheLibraryAndChangeTheMovieOnce()
    {
        using var factory = TestDbContextFactory.WithConnectionPerContext();
        var (movieId, torrentId) = await SetUpOrganizedTorrentAsync(factory);
        var (javinizerClient, localLibraryClient) = SetUpOrganizedJob("job-1", movieId, localMatchFound: true);
        javinizerClient.GetBatchJobAsync("job-1", true, Arg.Any<CancellationToken>()).Returns(Job(JavinizerJobStatus.Organized));
        // The last thing each of the four asks before it marks the download.
        var asked = 0;
        var operations = await javinizerClient.GetJobOperationsAsync("job-1");
        javinizerClient.GetJobOperationsAsync("job-1", Arg.Any<CancellationToken>()).Returns(_ =>
        {
            Interlocked.Increment(ref asked);
            return operations;
        });
        // Held until all of them have, and a moment longer for the others to run into the one that is marking it.
        localLibraryClient.RefreshLocalMetadataAsync(movieId, Arg.Any<CancellationToken>()).Returns(async _ =>
        {
            await Poll.UntilAsync(() => Volatile.Read(ref asked) >= 4);
            await Task.Delay(100);
            return new OperationResult(true, null);
        });
        var movieChangeNotifier = TestServices.MovieChangeNotifier();
        var movieChanges = 0;
        movieChangeNotifier.Changed += () => Interlocked.Increment(ref movieChanges);
        // One service per caller, as in the app, where it is scoped.
        TorrentSortService Service() => CreateService(factory, javinizerClient, localLibraryClient, movieChangeNotifier: movieChangeNotifier);

        await Task.WhenAll(
            Service().OrganizeAsync(torrentId, "/media/dest", "job-1"),
            Service().OrganizeAsync(torrentId, "/media/dest", "job-1"),
            Service().PollJobAsync(torrentId),
            Service().MarkOrganizedTorrentsSortedAsync()).WaitAsync(TimeSpan.FromSeconds(60));

        await localLibraryClient.Received(1).RefreshLocalMetadataAsync(movieId, Arg.Any<CancellationToken>());
        Assert.Equal(1, movieChanges);
        var (sortedAt, status) = await ReadStateAsync(factory, torrentId);
        Assert.NotNull(sortedAt);
        Assert.Equal(MovieStatus.Got, status);
    }

    [Fact]
    public async Task StoppedWhileReadingTheLibrary_LeavesTheDownloadToTheNextSync()
    {
        using var factory = new TestDbContextFactory();
        var (movieId, torrentId) = await SetUpOrganizedTorrentAsync(factory);
        var (javinizerClient, localLibraryClient) = SetUpOrganizedJob("job-1", movieId, localMatchFound: true);
        using var stopping = new CancellationTokenSource();
        localLibraryClient.RefreshLocalMetadataAsync(movieId, Arg.Any<CancellationToken>()).Returns<OperationResult>(_ =>
        {
            stopping.Cancel();
            throw new OperationCanceledException(stopping.Token);
        });
        var service = CreateService(factory, javinizerClient, localLibraryClient);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => service.MarkOrganizedTorrentsSortedAsync(stopping.Token));
        Assert.Null((await ReadStateAsync(factory, torrentId)).SortedAt);

        localLibraryClient.RefreshLocalMetadataAsync(movieId, Arg.Any<CancellationToken>()).Returns(new OperationResult(true, null));
        await service.MarkOrganizedTorrentsSortedAsync();

        var (sortedAt, status) = await ReadStateAsync(factory, torrentId);
        Assert.NotNull(sortedAt);
        Assert.Equal(MovieStatus.Got, status);
    }

    [Theory]
    [InlineData(1, MovieStatus.Got)]
    [InlineData(int.MaxValue, MovieStatus.Missing)]
    public async Task ReadingTheLibraryFails_IsTriedAgain_AndMarksSortedEitherWay(int failures, MovieStatus expected)
    {
        using var factory = new TestDbContextFactory();
        var (movieId, torrentId) = await SetUpOrganizedTorrentAsync(factory);
        var (javinizerClient, localLibraryClient) = SetUpOrganizedJob("job-1", movieId, localMatchFound: true);
        var calls = 0;
        localLibraryClient.RefreshLocalMetadataAsync(movieId, Arg.Any<CancellationToken>()).Returns(_ =>
            ++calls <= failures ? throw new IOException("unreadable") : new OperationResult(true, null));
        var service = CreateService(factory, javinizerClient, localLibraryClient);

        await service.PollJobAsync(torrentId);

        var (sortedAt, status) = await ReadStateAsync(factory, torrentId);
        Assert.NotNull(sortedAt);
        Assert.Equal(expected, status);

        // Retry still reads the library when that is all that's missing.
        failures = 0;
        Assert.True((await service.OrganizeAsync(torrentId, "/media/dest", "job-1").WaitAsync(TimeSpan.FromSeconds(30))).Success);
        Assert.Equal(MovieStatus.Got, (await ReadStateAsync(factory, torrentId)).Status);
    }

    /// <summary>Javbuddy lost contact while javinizer-go moved the files, which then went on and finished.</summary>
    [Theory]
    [InlineData(false, true)]
    [InlineData(true, true)]
    // It stays failed, so that it can be tried again.
    [InlineData(true, false)]
    public async Task ASortTheQueueGaveUpOn_BecomesSorted_OnceJavinizerHasFinishedIt(bool deleteAfterwards, bool readable)
    {
        using var factory = new TestDbContextFactory();
        var (movieId, torrentId) = await SetUpOrganizedTorrentAsync(factory);
        var gaveUp = new DateTime(2026, 1, 2, 3, 0, 0, DateTimeKind.Utc);
        var now = gaveUp.AddMinutes(10);
        await factory.AddAsync(new QueuedSort
        {
            TorrentDownloadId = torrentId,
            JavinizerJobId = "job-1",
            Destination = "/media",
            Stage = SortStage.Failed,
            Error = "timed out",
            FinishedAt = gaveUp,
            DeleteAfterwards = deleteAfterwards
        });
        var (javinizerClient, localLibraryClient) = SetUpOrganizedJob("job-1", movieId, localMatchFound: true);
        if (!readable) localLibraryClient.RefreshLocalMetadataAsync(movieId, Arg.Any<CancellationToken>()).Returns<OperationResult>(_ => throw new IOException("unreadable"));
        var qBittorrentClient = Substitute.For<IQBittorrentClient>();

        await CreateService(factory, javinizerClient, localLibraryClient, qBittorrentClient: qBittorrentClient, timeProvider: new SkippingTimeProvider(now, TimeSpan.FromSeconds(2)))
            .MarkOrganizedTorrentsSortedAsync();

        await using var db = await factory.CreateDbContextAsync();
        Assert.Equal(now, db.TorrentDownloads.Single().SortedAt);
        var sort = db.QueuedSorts.Single();
        Assert.Equal(readable ? (SortStage.Sorted, null, now) : (SortStage.Failed, "timed out", gaveUp), (sort.Stage, sort.Error, sort.FinishedAt));
        Assert.Equal(deleteAfterwards && readable ? "Javbuddy lost contact with javinizer-go while the files were moved." : null, sort.KeptReason);
        await qBittorrentClient.DidNotReceiveWithAnyArgs().DeleteTorrentAsync(default!, default, default);
    }

    [Fact]
    public async Task PollJobAsync_MarkingSortedFails_StillReturnsTheJob()
    {
        using var factory = new TestDbContextFactory();
        var (movieId, torrentId) = await SetUpOrganizedTorrentAsync(factory);
        var (javinizerClient, localLibraryClient) = SetUpOrganizedJob("job-1", movieId, localMatchFound: true);
        localLibraryClient.RefreshLocalMetadataAsync(movieId, Arg.Any<CancellationToken>()).Returns<OperationResult>(_ => throw new IOException("unreadable"));

        Assert.True((await CreateService(factory, javinizerClient, localLibraryClient).PollJobAsync(torrentId)).Success);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task MarkOrganizedTorrentsSortedAsync_SkipsADeletedJob_ButStopsWhenJavinizerIsOutOfReach(bool deleted)
    {
        using var factory = new TestDbContextFactory();
        await SetUpOrganizedTorrentAsync(factory, "job-gone");
        var movie = new Movie { Code = "XYZ-9", Status = MovieStatus.Missing };
        var row = new TorrentDownload { Movie = movie, MovieCode = "XYZ-9", JavinizerBatchJobId = "job-1" };
        await factory.AddAsync(row);
        var (torrentId, movieId) = (row.Id, movie.Id);
        var (javinizerClient, localLibraryClient) = SetUpOrganizedJob("job-1", movieId, localMatchFound: true);
        javinizerClient.GetBatchJobAsync("job-gone", false, Arg.Any<CancellationToken>()).Returns(new JavinizerBatchJobResult(false, null, "nope", deleted, Unreachable: !deleted));

        await CreateService(factory, javinizerClient, localLibraryClient).MarkOrganizedTorrentsSortedAsync();

        Assert.Equal(deleted, (await ReadStateAsync(factory, torrentId)).SortedAt is not null);
    }

    [Fact]
    public async Task OrganizeAsync_JobCancelled_StopsPollingWithError()
    {
        using var factory = new TestDbContextFactory();
        var (movieId, torrentId) = await SetUpOrganizedTorrentAsync(factory);
        var (javinizerClient, localLibraryClient) = SetUpOrganizedJob("job-1", movieId, localMatchFound: true);
        javinizerClient.GetBatchJobAsync("job-1", false, Arg.Any<CancellationToken>())
            .Returns(new JavinizerBatchJobResult(true, new BatchJobResponseDto { Status = JavinizerJobStatus.Cancelled }, null));

        var service = CreateService(factory, javinizerClient, localLibraryClient);
        var result = await service.OrganizeAsync(torrentId, "/media/dest", "job-1").WaitAsync(TimeSpan.FromSeconds(30));

        Assert.False(result.Success);
        Assert.Contains("cancelled", result.ErrorMessage);
    }

    [Fact]
    public async Task OrganizeAsync_UnchangedDefaultPosterWithFalseCropFlag_RestoresCropFlagBeforeOrganizing()
    {
        // Javinizer-go can report ShouldCropPoster = false for the untouched, scraped
        // default poster (see the poster-editor bug). Javbuddy must force it back to true before
        // organizing so the on-disk poster still gets cropped.
        using var factory = new TestDbContextFactory();
        var (movieId, torrentId) = await SetUpOrganizedTorrentAsync(factory);
        var (javinizerClient, localLibraryClient) = SetUpOrganizedJob("job-1", movieId, localMatchFound: false);

        var movie = new MovieViewDto { Id = "ABC-123", PosterUrl = "default.jpg", OriginalPosterUrl = "default.jpg", ShouldCropPoster = false };
        javinizerClient.GetBatchJobAsync("job-1", true, Arg.Any<CancellationToken>())
            .Returns(new JavinizerBatchJobResult(true, new BatchJobResponseDto
            {
                Results = new Dictionary<string, BatchFileResultDto>
                {
                    ["res-1"] = new() { ResultId = "res-1", FilePath = "/path/1.mp4", Movie = movie, Revision = 7 }
                }
            }, null));
        javinizerClient.UpdateResultAsync("job-1", "res-1", Arg.Any<MovieViewDto>(), Arg.Any<CancellationToken>(), Arg.Any<IReadOnlyDictionary<string, ulong>?>())
            .Returns(new OperationResult(true, null));

        var service = CreateService(factory, javinizerClient, localLibraryClient);
        var result = await service.OrganizeAsync(torrentId, "/media/dest", "job-1");

        Assert.True(result.Success);
        // The revisions are required by javinizer-go 1.6.4+ (409 "explicit cast changes require an
        // authoritative cast version and result revision" otherwise).
        await javinizerClient.Received(1).UpdateResultAsync(
            "job-1", "res-1", Arg.Is<MovieViewDto>(m => m.ShouldCropPoster == true), Arg.Any<CancellationToken>(),
            Arg.Is<IReadOnlyDictionary<string, ulong>?>(r => r!.Count == 1 && r["res-1"] == 7));
    }

    private static BatchFileResultDto Part(string resultId, string movieId, ulong revision, bool? crop = false, CropBoundsDto? bounds = null, string? scrapedId = null) => new()
    {
        ResultId = resultId,
        FilePath = $"/dl/{resultId}.mp4",
        MovieId = movieId,
        Revision = revision,
        Movie = new MovieViewDto { Id = scrapedId ?? movieId, PosterUrl = "default.jpg", OriginalPosterUrl = "default.jpg", ShouldCropPoster = crop, PosterCropBounds = bounds }
    };

    /// <summary>A fake that saves like javinizer-go: an edit covers every part of the movie and is refused
    /// with a 409 unless the revisions list all of them, each at its current value. Parts are the results
    /// whose movie_id or scraped id is the edited one's movie_id; the scraped id may not be another movie's.</summary>
    private static async Task<(OperationResult Result, List<string> Edits, IJavinizerClient Client)> OrganizeAsync(
        Dictionary<string, bool>? excluded, params BatchFileResultDto[] parts)
    {
        using var factory = new TestDbContextFactory();
        var (movieId, torrentId) = await SetUpOrganizedTorrentAsync(factory);
        var (javinizerClient, localLibraryClient) = SetUpOrganizedJob("job-1", movieId, localMatchFound: false);
        javinizerClient.GetBatchJobAsync("job-1", true, Arg.Any<CancellationToken>())
            .Returns(new JavinizerBatchJobResult(true, new BatchJobResponseDto { Results = parts.ToDictionary(p => p.FilePath!), Excluded = excluded }, null));
        var stored = parts.ToDictionary(p => p.ResultId, p => p.Revision!.Value);
        var edits = new List<string>();
        javinizerClient.UpdateResultAsync(default!, default!, default!, default, default).ReturnsForAnyArgs(ci =>
        {
            var target = parts.Single(p => p.ResultId == ci.ArgAt<string>(1));
            static bool Same(string? a, string? b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
            var family = parts.Where(p => Same(p.MovieId, target.MovieId) || Same(p.Movie?.Id, target.MovieId)).Select(p => p.ResultId).ToList();
            var scrapedId = ci.ArgAt<MovieViewDto>(2).Id;
            if (!Same(scrapedId, target.MovieId) && parts.Any(p => (Same(p.MovieId, scrapedId) || Same(p.Movie?.Id, scrapedId)) && !Same(p.MovieId, target.MovieId)))
            {
                return new OperationResult(false, "javinizer-go returned 409: target movie ID already belongs to a different family");
            }
            var sent = ci.ArgAt<IReadOnlyDictionary<string, ulong>?>(4)!;
            if (!sent.Keys.Order().SequenceEqual(family.Order()) || sent.Any(r => stored[r.Key] != r.Value))
            {
                return new OperationResult(false, "javinizer-go returned 409: result set changed");
            }
            family.ForEach(id => stored[id]++);
            edits.Add(target.ResultId);
            return new OperationResult(true, null);
        });

        return (await CreateService(factory, javinizerClient, localLibraryClient).OrganizeAsync(torrentId, "/media/dest", "job-1"), edits, javinizerClient);
    }

    [Fact]
    public async Task OrganizeAsync_MultiPartMovies_EditsEachOnceWithTheRevisionsOfAllItsParts()
    {
        // #478: one edit per part, each with only its own revision, was refused with a 409.
        var (result, edits, _) = await OrganizeAsync(null,
            Part("a1", "ABC-123", 3), Part("b1", "XYZ-9", 5), Part("a2", "abc-123", 4), Part("b2", "XYZ-9", 5));

        Assert.True(result.Success, result.ErrorMessage);
        Assert.Equal(["a2", "b1"], edits);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task OrganizeAsync_PartWithAFixedMatch_IsSavedThroughThePartNamedAfterTheMovie(bool fixedMatchFirst)
    {
        // Fix match changes the scraped id but not movie_id, and javinizer-go counts the result as a part by either.
        var named = Part("a1", "ABC-123", 3);
        var fixedMatch = Part("a2", "WRONG-1", 4, scrapedId: "ABC-123");

        var (result, edits, _) = await OrganizeAsync(null, fixedMatchFirst ? [fixedMatch, named] : [named, fixedMatch]);

        Assert.True(result.Success, result.ErrorMessage);
        Assert.Equal(["a1"], edits);
    }

    [Fact]
    public async Task OrganizeAsync_SourceOverrideOnOnePart_IsKeptWhenTheCropFlagIsSaved()
    {
        // javinizer-go applies a source override to one part only, which raises just that part's revision.
        var overridden = Part("a2", "ABC-123", 4);
        overridden.Movie!.Title = "Overridden";

        var (result, _, client) = await OrganizeAsync(null, Part("a1", "ABC-123", 3), overridden);

        Assert.True(result.Success, result.ErrorMessage);
        await client.Received(1).UpdateResultAsync("job-1", "a2", Arg.Is<MovieViewDto>(m => m.Title == "Overridden" && m.ShouldCropPoster == true),
            Arg.Any<CancellationToken>(), Arg.Any<IReadOnlyDictionary<string, ulong>?>());
    }

    [Fact]
    public async Task OrganizeAsync_SingleFileWithAFixedMatch_IsSaved()
    {
        var (result, edits, _) = await OrganizeAsync(null, Part("a1", "WRONG-1", 3, scrapedId: "ABC-123"));

        Assert.True(result.Success, result.ErrorMessage);
        Assert.Equal(["a1"], edits);
    }

    [Fact]
    public async Task OrganizeAsync_OnlyOnePartNeedsTheCropFlag_SavesTheMovieOnce()
    {
        var (result, edits, _) = await OrganizeAsync(null, Part("a1", "ABC-123", 3, crop: true), Part("a2", "ABC-123", 4));

        Assert.True(result.Success, result.ErrorMessage);
        Assert.Equal(["a2"], edits);
    }

    [Fact]
    public async Task OrganizeAsync_ExcludedPart_IsNotEditedButItsRevisionIsSent()
    {
        var (result, edits, _) = await OrganizeAsync(new() { ["/dl/a1.mp4"] = true }, Part("a1", "ABC-123", 3), Part("a2", "ABC-123", 4));

        Assert.True(result.Success, result.ErrorMessage);
        Assert.Equal(["a2"], edits);
    }

    [Fact]
    public async Task OrganizeAsync_AnyPartCroppedByHand_LeavesTheMovieAlone()
    {
        // The edit is saved for every part, so it would replace that part's crop.
        var (result, edits, client) = await OrganizeAsync(null, Part("a1", "ABC-123", 3), Part("a2", "ABC-123", 4, bounds: new CropBoundsDto()));

        Assert.True(result.Success, result.ErrorMessage);
        Assert.Empty(edits);
        await client.DidNotReceiveWithAnyArgs().UpdateResultAsync(default!, default!, default!, default, default);
    }

    [Fact]
    public async Task OrganizeAsync_ReplacedPoster_ClearsCropFlagBeforeOrganizing()
    {
        // A user-picked screenshot must never be auto-cropped, regardless of the flag javinizer-go
        // last reported for it.
        using var factory = new TestDbContextFactory();
        var (movieId, torrentId) = await SetUpOrganizedTorrentAsync(factory);
        var (javinizerClient, localLibraryClient) = SetUpOrganizedJob("job-1", movieId, localMatchFound: false);

        var movie = new MovieViewDto { Id = "ABC-123", PosterUrl = "shot2.jpg", OriginalPosterUrl = "default.jpg", ShouldCropPoster = true };
        javinizerClient.GetBatchJobAsync("job-1", true, Arg.Any<CancellationToken>())
            .Returns(new JavinizerBatchJobResult(true, new BatchJobResponseDto
            {
                Results = new Dictionary<string, BatchFileResultDto>
                {
                    ["res-1"] = new() { ResultId = "res-1", FilePath = "/path/1.mp4", Movie = movie }
                }
            }, null));
        javinizerClient.UpdateResultAsync("job-1", "res-1", Arg.Any<MovieViewDto>(), Arg.Any<CancellationToken>())
            .Returns(new OperationResult(true, null));

        var service = CreateService(factory, javinizerClient, localLibraryClient);
        var result = await service.OrganizeAsync(torrentId, "/media/dest", "job-1");

        Assert.True(result.Success);
        await javinizerClient.Received(1).UpdateResultAsync(
            "job-1", "res-1", Arg.Is<MovieViewDto>(m => m.ShouldCropPoster == false), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task OrganizeAsync_CropFlagAlreadyCorrect_SkipsUpdate()
    {
        using var factory = new TestDbContextFactory();
        var (movieId, torrentId) = await SetUpOrganizedTorrentAsync(factory);
        var (javinizerClient, localLibraryClient) = SetUpOrganizedJob("job-1", movieId, localMatchFound: false);

        var movie = new MovieViewDto { Id = "ABC-123", PosterUrl = "default.jpg", OriginalPosterUrl = "default.jpg", ShouldCropPoster = true };
        javinizerClient.GetBatchJobAsync("job-1", true, Arg.Any<CancellationToken>())
            .Returns(new JavinizerBatchJobResult(true, new BatchJobResponseDto
            {
                Results = new Dictionary<string, BatchFileResultDto>
                {
                    ["res-1"] = new() { ResultId = "res-1", FilePath = "/path/1.mp4", Movie = movie }
                }
            }, null));

        var service = CreateService(factory, javinizerClient, localLibraryClient);
        var result = await service.OrganizeAsync(torrentId, "/media/dest", "job-1");

        Assert.True(result.Success);
        await javinizerClient.DidNotReceive().UpdateResultAsync(
            Arg.Any<string>(), Arg.Any<string>(), Arg.Any<MovieViewDto>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task OrganizeAsync_ExcludedResult_SkipsCropFlagUpdate()
    {
        using var factory = new TestDbContextFactory();
        var (movieId, torrentId) = await SetUpOrganizedTorrentAsync(factory);
        var (javinizerClient, localLibraryClient) = SetUpOrganizedJob("job-1", movieId, localMatchFound: false);

        var movie = new MovieViewDto { Id = "ABC-123", PosterUrl = "default.jpg", OriginalPosterUrl = "default.jpg", ShouldCropPoster = false };
        javinizerClient.GetBatchJobAsync("job-1", true, Arg.Any<CancellationToken>())
            .Returns(new JavinizerBatchJobResult(true, new BatchJobResponseDto
            {
                Results = new Dictionary<string, BatchFileResultDto>
                {
                    ["res-1"] = new() { ResultId = "res-1", FilePath = "/path/1.mp4", Movie = movie }
                },
                Excluded = new Dictionary<string, bool> { ["res-1"] = true }
            }, null));

        var service = CreateService(factory, javinizerClient, localLibraryClient);
        var result = await service.OrganizeAsync(torrentId, "/media/dest", "job-1");

        Assert.True(result.Success);
        await javinizerClient.DidNotReceive().UpdateResultAsync(
            Arg.Any<string>(), Arg.Any<string>(), Arg.Any<MovieViewDto>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task OrganizeAsync_CropFlagUpdateFails_AbortsOrganize()
    {
        using var factory = new TestDbContextFactory();
        var (movieId, torrentId) = await SetUpOrganizedTorrentAsync(factory);
        var (javinizerClient, localLibraryClient) = SetUpOrganizedJob("job-1", movieId, localMatchFound: false);

        var movie = new MovieViewDto { Id = "ABC-123", PosterUrl = "default.jpg", OriginalPosterUrl = "default.jpg", ShouldCropPoster = false };
        javinizerClient.GetBatchJobAsync("job-1", true, Arg.Any<CancellationToken>())
            .Returns(new JavinizerBatchJobResult(true, new BatchJobResponseDto
            {
                Results = new Dictionary<string, BatchFileResultDto>
                {
                    ["res-1"] = new() { ResultId = "res-1", FilePath = "/path/1.mp4", Movie = movie }
                }
            }, null));
        javinizerClient.UpdateResultAsync("job-1", "res-1", Arg.Any<MovieViewDto>(), Arg.Any<CancellationToken>())
            .Returns(new OperationResult(false, "javinizer-go rejected the update."));

        var service = CreateService(factory, javinizerClient, localLibraryClient);
        var result = await service.OrganizeAsync(torrentId, "/media/dest", "job-1");

        Assert.False(result.Success);
        Assert.Equal("javinizer-go rejected the update.", result.ErrorMessage);
        await javinizerClient.DidNotReceive().OrganizeAsync(Arg.Any<string>(), Arg.Any<OrganizePreviewRequestDto>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task OrganizeAsync_BatchJobLoadFails_AbortsOrganize()
    {
        using var factory = new TestDbContextFactory();
        var (movieId, torrentId) = await SetUpOrganizedTorrentAsync(factory);
        var (javinizerClient, localLibraryClient) = SetUpOrganizedJob("job-1", movieId, localMatchFound: false);

        javinizerClient.GetBatchJobAsync("job-1", true, Arg.Any<CancellationToken>())
            .Returns(new JavinizerBatchJobResult(false, null, "javinizer-go is unreachable."));

        var service = CreateService(factory, javinizerClient, localLibraryClient);
        var result = await service.OrganizeAsync(torrentId, "/media/dest", "job-1");

        Assert.False(result.Success);
        Assert.Equal("javinizer-go is unreachable.", result.ErrorMessage);
        await javinizerClient.DidNotReceive().OrganizeAsync(Arg.Any<string>(), Arg.Any<OrganizePreviewRequestDto>(), Arg.Any<CancellationToken>());
    }

    private const long TorrentVideoSize = 10;

    private static ITestLocalLibrary LibraryWithVideo(bool found = true, bool withVideo = true, long videoSize = TorrentVideoSize, string folder = "/lib/ABC-123")
    {
        var client = Substitute.For<ITestLocalLibrary>();
        var metadata = new LocalMovieMetadata();
        if (withVideo) metadata.VideoFiles.Add(new LocalVideoFileMetadata { FileName = "ABC-123.mp4", IsPrimary = true, FileSizeBytes = videoSize });
        client.GetRootPathsAsync(Arg.Any<CancellationToken>()).Returns([Path.GetDirectoryName(folder)!]);
        client.TryGetMetadataAsync("ABC-123", Arg.Any<CancellationToken>(), Arg.Any<bool>())
            .Returns(found ? new LocalLookupResult(true, folder, metadata, null) : new LocalLookupResult(false, null, null, "No local folder found for this code."));
        client.SetUnreachableFolders();
        return client;
    }

    /// <summary>qBittorrent listing the torrent's video at the same size as <see cref="LibraryWithVideo"/>'s copy.</summary>
    private static IQBittorrentClient QBittorrentWithMatchingVideo(string savePath = "/downloads", string name = "[site] ABC-123/abc123.mp4") =>
        QBittorrentWithFiles(new QBittorrentFilesResult(true, [new QBittorrentFileDto { Name = name, Size = TorrentVideoSize }]), savePath);

    private static async Task<int> SetUpTorrentAsync(TestDbContextFactory factory, string? hash, string? contentPath, string? savePath = null, bool sorted = true)
    {
        var movie = new Movie { Code = "ABC-123", Status = MovieStatus.Missing };
        TorrentDownload torrent;
        await using (var db = await factory.CreateDbContextAsync())
        {
            db.Movies.Add(movie);
            await db.SaveChangesAsync();

            torrent = new TorrentDownload { MovieId = movie.Id, MovieCode = "ABC-123", Hash = hash, ContentPath = contentPath, SavePath = savePath, SortedAt = sorted ? DateTime.UtcNow : null };
            db.TorrentDownloads.Add(torrent);
            await db.SaveChangesAsync();
        }

        return torrent.Id;
    }

    private static IQBittorrentClient QBittorrentWithFiles(QBittorrentFilesResult files, string savePath = "/downloads", QBittorrentTorrentsResult? torrents = null)
    {
        var client = Substitute.For<IQBittorrentClient>();
        client.GetTorrentFilesAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(files);
        client.GetTorrentsByHashAsync(Arg.Any<IReadOnlyCollection<string>>(), Arg.Any<CancellationToken>()).Returns(call =>
            torrents ?? new QBittorrentTorrentsResult(true, [.. call.Arg<IReadOnlyCollection<string>>().Select(h => new QBittorrentTorrentDto { Hash = h.ToUpperInvariant(), SavePath = savePath })]));
        client.GetFolderFilesAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(new QBittorrentFolderResult(true, []));
        // Nothing but the sorted torrents.
        string[] hashes = ["abc123", "def456", "h1"];
        client.GetAllTorrentsAsync(Arg.Any<CancellationToken>()).Returns(new QBittorrentTorrentsResult(true, [.. hashes.Select(h => new QBittorrentTorrentDto { Hash = h, SavePath = $"/{h}" })]));
        return client;
    }

    [Fact]
    public async Task PreviewCleanupAsync_NoHash_ReturnsFailureWithoutAskingQBittorrent()
    {
        using var factory = new TestDbContextFactory();
        var torrentId = await SetUpTorrentAsync(factory, hash: null, contentPath: "/downloads/tv/X", savePath: "/downloads/tv");
        var qBittorrent = Substitute.For<IQBittorrentClient>();

        var service = CreateService(factory, Substitute.For<IJavinizerClient>(), LibraryWithVideo(), qBittorrentClient: qBittorrent);
        var result = await service.PreviewCleanupAsync(torrentId);

        Assert.False(result.Success);
        await qBittorrent.DidNotReceiveWithAnyArgs().GetTorrentFilesAsync(default!, default);
    }

    [Fact]
    public async Task PreviewCleanupAsync_ListsQBittorrentsFilesForTheTorrent_WhateverJavbuddyCanSeeOnDisk()
    {
        using var factory = new TestDbContextFactory();
        // A path Javbuddy can't reach (another qBittorrent category, no mapping): the listing comes from qBittorrent.
        var torrentId = await SetUpTorrentAsync(factory, hash: "h1", contentPath: "/downloads/tv/SNOS-509/SNOS-509.mp4", savePath: "/downloads/tv");
        var qBittorrent = QBittorrentWithFiles(new QBittorrentFilesResult(true,
        [
            new QBittorrentFileDto { Name = "SNOS-509/SNOS-509.mp4", Size = 10 },
            new QBittorrentFileDto { Name = "SNOS-509/ad.txt", Size = 1 }
        ]), savePath: "/downloads/tv");

        var service = CreateService(factory, Substitute.For<IJavinizerClient>(), LibraryWithVideo(folder: MovieFolderOnDisk()), qBittorrentClient: qBittorrent);
        var result = await service.PreviewCleanupAsync(torrentId);

        Assert.True(result.Success);
        Assert.Equal("/downloads/tv", result.ResolvedPath);
        Assert.Equal(["SNOS-509/ad.txt", "SNOS-509/SNOS-509.mp4"], result.EntryPaths);
        await qBittorrent.Received(1).GetTorrentFilesAsync("h1", Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task PreviewCleanupAsync_QBittorrentFails_ReturnsItsError()
    {
        using var factory = new TestDbContextFactory();
        var torrentId = await SetUpTorrentAsync(factory, hash: "h1", contentPath: "/downloads/tv/X.mp4", savePath: "/downloads/tv");
        var qBittorrent = QBittorrentWithFiles(QBittorrentFilesResult.Failure("qBittorrent no longer has this torrent."));

        var service = CreateService(factory, Substitute.For<IJavinizerClient>(), LibraryWithVideo(), qBittorrentClient: qBittorrent);
        var result = await service.PreviewCleanupAsync(torrentId);

        Assert.False(result.Success);
        Assert.Equal("qBittorrent no longer has this torrent.", result.ErrorMessage);
    }

    [Fact]
    public async Task PreviewCleanupAsync_NoFilesListed_ReturnsFailure()
    {
        using var factory = new TestDbContextFactory();
        var torrentId = await SetUpTorrentAsync(factory, hash: "h1", contentPath: null, savePath: "/downloads/tv");
        var qBittorrent = QBittorrentWithFiles(new QBittorrentFilesResult(true, []));

        var service = CreateService(factory, Substitute.For<IJavinizerClient>(), LibraryWithVideo(), qBittorrentClient: qBittorrent);
        var result = await service.PreviewCleanupAsync(torrentId);

        Assert.False(result.Success);
    }

    [Fact]
    public async Task CleanupSourceAsync_RowNotFound_ReturnsFailure()
    {
        using var factory = new TestDbContextFactory();
        var service = CreateService(factory, Substitute.For<IJavinizerClient>());

        var result = await service.CleanupSourceAsync(-1);

        Assert.False(result.Success);
    }

    [Fact]
    public async Task CleanupSourceAsync_NoHash_ReturnsFailure()
    {
        using var factory = new TestDbContextFactory();
        var torrentId = await SetUpTorrentAsync(factory, hash: null, contentPath: "/media/x");

        var service = CreateService(factory, Substitute.For<IJavinizerClient>());
        var result = await service.CleanupSourceAsync(torrentId);

        Assert.False(result.Success);
    }

    [Fact]
    public async Task CleanupSourceAsync_Success_DeletesWithFiles_AndMarksRemoved()
    {
        using var factory = new TestDbContextFactory();
        var torrentId = await SetUpTorrentAsync(factory, hash: "abc123", contentPath: "/media/x");

        var qBittorrentClient = QBittorrentWithMatchingVideo();
        qBittorrentClient.DeleteTorrentAsync("abc123", deleteFiles: true, Arg.Any<CancellationToken>()).Returns(new QBittorrentDeleteResult(true));

        var service = CreateService(factory, Substitute.For<IJavinizerClient>(), LibraryWithVideo(folder: MovieFolderOnDisk()), qBittorrentClient: qBittorrentClient);
        var result = await service.CleanupSourceAsync(torrentId);

        Assert.True(result.Success);
        await qBittorrentClient.Received(1).DeleteTorrentAsync("abc123", deleteFiles: true, Arg.Any<CancellationToken>());

        await using var readDb = await factory.CreateDbContextAsync();
        var updated = await readDb.TorrentDownloads.FindAsync(torrentId);
        Assert.NotNull(updated!.RemovedFromClientAt);
        Assert.Equal(TorrentDownloadStatus.Removed, updated.Status);
    }

    [Fact]
    public async Task CleanupSourceAsync_ClientFails_ReturnsFailure_AndDoesNotMarkRemoved()
    {
        using var factory = new TestDbContextFactory();
        var torrentId = await SetUpTorrentAsync(factory, hash: "abc123", contentPath: "/media/x");

        var qBittorrentClient = QBittorrentWithMatchingVideo();
        qBittorrentClient.DeleteTorrentAsync("abc123", deleteFiles: true, Arg.Any<CancellationToken>()).Returns(new QBittorrentDeleteResult(false));

        var service = CreateService(factory, Substitute.For<IJavinizerClient>(), LibraryWithVideo(folder: MovieFolderOnDisk()), qBittorrentClient: qBittorrentClient);
        var result = await service.CleanupSourceAsync(torrentId);

        Assert.Equal(TorrentCleanupResult.NotNow("qBittorrent failed to delete the torrent."), result);
        await qBittorrentClient.Received(1).DeleteTorrentAsync("abc123", deleteFiles: true, Arg.Any<CancellationToken>());

        await using var readDb = await factory.CreateDbContextAsync();
        var updated = await readDb.TorrentDownloads.FindAsync(torrentId);
        Assert.Null(updated!.RemovedFromClientAt);
    }

    [Theory]
    [InlineData(false, true, true, "hasn't been organized")]   // SortedAt null (organize/refresh never completed)
    [InlineData(true, false, false, "No video file")]          // library folder not found
    [InlineData(true, true, false, "No video file")]           // folder found but holds no video (e.g. metadata-artwork mode)
    public async Task CleanupSourceAsync_NotSafe_IsRefusedAndNeverDeletes(bool sorted, bool folderFound, bool withVideo, string expectedMessage)
    {
        using var factory = new TestDbContextFactory();
        var torrentId = await SetUpTorrentAsync(factory, hash: "abc123", contentPath: "/media/x", sorted: sorted);
        var qBittorrentClient = QBittorrentWithMatchingVideo();
        qBittorrentClient.DeleteTorrentAsync("abc123", deleteFiles: true, Arg.Any<CancellationToken>()).Returns(new QBittorrentDeleteResult(true));

        var service = CreateService(factory, Substitute.For<IJavinizerClient>(), LibraryWithVideo(folderFound, withVideo), qBittorrentClient: qBittorrentClient);
        var result = await service.CleanupSourceAsync(torrentId);

        Assert.False(result.Success);
        Assert.Contains(expectedMessage, result.ErrorMessage);
        await qBittorrentClient.DidNotReceiveWithAnyArgs().DeleteTorrentAsync(default!, default, default);
        await using var readDb = await factory.CreateDbContextAsync();
        Assert.Null((await readDb.TorrentDownloads.FindAsync(torrentId))!.RemovedFromClientAt);
    }

    [Fact]
    public async Task CleanupSourceAsync_OrganizeRefreshFailed_IsRefused()
    {
        // OrganizeAsync's refresh found no library folder, so SortedAt is set but the library has no video.
        using var factory = new TestDbContextFactory();
        var torrentId = await SetUpTorrentAsync(factory, hash: "abc123", contentPath: "/media/x");
        var library = LibraryWithVideo(found: false);
        var qBittorrentClient = QBittorrentWithMatchingVideo();

        var service = CreateService(factory, Substitute.For<IJavinizerClient>(), library, qBittorrentClient: qBittorrentClient);
        var result = await service.CleanupSourceAsync(torrentId);

        Assert.False(result.Success);
        await qBittorrentClient.DidNotReceiveWithAnyArgs().DeleteTorrentAsync(default!, default, default);
    }

    [Fact]
    public async Task PreviewCleanupAsync_NotSafe_IsRefusedBeforeAskingQBittorrent()
    {
        using var factory = new TestDbContextFactory();
        var torrentId = await SetUpTorrentAsync(factory, hash: "h1", contentPath: "/x", sorted: false);
        var qBittorrent = Substitute.For<IQBittorrentClient>();

        var service = CreateService(factory, Substitute.For<IJavinizerClient>(), LibraryWithVideo(), qBittorrentClient: qBittorrent);
        var result = await service.PreviewCleanupAsync(torrentId);

        Assert.False(result.Success);
        await qBittorrent.DidNotReceiveWithAnyArgs().GetTorrentFilesAsync(default!, default);
    }

    [Fact]
    public async Task CheckCleanupAllowedAsync_SortedWithVideo_IsAllowed()
    {
        using var factory = new TestDbContextFactory();
        var torrentId = await SetUpTorrentAsync(factory, hash: "h1", contentPath: "/x");

        var service = CreateService(factory, Substitute.For<IJavinizerClient>(), LibraryWithVideo(folder: MovieFolderOnDisk()), qBittorrentClient: QBittorrentWithMatchingVideo());

        Assert.True((await service.CheckCleanupAllowedAsync(torrentId)).Success);
    }

    private static readonly QBittorrentFileDto[] VrParts =
    [
        new() { Name = "ABC-123/ABC-123.PART1_8K.mp4", Size = 4000 },
        new() { Name = "ABC-123/ABC-123.PART2_8K.mp4", Size = 3000 },
        new() { Name = "ABC-123/cover.jpg", Size = 5 }
    ];

    /// <summary>A sorted torrent whose files have no same-size video in the library folder, which holds one real file.</summary>
    private async Task<(TorrentSortService Service, int TorrentId, IQBittorrentClient QBittorrent, LocalVideoFileMetadata LibraryVideo)> SetUpUnmatchedAsync(
        TestDbContextFactory factory, long librarySize = 7000, string savePath = "/downloads", params QBittorrentFileDto[] files)
    {
        var torrentId = await SetUpTorrentAsync(factory, hash: "abc123", contentPath: null);
        var qBittorrent = QBittorrentWithFiles(new QBittorrentFilesResult(true, files.Length > 0 ? [.. files] : [.. VrParts]), savePath);
        qBittorrent.DeleteTorrentAsync("abc123", deleteFiles: true, Arg.Any<CancellationToken>()).Returns(new QBittorrentDeleteResult(true));
        var libraryClient = LibraryWithVideo(videoSize: librarySize, folder: MovieFolderOnDisk());
        var video = (await libraryClient.TryGetMetadataAsync("ABC-123")).Metadata!.VideoFiles.Single();
        return (CreateService(factory, Substitute.For<IJavinizerClient>(), libraryClient, qBittorrentClient: qBittorrent), torrentId, qBittorrent, video);
    }

    [Fact]
    public async Task CleanupSourceAsync_MergedParts_WarnsAndDeletesOnlyOnceAcknowledged()
    {
        using var factory = new TestDbContextFactory();
        var (service, torrentId, qBittorrent, _) = await SetUpUnmatchedAsync(factory);

        Assert.True((await service.CheckCleanupAllowedAsync(torrentId)).Success);
        var preview = await service.PreviewCleanupAsync(torrentId);
        Assert.True(preview.Success, preview.ErrorMessage);
        Assert.Equal(["ABC-123/ABC-123.PART1_8K.mp4", "ABC-123/ABC-123.PART2_8K.mp4"], preview.Warning!.UnmatchedFiles.Select(f => f.Name));
        Assert.Equal([4000L, 3000L], preview.Warning.UnmatchedFiles.Select(f => f.Size));
        Assert.Equal([("ABC-123.mp4", 7000L)], preview.Warning.LibraryVideos.Select(f => (f.Name, f.Size)));
        Assert.Equal("ABC-123.mp4", preview.Warning.MergedVideo?.Name);

        var refused = await service.CleanupSourceAsync(torrentId);
        Assert.False(refused.Success);
        Assert.True(refused.NeedsAcknowledgement);
        await qBittorrent.DidNotReceiveWithAnyArgs().DeleteTorrentAsync(default!, default, default);

        var result = await service.CleanupSourceAsync(torrentId, preview.Warning);
        Assert.True(result.Success, result.ErrorMessage);
        await qBittorrent.Received(1).DeleteTorrentAsync("abc123", deleteFiles: true, Arg.Any<CancellationToken>());
        await using var readDb = await factory.CreateDbContextAsync();
        Assert.NotNull((await readDb.TorrentDownloads.FindAsync(torrentId))!.RemovedFromClientAt);
    }

    /// <summary>An upgrade: javinizer-go skipped the new download as a duplicate, so the library's video is the old,
    /// differently sized copy.</summary>
    [Fact]
    public async Task PreviewCleanupAsync_LibraryOnlyHasAnOlderCopy_WarnsWithoutCallingItMerged()
    {
        using var factory = new TestDbContextFactory();
        var (service, torrentId, _, _) = await SetUpUnmatchedAsync(factory, 2500, files:
        [
            new QBittorrentFileDto { Name = "ABC-123/ABC-123.mp4", Size = 4000 },
            new QBittorrentFileDto { Name = "ABC-123/sample.mp4", Size = 50 }
        ]);

        var warning = (await service.PreviewCleanupAsync(torrentId)).Warning;

        Assert.Equal(["ABC-123/ABC-123.mp4"], warning!.UnmatchedFiles.Select(f => f.Name));
        Assert.Null(warning.MergedVideo);
        Assert.True((await service.CleanupSourceAsync(torrentId)).NeedsAcknowledgement);
    }

    [Theory]
    [InlineData("library size")]
    [InlineData("library file replaced")]
    [InlineData("torrent files")]
    public async Task CleanupSourceAsync_FilesChangedSinceTheAcknowledgement_AsksAgain(string change)
    {
        using var factory = new TestDbContextFactory();
        var (service, torrentId, qBittorrent, video) = await SetUpUnmatchedAsync(factory);
        var acknowledged = (await service.PreviewCleanupAsync(torrentId)).Warning;

        if (change == "library size") video.FileSizeBytes = 2000;
        else if (change == "library file replaced") video.LastWriteUtc = new DateTime(2026, 12, 24, 0, 0, 0, DateTimeKind.Utc);
        else
        {
            qBittorrent.GetTorrentFilesAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
                .Returns(new QBittorrentFilesResult(true, [.. VrParts, new QBittorrentFileDto { Name = "ABC-123/ABC-123.PART3_8K.mp4", Size = 3500 }]));
        }

        var result = await service.CleanupSourceAsync(torrentId, acknowledged);

        Assert.False(result.Success);
        Assert.True(result.NeedsAcknowledgement);
        Assert.Contains("changed", result.ErrorMessage);
        await qBittorrent.DidNotReceiveWithAnyArgs().DeleteTorrentAsync(default!, default, default);

        Assert.True((await service.CleanupSourceAsync(torrentId, (await service.PreviewCleanupAsync(torrentId)).Warning)).Success);
    }

    [Theory]
    [InlineData("not sorted", "hasn't been organized")]
    [InlineData("no library video", "No video file")]
    [InlineData("only a symlink", "no regular video file")]
    [InlineData("inside the library", "inside your library")]
    [InlineData("same folder, unmapped", "all the files of the movie's library folder")]
    [InlineData("files not listed", "unreachable")]
    [InlineData("torrent not found", "didn't say where")]
    [InlineData("folder not listed", "unreachable")]
    public async Task CleanupSourceAsync_HardBlock_StaysOneWithAnAcknowledgement(string block, string expectedMessage)
    {
        using var factory = new TestDbContextFactory();
        var (service, torrentId, qBittorrent, _) = await SetUpUnmatchedAsync(factory);
        var acknowledged = (await service.PreviewCleanupAsync(torrentId)).Warning;
        Assert.NotNull(acknowledged);

        var libraryFile = Path.Combine(library.FullName, "ABC-123", "ABC-123.mp4");
        switch (block)
        {
            case "not sorted":
                await using (var db = await factory.CreateDbContextAsync())
                {
                    (await db.TorrentDownloads.FindAsync(torrentId))!.SortedAt = null;
                    await db.SaveChangesAsync();
                }
                break;
            case "no library video":
                service = CreateService(factory, Substitute.For<IJavinizerClient>(), LibraryWithVideo(withVideo: false), qBittorrentClient: qBittorrent);
                break;
            case "only a symlink":
                File.Move(libraryFile, Path.Combine(library.FullName, "elsewhere.mp4"));
                File.CreateSymbolicLink(libraryFile, Path.Combine(library.FullName, "elsewhere.mp4"));
                break;
            case "inside the library":
                qBittorrent.GetTorrentsByHashAsync(Arg.Any<IReadOnlyCollection<string>>(), Arg.Any<CancellationToken>())
                    .Returns(new QBittorrentTorrentsResult(true, [new QBittorrentTorrentDto { Hash = "abc123", SavePath = library.FullName }]));
                break;
            case "same folder, unmapped":
                qBittorrent.GetFolderFilesAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(new QBittorrentFolderResult(true, ["ABC-123.mp4"]));
                break;
            case "files not listed":
                qBittorrent.GetTorrentFilesAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(QBittorrentFilesResult.Failure("qBittorrent is unreachable."));
                break;
            case "torrent not found":
                qBittorrent.GetTorrentsByHashAsync(Arg.Any<IReadOnlyCollection<string>>(), Arg.Any<CancellationToken>()).Returns(new QBittorrentTorrentsResult(true, []));
                break;
            case "folder not listed":
                qBittorrent.GetFolderFilesAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(QBittorrentFolderResult.Failure("qBittorrent is unreachable."));
                break;
        }

        var result = await service.CleanupSourceAsync(torrentId, acknowledged);

        Assert.False(result.Success);
        Assert.False(result.NeedsAcknowledgement);
        Assert.Contains(expectedMessage, result.ErrorMessage);
        Assert.False((await service.CheckCleanupAllowedAsync(torrentId)).Success);
        await qBittorrent.DidNotReceiveWithAnyArgs().DeleteTorrentAsync(default!, default, default);
    }

    /// <summary>Sorting by copy or hard link leaves the merged file in the torrent's folder. qBittorrent doesn't delete it, so
    /// one that can't be matched to the library (not sorted, the library's file repaired since, or a folder Javbuddy can't
    /// see) is named in the warning and never blocks.</summary>
    [Theory]
    [InlineData(7000, false, null)]
    [InlineData(6990, true, 6990L)]
    [InlineData(null, true, 0L)]
    public async Task CleanupSourceAsync_MergedFileStillInTheTorrentFolder_NeverBlocks(int? sizeOnDisk, bool named, long? namedSize)
    {
        using var factory = new TestDbContextFactory();
        var downloads = Directory.CreateTempSubdirectory("javbuddy-downloads-");
        try
        {
            var leftover = Path.Combine(downloads.FullName, "ABC-123", "ABC-123.mp4");
            if (sizeOnDisk is { } size)
            {
                downloads.CreateSubdirectory("ABC-123");
                await File.WriteAllBytesAsync(leftover, new byte[size]);
            }

            var (service, torrentId, qBittorrent, _) = await SetUpUnmatchedAsync(factory, savePath: downloads.FullName);
            await File.WriteAllTextAsync(Path.Combine(library.FullName, "ABC-123", "ABC-123.nfo"), "<movie />");
            qBittorrent.GetFolderFilesAsync(Path.Combine(downloads.FullName, "ABC-123"), Arg.Any<CancellationToken>())
                .Returns(new QBittorrentFolderResult(true, ["ABC-123.PART1_8K.mp4", "ABC-123.PART2_8K.mp4", "ABC-123.mp4"]));

            var preview = await service.PreviewCleanupAsync(torrentId);

            Assert.True(preview.Success, preview.ErrorMessage);
            Assert.NotNull(preview.Warning);
            Assert.Equal(named ? leftover : null, preview.Warning.LeftoverMerge?.Name);
            Assert.Equal(namedSize, preview.Warning.LeftoverMerge?.Size);

            if (named)
            {
                // Agreeing to a warning that didn't name the file doesn't cover it.
                Assert.True((await service.CleanupSourceAsync(torrentId, preview.Warning with { LeftoverMerge = null })).NeedsAcknowledgement);
            }

            await qBittorrent.DidNotReceiveWithAnyArgs().DeleteTorrentAsync(default!, default, default);
            var result = await service.CleanupSourceAsync(torrentId, preview.Warning);
            Assert.True(result.Success, result.ErrorMessage);
        }
        finally
        {
            downloads.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task CleanupSourceAsync_LibraryVideoIsASymlinkIntoTheTorrent_IsRefusedAndNeverDeletes()
    {
        var root = Directory.CreateTempSubdirectory("javbuddy-cleanup-");
        try
        {
            var torrentVideo = Path.Combine(Directory.CreateDirectory(Path.Combine(root.FullName, "torrent")).FullName, "ABC-123.mp4");
            await File.WriteAllBytesAsync(torrentVideo, new byte[TorrentVideoSize]);
            var libraryFolder = Directory.CreateDirectory(Path.Combine(root.FullName, "library", "ABC-123")).FullName;
            File.CreateSymbolicLink(Path.Combine(libraryFolder, "ABC-123.mp4"), torrentVideo);

            using var factory = new TestDbContextFactory();
            var torrentId = await SetUpTorrentAsync(factory, hash: "abc123", contentPath: "/media/x");
            var qBittorrentClient = QBittorrentWithMatchingVideo();
            qBittorrentClient.DeleteTorrentAsync("abc123", deleteFiles: true, Arg.Any<CancellationToken>()).Returns(new QBittorrentDeleteResult(true));

            var service = CreateService(factory, Substitute.For<IJavinizerClient>(), LibraryWithVideo(folder: libraryFolder), qBittorrentClient: qBittorrentClient);
            var result = await service.CleanupSourceAsync(torrentId);

            Assert.False(result.Success);
            Assert.Contains("no regular video file", result.ErrorMessage);
            await qBittorrentClient.DidNotReceiveWithAnyArgs().DeleteTorrentAsync(default!, default, default);
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    /// <summary>Runs a cleanup against a real library file at <c>library/ABC-123/ABC-123.mp4</c> in a temp folder.
    /// <paramref name="arrange"/> gets that temp folder and returns qBittorrent's save path. qBittorrent lists what is
    /// really on disk, and also sees the temp folder as <c>/qbt</c>, a path Javbuddy doesn't have.</summary>
    private static async Task<(OperationResult Result, bool Deleted)> CleanUpAsync(
        Func<string, string> arrange, string fileName = "ABC-123/ABC-123.mp4", Func<string, (string, string)[]>? mapping = null, QBittorrentFolderResult? listing = null)
    {
        var temp = Directory.CreateTempSubdirectory("javbuddy-cleanup-");
        try
        {
            var movieFolder = Directory.CreateDirectory(Path.Combine(temp.FullName, "library", "ABC-123")).FullName;
            await File.WriteAllBytesAsync(Path.Combine(movieFolder, "ABC-123.mp4"), new byte[TorrentVideoSize]);
            await File.WriteAllTextAsync(Path.Combine(movieFolder, "ABC-123.nfo"), "<movie />");
            var savePath = arrange(temp.FullName);

            using var factory = new TestDbContextFactory();
            var torrentId = await SetUpTorrentAsync(factory, hash: "abc123", contentPath: null, savePath: "/stale");
            var qBittorrent = QBittorrentWithMatchingVideo(savePath, fileName);
            qBittorrent.DeleteTorrentAsync("abc123", deleteFiles: true, Arg.Any<CancellationToken>()).Returns(new QBittorrentDeleteResult(true));
            qBittorrent.GetFolderFilesAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(call =>
            {
                if (listing is not null) return listing;
                var folder = call.Arg<string>();
                if (folder.StartsWith("/qbt", StringComparison.Ordinal)) folder = temp.FullName + folder["/qbt".Length..];
                return new QBittorrentFolderResult(true, Directory.Exists(folder) ? [.. Directory.EnumerateFiles(folder).Select(f => Path.GetFileName(f))] : []);
            });
            var service = CreateService(factory, Substitute.For<IJavinizerClient>(), LibraryWithVideo(folder: movieFolder),
                qBittorrentClient: qBittorrent, pathMapping: mapping?.Invoke(temp.FullName) ?? []);

            var preview = await service.PreviewCleanupAsync(torrentId);
            var result = await service.CleanupSourceAsync(torrentId);

            Assert.Equal(preview.Success, result.Success);
            Assert.Equal(preview.ErrorMessage, result.ErrorMessage);
            return (result, qBittorrent.ReceivedCalls().Any(c => c.GetMethodInfo().Name == nameof(IQBittorrentClient.DeleteTorrentAsync)));
        }
        finally
        {
            temp.Delete(recursive: true);
        }
    }

    private static string DownloadFolder(string temp) => Directory.CreateDirectory(Path.Combine(temp, "downloads", "ABC-123")).FullName;

    [Theory]
    [InlineData("library", "ABC-123/ABC-123.mp4")]
    [InlineData("library/", "ABC-123/ABC-123.mp4")]
    [InlineData("LIBRARY", "ABC-123/ABC-123.mp4")]
    [InlineData("library/ABC-123", "ABC-123.mp4")]
    [InlineData("library/incoming", "other name.mp4")]
    [InlineData("", "library/ABC-123/ABC-123.mp4")]
    public async Task CleanupSourceAsync_TorrentIsInsideTheLibrary_IsRefusedAndNeverDeletes(string savePath, string fileName)
    {
        var (result, deleted) = await CleanUpAsync(temp => $"{temp}/{savePath}", fileName);

        Assert.False(result.Success);
        Assert.Contains("inside your library", result.ErrorMessage);
        Assert.False(deleted);
    }

    [Fact]
    public async Task CleanupSourceAsync_SavePathIsASymlinkToTheLibrary_IsRefused()
    {
        var (result, deleted) = await CleanUpAsync(temp =>
        {
            var link = Path.Combine(temp, "downloads");
            Directory.CreateSymbolicLink(link, Path.Combine(temp, "library"));
            return link;
        });

        Assert.Contains("inside your library", result.ErrorMessage);
        Assert.False(deleted);
    }

    [Fact]
    public async Task CleanupSourceAsync_MovieFolderIsASymlinkToTheTorrent_IsRefused()
    {
        var (result, deleted) = await CleanUpAsync(temp =>
        {
            var movieFolder = Path.Combine(temp, "library", "ABC-123");
            Directory.CreateDirectory(Path.Combine(temp, "downloads"));
            Directory.Move(movieFolder, Path.Combine(temp, "downloads", "ABC-123"));
            Directory.CreateSymbolicLink(movieFolder, Path.Combine(temp, "downloads", "ABC-123"));
            return Path.Combine(temp, "downloads");
        });

        Assert.Contains("all the files of the movie's library folder", result.ErrorMessage);
        Assert.False(deleted);
    }

    [Fact]
    public async Task CleanupSourceAsync_PathMappingLeadsIntoTheLibrary_IsRefused()
    {
        var (result, deleted) = await CleanUpAsync(_ => "/qbt/jav", "renamed/video.mp4", temp =>
        [
            ("PathMapping:QBittorrentPrefix", "/qbt/jav"),
            ("PathMapping:JavinizerPrefix", "/javinizer"),
            ("PathMapping:AppPrefix", Path.Combine(temp, "library"))
        ]);

        Assert.Contains("inside your library", result.ErrorMessage);
        Assert.False(deleted);
    }

    /// <summary>A deeper mapping than the save path still counts for the files below it.</summary>
    [Fact]
    public async Task CleanupSourceAsync_PathMappingOfASubfolderLeadsIntoTheLibrary_IsRefused()
    {
        var (result, deleted) = await CleanUpAsync(_ => "/other", "jav/renamed/video.mp4", temp =>
        [
            ("PathMapping:QBittorrentPrefix", "/other/jav"),
            ("PathMapping:JavinizerPrefix", "/javinizer"),
            ("PathMapping:AppPrefix", Path.Combine(temp, "library"))
        ]);

        Assert.Contains("inside your library", result.ErrorMessage);
        Assert.False(deleted);
    }

    [Theory]
    [InlineData("/qbt/library", "ABC-123/ABC-123.mp4")]
    [InlineData("/qbt/library/ABC-123/", "ABC-123.mp4")]
    [InlineData("/qbt/library", "ABC-123/before the rename.mp4")]
    public async Task CleanupSourceAsync_QBittorrentSeesTheLibraryUnderAnUnmappedPath_IsRefused(string savePath, string fileName)
    {
        var (result, deleted) = await CleanUpAsync(_ => savePath, fileName);

        Assert.Contains("all the files of the movie's library folder", result.ErrorMessage);
        Assert.False(deleted);
    }

    [Fact]
    public async Task CleanupSourceAsync_QBittorrentCantListTheFolder_IsRefused()
    {
        var (result, deleted) = await CleanUpAsync(_ => "/qbt/downloads", listing: QBittorrentFolderResult.Failure("qBittorrent returned 500."));

        Assert.Contains("qBittorrent returned 500.", result.ErrorMessage);
        Assert.False(deleted);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task CleanupSourceAsync_FileWasMovedOutOfAnIdenticallyNamedDownload_IsAllowed(bool javbuddySeesDownloads)
    {
        var (result, deleted) = await CleanUpAsync(temp =>
        {
            DownloadFolder(temp);
            return javbuddySeesDownloads ? Path.Combine(temp, "downloads") : "/qbt/downloads";
        });

        Assert.True(result.Success, result.ErrorMessage);
        Assert.True(deleted);
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public async Task CleanupSourceAsync_LibraryFileIsAHardLinkOrCopy_IsAllowed(bool hardLink, bool javbuddySeesDownloads)
    {
        var (result, deleted) = await CleanUpAsync(temp =>
        {
            var libraryFile = Path.Combine(temp, "library", "ABC-123", "ABC-123.mp4");
            var torrentFile = Path.Combine(DownloadFolder(temp), "ABC-123.mp4");
            if (hardLink) File.CreateHardLink(torrentFile, libraryFile);
            else File.Copy(libraryFile, torrentFile);
            return javbuddySeesDownloads ? Path.Combine(temp, "downloads") : "/qbt/downloads";
        });

        Assert.True(result.Success, result.ErrorMessage);
        Assert.True(deleted);
    }

    [Fact]
    public async Task CleanupSourceAsync_DownloadsBesideTheLibraryWithTheSameNamePrefix_IsAllowed()
    {
        var (result, _) = await CleanUpAsync(temp => Directory.CreateDirectory(Path.Combine(temp, "library-downloads")).FullName, "x.mp4");

        Assert.True(result.Success, result.ErrorMessage);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task CleanupSourceAsync_QBittorrentDoesntSayWhereTheFilesAre_IsRefused(bool success)
    {
        using var factory = new TestDbContextFactory();
        var torrentId = await SetUpTorrentAsync(factory, hash: "abc123", contentPath: "/downloads/x", savePath: "/downloads");
        var qBittorrent = QBittorrentWithFiles(
            new QBittorrentFilesResult(true, [new QBittorrentFileDto { Name = "x.mp4", Size = TorrentVideoSize }]),
            torrents: new QBittorrentTorrentsResult(success, []));

        var service = CreateService(factory, Substitute.For<IJavinizerClient>(), LibraryWithVideo(), qBittorrentClient: qBittorrent);
        var result = await service.CleanupSourceAsync(torrentId);

        Assert.False(result.Success);
        await qBittorrent.DidNotReceiveWithAnyArgs().DeleteTorrentAsync(default!, default, default);
    }

    [Fact]
    public async Task CleanupSourceAsync_QBittorrentCantListFiles_IsRefusedAndNeverDeletes()
    {
        using var factory = new TestDbContextFactory();
        var torrentId = await SetUpTorrentAsync(factory, hash: "abc123", contentPath: "/media/x");
        var qBittorrentClient = QBittorrentWithFiles(QBittorrentFilesResult.Failure("qBittorrent is unreachable."));

        var service = CreateService(factory, Substitute.For<IJavinizerClient>(), LibraryWithVideo(), qBittorrentClient: qBittorrentClient);
        var result = await service.CleanupSourceAsync(torrentId);

        Assert.False(result.Success);
        await qBittorrentClient.DidNotReceiveWithAnyArgs().DeleteTorrentAsync(default!, default, default);
    }

    [Fact]
    public async Task OrganizeAndPreview_SendExplicitMoveMode_NotJavinizerGosConfiguredDefaults()
    {
        using var factory = new TestDbContextFactory();
        var (movieId, torrentId) = await SetUpOrganizedTorrentAsync(factory);
        var (javinizerClient, localLibraryClient) = SetUpOrganizedJob("job-1", movieId, localMatchFound: true);
        javinizerClient.PreviewOrganizeAsync(default!, default!, default!, default)
            .ReturnsForAnyArgs(new JavinizerOrganizePreviewResult(true, null, null));
        var service = CreateService(factory, javinizerClient, localLibraryClient);

        await service.OrganizeAsync(torrentId, "/media/dest", "job-1").WaitAsync(TimeSpan.FromSeconds(30));
        await service.PreviewAsync(torrentId, "res-1", "/media/dest");
        await service.PreviewWithEditsAsync(torrentId, "res-1", "/media/dest", new MovieViewDto { Id = "ABC-123" });

        var bodies = javinizerClient.ReceivedCalls()
            .Select(c => c.GetArguments().OfType<OrganizePreviewRequestDto>().FirstOrDefault())
            .Where(b => b is not null).ToList();
        Assert.Equal(3, bodies.Count);
        Assert.All(bodies, b =>
        {
            var json = System.Text.Json.JsonSerializer.Serialize(b);
            Assert.Contains("\"operation_mode\":\"organize\"", json);
            Assert.Contains("\"copy_only\":false", json);
            Assert.Contains("\"link_mode\":\"none\"", json);
        });
    }

    [Fact]
    public async Task PreviewWithEditsAsync_SendsDestinationAndUnsavedMovie()
    {
        using var factory = new TestDbContextFactory();
        var (_, torrentId) = await SetUpOrganizedTorrentAsync(factory);
        var javinizerClient = Substitute.For<IJavinizerClient>();
        javinizerClient.PreviewOrganizeAsync(default!, default!, default!, default)
            .ReturnsForAnyArgs(new JavinizerOrganizePreviewResult(true, new OrganizePreviewResponseDto(), null));
        var service = CreateService(factory, javinizerClient);

        await service.PreviewWithEditsAsync(torrentId, "res-1", "/out", new MovieViewDto { Title = "X" });

        await javinizerClient.Received().PreviewOrganizeAsync("job-1", "res-1",
            Arg.Is<OrganizePreviewRequestDto>(r => r.Movie!.Title == "X" && r.Destination == "/out"), Arg.Any<CancellationToken>());
    }

    [Fact]
    public void OrganizePreviewRequestDto_OmitsMovieWhenNull()
    {
        var json = System.Text.Json.JsonSerializer.Serialize(new OrganizePreviewRequestDto { Destination = "/out" });

        Assert.DoesNotContain("\"movie\"", json);
    }

    [Fact]
    public async Task RescrapeWithScrapersAsync_SendsForcedRescrapeLimitedToScrapers()
    {
        using var factory = new TestDbContextFactory();
        var (_, torrentId) = await SetUpOrganizedTorrentAsync(factory);
        var javinizerClient = Substitute.For<IJavinizerClient>();
        javinizerClient.RescrapeAsync(default!, default!, default!, default).ReturnsForAnyArgs(new OperationResult(true, null));
        var service = CreateService(factory, javinizerClient);

        await service.RescrapeWithScrapersAsync(torrentId, "res-1", "ABC-123", ["dmm"]);

        await javinizerClient.Received().RescrapeAsync("job-1", "res-1",
            Arg.Is<BatchRescrapeRequestDto>(r => r.Force && r.ManualSearchInput == "ABC-123" && r.SelectedScrapers!.SequenceEqual(new[] { "dmm" })),
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task OverrideFieldAsync_And_GetResultSourcesAsync_UseTheTorrentsJob()
    {
        using var factory = new TestDbContextFactory();
        var (_, torrentId) = await SetUpOrganizedTorrentAsync(factory, "job-7");
        var javinizerClient = Substitute.For<IJavinizerClient>();
        javinizerClient.OverrideFieldAsync(default!, default!, default!, default!, default).ReturnsForAnyArgs(new JavinizerFieldOverrideResult(true, new FieldOverrideResponseDto(), null));
        javinizerClient.GetResultSourcesAsync(default!, default!, default).ReturnsForAnyArgs(new JavinizerSourcesResult(true, [], null));
        var service = CreateService(factory, javinizerClient);

        await service.OverrideFieldAsync(torrentId, "res-1", "maker", "dmm");
        await service.GetResultSourcesAsync(torrentId, "res-1");

        await javinizerClient.Received().OverrideFieldAsync("job-7", "res-1", "maker", "dmm", Arg.Any<CancellationToken>());
        await javinizerClient.Received().GetResultSourcesAsync("job-7", "res-1", Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task OverrideFieldAsync_NoJob_ReturnsFailureWithoutCallingJavinizer()
    {
        using var factory = new TestDbContextFactory();
        var torrentId = await SetUpTorrentAsync(factory, null, null);
        var javinizerClient = Substitute.For<IJavinizerClient>();
        var service = CreateService(factory, javinizerClient);

        var result = await service.OverrideFieldAsync(torrentId, "res-1", "maker", "dmm");

        Assert.False(result.Success);
        await javinizerClient.DidNotReceiveWithAnyArgs().OverrideFieldAsync(default!, default!, default!, default!, default);
    }

    [Fact]
    public async Task OrganizeAsync_LeavesManuallyCroppedPosterFlagAlone()
    {
        // A manual crop (javinizer-go poster-crop) stores PosterCropBounds and clears the
        // auto-crop flag on purpose; the "restore the crop flag" must not undo it.
        using var factory = new TestDbContextFactory();
        var (movieId, torrentId) = await SetUpOrganizedTorrentAsync(factory);
        var (javinizerClient, localLibraryClient) = SetUpOrganizedJob("job-1", movieId, localMatchFound: false);

        var movie = new MovieViewDto
        {
            Id = "ABC-123",
            PosterUrl = "default.jpg",
            OriginalPosterUrl = "default.jpg",
            ShouldCropPoster = false,
            PosterCropBounds = new CropBoundsDto { X = 0, Y = 0, Width = 100, Height = 150 }
        };
        javinizerClient.GetBatchJobAsync("job-1", true, Arg.Any<CancellationToken>())
            .Returns(new JavinizerBatchJobResult(true, new BatchJobResponseDto
            {
                Results = new Dictionary<string, BatchFileResultDto>
                {
                    ["res-1"] = new() { ResultId = "res-1", FilePath = "/path/1.mp4", Movie = movie }
                }
            }, null));

        var service = CreateService(factory, javinizerClient, localLibraryClient);
        var result = await service.OrganizeAsync(torrentId, "/media/dest", "job-1");

        Assert.True(result.Success);
        await javinizerClient.DidNotReceiveWithAnyArgs().UpdateResultAsync(default!, default!, default!, default);
    }

    [Fact]
    public async Task CropPosterAsync_ConvertsNormalizedRectToClampedPixels()
    {
        using var factory = new TestDbContextFactory();
        var (_, torrentId) = await SetUpOrganizedTorrentAsync(factory);
        var javinizerClient = Substitute.For<IJavinizerClient>();
        javinizerClient.CropPosterAsync("job-1", "res-1", Arg.Any<PosterCropRequestDto>(), Arg.Any<CancellationToken>())
            .Returns(new JavinizerPosterCropResult(true, new PosterCropResponseDto(), null));
        var service = CreateService(factory, javinizerClient);

        await service.CropPosterAsync(torrentId, "res-1", new NormalizedCropRect(0.5, 0.1, 0.6, 0.95), 800, 538);

        await javinizerClient.Received().CropPosterAsync("job-1", "res-1",
            Arg.Is<PosterCropRequestDto>(r => r.X == 400 && r.Y == 54 && r.Width == 400 && r.Height == 484), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task GetPosterCropSourceAsync_ReadsDimensionsWithSkia()
    {
        using var factory = new TestDbContextFactory();
        var (_, torrentId) = await SetUpOrganizedTorrentAsync(factory);
        using var bitmap = new SkiaSharp.SKBitmap(40, 60);
        using var image = SkiaSharp.SKImage.FromBitmap(bitmap);
        using var encoded = image.Encode(SkiaSharp.SKEncodedImageFormat.Jpeg, 80);
        var javinizerClient = Substitute.For<IJavinizerClient>();
        javinizerClient.GetTempPosterAsync("job-1", "ABC-123", true, Arg.Any<CancellationToken>())
            .Returns(new JavinizerBytesResult(true, encoded.ToArray(), "image/jpeg", null));
        var service = CreateService(factory, javinizerClient);

        var (source, error) = await service.GetPosterCropSourceAsync(torrentId, "ABC-123");

        Assert.Null(error);
        Assert.Equal((40, 60, "image/jpeg"), (source!.Width, source.Height, source.ContentType));
    }

    [Fact]
    public async Task GetPosterCropSourceAsync_UnreadableBytes_ReturnsError()
    {
        using var factory = new TestDbContextFactory();
        var (_, torrentId) = await SetUpOrganizedTorrentAsync(factory);
        var javinizerClient = Substitute.For<IJavinizerClient>();
        javinizerClient.GetTempPosterAsync("job-1", "ABC-123", true, Arg.Any<CancellationToken>())
            .Returns(new JavinizerBytesResult(true, [1, 2, 3], "image/jpeg", null));
        var service = CreateService(factory, javinizerClient);

        var (source, error) = await service.GetPosterCropSourceAsync(torrentId, "ABC-123");

        Assert.Null(source);
        Assert.NotNull(error);
    }

    [Fact]
    public async Task GetPosterCropSourceAsync_NoFullSizePoster_FallsBackToTheCroppedOne()
    {
        using var factory = new TestDbContextFactory();
        var (_, torrentId) = await SetUpOrganizedTorrentAsync(factory);
        using var bitmap = new SkiaSharp.SKBitmap(20, 30);
        using var image = SkiaSharp.SKImage.FromBitmap(bitmap);
        using var encoded = image.Encode(SkiaSharp.SKEncodedImageFormat.Jpeg, 80);
        var javinizerClient = Substitute.For<IJavinizerClient>();
        javinizerClient.GetTempPosterAsync("job-1", "ABC-123", true, Arg.Any<CancellationToken>())
            .Returns(new JavinizerBytesResult(false, null, null, "javinizer-go returned 404: not found", NotFound: true));
        javinizerClient.GetTempPosterAsync("job-1", "ABC-123", false, Arg.Any<CancellationToken>())
            .Returns(new JavinizerBytesResult(true, encoded.ToArray(), "image/jpeg", null));
        var service = CreateService(factory, javinizerClient);

        var (source, error) = await service.GetPosterCropSourceAsync(torrentId, "ABC-123");

        Assert.Null(error);
        Assert.Equal((20, 30, false), (source!.Width, source.Height, source.IsFullSize));
    }

    [Fact]
    public async Task GetPosterCropSourceAsync_OtherFailure_DoesNotFallBack()
    {
        using var factory = new TestDbContextFactory();
        var (_, torrentId) = await SetUpOrganizedTorrentAsync(factory);
        var javinizerClient = Substitute.For<IJavinizerClient>();
        javinizerClient.GetTempPosterAsync("job-1", "ABC-123", true, Arg.Any<CancellationToken>())
            .Returns(new JavinizerBytesResult(false, null, null, "javinizer-go returned 500: boom"));
        var service = CreateService(factory, javinizerClient);

        var (source, error) = await service.GetPosterCropSourceAsync(torrentId, "ABC-123");

        Assert.Null(source);
        Assert.Contains("500", error);
        await javinizerClient.DidNotReceive().GetTempPosterAsync(Arg.Any<string>(), Arg.Any<string>(), false, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task OrganizeAndCleanup_DuringDatabaseMaintenance_AreRefusedBeforeAnyFileIsTouched()
    {
        using var factory = new TestDbContextFactory();
        var javinizer = Substitute.For<IJavinizerClient>();
        var qBittorrent = Substitute.For<IQBittorrentClient>();
        var gate = new DatabaseMaintenanceGate();
        var service = CreateService(factory, javinizer, qBittorrentClient: qBittorrent, maintenanceGate: gate);
        using var vacuum = await gate.EnterExclusiveAsync();

        await Assert.ThrowsAsync<DatabaseMaintenanceException>(() => service.OrganizeAsync(1, "/library", "job-1"));
        await Assert.ThrowsAsync<DatabaseMaintenanceException>(() => service.CleanupSourceAsync(1));

        Assert.Empty(javinizer.ReceivedCalls());
        Assert.Empty(qBittorrent.ReceivedCalls());
    }

    [Theory]
    [InlineData(true, "javbuddy")]
    [InlineData(false, null)]
    public async Task StartBatchScrapeAsync_UsesTheLayoutProfileOnlyWhenItExists(bool isSetUp, string? expectedProfile)
    {
        using var factory = new TestDbContextFactory();
        var client = Substitute.For<IJavinizerClient>();
        client.BatchScrapeAsync(Arg.Any<BatchScrapeRequestDto>(), Arg.Any<CancellationToken>())
            .Returns(new JavinizerBatchScrapeResult(true, new BatchScrapeResponseDto { JobId = "job-1" }, null));
        var profile = Substitute.For<IJavinizerLayoutProfileService>();
        profile.GetStatusAsync(Arg.Any<CancellationToken>()).Returns(new LayoutProfileStatus(isSetUp));

        var result = await CreateService(factory, client, layoutProfile: profile).StartBatchScrapeAsync(1, ["/downloads/a.mp4"], "/media");

        Assert.True(result.Success);
        await client.Received(1).BatchScrapeAsync(Arg.Is<BatchScrapeRequestDto>(r => r.ProfileId == expectedProfile), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task StartBatchScrapeAsync_TellsJavinizerTheCodesItCantSee()
    {
        using var factory = new TestDbContextFactory();
        var client = Substitute.For<IJavinizerClient>();
        BatchScrapeRequestDto? request = null;
        client.BatchScrapeAsync(Arg.Do<BatchScrapeRequestDto>(r => request = r), Arg.Any<CancellationToken>())
            .Returns(new JavinizerBatchScrapeResult(true, new BatchScrapeResponseDto { JobId = "job-1" }, null));
        var profile = Substitute.For<IJavinizerLayoutProfileService>();
        profile.GetStatusAsync(Arg.Any<CancellationToken>()).Returns(new LayoutProfileStatus(false));
        var service = CreateService(factory, client, layoutProfile: profile);

        await service.StartBatchScrapeAsync(1, ["/dl/a.mp4"], "/media", new Dictionary<string, string> { ["/dl/a.mp4"] = "ABCD-123" });
        Assert.Equal("ABCD-123", request!.ManualInputs!["/dl/a.mp4"]);

        await service.StartBatchScrapeAsync(1, ["/dl/a.mp4"], "/media", new Dictionary<string, string>());
        Assert.Null(request.ManualInputs);
    }

    [Fact]
    public async Task StartBatchScrapeAsync_ProfileCheckFails_DoesNotStart()
    {
        using var factory = new TestDbContextFactory();
        var client = Substitute.For<IJavinizerClient>();
        var profile = Substitute.For<IJavinizerLayoutProfileService>();
        profile.GetStatusAsync(Arg.Any<CancellationToken>()).Returns(new LayoutProfileStatus(false, "timed out"));

        var result = await CreateService(factory, client, layoutProfile: profile).StartBatchScrapeAsync(1, ["/downloads/a.mp4"], "/media");

        Assert.False(result.Success);
        Assert.Contains("timed out", result.ErrorMessage);
        await client.DidNotReceive().BatchScrapeAsync(Arg.Any<BatchScrapeRequestDto>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ScanAsync_FolderNotAllowed_ChecksTheTranslatedSavePath_AndReportsTheIssue()
    {
        using var factory = new TestDbContextFactory();
        var torrent = new TorrentDownload { Movie = new Movie { Code = "ABC-123" }, MovieCode = "ABC-123", SavePath = "/qb/jav", ContentPath = "/qb/jav/ABC-123" };
        await factory.AddAsync(torrent);
        var id = torrent.Id;
        var client = Substitute.For<IJavinizerClient>();
        client.ScanAsync("/downloads/jav/ABC-123", true, Arg.Any<CancellationToken>()).Returns(new JavinizerScanResult(false, null, "403"));
        var issue = new DestinationAccessIssue(new DestinationAccessPath(DestinationAccessPathKind.DownloadFolder, "", "/downloads/jav"), DestinationAccessProblem.NotAllowed);
        var access = Substitute.For<IJavinizerDestinationAccessService>();
        access.CheckScanPathAsync("/downloads/jav/ABC-123", "/downloads/jav", Arg.Any<CancellationToken>()).Returns(issue);
        var service = CreateService(factory, client, destinationAccess: access,
            pathMapping: [("PathMapping:QBittorrentPrefix", "/qb"), ("PathMapping:JavinizerPrefix", "/downloads")]);

        var result = await service.ScanAsync(id, "/downloads/jav/ABC-123");

        Assert.Equal((false, "403", issue), (result.Success, result.ErrorMessage, result.AccessIssue));
    }

    [Fact]
    public async Task FixLayoutAsync_WithoutAJob_Fails()
    {
        using var factory = new TestDbContextFactory();
        var profile = Substitute.For<IJavinizerLayoutProfileService>();

        var result = await CreateService(factory, Substitute.For<IJavinizerClient>(), layoutProfile: profile).FixLayoutAsync(1, ["poster_format"]);

        Assert.False(result.Success);
        await profile.DidNotReceive().FixAsync(Arg.Any<string>(), Arg.Any<IReadOnlyCollection<string>>(), Arg.Any<CancellationToken>());
    }

    /// <summary>A pack of ABC-123, XYZ-789 (which Javbuddy doesn't have) and a file nobody knows, with these movies in the sort
    /// queue.</summary>
    private static async Task<(int MovieId, int TorrentId)> SetUpPackAsync(TestDbContextFactory factory, params TorrentDownloadMovie[] movies)
    {
        var ids = await SetUpOrganizedTorrentAsync(factory);
        foreach (var movie in movies)
        {
            movie.TorrentDownloadId = ids.TorrentId;
            await factory.AddAsync(movie);
        }

        await factory.AddAsync(new QueuedSort { TorrentDownloadId = ids.TorrentId, JavinizerJobId = "job-1", Destination = "/media", Stage = SortStage.Organizing, DeleteAfterwards = true });
        return ids;
    }

    private static TorrentDownloadMovie PackMovie(string code) => new() { MovieCode = code, Files = [$"/dl/{code}.mp4"] };

    private static (IJavinizerClient Client, IJavinizerLayoutProfileService Profile) SetUpPackJob(string statusAfterwards)
    {
        var (client, _) = SetUpOrganizedJob("job-1", 0, localMatchFound: true);
        static BatchFileResultDto File(string code, bool found = true) => new()
        {
            ResultId = code,
            FilePath = $"/dl/{code}.mp4",
            Movie = found ? new MovieViewDto { Id = code, Code = code.ToLowerInvariant() } : null,
            Status = found ? JavinizerJobStatus.Completed : JavinizerJobStatus.Failed
        };
        client.GetBatchJobAsync("job-1", true, Arg.Any<CancellationToken>()).Returns(new JavinizerBatchJobResult(true, new BatchJobResponseDto
        {
            Status = JavinizerJobStatus.Completed,
            Destination = "/media",
            Results = new() { ["1"] = File("ABC-123"), ["2"] = File("XYZ-789"), ["3"] = File("unknown", found: false), ["4"] = File("bonus") },
            Excluded = new() { ["/dl/bonus.mp4"] = true }
        }, null));
        client.GetBatchJobAsync("job-1", false, Arg.Any<CancellationToken>()).Returns(Job(statusAfterwards));
        client.BatchScrapeAsync(Arg.Any<BatchScrapeRequestDto>(), Arg.Any<CancellationToken>())
            .Returns(new JavinizerBatchScrapeResult(true, new BatchScrapeResponseDto { JobId = "job-2" }, null));
        SetUpApplied(client);
        var profile = Substitute.For<IJavinizerLayoutProfileService>();
        profile.GetStatusAsync(Arg.Any<CancellationToken>()).Returns(new LayoutProfileStatus(false));
        return (client, profile);
    }

    private static ITestLocalLibrary RefreshedLibrary()
    {
        var library = Substitute.For<ITestLocalLibrary>();
        library.RefreshLocalMetadataAsync(Arg.Any<int>(), Arg.Any<CancellationToken>()).Returns(OperationResult.Ok());
        return library;
    }

    private static void SetUpApplied(IJavinizerClient client, params string[] codes) =>
        client.GetJobOperationsAsync("job-1", Arg.Any<CancellationToken>()).Returns(new JavinizerJobOperationsResult(true, new JobOperationsResponseDto
        {
            JobStatus = JavinizerJobStatus.Completed,
            Operations = [.. codes.Select((code, i) => new JobOperationDto { Id = i + 1, OriginalPath = $"/dl/{code}.mp4", RevertStatus = "applied" })]
        }, null));

    [Theory]
    [InlineData(true)]
    // Without a record of what javinizer-go moved, nothing says that a movie is sorted or left.
    [InlineData(false)]
    public async Task APartOfAPackOrganizedInJavinizer_LooksUpTheOtherMovies(bool recorded)
    {
        using var factory = new TestDbContextFactory();
        var (movieId, torrentId) = await SetUpOrganizedTorrentAsync(factory);
        var (client, profile) = SetUpPackJob(JavinizerJobStatus.Organized);
        if (recorded) SetUpApplied(client, "ABC-123");

        await CreateService(factory, client, RefreshedLibrary(), layoutProfile: profile).MarkOrganizedTorrentsSortedAsync();

        await client.Received(recorded ? 1 : 0).BatchScrapeAsync(Arg.Is<BatchScrapeRequestDto>(r => r.Files.SequenceEqual(new[] { "/dl/XYZ-789.mp4" })), Arg.Any<CancellationToken>());
        await using var db = await factory.CreateDbContextAsync();
        Assert.Null((await db.TorrentDownloads.FindAsync(torrentId))!.SortedAt);
        // The page and the queue tell from this what is sorted and what is left.
        Assert.Equal(recorded ? [(movieId, "ABC-123", true)] : [], db.TorrentDownloadMovies.AsEnumerable().Select(m => (m.MovieId, m.MovieCode, m.SortedAt is not null)));
    }

    /// <summary>One Javbuddy doesn't have is only noted, not added.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task MoviesOrganizedInJavinizer_AfterAPartWasSorted_AreRecordedToo(bool tracked)
    {
        using var factory = new TestDbContextFactory();
        var other = new Movie { Code = "XYZ-789", Status = MovieStatus.Missing };
        if (tracked) await factory.AddAsync(other);
        var (movieId, torrentId) = await SetUpOrganizedTorrentAsync(factory);
        await factory.AddAsync(new TorrentDownloadMovie { TorrentDownloadId = torrentId, MovieId = movieId, MovieCode = "ABC-123", Files = ["/dl/ABC-123.mp4"], SortedAt = DateTime.UtcNow });
        var (client, profile) = SetUpPackJob(JavinizerJobStatus.Organized);
        SetUpApplied(client, "ABC-123", "XYZ-789");
        var movieAdd = Substitute.For<IMovieAddService>();

        await CreateService(factory, client, RefreshedLibrary(), layoutProfile: profile, movieAdd: movieAdd).MarkOrganizedTorrentsSortedAsync();

        await using var db = await factory.CreateDbContextAsync();
        Assert.Equal([("ABC-123", (int?)movieId), ("XYZ-789", tracked ? other.Id : null)], db.TorrentDownloadMovies.OrderBy(m => m.Id).AsEnumerable().Select(m => (m.MovieCode, m.MovieId)));
        Assert.All(db.TorrentDownloadMovies, m => Assert.NotNull(m.SortedAt));
        if (tracked) Assert.Equal(MovieStatus.Got, (await db.Movies.FindAsync(other.Id))!.Status);
        await movieAdd.DidNotReceiveWithAnyArgs().AddIfNotTrackedAsync(default!, default);
    }

    [Fact]
    public async Task AVideoSkippedInJavinizer_IsNotLookedUpAgain()
    {
        using var factory = new TestDbContextFactory();
        var (_, torrentId) = await SetUpOrganizedTorrentAsync(factory);
        var (client, profile) = SetUpPackJob(JavinizerJobStatus.Organized);
        SetUpApplied(client, "ABC-123");
        (await client.GetBatchJobAsync("job-1", true)).Data!.Results!["2"].VideoOutcome = "skipped";

        await CreateService(factory, client, RefreshedLibrary(), layoutProfile: profile).MarkOrganizedTorrentsSortedAsync();

        await client.DidNotReceiveWithAnyArgs().BatchScrapeAsync(default!, default);
        Assert.NotNull((await ReadStateAsync(factory, torrentId)).SortedAt);
    }

    [Fact]
    public async Task APackOrganizedInJavinizer_WhenItsOperationsCantBeRead_IsNotCalledSorted()
    {
        using var factory = new TestDbContextFactory();
        var (_, torrentId) = await SetUpOrganizedTorrentAsync(factory);
        var (client, profile) = SetUpPackJob(JavinizerJobStatus.Organized);
        SetUpApplied(client, "ABC-123");
        var operations = await client.GetJobOperationsAsync("job-1");
        // The first answer is for whether the files are still where they were moved to.
        client.GetJobOperationsAsync("job-1", Arg.Any<CancellationToken>()).Returns(operations, new JavinizerJobOperationsResult(false, null, "down"), operations);
        var service = CreateService(factory, client, RefreshedLibrary(), layoutProfile: profile);

        await service.MarkOrganizedTorrentsSortedAsync();
        Assert.Null((await ReadStateAsync(factory, torrentId)).SortedAt);
        await client.DidNotReceiveWithAnyArgs().BatchScrapeAsync(default!, default);

        await service.MarkOrganizedTorrentsSortedAsync();
        await client.Received(1).BatchScrapeAsync(Arg.Is<BatchScrapeRequestDto>(r => r.Files.SequenceEqual(new[] { "/dl/XYZ-789.mp4" })), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task OrganizeAsync_AQueuedMovieWasLeftOutMeanwhile_MovesNothing()
    {
        using var factory = new TestDbContextFactory();
        var (_, torrentId) = await SetUpPackAsync(factory, PackMovie("bonus"));
        var (client, profile) = SetUpPackJob(JavinizerJobStatus.Organized);

        var result = await CreateService(factory, client, RefreshedLibrary(), layoutProfile: profile).OrganizeAsync(torrentId, "/media", "job-1").WaitAsync(TimeSpan.FromSeconds(30));

        Assert.Contains("nothing was moved", result.ErrorMessage);
        await client.DidNotReceiveWithAnyArgs().OrganizeAsync(default!, default!, default);
    }

    [Theory]
    [InlineData(JavinizerJobStatus.Organized)]
    // A file of a movie that isn't sorted now failed before, so the job doesn't count as organized.
    [InlineData(JavinizerJobStatus.Completed)]
    public async Task OrganizeAsync_SomeMoviesOfAPack_SortsOnlyThose_AndLooksUpTheRestAgain(string statusAfterwards)
    {
        using var factory = new TestDbContextFactory();
        var (movieId, torrentId) = await SetUpPackAsync(factory, PackMovie("ABC-123"));
        var (client, profile) = SetUpPackJob(statusAfterwards);
        client.OrganizeAsync("job-1", Arg.Any<OrganizePreviewRequestDto>(), Arg.Any<CancellationToken>()).Returns(_ =>
        {
            SetUpApplied(client, "ABC-123");
            return OperationResult.Ok();
        });
        var movieAdd = Substitute.For<IMovieAddService>();
        movieAdd.AddIfNotTrackedAsync("ABC-123", Arg.Any<CancellationToken>()).Returns(new MovieAddOutcome(null, new Movie { Id = movieId, Code = "ABC-123" }));

        var result = await CreateService(factory, client, RefreshedLibrary(), layoutProfile: profile, movieAdd: movieAdd).OrganizeAsync(torrentId, "/media", "job-1").WaitAsync(TimeSpan.FromSeconds(30));

        Assert.True(result.Success, result.ErrorMessage);
        await client.Received(1).OrganizeAsync("job-1", Arg.Is<OrganizePreviewRequestDto>(r => r.RetryFilePaths!.SequenceEqual(new[] { "/dl/ABC-123.mp4" })), Arg.Any<CancellationToken>());
        await client.Received(1).BatchScrapeAsync(Arg.Is<BatchScrapeRequestDto>(r =>
            r.Files.SequenceEqual(new[] { "/dl/XYZ-789.mp4", "/dl/unknown.mp4" }) && r.ManualInputs!.Single().Value == "XYZ-789"), Arg.Any<CancellationToken>());
        await using var db = await factory.CreateDbContextAsync();
        var download = (await db.TorrentDownloads.FindAsync(torrentId))!;
        Assert.Equal(("job-2", null, true), (download.JavinizerBatchJobId, download.SortedAt, download.DeleteWhenSorted));
        Assert.Empty(db.QueuedSorts);
        var sorted = Assert.Single(db.TorrentDownloadMovies);
        Assert.Equal(movieId, sorted.MovieId);
        Assert.NotNull(sorted.SortedAt);
    }

    [Theory]
    [InlineData(false)]
    // The rest is only looked up once every movie of this sort is read: with its new job nothing would try them again.
    [InlineData(true)]
    public async Task OrganizeAsync_OneMovieOfAPackCantBeRead_FailsUntilTryingAgainReadsIt(bool moreInTheJob)
    {
        using var factory = new TestDbContextFactory();
        var second = new Movie { Code = "XYZ-789", Status = MovieStatus.Missing };
        await factory.AddAsync(second);
        var (movieId, torrentId) = await SetUpPackAsync(factory, [PackMovie("ABC-123"), PackMovie("XYZ-789"), .. moreInTheJob ? [] : new[] { PackMovie("unknown") }]);
        var (client, profile) = SetUpPackJob(JavinizerJobStatus.Organized);
        SetUpApplied(client, ["ABC-123", "XYZ-789", .. moreInTheJob ? [] : new[] { "unknown" }]);
        var movieAdd = Substitute.For<IMovieAddService>();
        movieAdd.AddIfNotTrackedAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(new MovieAddOutcome(null, new Movie { Id = movieId, Code = "ABC-123" }));
        movieAdd.AddIfNotTrackedAsync("XYZ-789", Arg.Any<CancellationToken>()).Returns(new MovieAddOutcome(null, second));
        var local = RefreshedLibrary();
        var unreadable = true;
        local.RefreshLocalMetadataAsync(second.Id, Arg.Any<CancellationToken>()).Returns(_ => unreadable ? throw new IOException("unreadable") : OperationResult.Ok());
        var service = CreateService(factory, client, local, layoutProfile: profile, movieAdd: movieAdd);

        var error = await Assert.ThrowsAsync<IOException>(() => service.OrganizeAsync(torrentId, "/media", "job-1").WaitAsync(TimeSpan.FromSeconds(30)));

        Assert.Equal("unreadable", error.Message);
        await using (var db = await factory.CreateDbContextAsync())
        {
            Assert.Equal(["XYZ-789"], db.TorrentDownloadMovies.Where(m => m.SortedAt == null).Select(m => m.MovieCode));
            var download = (await db.TorrentDownloads.FindAsync(torrentId))!;
            Assert.Equal(("job-1", moreInTheJob), (download.JavinizerBatchJobId, download.SortedAt is null));
            Assert.Single(db.QueuedSorts);
        }
        await client.DidNotReceiveWithAnyArgs().BatchScrapeAsync(default!, default);

        var organizedJob = (await client.GetBatchJobAsync("job-1", true)).Data!;
        organizedJob.Status = JavinizerJobStatus.Organized;
        client.GetBatchJobAsync("job-1", true, Arg.Any<CancellationToken>()).Returns(new JavinizerBatchJobResult(true,
            organizedJob, null));
        unreadable = false;
        Assert.True((await service.OrganizeAsync(torrentId, "/media", "job-1").WaitAsync(TimeSpan.FromSeconds(30))).Success);

        await using var read = await factory.CreateDbContextAsync();
        Assert.All(read.TorrentDownloadMovies, m => Assert.NotNull(m.SortedAt));
        Assert.Equal(MovieStatus.Got, (await read.Movies.FindAsync(second.Id))!.Status);
        Assert.Equal(moreInTheJob ? "job-2" : "job-1", (await read.TorrentDownloads.FindAsync(torrentId))!.JavinizerBatchJobId);
    }

    /// <summary>Javbuddy restarted, or lost contact, while javinizer-go moved a part of a pack, and it has finished since. The first
    /// look at the job then marks that part sorted and looks up the other movies, which nobody has reviewed.</summary>
    [Theory]
    [InlineData(JavinizerJobStatus.Completed)]
    [InlineData(JavinizerJobStatus.Pending)]
    [InlineData(JavinizerJobStatus.Running)]
    // The lookup of the other movies couldn't be started, so the download has no job.
    [InlineData(null)]
    public async Task ResumedSortOfAPack_ThatJavinizerFinished_LeavesTheNewLookupOfTheRestAlone(string? newJobStatus)
    {
        using var factory = new TestDbContextFactory();
        var (movieId, torrentId) = await SetUpPackAsync(factory, PackMovie("ABC-123"));
        var (client, profile) = SetUpPackJob(JavinizerJobStatus.Organized);
        SetUpApplied(client, "ABC-123");
        if (newJobStatus is null)
        {
            client.BatchScrapeAsync(Arg.Any<BatchScrapeRequestDto>(), Arg.Any<CancellationToken>()).Returns(new JavinizerBatchScrapeResult(false, null, "down"));
        }
        else
        {
            client.GetBatchJobAsync("job-2", true, Arg.Any<CancellationToken>()).Returns(new JavinizerBatchJobResult(true, new BatchJobResponseDto
            {
                Status = newJobStatus,
                Results = new() { ["1"] = new() { ResultId = "1", FilePath = "/dl/XYZ-789.mp4", Movie = new MovieViewDto { Id = "XYZ-789" }, Status = JavinizerJobStatus.Completed } },
            }, null));
            client.GetBatchJobAsync("job-2", false, Arg.Any<CancellationToken>()).Returns(Job(JavinizerJobStatus.Completed));
            client.OrganizeAsync("job-2", Arg.Any<OrganizePreviewRequestDto>(), Arg.Any<CancellationToken>()).Returns(OperationResult.Ok());
        }

        var movieAdd = Substitute.For<IMovieAddService>();
        movieAdd.AddIfNotTrackedAsync("ABC-123", Arg.Any<CancellationToken>()).Returns(new MovieAddOutcome(null, new Movie { Id = movieId, Code = "ABC-123" }));
        var qBittorrent = Substitute.For<IQBittorrentClient>();
        await using var services = new ServiceCollection()
            .AddSingleton<ITorrentSortService>(CreateService(factory, client, RefreshedLibrary(), qBittorrentClient: qBittorrent, layoutProfile: profile, movieAdd: movieAdd))
            .BuildServiceProvider();
        // Its clock stands still, so the finished activity stays listed.
        var activities = TestServices.TaskActivityTracker(timeProvider: new FakeTimeProvider());
        using var worker = new SortQueueWorker(services.GetRequiredService<IServiceScopeFactory>(), factory, Substitute.For<IVrMergeJobTracker>(), new SortQueueSignal(),
            activities, TestServices.TorrentChangeNotifier(), new TorrentSyncMemory(), new DatabaseMaintenanceGate(), NullLogger<SortQueueWorker>.Instance, TimeProvider.System);

        Assert.True(await worker.RunNextAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(30)));

        await client.DidNotReceiveWithAnyArgs().OrganizeAsync(default!, default!, default);
        Assert.False(Assert.Single(activities.GetAll()).Activity.Failed);
        await qBittorrent.DidNotReceiveWithAnyArgs().DeleteTorrentAsync(default!, default, default);
        await using var db = await factory.CreateDbContextAsync();
        Assert.Empty(db.QueuedSorts);
        var download = (await db.TorrentDownloads.FindAsync(torrentId))!;
        Assert.Equal((newJobStatus is null ? null : "job-2", null, true), (download.JavinizerBatchJobId, download.SortedAt, download.DeleteWhenSorted));
        Assert.Equal(["ABC-123"], db.TorrentDownloadMovies.AsEnumerable().Select(m => m.MovieCode));
    }

    /// <summary>Javbuddy stopped after marking the movies as sorted and before it finished the sort. No movie waits any more, which
    /// must not have the whole job organized.</summary>
    [Theory]
    [InlineData("ABC-123", true, "applied", true)]
    // Moved back in javinizer-go since.
    [InlineData("ABC-123", true, "reverted", false)]
    [InlineData("ABC-123", false, "applied", false)]
    // Sorted with an earlier job, so this one says nothing about it.
    [InlineData("DEF-456", true, "applied", false)]
    public async Task OrganizeAsync_WhenTheSortsMoviesAreMarkedAlready_MovesNothing(string sortedCode, bool downloadSorted, string revertStatus, bool success)
    {
        using var factory = new TestDbContextFactory();
        var movie = PackMovie(sortedCode);
        movie.SortedAt = DateTime.UtcNow;
        var (_, torrentId) = await SetUpPackAsync(factory, movie);
        if (downloadSorted)
        {
            await using var db = await factory.CreateDbContextAsync();
            (await db.TorrentDownloads.FindAsync(torrentId))!.SortedAt = DateTime.UtcNow;
            await db.SaveChangesAsync();
        }

        var (client, profile) = SetUpPackJob(JavinizerJobStatus.Completed);
        client.GetJobOperationsAsync("job-1", Arg.Any<CancellationToken>()).Returns(new JavinizerJobOperationsResult(true, new JobOperationsResponseDto
        {
            JobStatus = JavinizerJobStatus.Completed,
            Operations = [new JobOperationDto { Id = 1, OriginalPath = "/dl/ABC-123.mp4", RevertStatus = revertStatus }]
        }, null));

        var result = await CreateService(factory, client, RefreshedLibrary(), layoutProfile: profile).OrganizeAsync(torrentId, "/media", "job-1").WaitAsync(TimeSpan.FromSeconds(30));

        Assert.Equal(success, result.Success);
        await client.DidNotReceiveWithAnyArgs().OrganizeAsync(default!, default!, default);
        Assert.Equal(downloadSorted, (await ReadStateAsync(factory, torrentId)).SortedAt is not null);
    }

    [Fact]
    public async Task OrganizeAsync_AnotherJobThanTheReviewedOne_IsAConflict()
    {
        using var factory = new TestDbContextFactory();
        var (_, torrentId) = await SetUpPackAsync(factory, PackMovie("ABC-123"));
        var (client, profile) = SetUpPackJob(JavinizerJobStatus.Organized);

        var result = await CreateService(factory, client, RefreshedLibrary(), layoutProfile: profile).OrganizeAsync(torrentId, "/media", "job-0");

        Assert.True(result is { Success: false, IsConflict: true });
        await client.DidNotReceiveWithAnyArgs().OrganizeAsync(default!, default!, default);
    }

    [Fact]
    public async Task OneUnreadableMovie_DoesNotKeepOtherDownloadsFromBeingMarked()
    {
        using var factory = new TestDbContextFactory();
        var (movieId, _) = await SetUpOrganizedTorrentAsync(factory);
        var other = new TorrentDownload { Movie = new Movie { Code = "XYZ-9" }, MovieCode = "XYZ-9", JavinizerBatchJobId = "job-1" };
        await factory.AddAsync(other);
        var (client, local) = SetUpOrganizedJob("job-1", movieId, localMatchFound: true);
        local.RefreshLocalMetadataAsync(movieId, Arg.Any<CancellationToken>()).Returns<OperationResult>(_ => throw new IOException("unreadable"));
        local.RefreshLocalMetadataAsync(other.MovieId, Arg.Any<CancellationToken>()).Returns(OperationResult.Ok());

        await CreateService(factory, client, local).MarkOrganizedTorrentsSortedAsync();

        Assert.NotNull((await ReadStateAsync(factory, other.Id)).SortedAt);
    }

    [Fact]
    public async Task AJobOrganizedForOtherFiles_DoesNotMarkTheWaitingMoviesSorted()
    {
        using var factory = new TestDbContextFactory();
        var (_, torrentId) = await SetUpPackAsync(factory, PackMovie("ABC-123"), PackMovie("XYZ-789"));
        var (client, profile) = SetUpPackJob(JavinizerJobStatus.Organized);
        SetUpApplied(client, "ABC-123");
        var service = CreateService(factory, client, RefreshedLibrary(), layoutProfile: profile);

        await service.PollJobAsync(torrentId);
        await service.MarkOrganizedTorrentsSortedAsync();
        Assert.False((await service.OrganizeAsync(torrentId, "/media", "job-1").WaitAsync(TimeSpan.FromSeconds(30))).Success);

        await using var db = await factory.CreateDbContextAsync();
        Assert.Null((await db.TorrentDownloads.FindAsync(torrentId))!.SortedAt);
        Assert.All(db.TorrentDownloadMovies, m => Assert.Null(m.SortedAt));
    }

    [Fact]
    public async Task OrganizeAsync_WhenItIsUnknownWhatIsLeft_DoesNotCallTheDownloadSorted()
    {
        using var factory = new TestDbContextFactory();
        var (_, torrentId) = await SetUpPackAsync(factory, new TorrentDownloadMovie { MovieCode = "", Files = ["/dl/ABC-123.mp4"] });
        var (client, profile) = SetUpPackJob(JavinizerJobStatus.Organized);
        var job = await client.GetBatchJobAsync("job-1", true);
        client.ClearReceivedCalls();
        client.GetBatchJobAsync("job-1", true, Arg.Any<CancellationToken>()).Returns(job, new JavinizerBatchJobResult(false, null, "down"));
        SetUpApplied(client, "ABC-123");

        var service = CreateService(factory, client, RefreshedLibrary(), layoutProfile: profile);
        await Record.ExceptionAsync(() => service.OrganizeAsync(torrentId, "/media", "job-1").WaitAsync(TimeSpan.FromSeconds(30)));

        Assert.Null((await ReadStateAsync(factory, torrentId)).SortedAt);
    }

    [Fact]
    public async Task OrganizeAsync_TheLastMoviesOfAPack_AddsTheUntrackedOne_AndFinishesTheDownload()
    {
        using var factory = new TestDbContextFactory();
        var added = new Movie { Code = "XYZ-789" };
        await factory.AddAsync(added);
        var (movieId, torrentId) = await SetUpPackAsync(factory, PackMovie("ABC-123"), PackMovie("XYZ-789"), PackMovie("unknown"));
        var (client, profile) = SetUpPackJob(JavinizerJobStatus.Organized);
        SetUpApplied(client, "ABC-123", "XYZ-789", "unknown");
        var movieAdd = Substitute.For<IMovieAddService>();
        movieAdd.AddIfNotTrackedAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(new MovieAddOutcome(null, new Movie { Id = movieId, Code = "ABC-123" }));
        movieAdd.AddIfNotTrackedAsync("XYZ-789", Arg.Any<CancellationToken>()).Returns(new MovieAddOutcome(new MovieAddResult(added, true, null), null));

        var result = await CreateService(factory, client, RefreshedLibrary(), layoutProfile: profile, movieAdd: movieAdd).OrganizeAsync(torrentId, "/media", "job-1").WaitAsync(TimeSpan.FromSeconds(30));

        Assert.True(result.Success, result.ErrorMessage);
        await client.DidNotReceiveWithAnyArgs().BatchScrapeAsync(default!, default);
        await using var db = await factory.CreateDbContextAsync();
        var download = (await db.TorrentDownloads.FindAsync(torrentId))!;
        Assert.NotNull(download.SortedAt);
        Assert.Equal("job-1", download.JavinizerBatchJobId);
        Assert.All(db.TorrentDownloadMovies, m => Assert.NotNull(m.SortedAt));
        Assert.Contains(db.TorrentDownloadMovies, m => m.MovieId == added.Id);
        Assert.Single(db.QueuedSorts);
    }

    /// <summary>The movie's folder is there by then, so the add already makes it Got.</summary>
    [Fact]
    public async Task OrganizeAsync_AnUntrackedMovieOfAPack_IsGotOnceAdded_AndTheDownloadIsDone()
    {
        using var factory = new TestDbContextFactory();
        using var root = new TempDirectory();
        await File.WriteAllTextAsync(Path.Combine(root.AddMovieFolder("XYZ-789"), "XYZ-789.mp4"), "video");
        var (movieId, torrentId) = await SetUpPackAsync(factory, PackMovie("ABC-123"), PackMovie("XYZ-789"), PackMovie("unknown"));
        var (client, profile) = SetUpPackJob(JavinizerJobStatus.Organized);
        SetUpApplied(client, "ABC-123", "XYZ-789", "unknown");
        var adds = MovieAddServiceTests.CreateService(factory, localLibraryClient: TestLocalLibrary.Over(factory, root.Path));
        MovieAddOutcome? outcome = null;
        var movieAdd = Substitute.For<IMovieAddService>();
        movieAdd.AddIfNotTrackedAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(new MovieAddOutcome(null, new Movie { Id = movieId, Code = "ABC-123" }));
        movieAdd.AddIfNotTrackedAsync("XYZ-789", Arg.Any<CancellationToken>()).Returns(async _ => outcome = await adds.AddIfNotTrackedAsync("XYZ-789"));

        var result = await CreateService(factory, client, RefreshedLibrary(), layoutProfile: profile, movieAdd: movieAdd).OrganizeAsync(torrentId, "/media", "job-1").WaitAsync(TimeSpan.FromSeconds(30));

        Assert.True(result.Success, result.ErrorMessage);
        Assert.Equal(MovieStatus.Got, outcome!.Added!.Movie.Status);
        await using var db = await factory.CreateDbContextAsync();
        Assert.Equal(MovieStatus.Got, (await db.Movies.FindAsync(outcome.Added.Movie.Id))!.Status);
        Assert.NotNull((await db.TorrentDownloads.FindAsync(torrentId))!.SortedAt);
        Assert.All(db.TorrentDownloadMovies, m => Assert.NotNull(m.SortedAt));
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(false, false)]
    public async Task CheckCleanupAllowedAsync_ForAPack_NeedsEveryMovieInTheLibrary_ButNotWhatWasLeftOut(bool secondInLibrary, bool allowed)
    {
        using var factory = new TestDbContextFactory();
        var torrentId = await SetUpTorrentAsync(factory, hash: "h1", contentPath: "/downloads/pack", savePath: "/downloads");
        var now = DateTime.UtcNow;
        foreach (var movie in new[] { PackMovie("ABC-123"), PackMovie("XYZ-789") })
        {
            movie.TorrentDownloadId = torrentId;
            movie.SortedAt = now;
            await factory.AddAsync(movie);
        }
        await factory.AddAsync(new TorrentDownloadMovie { TorrentDownloadId = torrentId, Files = ["/downloads/pack/bonus.mp4"], LeftOut = true });
        var library = LibraryWithVideo(folder: MovieFolderOnDisk());
        var second = new LocalMovieMetadata();
        second.VideoFiles.Add(new LocalVideoFileMetadata { FileName = "XYZ-789.mp4", IsPrimary = true, FileSizeBytes = 77 });
        library.TryGetMetadataAsync("XYZ-789", Arg.Any<CancellationToken>(), Arg.Any<bool>())
            .Returns(secondInLibrary ? new LocalLookupResult(true, MovieFolderOnDisk(), second, null) : new LocalLookupResult(false, null, null, "No local folder found for this code."));
        var qBittorrent = QBittorrentWithFiles(new QBittorrentFilesResult(true,
        [
            new QBittorrentFileDto { Name = "pack/a.mp4", Size = TorrentVideoSize },
            new QBittorrentFileDto { Name = "pack/b.mp4", Size = 77 },
            new QBittorrentFileDto { Name = "pack/bonus.mp4", Size = TorrentVideoSize * 3 }
        ]));

        var service = CreateService(factory, Substitute.For<IJavinizerClient>(), library, qBittorrentClient: qBittorrent);

        var check = await service.CheckCleanupAllowedAsync(torrentId);
        Assert.Equal(allowed, check.Success);
        if (allowed) Assert.Null((await service.PreviewCleanupAsync(torrentId)).Warning);
        else Assert.Contains("XYZ-789", check.ErrorMessage);
    }

    [Theory]
    [InlineData(false, false, false)]
    [InlineData(true, false, true)]
    // The torrent doesn't know the merged video, so it is moved as usual.
    [InlineData(true, true, false)]
    public async Task OrganizeAsync_CopiesTheFiles_WhenTheDownloadKeepsSeeding(bool keepsSeeding, bool merged, bool copies)
    {
        using var factory = new TestDbContextFactory();
        var (movieId, torrentId) = await SetUpPackAsync(factory, PackMovie("ABC-123"), PackMovie("XYZ-789"), PackMovie("unknown"));
        await using (var db = await factory.CreateDbContextAsync())
        {
            if (keepsSeeding) (await db.TorrentDownloads.FindAsync(torrentId))!.SeedDays = 30;
            await db.SaveChangesAsync();
        }

        if (merged)
        {
            foreach (var code in new[] { "ABC-123", "XYZ-789", "unknown" })
            {
                await factory.AddAsync(new TorrentMerge { TorrentDownloadId = torrentId, OutputPath = $"/dl/{code}.mp4", ChapterName = code, MergedAt = DateTime.UtcNow, MergedSize = 5 });
            }
        }

        var (client, profile) = SetUpPackJob(JavinizerJobStatus.Organized);
        SetUpApplied(client, "ABC-123", "XYZ-789", "unknown");
        var movieAdd = Substitute.For<IMovieAddService>();
        movieAdd.AddIfNotTrackedAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(new MovieAddOutcome(null, new Movie { Id = movieId, Code = "ABC-123" }));

        await CreateService(factory, client, RefreshedLibrary(), layoutProfile: profile, movieAdd: movieAdd).OrganizeAsync(torrentId, "/media", "job-1").WaitAsync(TimeSpan.FromSeconds(30));

        await client.Received(1).OrganizeAsync("job-1", Arg.Is<OrganizePreviewRequestDto>(r => r.CopyOnly == copies && r.LinkMode == "none"), Arg.Any<CancellationToken>());
    }

    [Theory]
    [InlineData("copied", true)]
    [InlineData("not in the library", false)]
    [InlineData("same folder", false)]
    public async Task OrganizeAsync_AfterCopying_RemovesAMergedVideoOnlyWhenTheLibraryHasIt(string state, bool removed)
    {
        using var factory = new TestDbContextFactory();
        var download = library.CreateSubdirectory("download").FullName;
        var output = Path.Combine(download, "ABC-123.mp4");
        File.WriteAllBytes(output, new byte[50]);
        var row = PackMovie("ABC-123");
        var (movieId, torrentId) = await SetUpPackAsync(factory, row, PackMovie("XYZ-789"), PackMovie("unknown"));
        await factory.AddAsync(new TorrentMerge { TorrentDownloadId = torrentId, OutputPath = output, ChapterName = "ABC-123", MergedAt = DateTime.UtcNow, MergedSize = 50 });
        var movieFolder = state == "same folder" ? download : library.CreateSubdirectory("ABC-123").FullName;
        File.WriteAllText(Path.Combine(movieFolder, "ABC-123.nfo"), "x");
        if (state == "copied") File.Copy(output, Path.Combine(movieFolder, "ABC-123.mp4"));
        var (client, profile) = SetUpPackJob(JavinizerJobStatus.Organized);
        SetUpApplied(client, "ABC-123", "XYZ-789", "unknown");
        var local = LibraryWithVideo(videoSize: state == "not in the library" ? 49 : 50, folder: movieFolder);
        local.RefreshLocalMetadataAsync(Arg.Any<int>(), Arg.Any<CancellationToken>()).Returns(OperationResult.Ok());
        local.TryGetMetadataAsync(Arg.Is<string>(c => c != "ABC-123"), Arg.Any<CancellationToken>(), Arg.Any<bool>()).Returns(new LocalLookupResult(false, null, null, null));
        var movieAdd = Substitute.For<IMovieAddService>();
        movieAdd.AddIfNotTrackedAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(new MovieAddOutcome(null, new Movie { Id = movieId, Code = "ABC-123" }));

        await CreateService(factory, client, local, layoutProfile: profile, movieAdd: movieAdd).OrganizeAsync(torrentId, "/media", "job-1").WaitAsync(TimeSpan.FromSeconds(30));

        Assert.Equal(!removed, File.Exists(output));
    }

    [Fact]
    public async Task DeleteSeededTorrentsAsync_DeletesOnlyWhatReachedItsGoal_AndGivesUpOnWhatIsntSafe()
    {
        using var factory = new TestDbContextFactory();
        var torrentId = await SetUpTorrentAsync(factory, hash: "abc123", contentPath: "/media/x");
        await factory.AddAsync(new QueuedSort { TorrentDownloadId = torrentId, Destination = "/media", Stage = SortStage.Sorted });
        var qBittorrent = QBittorrentWithMatchingVideo();
        qBittorrent.DeleteTorrentAsync("abc123", deleteFiles: true, Arg.Any<CancellationToken>()).Returns(new QBittorrentDeleteResult(true));
        await SetAsync(d => (d.SeedRatio, d.Ratio, d.DeleteWhenSeeded) = (5, 4.9, true));
        var folder = MovieFolderOnDisk();

        await RunAsync(LibraryWithVideo(folder: folder));
        await qBittorrent.DidNotReceiveWithAnyArgs().DeleteTorrentAsync(default!, default, default);

        await SetAsync(d => d.Ratio = 5);
        await RunAsync(LibraryWithVideo(found: false));
        await qBittorrent.DidNotReceiveWithAnyArgs().DeleteTorrentAsync(default!, default, default);
        await using (var db = await factory.CreateDbContextAsync())
        {
            Assert.False(db.TorrentDownloads.Single().DeleteWhenSeeded);
            Assert.Contains("only copy", db.QueuedSorts.Single().KeptReason);
        }

        await SetAsync(d => d.DeleteWhenSeeded = true);
        await RunAsync(LibraryWithVideo(folder: folder));
        await qBittorrent.Received(1).DeleteTorrentAsync("abc123", deleteFiles: true, Arg.Any<CancellationToken>());

        Task RunAsync(ITestLocalLibrary local) => CreateService(factory, Substitute.For<IJavinizerClient>(), local, qBittorrentClient: qBittorrent).DeleteSeededTorrentsAsync();

        async Task SetAsync(Action<TorrentDownload> change)
        {
            await using var db = await factory.CreateDbContextAsync();
            change(db.TorrentDownloads.Single());
            await db.SaveChangesAsync();
        }
    }

    [Theory]
    [InlineData("library offline", "can't be reached")]
    [InlineData("library fails", "server log")]
    [InlineData("folder unreadable", "can't read the movie's library folder")]
    [InlineData("files fail", "timed out")]
    [InlineData("save path fails", "timed out")]
    [InlineData("listing fails", "timed out")]
    [InlineData("other torrents fail", "timed out")]
    [InlineData("delete fails", "failed to delete")]
    public async Task DeleteSeededTorrentsAsync_CouldNotCheck_TriesAgainLater(string trouble, string expectedReason)
    {
        using var factory = new TestDbContextFactory();
        var torrentId = await SetUpSeededAsync(factory);
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.Zero));
        var memory = new TorrentSyncMemory();
        var notifier = TestServices.TorrentChangeNotifier();
        var notifications = 0;
        notifier.Changed += () => notifications++;
        var qBittorrent = QBittorrentWithMatchingVideo();
        qBittorrent.DeleteTorrentAsync("abc123", deleteFiles: true, Arg.Any<CancellationToken>()).Returns(new QBittorrentDeleteResult(trouble != "delete fails"));
        var local = LibraryWithVideo(found: trouble is not ("library offline" or "folder unreadable"), folder: MovieFolderOnDisk());
        switch (trouble)
        {
            case "library offline":
                local.SetUnreachableFolders("/lib");
                break;
            case "folder unreadable":
                local.TryGetMetadataAsync(default!, default, default).ReturnsForAnyArgs(new LocalLookupResult(false, null, null, "Unreadable.", FolderUnreadable: true));
                local.ResolveMovieFolderPathAsync("ABC-123", Arg.Any<CancellationToken>()).Returns("/lib/ABC-123");
                break;
            case "library fails":
                local.TryGetMetadataAsync(default!, default, default).ReturnsForAnyArgs<LocalLookupResult>(_ => throw new IOException("Input/output error"));
                break;
            case "files fail":
                qBittorrent.GetTorrentFilesAsync(default!, default).ReturnsForAnyArgs(QBittorrentFilesResult.Failure("Request to qBittorrent timed out."));
                break;
            case "save path fails":
                qBittorrent.GetTorrentsByHashAsync(Arg.Any<IReadOnlyCollection<string>>(), Arg.Any<CancellationToken>()).Returns(QBittorrentTorrentsResult.Failure("Request to qBittorrent timed out."));
                break;
            case "other torrents fail":
                qBittorrent.GetAllTorrentsAsync(default).ReturnsForAnyArgs(QBittorrentTorrentsResult.Failure("Request to qBittorrent timed out."));
                break;
            case "listing fails":
                qBittorrent.GetFolderFilesAsync(default!, default).ReturnsForAnyArgs(QBittorrentFolderResult.Failure("Request to qBittorrent timed out."));
                break;
        }

        await RunAsync(local, qBittorrent);
        await RunAsync(local, qBittorrent);

        await using (var db = await factory.CreateDbContextAsync())
        {
            Assert.True(db.TorrentDownloads.Single().DeleteWhenSeeded);
            Assert.Null(db.QueuedSorts.Single().KeptReason);
            Assert.Null(db.TorrentDownloads.Single().RemovedFromClientAt);
        }
        // The second run came too soon.
        Assert.Equal(1, memory.GetPostponedDeletion(torrentId)!.Attempts);
        Assert.Contains(expectedReason, memory.GetPostponedDeletion(torrentId)!.Reason);
        Assert.Equal(1, notifications);

        clock.Advance(TimeSpan.FromMinutes(1));
        await RunAsync(local, qBittorrent);
        Assert.Equal(2, memory.GetPostponedDeletion(torrentId)!.Attempts);
        Assert.Equal(1, notifications);

        // Everything is back: it is deleted at the next try.
        var working = QBittorrentWithMatchingVideo();
        working.DeleteTorrentAsync("abc123", deleteFiles: true, Arg.Any<CancellationToken>()).Returns(new QBittorrentDeleteResult(true));
        clock.Advance(TimeSpan.FromMinutes(1));
        await RunAsync(LibraryWithVideo(folder: MovieFolderOnDisk()), working);
        await working.DidNotReceiveWithAnyArgs().DeleteTorrentAsync(default!, default, default);
        clock.Advance(TimeSpan.FromMinutes(1));
        await RunAsync(LibraryWithVideo(folder: MovieFolderOnDisk()), working);
        await working.Received(1).DeleteTorrentAsync("abc123", deleteFiles: true, Arg.Any<CancellationToken>());

        await RunAsync(LibraryWithVideo(folder: MovieFolderOnDisk()), working);
        Assert.Null(memory.GetPostponedDeletion(torrentId));

        Task RunAsync(ITestLocalLibrary library, IQBittorrentClient client) =>
            CreateService(factory, Substitute.For<IJavinizerClient>(), library, notifier, client, timeProvider: clock, syncMemory: memory).DeleteSeededTorrentsAsync();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task DeleteSeededTorrentsAsync_RealLibrary_WaitsForAnOfflineShare_ButGivesUpOnAMissingMovie(bool offline)
    {
        using var factory = new TestDbContextFactory();
        var torrentId = await SetUpSeededAsync(factory);
        var root = library.CreateSubdirectory("share");
        await using (var db = await factory.CreateDbContextAsync())
        {
            var movie = db.Movies.Single();
            (movie.Status, movie.LocalRootPath, movie.LocalGroupFolder) = (MovieStatus.Got, root.FullName, "");
            await db.SaveChangesAsync();
        }

        // An unmounted share leaves its mount folder behind, empty.
        if (!offline) root.CreateSubdirectory("XYZ-789");
        var memory = new TorrentSyncMemory();
        var qBittorrent = QBittorrentWithMatchingVideo();
        qBittorrent.DeleteTorrentAsync("abc123", deleteFiles: true, Arg.Any<CancellationToken>()).Returns(new QBittorrentDeleteResult(true));
        var local = TestLocalLibrary.Over(factory, root.FullName);
        var clock = new FakeTimeProvider(DateTimeOffset.UtcNow);
        Task RunAsync() => CreateService(factory, Substitute.For<IJavinizerClient>(), local, qBittorrentClient: qBittorrent, timeProvider: clock, syncMemory: memory).DeleteSeededTorrentsAsync();

        await RunAsync();

        await using (var db = await factory.CreateDbContextAsync()) Assert.Equal(offline, db.TorrentDownloads.Single().DeleteWhenSeeded);
        Assert.Equal(offline, memory.GetPostponedDeletion(torrentId) is not null);
        await qBittorrent.DidNotReceiveWithAnyArgs().DeleteTorrentAsync(default!, default, default);
        if (!offline) return;

        // Back within the lifetime of the folder list that was read while it was offline.
        await File.WriteAllBytesAsync(Path.Combine(root.CreateSubdirectory("ABC-123").FullName, "ABC-123.mp4"), new byte[TorrentVideoSize]);
        clock.Advance(TimeSpan.FromMinutes(1));
        await RunAsync();
        await qBittorrent.Received(1).DeleteTorrentAsync("abc123", deleteFiles: true, Arg.Any<CancellationToken>());
    }

    [Theory]
    [InlineData(UnixFileMode.None)]
    [InlineData(UnixFileMode.UserRead)] // its files are listed, but can't be opened
    public async Task DeleteSeededTorrentsAsync_RealLibrary_WaitsForAFolderItCannotRead(UnixFileMode mode)
    {
        if (!RestrictedFolder.Applies) return;
        using var factory = new TestDbContextFactory();
        var torrentId = await SetUpSeededAsync(factory);
        var root = library.CreateSubdirectory("share");
        var folder = root.CreateSubdirectory("ABC-123").FullName;
        await File.WriteAllBytesAsync(Path.Combine(folder, "ABC-123.mp4"), new byte[TorrentVideoSize]);
        var memory = new TorrentSyncMemory();
        var qBittorrent = QBittorrentWithMatchingVideo();
        qBittorrent.DeleteTorrentAsync("abc123", deleteFiles: true, Arg.Any<CancellationToken>()).Returns(new QBittorrentDeleteResult(true));
        var local = TestLocalLibrary.Over(factory, root.FullName);
        var clock = new FakeTimeProvider(DateTimeOffset.UtcNow);
        Task RunAsync() => CreateService(factory, Substitute.For<IJavinizerClient>(), local, qBittorrentClient: qBittorrent, timeProvider: clock, syncMemory: memory).DeleteSeededTorrentsAsync();

        using (new RestrictedFolder(folder, mode)) await RunAsync();

        await using (var db = await factory.CreateDbContextAsync()) Assert.True(db.TorrentDownloads.Single().DeleteWhenSeeded);
        Assert.Contains($"can't read the movie's library folder ({folder})", memory.GetPostponedDeletion(torrentId)?.Reason);
        await qBittorrent.DidNotReceiveWithAnyArgs().DeleteTorrentAsync(default!, default, default);

        clock.Advance(TimeSpan.FromMinutes(1));
        await RunAsync();
        await qBittorrent.Received(1).DeleteTorrentAsync("abc123", deleteFiles: true, Arg.Any<CancellationToken>());
    }

    [Theory]
    [InlineData("nothing", true)]
    [InlineData("box unticked", false)]
    [InlineData("goal raised", false)]
    public async Task DeleteSeededTorrentsAsync_ChangedWhileAnEarlierOneIsChecked_IsNotDeleted(string change, bool deleted)
    {
        using var factory = new TestDbContextFactory();
        var firstId = await SetUpSeededAsync(factory);
        var second = new TorrentDownload
        {
            Movie = new Movie { Code = "ABC-124", Status = MovieStatus.Got },
            MovieCode = "ABC-124",
            Hash = "def456",
            SortedAt = DateTime.UtcNow,
            SeedRatio = 5,
            Ratio = 5,
            DeleteWhenSeeded = true
        };
        await factory.AddAsync(second);
        Assert.True(second.Id > firstId);
        var qBittorrent = QBittorrentWithMatchingVideo();
        qBittorrent.GetTorrentFilesAsync("abc123", Arg.Any<CancellationToken>()).Returns(async _ =>
        {
            await using var db = await factory.CreateDbContextAsync();
            var row = db.TorrentDownloads.Single(d => d.Id == second.Id);
            if (change == "box unticked") row.DeleteWhenSeeded = false;
            if (change == "goal raised") row.SeedRatio = 10;
            await db.SaveChangesAsync();
            return QBittorrentFilesResult.Failure("Request to qBittorrent timed out.");
        });

        var local = LibraryWithVideo(folder: MovieFolderOnDisk());
        var found = await local.TryGetMetadataAsync("ABC-123", default, false);
        local.TryGetMetadataAsync("ABC-124", Arg.Any<CancellationToken>(), Arg.Any<bool>()).Returns(found);

        await CreateService(factory, Substitute.For<IJavinizerClient>(), local, qBittorrentClient: qBittorrent).DeleteSeededTorrentsAsync();

        await qBittorrent.Received(1).GetTorrentFilesAsync("abc123", Arg.Any<CancellationToken>());
        // Its cleanup starts with the file list.
        await qBittorrent.Received(deleted ? 1 : 0).GetTorrentFilesAsync("def456", Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task CleanupSourceAsync_FilesInsideTheLibrary_IsNotTriedAgain()
    {
        using var factory = new TestDbContextFactory();
        var torrentId = await SetUpSeededAsync(factory);
        var memory = new TorrentSyncMemory();

        await CreateService(factory, Substitute.For<IJavinizerClient>(), LibraryWithVideo(folder: MovieFolderOnDisk()),
            qBittorrentClient: QBittorrentWithMatchingVideo(savePath: library.FullName), syncMemory: memory).DeleteSeededTorrentsAsync();

        Assert.Null(memory.GetPostponedDeletion(torrentId));
        await using var db = await factory.CreateDbContextAsync();
        Assert.False(db.TorrentDownloads.Single().DeleteWhenSeeded);
        Assert.Contains("inside your library", db.QueuedSorts.Single().KeptReason);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AnotherTorrentUsesTheFiles_KeepsThem_AlsoWhenDeletedAutomatically(bool automatically)
    {
        using var factory = new TestDbContextFactory();
        var torrentId = await SetUpSeededAsync(factory);
        // Untracked, and only this one file is shared.
        var qBittorrent = QBittorrentWithMatchingVideo(name: "ABC-123/abc123.mp4");
        qBittorrent.GetAllTorrentsAsync(Arg.Any<CancellationToken>()).Returns(new QBittorrentTorrentsResult(true,
        [
            new QBittorrentTorrentDto { Hash = "ABC123", SavePath = "/downloads" },
            new QBittorrentTorrentDto { Hash = "foreign", Name = "Cross-seed", SavePath = "/downloads", ContentPath = "/downloads/ABC-123" }
        ]));
        qBittorrent.GetTorrentFilesAsync("foreign", Arg.Any<CancellationToken>()).Returns(new QBittorrentFilesResult(true,
            [new QBittorrentFileDto { Name = "ABC-123/abc123.mp4", Size = TorrentVideoSize }, new QBittorrentFileDto { Name = "ABC-123/more.mp4", Size = 5 }]));
        qBittorrent.DeleteTorrentAsync(default!, default, default).ReturnsForAnyArgs(new QBittorrentDeleteResult(true));
        var service = CreateService(factory, Substitute.For<IJavinizerClient>(), LibraryWithVideo(folder: MovieFolderOnDisk()), qBittorrentClient: qBittorrent);

        if (automatically)
        {
            await service.DeleteSeededTorrentsAsync();
            await using var db = await factory.CreateDbContextAsync();
            Assert.False(db.TorrentDownloads.Single().DeleteWhenSeeded);
            Assert.Contains("\"Cross-seed\"", db.QueuedSorts.Single().KeptReason);
        }
        else
        {
            Assert.Contains("\"Cross-seed\"", (await service.PreviewCleanupAsync(torrentId)).ErrorMessage);
            Assert.Contains("\"Cross-seed\"", (await service.CleanupSourceAsync(torrentId)).ErrorMessage);
        }

        await qBittorrent.DidNotReceiveWithAnyArgs().DeleteTorrentAsync(default!, default, default);
    }

    /// <summary>A sorted download that has reached its seeding goal and is to be deleted then.</summary>
    private static async Task<int> SetUpSeededAsync(TestDbContextFactory factory)
    {
        var torrentId = await SetUpTorrentAsync(factory, hash: "abc123", contentPath: "/media/x");
        await factory.AddAsync(new QueuedSort { TorrentDownloadId = torrentId, Destination = "/media", Stage = SortStage.Sorted });
        await using var db = await factory.CreateDbContextAsync();
        var download = db.TorrentDownloads.Single();
        (download.SeedRatio, download.Ratio, download.DeleteWhenSeeded) = (5, 5, true);
        await db.SaveChangesAsync();
        return torrentId;
    }

    [Fact]
    public async Task MarkOrganizedTorrentsSortedAsync_AJobJavinizerCannotReturn_DoesNotStopTheOthers()
    {
        using var factory = new TestDbContextFactory();
        var ids = await SetUpThreeJobsAsync(factory);
        var client = OrganizedJobs();
        client.GetBatchJobAsync("job-2", false, Arg.Any<CancellationToken>()).Returns(new JavinizerBatchJobResult(false, null, "javinizer-go returned 500: broken"));

        await CreateService(factory, client, RefreshedLibrary()).MarkOrganizedTorrentsSortedAsync();

        Assert.NotNull((await ReadStateAsync(factory, ids[0])).SortedAt);
        Assert.Null((await ReadStateAsync(factory, ids[1])).SortedAt);
        Assert.NotNull((await ReadStateAsync(factory, ids[2])).SortedAt);
    }

    [Fact]
    public async Task MarkOrganizedTorrentsSortedAsync_GoesOnAfterTheJobTheLastPassEndedWith()
    {
        using var factory = new TestDbContextFactory();
        await SetUpThreeJobsAsync(factory);
        List<string> asked = [];
        var client = Substitute.For<IJavinizerClient>();
        client.GetBatchJobAsync(Arg.Any<string>(), false, Arg.Any<CancellationToken>()).Returns(call =>
        {
            asked.Add(call.Arg<string>());
            return asked.Count == 2 ? new JavinizerBatchJobResult(false, null, "timed out", Unreachable: true) : Job(JavinizerJobStatus.Running);
        });
        var memory = new TorrentSyncMemory();
        // A new service each time, as in the app, where it is scoped.
        Task RunAsync() => CreateService(factory, client, RefreshedLibrary(), syncMemory: memory).MarkOrganizedTorrentsSortedAsync();

        await RunAsync();
        Assert.Equal(["job-1", "job-2"], asked);

        await RunAsync();
        Assert.Equal(["job-1", "job-2", "job-3", "job-1", "job-2"], asked);
    }

    private static async Task<List<int>> SetUpThreeJobsAsync(TestDbContextFactory factory)
    {
        List<int> ids = [];
        for (var i = 1; i <= 3; i++)
        {
            var row = new TorrentDownload { Movie = new Movie { Code = $"ABC-00{i}", Status = MovieStatus.Missing }, MovieCode = $"ABC-00{i}", JavinizerBatchJobId = $"job-{i}" };
            await factory.AddAsync(row);
            ids.Add(row.Id);
        }

        return ids;
    }

    private static IJavinizerClient OrganizedJobs()
    {
        var client = Substitute.For<IJavinizerClient>();
        for (var i = 1; i <= 3; i++)
        {
            client.GetBatchJobAsync($"job-{i}", Arg.Any<bool>(), Arg.Any<CancellationToken>()).Returns(Job(JavinizerJobStatus.Organized));
            SetUpOperations(client, $"job-{i}", JavinizerJobStatus.Organized, "applied");
        }

        return client;
    }

    [Fact]
    public async Task OrganizeAsync_JavinizerRecordedNoOperationAtAll_SaysThatTheMoveCouldNotBeVerified()
    {
        using var factory = new TestDbContextFactory();
        var (movieId, torrentId) = await SetUpOrganizedTorrentAsync(factory);
        await factory.AddAsync(new TorrentDownloadMovie { TorrentDownloadId = torrentId, MovieId = movieId, MovieCode = "ABC-123", Files = ["/dl/ABC-123.mp4"] });
        var (client, local) = SetUpOrganizedJob("job-1", movieId, localMatchFound: true);
        client.GetBatchJobAsync("job-1", true, Arg.Any<CancellationToken>()).Returns(Job(JavinizerJobStatus.Organized));
        SetUpOperations(client, "job-1", JavinizerJobStatus.Organized);

        var result = await CreateService(factory, client, local).OrganizeAsync(torrentId, "/media/dest", "job-1").WaitAsync(TimeSpan.FromSeconds(30));

        Assert.False(result.Success);
        Assert.Contains("no record of moving any file", result.ErrorMessage);
        Assert.Null((await ReadStateAsync(factory, torrentId)).SortedAt);
    }
}
