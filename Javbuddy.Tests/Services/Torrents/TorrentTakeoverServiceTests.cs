using Javbuddy.Models;
using Javbuddy.Services.Movies;
using Javbuddy.Services.QBittorrent;
using Javbuddy.Services.Torrents;
using Javbuddy.Tests.TestSupport;
using Microsoft.EntityFrameworkCore;
using NSubstitute;

namespace Javbuddy.Tests.Services.Torrents;

public class TorrentTakeoverServiceTests
{
    private sealed class Fixture : IDisposable
    {
        public TestDbContextFactory Factory { get; } = new();
        public IQBittorrentClient Client { get; } = Substitute.For<IQBittorrentClient>();
        public IMovieAddService MovieAdd { get; } = Substitute.For<IMovieAddService>();
        public TorrentChangeNotifier Notifier { get; } = TestServices.TorrentChangeNotifier();
        public int Notifications { get; private set; }

        public Fixture()
        {
            Notifier.Changed += () => Notifications++;
            // Stands in for MovieAddService: adds the movie row it would add.
            MovieAdd.AddAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(async call =>
            {
                await using var db = await Factory.CreateDbContextAsync();
                var movie = new Movie { Code = call.Arg<string>() };
                db.Movies.Add(movie);
                await db.SaveChangesAsync();
                return new MovieAddResult(movie, true, null);
            });
        }

        public TorrentTakeoverService Service => new(Client, Factory, MovieAdd, Notifier);

        public void Live(params QBittorrentTorrentDto[] torrents) =>
            Client.GetTorrentsByHashAsync(Arg.Any<IReadOnlyCollection<string>>(), Arg.Any<CancellationToken>())
                .Returns(new QBittorrentTorrentsResult(true, [.. torrents]));

        public async Task<int> SeedMovieAsync(string code)
        {
            await using var db = await Factory.CreateDbContextAsync();
            var movie = new Movie { Code = code };
            db.Movies.Add(movie);
            await db.SaveChangesAsync();
            return movie.Id;
        }

        public async Task<int> SeedDownloadAsync(string hash, DateTime? removedAt = null)
        {
            var movieId = await SeedMovieAsync($"TRK-{Guid.NewGuid():N}"[..12]);
            await using var db = await Factory.CreateDbContextAsync();
            var row = new TorrentDownload { MovieId = movieId, MovieCode = "TRK-001", Hash = hash, RemovedFromClientAt = removedAt };
            db.TorrentDownloads.Add(row);
            await db.SaveChangesAsync();
            return row.Id;
        }

        public void Dispose() => Factory.Dispose();
    }

    private static QBittorrentTorrentDto Finished(string hash, string name) => new()
    {
        Hash = hash,
        Name = name,
        Size = 1234,
        Progress = 1,
        State = "stalledUP",
        SavePath = "/downloads",
        ContentPath = $"/downloads/{name}",
        CompletionOn = 1_700_000_000
    };

    [Fact]
    public async Task ListAsync_MarksTrackedTorrents_AndSuggestsACodeFromTheName()
    {
        using var f = new Fixture();
        var trackedId = await f.SeedDownloadAsync("AAA");
        await f.SeedDownloadAsync("BBB", removedAt: DateTime.UtcNow);
        f.Client.GetAllTorrentsAsync(Arg.Any<CancellationToken>()).Returns(new QBittorrentTorrentsResult(true,
        [
            new QBittorrentTorrentDto { Hash = "aaa", Name = "whatever", AddedOn = 2 },
            new QBittorrentTorrentDto { Hash = "bbb", Name = "[site] sivr-505 1080p", AddedOn = 1 }
        ]));

        var list = await f.Service.ListAsync();

        Assert.True(list.Success);
        Assert.Equal(["aaa", "bbb"], list.Torrents.Select(t => t.Torrent.Hash));
        Assert.Equal(trackedId, list.Torrents[0].TrackedDownloadId);
        Assert.Equal("TRK-001", list.Torrents[0].TrackedMovieCode);
        // A removed row no longer tracks its torrent.
        Assert.Null(list.Torrents[1].TrackedDownloadId);
        Assert.Equal("SIVR-505", list.Torrents[1].SuggestedCode);
    }

    [Theory]
    [InlineData("ABCD.FHD.Pack.701-800", null)]
    [InlineData("ABCD-701-800", "ABCD-701")]
    [InlineData("010120-001 1080p", "010120-001")]
    public async Task ListAsync_DoesntTakeAPacksRangeForACode(string name, string? expected)
    {
        using var f = new Fixture();
        f.Client.GetAllTorrentsAsync(Arg.Any<CancellationToken>()).Returns(new QBittorrentTorrentsResult(true, [new QBittorrentTorrentDto { Hash = "aaa", Name = name }]));

        Assert.Equal(expected, (await f.Service.ListAsync()).Torrents.Single().SuggestedCode);
    }

