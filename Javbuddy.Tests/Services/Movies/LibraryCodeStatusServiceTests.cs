using Javbuddy.Models;
using Javbuddy.Services.Jellyfin;
using Javbuddy.Services.Movies;
using Javbuddy.Services.R18Dev;
using Javbuddy.Tests.TestSupport;
using Microsoft.Extensions.Time.Testing;
using NSubstitute;

namespace Javbuddy.Tests.Services.Movies;

public sealed class LibraryCodeStatusServiceTests : IDisposable
{
    private readonly SelectCommandCounter selects = new();
    private readonly TestDbContextFactory factory;
    private readonly R18DevLibrarySnapshotCache cache;
    private readonly IMediaServerClient mediaServer = Substitute.For<IMediaServerClient>();

    public LibraryCodeStatusServiceTests()
    {
        factory = new TestDbContextFactory(selects);
        cache = TestServices.R18DevLibrarySnapshotCache(factory, new FakeTimeProvider());
        mediaServer.GetWebBaseUrlAsync(Arg.Any<CancellationToken>()).Returns((string?)null);
    }

    public void Dispose()
    {
        cache.Dispose();
        factory.Dispose();
    }

    private LibraryCodeStatusService Service() =>
        new(new LibraryCodeMatcher(cache), TestServices.MovieGridQueryService(factory), factory, mediaServer);

    private async Task<Movie> AddMovieAsync(string code, MovieStatus status, Action<Movie>? configure = null)
    {
        await using var db = await factory.CreateDbContextAsync();
        var movie = new Movie { Code = code, Status = status };
        configure?.Invoke(movie);
        db.Movies.Add(movie);
        await db.SaveChangesAsync();
        return movie;
    }

    [Fact]
    public async Task GetStatusesAsync_GotWantedDownloadingDeletedUntracked()
    {
        var got = await AddMovieAsync("ABP-1", MovieStatus.Got);
        var wanted = await AddMovieAsync("SSIS-100", MovieStatus.Missing, m => m.MetaTitle = "Wanted Title");
        var downloading = await AddMovieAsync("MIDE-500", MovieStatus.Missing);
        await using (var db = await factory.CreateDbContextAsync())
        {
            db.TorrentDownloads.Add(new TorrentDownload { MovieId = downloading.Id, MovieCode = "MIDE-500", Status = TorrentDownloadStatus.Downloading });
            // A finished torrent no longer counts.
            db.TorrentDownloads.Add(new TorrentDownload { MovieId = wanted.Id, MovieCode = "SSIS-100", Status = TorrentDownloadStatus.Downloading, SortedAt = DateTime.UtcNow });
            db.DeletedMovies.Add(new DeletedMovie { Code = "IPX-001", NormalizedCode = "IPX001", CanonicalKey = CodeNormalization.GetCanonicalKey("IPX-001") });
            await db.SaveChangesAsync();
        }

        var statuses = await Service().GetStatusesAsync(["118ABP-001", "ssis100", "MIDE-500", "IPX-1", "FC2-PPV-1234567"]);

        Assert.Equal(["118ABP-001", "ssis100", "MIDE-500", "IPX-1", "FC2-PPV-1234567"], statuses.Select(s => s.Code));
        Assert.Equal(LibraryCodeState.Got, statuses[0].State);
        Assert.Equal("ABP-1", statuses[0].MatchedCode);
        Assert.Equal(got.Id, statuses[0].MovieId);
        Assert.Equal(LibraryCodeState.Wanted, statuses[1].State);
        Assert.Equal("Wanted Title", statuses[1].Title);
        Assert.Equal(LibraryCodeState.Downloading, statuses[2].State);
        Assert.Equal(LibraryCodeState.Deleted, statuses[3].State);
        Assert.Equal("IPX-001", statuses[3].MatchedCode);
        Assert.Null(statuses[3].MovieId);
        Assert.Equal(LibraryCodeState.Untracked, statuses[4].State);
        Assert.Null(statuses[4].MatchedCode);
        Assert.Null(statuses[4].MovieId);
    }

    [Fact]
    public async Task GetStatusesAsync_GotBeatsAnActiveTorrent()
    {
        var movie = await AddMovieAsync("ABP-123", MovieStatus.Got);
        await using (var db = await factory.CreateDbContextAsync())
        {
            db.TorrentDownloads.Add(new TorrentDownload { MovieId = movie.Id, MovieCode = "ABP-123", Status = TorrentDownloadStatus.Seeding });
            await db.SaveChangesAsync();
        }

        var status = Assert.Single(await Service().GetStatusesAsync(["ABP-123"]));

        Assert.Equal(LibraryCodeState.Got, status.State);
    }

    [Fact]
    public async Task GetStatusesAsync_KeepsDuplicatesAndInvalidCodes_InOrder_WithoutError()
    {
        await AddMovieAsync("ABP-123", MovieStatus.Got);

        var statuses = await Service().GetStatusesAsync(["ABP-123", "", "???", "abp123", "   "]);

        Assert.Equal(5, statuses.Count);
        Assert.Equal([LibraryCodeState.Got, LibraryCodeState.Untracked, LibraryCodeState.Untracked, LibraryCodeState.Got, LibraryCodeState.Untracked], statuses.Select(s => s.State));
        Assert.Equal(statuses[0].MovieId, statuses[3].MovieId);
        Assert.All(new[] { statuses[1], statuses[2], statuses[4] }, s => Assert.Null(s.MatchedCode));
    }