    [Fact]
    public async Task SuggestCodeFromFilesAsync_TakesTheFirstFullSizeVideosCode()
    {
        using var f = new Fixture();
        static QBittorrentFileDto File(string name, long size) => new() { Name = $"Pack 701-800/{name}", Size = size };
        f.Client.GetTorrentFilesAsync("aaa", Arg.Any<CancellationToken>()).Returns(new QBittorrentFilesResult(true,
            [File("ABCD-702.mp4", 9000), File("abcd-701.mp4", 8000), File("AAAA-001.mp4", 50), File("ABCD-700.txt", 9000), File("ABCD-699-sample.mp4", 9000)]));
        f.Client.GetTorrentFilesAsync("bbb", Arg.Any<CancellationToken>()).Returns(QBittorrentFilesResult.Failure("down"));

        Assert.Equal("ABCD-701", await f.Service.SuggestCodeFromFilesAsync("aaa"));
        Assert.Null(await f.Service.SuggestCodeFromFilesAsync("bbb"));
    }

    [Fact]
    public async Task ListAsync_ListsEveryCategory()
    {
        using var f = new Fixture();
        f.Client.GetAllTorrentsAsync(Arg.Any<CancellationToken>()).Returns(new QBittorrentTorrentsResult(true, []));

        await f.Service.ListAsync();

        await f.Client.Received(1).GetAllTorrentsAsync(Arg.Any<CancellationToken>());
        await f.Client.DidNotReceiveWithAnyArgs().GetTorrentsAsync(default);
    }

    [Fact]
    public async Task ListAsync_ClientFailure_ReportsIt()
    {
        using var f = new Fixture();
        f.Client.GetAllTorrentsAsync(Arg.Any<CancellationToken>()).Returns(QBittorrentTorrentsResult.Failure("down"));

        var list = await f.Service.ListAsync();

        Assert.False(list.Success);
        Assert.Equal("down", list.ErrorMessage);
    }

    [Fact]
    public async Task TakeOverAsync_ExistingMovie_RecordsTheTorrentWithoutAddingTheMovie()
    {
        using var f = new Fixture();
        var movieId = await f.SeedMovieAsync("SIVR-505");
        f.Live(Finished("abc", "[site] SIVR-505 1080p"));

        var result = await f.Service.TakeOverAsync("abc", " sivr-505 ");

        Assert.True(result.Success);
        await f.MovieAdd.DidNotReceiveWithAnyArgs().AddAsync(default!, default);
        await using var db = await f.Factory.CreateDbContextAsync();
        var row = await db.TorrentDownloads.SingleAsync();
        Assert.Equal(result.TorrentDownloadId, row.Id);
        Assert.Equal(movieId, row.MovieId);
        Assert.Equal("SIVR-505", row.MovieCode);
        Assert.Equal("[site] SIVR-505 1080p", row.ReleaseTitle);
        Assert.Equal("abc", row.Hash);
        Assert.Equal(1234, row.Size);
        Assert.Equal("/downloads", row.SavePath);
        Assert.Equal("/downloads/[site] SIVR-505 1080p", row.ContentPath);
        Assert.Equal(TorrentDownloadStatus.Seeding, row.Status);
        Assert.NotNull(row.CompletedAt);
        Assert.True(row.AddedOutsideJavbuddy);
        Assert.Equal(1, f.Notifications);
    }

    [Theory]
    [InlineData("SIVR-505")]
    [InlineData("Sivr-505")]
    public async Task TakeOverAsync_CodeWithoutItsHyphen_FindsTheTrackedMovie(string trackedCode)
    {
        using var f = new Fixture();
        var movieId = await f.SeedMovieAsync(trackedCode);
        f.Live(Finished("abc", "SIVR505.mp4"));

        var result = await f.Service.TakeOverAsync("abc", "sivr505");

        Assert.True(result.Success);
        await f.MovieAdd.DidNotReceiveWithAnyArgs().AddAsync(default!, default);
        await using var db = await f.Factory.CreateDbContextAsync();
        var row = await db.TorrentDownloads.SingleAsync();
        Assert.Equal(movieId, row.MovieId);
        Assert.Equal(trackedCode, row.MovieCode);
    }

    [Fact]
    public async Task TakeOverAsync_FinishedTorrentInATransientState_IsRecordedAsCompleted()
    {
        using var f = new Fixture();
        await f.SeedMovieAsync("ABP-123");
        var torrent = Finished("abc", "ABP-123");
        torrent.State = "checkingResumeData";
        f.Live(torrent);

        await f.Service.TakeOverAsync("abc", "ABP-123");

        await using var db = await f.Factory.CreateDbContextAsync();
        Assert.Equal(TorrentDownloadStatus.Completed, (await db.TorrentDownloads.SingleAsync()).Status);
    }