    [Fact]
    public async Task GetStatusesAsync_ReportsThePrimaryVersion_AndTheVersionCount()
    {
        await AddMovieAsync("ABP-123", MovieStatus.Got, m =>
        {
            m.MovieFiles.Add(new MovieFile { FileName = "ABP-123-RIFE.mkv", VersionTag = "RIFE", FileSizeBytes = 10 });
            m.MovieFiles.Add(new MovieFile { FileName = "ABP-123.mp4", VersionTag = "Original", IsPrimary = true, FileSizeBytes = 4831838208, Width = 1920, Height = 1080, VideoCodec = "HEVC", OverallBitRateKbps = 5200, VrType = "SBS" });
        });
        await AddMovieAsync("SSIS-100", MovieStatus.Missing);

        var statuses = await Service().GetStatusesAsync(["ABP-123", "SSIS-100"]);

        var primary = statuses[0].PrimaryFile;
        Assert.NotNull(primary);
        Assert.Equal("ABP-123.mp4", primary.FileName);
        Assert.Equal(4831838208, primary.FileSizeBytes);
        Assert.Equal((1920, 1080), (primary.Width, primary.Height));
        Assert.Equal("HEVC", primary.VideoCodec);
        Assert.Equal(5200, primary.OverallBitRateKbps);
        Assert.Equal("SBS", primary.VrType);
        Assert.Equal(2, statuses[0].VersionCount);
        Assert.Null(statuses[1].PrimaryFile);
        Assert.Equal(0, statuses[1].VersionCount);
    }

    [Fact]
    public async Task GetStatusesAsync_AWantedMovieWithAStaleFileRow_ReportsNoVersion()
    {
        // A rescan that sets a movie back to Missing can leave its MovieFiles rows (issue #231).
        await AddMovieAsync("SSIS-200", MovieStatus.Missing, m =>
            m.MovieFiles.Add(new MovieFile { FileName = "SSIS-200.mp4", VersionTag = "Original", IsPrimary = true, FileSizeBytes = 100 }));

        var status = Assert.Single(await Service().GetStatusesAsync(["SSIS-200"]));

        Assert.Equal(LibraryCodeState.Wanted, status.State);
        Assert.Null(status.PrimaryFile);
        Assert.Equal(0, status.VersionCount);
    }

    [Fact]
    public async Task GetStatusesAsync_BuildsJellyfinLinks_ReadingTheMediaServerSettingsOnce()
    {
        mediaServer.GetWebBaseUrlAsync(Arg.Any<CancellationToken>()).Returns("http://jf.local/");
        await AddMovieAsync("ABP-1", MovieStatus.Got, m => (m.JellyfinItemId, m.JellyfinServerId) = ("item1", "srv"));
        await AddMovieAsync("ABP-2", MovieStatus.Got, m => (m.JellyfinItemId, m.JellyfinServerId) = ("item2", "srv"));
        await AddMovieAsync("ABP-3", MovieStatus.Got);

        var statuses = await Service().GetStatusesAsync(["ABP-1", "ABP-2", "ABP-3"]);

        Assert.Equal("http://jf.local/web/index.html#!/details?id=item1&serverId=srv", statuses[0].JellyfinUrl);
        Assert.Equal("http://jf.local/web/index.html#!/details?id=item2&serverId=srv", statuses[1].JellyfinUrl);
        Assert.Null(statuses[2].JellyfinUrl);
        await mediaServer.Received(1).GetWebBaseUrlAsync(Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task GetStatusesAsync_MediaServerOff_NoJellyfinLinks()
    {
        await AddMovieAsync("ABP-1", MovieStatus.Got, m => (m.JellyfinItemId, m.JellyfinServerId) = ("item1", "srv"));

        var status = Assert.Single(await Service().GetStatusesAsync(["ABP-1"]));

        Assert.Null(status.JellyfinUrl);
    }

    [Fact]
    public async Task GetStatusesAsync_QueryCountDoesNotGrowWithTheBatch()
    {
        for (var i = 1; i <= 50; i++)
        {
            await AddMovieAsync($"ABP-{i}", i % 2 == 0 ? MovieStatus.Got : MovieStatus.Missing, m =>
                m.MovieFiles.Add(new MovieFile { FileName = $"ABP-{i}.mp4", IsPrimary = true }));
        }
        var service = Service();

        selects.Reset();
        cache.Invalidate();
        await service.GetStatusesAsync(["ABP-1", "ABP-2"]);
        var small = selects.Count;

        selects.Reset();
        cache.Invalidate();
        await service.GetStatusesAsync([.. Enumerable.Range(1, 50).Select(i => $"abp{i:000}"), "NOPE-1"]);
        var large = selects.Count;

        Assert.True(small > 0);
        Assert.Equal(small, large);
    }
}