    [Fact]
    public async Task TakeOverAsync_TorrentBeingMoved_IsRefused()
    {
        using var f = new Fixture();
        var torrent = Finished("abc", "ABP-123");
        torrent.State = "moving";
        f.Live(torrent);

        var result = await f.Service.TakeOverAsync("abc", "ABP-123");

        Assert.False(result.Success);
        Assert.Equal(TorrentTakeoverFailure.NotFinished, result.FailureKind);
        Assert.Contains("still moving", result.ErrorMessage);
        await f.MovieAdd.DidNotReceiveWithAnyArgs().AddAsync(default!, default);
        await using var db = await f.Factory.CreateDbContextAsync();
        Assert.Empty(db.TorrentDownloads);
    }

    [Fact]
    public async Task TakeOverAsync_MovieAddedConcurrently_UsesThatMovie()
    {
        using var f = new Fixture();
        f.Live(Finished("abc", "ABP-123"));
        f.MovieAdd.AddAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns<Task<MovieAddResult>>(async _ =>
        {
            await f.SeedMovieAsync("ABP-123");
            throw new DbUpdateException("UNIQUE constraint failed: Movies.Code");
        });

        var result = await f.Service.TakeOverAsync("abc", "ABP-123");

        Assert.True(result.Success);
        await using var db = await f.Factory.CreateDbContextAsync();
        Assert.Equal("ABP-123", (await db.TorrentDownloads.Include(d => d.Movie).SingleAsync()).Movie!.Code);
    }

    [Fact]
    public async Task TakeOverAsync_UntrackedMovie_AddsItFirst()
    {
        using var f = new Fixture();
        f.Live(Finished("abc", "ABP-123"));

        var result = await f.Service.TakeOverAsync("abc", "ABP-123");

        Assert.True(result.Success);
        await f.MovieAdd.Received(1).AddAsync("ABP-123", Arg.Any<CancellationToken>());
        await using var db = await f.Factory.CreateDbContextAsync();
        var row = await db.TorrentDownloads.Include(d => d.Movie).SingleAsync();
        Assert.Equal("ABP-123", row.Movie!.Code);
    }

    [Theory]
    [InlineData("ABC", "abc")]
    [InlineData("abc", "ABC")]
    public async Task TakeOverAsync_AlreadyTracked_ReturnsTheExistingDownload(string trackedHash, string hash)
    {
        using var f = new Fixture();
        var existingId = await f.SeedDownloadAsync(trackedHash);
        f.Live(Finished("abc", "ABP-123"));

        var result = await f.Service.TakeOverAsync(hash, "ABP-123");

        Assert.True(result.Success);
        Assert.Equal(existingId, result.TorrentDownloadId);
        await f.MovieAdd.DidNotReceiveWithAnyArgs().AddAsync(default!, default);
        await using var db = await f.Factory.CreateDbContextAsync();
        Assert.Equal(1, await db.TorrentDownloads.CountAsync());
        Assert.Equal(0, f.Notifications);
    }

    [Fact]
    public async Task TakeOverAsync_StillDownloading_IsRefused()
    {
        using var f = new Fixture();
        var torrent = Finished("abc", "ABP-123");
        torrent.Progress = 0.4;
        torrent.State = "downloading";
        f.Live(torrent);

        var result = await f.Service.TakeOverAsync("abc", "ABP-123");

        Assert.False(result.Success);
        Assert.Equal(TorrentTakeoverFailure.NotFinished, result.FailureKind);
        await f.MovieAdd.DidNotReceiveWithAnyArgs().AddAsync(default!, default);
    }

    [Fact]
    public async Task TakeOverAsync_TorrentGone_IsRefused()
    {
        using var f = new Fixture();
        f.Live();

        var result = await f.Service.TakeOverAsync("abc", "ABP-123");

        Assert.False(result.Success);
        Assert.Equal("qBittorrent no longer has this torrent.", result.ErrorMessage);
        Assert.Equal(TorrentTakeoverFailure.NotFound, result.FailureKind);
    }

    [Fact]
    public async Task TakeOverAsync_QBittorrentUnreachable_IsAnUnreachableFailure()
    {
        using var f = new Fixture();
        f.Client.GetTorrentsByHashAsync(Arg.Any<IReadOnlyCollection<string>>(), Arg.Any<CancellationToken>())
            .Returns(QBittorrentTorrentsResult.Failure("down"));

        var result = await f.Service.TakeOverAsync("abc", "ABP-123");

        Assert.False(result.Success);
        Assert.Equal("down", result.ErrorMessage);
        Assert.Equal(TorrentTakeoverFailure.Unreachable, result.FailureKind);
    }

    [Fact]
    public async Task TakeOverAsync_NoCode_IsRefusedWithoutCallingQBittorrent()
    {
        using var f = new Fixture();

        var result = await f.Service.TakeOverAsync("abc", "  ");

        Assert.False(result.Success);
        Assert.Equal(TorrentTakeoverFailure.Invalid, result.FailureKind);
        await f.Client.DidNotReceiveWithAnyArgs().GetTorrentsByHashAsync(default!, default);
    }
}
