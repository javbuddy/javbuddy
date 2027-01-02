using System.Net;
using System.Text;
using System.Text.Json;
using Javbuddy.Data;
using Javbuddy.Models;
using Javbuddy.Services.Common;
using Javbuddy.Services.Infrastructure;
using Javbuddy.Services.Javinizer;
using Javbuddy.Services.Prowlarr;
using Javbuddy.Services.QBittorrent;
using Javbuddy.Services.R18Dev;
using Javbuddy.Tests.TestSupport;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;

namespace Javbuddy.Tests.Startup;

/// <summary>The /api/v1 release and download routes against the real app, with Prowlarr and qBittorrent substituted
/// (<see cref="FakeIntegrationsApiAppFactory"/>): search → grab through the handoff, the queue and its status, removal,
/// refresh, history (since, skip/take), the deleted-movie history, qBittorrent's torrent list and takeover, and each
/// route's 400/404/410/422/502/503. Each test seeds its own codes, since the class shares one app and database, and
/// puts the substitutes back to "not configured" first.</summary>
public sealed class DownloadApiEndpointsTests : IClassFixture<FakeIntegrationsApiAppFactory>
{
    private readonly FakeIntegrationsApiAppFactory factory;

    public DownloadApiEndpointsTests(FakeIntegrationsApiAppFactory factory)
    {
        this.factory = factory;
        factory.ResetDownloadClients();
    }

    private static HttpContent Body(object value) => new StringContent(JsonSerializer.Serialize(value), Encoding.UTF8, "application/json");

    private async Task<T> SeedAsync<T>(T entity) where T : class
    {
        var dbFactory = factory.Services.GetRequiredService<IDbContextFactory<AppDbContext>>();
        await dbFactory.AddAsync(entity);
        factory.Services.GetRequiredService<R18DevLibrarySnapshotCache>().Invalidate();
        return entity;
    }

    private async Task<TorrentDownload> SeedDownloadAsync(Movie movie, string title, Action<TorrentDownload>? configure = null)
    {
        var row = new TorrentDownload { MovieId = movie.Id, MovieCode = movie.Code, ReleaseTitle = title, Status = TorrentDownloadStatus.Downloading };
        configure?.Invoke(row);
        return await SeedAsync(row);
    }

    private async Task<T> ReadAsync<T>(Func<AppDbContext, Task<T>> read)
    {
        var dbFactory = factory.Services.GetRequiredService<IDbContextFactory<AppDbContext>>();
        await using var db = await dbFactory.CreateDbContextAsync();
        return await read(db);
    }

    private void ProwlarrConfigured() => factory.Prowlarr.GetBaseUrlAsync(Arg.Any<CancellationToken>()).Returns("http://prowlarr.test");

    private void QBittorrentConfigured() => factory.QBittorrent.GetBaseUrlAsync(Arg.Any<CancellationToken>()).Returns("http://qbittorrent.test");

    private static ReleaseResourceDto Release(string title, int seeders) => new()
    {
        Guid = $"guid-{title}",
        Title = title,
        Indexer = "Nyaa",
        IndexerId = 3,
        Size = 2048,
        Seeders = seeders,
        Leechers = 1,
        Age = 5,
        Protocol = "torrent",
        MagnetUrl = $"magnet:?xt=urn:btih:{title}",
        DownloadUrl = "http://prowlarr.test/1/download?apikey=prowlarr-secret",
    };

    // ---- releases and grab ----

    [Fact]
    public async Task Releases_ThenGrab_SendsTheMagnetToQBittorrent_AndQueuesTheDownload()
    {
        var movie = await SeedAsync(new Movie { Code = "APIREL-1" });
        ProwlarrConfigured();
        QBittorrentConfigured();
        factory.Prowlarr.SearchAsync("APIREL-1", Arg.Any<CancellationToken>()).Returns(new ProwlarrSearchResult(true, [Release("low", 1), Release("high", 30)], null));
        factory.Prowlarr.GetDisabledIndexersAsync(Arg.Any<CancellationToken>()).Returns([new ProwlarrDisabledIndexer(9, "Off")]);
        factory.QBittorrent.AddMagnetAsync("APIREL-1", "magnet:?xt=urn:btih:high", Arg.Any<CancellationToken>()).Returns(new OperationResult(true, null));
        var client = factory.CreateApiClient();

        var search = await (await client.PostAsync($"/api/v1/movies/{movie.Id}/releases/search", content: null)).JsonAsync();
        var releases = search.GetProperty("releases").EnumerateArray().ToList();
        Assert.Equal(["high", "low"], releases.Select(r => r.GetProperty("title").GetString()));
        Assert.Equal("disabled in Prowlarr", search.GetProperty("disabledIndexers")[0].GetProperty("reason").GetString());
        Assert.DoesNotContain("prowlarr-secret", search.ToString());
        Assert.DoesNotContain("magnet:", search.ToString());
        var releaseId = releases[0].GetProperty("releaseId").GetString();

        var grab = await (await client.PostAsync($"/api/v1/movies/{movie.Id}/grab", Body(new { releaseId }))).JsonAsync();
        Assert.Equal("high", grab.GetProperty("title").GetString());

        var queued = await ReadAsync(db => db.TorrentDownloads.SingleAsync(d => d.MovieId == movie.Id));
        Assert.Equal(("high", TorrentDownloadStatus.Queued), (queued.ReleaseTitle, queued.Status));

        // A releaseId is used up by its grab.
        await (await client.PostAsync($"/api/v1/movies/{movie.Id}/grab", Body(new { releaseId }))).ProblemAsync(HttpStatusCode.Gone);
    }

    [Fact]
    public async Task Releases_SayWhatTheMovieHas_AndWhoseEachReleaseIs()
    {
        var wanted = await SeedAsync(new Movie { Code = "APICHK-101" });
        var owned = await SeedAsync(new Movie { Code = "APICHK-102", Status = MovieStatus.Got });
        var active = await SeedDownloadAsync(owned, "active");
        await SeedDownloadAsync(owned, "failed", d => d.Status = TorrentDownloadStatus.Error);
        await SeedDownloadAsync(owned, "sorted", d => d.SortedAt = DateTime.UtcNow);
        ProwlarrConfigured();
        factory.Prowlarr.SearchAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(new ProwlarrSearchResult(true,
            [Release("[4K] apichk00101", 3), Release("APICHK-102 FHD", 2), Release("No code HD", 1)], null));
        var client = factory.CreateApiClient();

        var first = await (await client.PostAsync($"/api/v1/movies/{wanted.Id}/releases/search", content: null)).JsonAsync();
        var second = await (await client.PostAsync($"/api/v1/movies/{owned.Id}/releases/search", content: null)).JsonAsync();

        Assert.Equal(("wanted", "[]"), (first.GetProperty("movieStatus").GetString(), first.GetProperty("activeDownloadIds").GetRawText()));
        Assert.Equal(("got", $"[{active.Id}]"), (second.GetProperty("movieStatus").GetString(), second.GetProperty("activeDownloadIds").GetRawText()));
        static IEnumerable<string> Checks(JsonElement search) => search.GetProperty("releases").EnumerateArray()
            .Select(r => $"{r.GetProperty("parsedCode").GetRawText()} {r.GetProperty("matchesMovie").GetRawText()} {r.GetProperty("resolution").GetRawText()}");
        Assert.Equal(["\"APICHK-101\" true \"2160p\"", "\"APICHK-102\" false \"1080p\"", "null null null"], Checks(first));
        Assert.Equal(["\"APICHK-101\" false \"2160p\"", "\"APICHK-102\" true \"1080p\"", "null null null"], Checks(second));
    }

    /// <summary>A sync that runs while qBittorrent already has the torrent and the download isn't saved yet doesn't change which
    /// download it is.</summary>
    [Fact]
    public async Task Grab_AnswersTheDownloadsId_AsTheQueueHasIt_AlsoWithASyncInBetween()
    {
        var movie = await SeedAsync(new Movie { Code = "APICHK-103" });
        ProwlarrConfigured();
        QBittorrentConfigured();
        // Other tests of the class may have left a taken-over torrent in the queue, which the sync looks up by its hash.
        factory.QBittorrent.GetTorrentsByHashAsync(Arg.Any<IReadOnlyCollection<string>>(), Arg.Any<CancellationToken>()).Returns(new QBittorrentTorrentsResult(true, []));
        factory.Prowlarr.SearchAsync("APICHK-103", Arg.Any<CancellationToken>()).Returns(new ProwlarrSearchResult(true, [Release("APICHK-103", 3)], null));
        var client = factory.CreateApiClient();
        async Task<JsonElement> RefreshAsync() => await (await client.PostAsync("/api/v1/queue/refresh", content: null)).JsonAsync();
        JsonElement QueueItem(JsonElement queue) => Assert.Single(queue.GetProperty("items").EnumerateArray(), i => i.GetProperty("movieId").GetInt32() == movie.Id);
        factory.QBittorrent.AddMagnetAsync("APICHK-103", Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(async _ =>
        {
            factory.QBittorrent.GetTorrentsAsync(Arg.Any<CancellationToken>()).Returns(new QBittorrentTorrentsResult(true,
                [new QBittorrentTorrentDto { Hash = "apichk103hash", Tags = "APICHK-103", State = "downloading", Progress = 0.1, AddedOn = DateTimeOffset.UtcNow.ToUnixTimeSeconds() }]));
            await RefreshAsync();
            return new OperationResult(true);
        });
        var releaseId = (await (await client.PostAsync($"/api/v1/movies/{movie.Id}/releases/search", content: null)).JsonAsync()).GetProperty("releases")[0].GetProperty("releaseId").GetString();

        var grab = await (await client.PostAsync($"/api/v1/movies/{movie.Id}/grab", Body(new { releaseId }))).JsonAsync();
        var queued = QueueItem(await (await client.GetAsync("/api/v1/queue")).JsonAsync());
        var synced = QueueItem(await RefreshAsync());

        var id = grab.GetProperty("downloadId").GetInt32();
        Assert.Equal((id, id), (queued.GetProperty("id").GetInt32(), synced.GetProperty("id").GetInt32()));
        Assert.Equal("apichk103hash", synced.GetProperty("hash").GetString());
        // Nothing to warn about: the movie's own new download doesn't count.
        Assert.False(grab.TryGetProperty("warning", out _));
    }

    [Fact]
    public async Task Grab_OfAnotherMoviesRelease_OrForAMovieThatHasOne_WarnsAndSendsIt()
    {
        var movie = await SeedAsync(new Movie { Code = "APICHK-104", Status = MovieStatus.Got });
        var active = await SeedDownloadAsync(movie, "active");
        ProwlarrConfigured();
        QBittorrentConfigured();
        factory.Prowlarr.SearchAsync("APICHK-104", Arg.Any<CancellationToken>()).Returns(new ProwlarrSearchResult(true, [Release("APICHK-105 1080p", 3)], null));
        factory.QBittorrent.AddMagnetAsync("APICHK-104", Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(new OperationResult(true));
        var client = factory.CreateApiClient();
        var releaseId = (await (await client.PostAsync($"/api/v1/movies/{movie.Id}/releases/search", content: null)).JsonAsync()).GetProperty("releases")[0].GetProperty("releaseId").GetString();

        var grab = await (await client.PostAsync($"/api/v1/movies/{movie.Id}/grab", Body(new { releaseId }))).JsonAsync();

        Assert.Equal(
            $"The release's title names APICHK-105, not APICHK-104. APICHK-104 was already owned and already had an active download (id {active.Id}).",
            grab.GetProperty("warning").GetString());
        Assert.True(await ReadAsync(db => db.TorrentDownloads.AnyAsync(d => d.Id == grab.GetProperty("downloadId").GetInt32() && d.MovieId == movie.Id)));
    }

    [Fact]
    public async Task Grab_AnotherMoviesReleaseId_Is410()
    {
        var searched = await SeedAsync(new Movie { Code = "APIREL-2" });
        var other = await SeedAsync(new Movie { Code = "APIREL-3" });
        ProwlarrConfigured();
        QBittorrentConfigured();
        factory.Prowlarr.SearchAsync("APIREL-2", Arg.Any<CancellationToken>()).Returns(new ProwlarrSearchResult(true, [Release("x", 3)], null));
        var client = factory.CreateApiClient();
        var releaseId = (await (await client.PostAsync($"/api/v1/movies/{searched.Id}/releases/search", content: null)).JsonAsync()).GetProperty("releases")[0].GetProperty("releaseId").GetString();

        await (await client.PostAsync($"/api/v1/movies/{other.Id}/grab", Body(new { releaseId }))).ProblemAsync(HttpStatusCode.Gone);
        await (await client.PostAsync($"/api/v1/movies/{searched.Id}/grab", Body(new { releaseId = "0123456789abcdef0123456789abcdef" }))).ProblemAsync(HttpStatusCode.Gone);
    }

    [Fact]
    public async Task Grab_RefusedByQBittorrent_Is422_WithTheReason()
    {
        var movie = await SeedAsync(new Movie { Code = "APIREL-4" });
        ProwlarrConfigured();
        QBittorrentConfigured();
        factory.Prowlarr.SearchAsync("APIREL-4", Arg.Any<CancellationToken>()).Returns(new ProwlarrSearchResult(true, [Release("r", 3)], null));
        factory.QBittorrent.AddMagnetAsync("APIREL-4", Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(new OperationResult(false, "qBittorrent said no."));
        var client = factory.CreateApiClient();
        var releaseId = (await (await client.PostAsync($"/api/v1/movies/{movie.Id}/releases/search", content: null)).JsonAsync()).GetProperty("releases")[0].GetProperty("releaseId").GetString();

        var problem = await (await client.PostAsync($"/api/v1/movies/{movie.Id}/grab", Body(new { releaseId }))).ProblemAsync(HttpStatusCode.UnprocessableEntity);

        Assert.Equal("qBittorrent said no.", problem.GetProperty("detail").GetString());
        Assert.False(await ReadAsync(db => db.TorrentDownloads.AnyAsync(d => d.MovieId == movie.Id)));
    }

    // API-3 (#625): 422 is about the release, 502 about a service that may answer again.
    [Fact]
    public async Task Grab_QBittorrentUnreachable_Is502_AndTheReleaseIdStillWorksAfterwards()
    {
        var movie = await SeedAsync(new Movie { Code = "APIREL-9" });
        ProwlarrConfigured();
        QBittorrentConfigured();
        factory.Prowlarr.SearchAsync("APIREL-9", Arg.Any<CancellationToken>()).Returns(new ProwlarrSearchResult(true, [Release("r", 3)], null));
        factory.QBittorrent.AddMagnetAsync("APIREL-9", Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(OperationResult.IntegrationFailure("Request to qBittorrent timed out."), new OperationResult(true, null));
        var client = factory.CreateApiClient();
        var releaseId = (await (await client.PostAsync($"/api/v1/movies/{movie.Id}/releases/search", content: null)).JsonAsync()).GetProperty("releases")[0].GetProperty("releaseId").GetString();

        var problem = await (await client.PostAsync($"/api/v1/movies/{movie.Id}/grab", Body(new { releaseId }))).ProblemAsync(HttpStatusCode.BadGateway);
        var retried = await (await client.PostAsync($"/api/v1/movies/{movie.Id}/grab", Body(new { releaseId }))).JsonAsync();

        Assert.Equal("Request to qBittorrent timed out.", problem.GetProperty("detail").GetString());
        Assert.Equal("r", retried.GetProperty("title").GetString());
    }

    [Fact]
    public async Task Grab_DuringDatabaseMaintenance_Is503_AndTheReleaseIdStillWorksAfterwards()
    {
        var movie = await SeedAsync(new Movie { Code = "APIREL-10" });
        ProwlarrConfigured();
        QBittorrentConfigured();
        factory.Prowlarr.SearchAsync("APIREL-10", Arg.Any<CancellationToken>()).Returns(new ProwlarrSearchResult(true, [Release("r", 3)], null));
        factory.QBittorrent.AddMagnetAsync("APIREL-10", Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(new OperationResult(true, null));
        var client = factory.CreateApiClient();
        var releaseId = (await (await client.PostAsync($"/api/v1/movies/{movie.Id}/releases/search", content: null)).JsonAsync()).GetProperty("releases")[0].GetProperty("releaseId").GetString();

        using (await factory.Services.GetRequiredService<DatabaseMaintenanceGate>().EnterExclusiveAsync())
        {
            var refused = await client.PostAsync($"/api/v1/movies/{movie.Id}/grab", Body(new { releaseId }));
            await refused.ProblemAsync(HttpStatusCode.ServiceUnavailable);
            Assert.NotNull(refused.Headers.RetryAfter);
        }
        var retried = await (await client.PostAsync($"/api/v1/movies/{movie.Id}/grab", Body(new { releaseId }))).JsonAsync();

        Assert.Equal("r", retried.GetProperty("title").GetString());
    }

    [Fact]
    public async Task Grab_QBittorrentNotConfigured_Is503()
    {
        var movie = await SeedAsync(new Movie { Code = "APIREL-5" });
        ProwlarrConfigured();
        factory.Prowlarr.SearchAsync("APIREL-5", Arg.Any<CancellationToken>()).Returns(new ProwlarrSearchResult(true, [Release("r", 3)], null));
        var client = factory.CreateApiClient();
        var releaseId = (await (await client.PostAsync($"/api/v1/movies/{movie.Id}/releases/search", content: null)).JsonAsync()).GetProperty("releases")[0].GetProperty("releaseId").GetString();

        await (await client.PostAsync($"/api/v1/movies/{movie.Id}/grab", Body(new { releaseId }))).ProblemAsync(HttpStatusCode.ServiceUnavailable);
        await factory.QBittorrent.DidNotReceiveWithAnyArgs().AddMagnetAsync(default!, default!, default);
    }

    [Fact]
    public async Task Grab_NoReleaseId_Is400_AndAnUnknownMovie404()
    {
        var movie = await SeedAsync(new Movie { Code = "APIREL-6" });
        var client = factory.CreateApiClient();

        await (await client.PostAsync($"/api/v1/movies/{movie.Id}/grab", Body(new { }))).ProblemAsync(HttpStatusCode.BadRequest);
        await (await client.PostAsync("/api/v1/movies/999999/grab", Body(new { releaseId = "abc" }))).ProblemAsync(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Releases_NotConfigured503_Failing502_UnknownMovie404()
    {
        var movie = await SeedAsync(new Movie { Code = "APIREL-7" });
        var client = factory.CreateApiClient();

        await (await client.PostAsync($"/api/v1/movies/{movie.Id}/releases/search", content: null)).ProblemAsync(HttpStatusCode.ServiceUnavailable);
        await (await client.PostAsync("/api/v1/movies/999999/releases/search", content: null)).ProblemAsync(HttpStatusCode.NotFound);

        ProwlarrConfigured();
        factory.Prowlarr.SearchAsync("APIREL-7", Arg.Any<CancellationToken>()).Returns(new ProwlarrSearchResult(false, null, "Prowlarr returned 500: boom"));
        var problem = await (await client.PostAsync($"/api/v1/movies/{movie.Id}/releases/search", content: null)).ProblemAsync(HttpStatusCode.BadGateway);
        Assert.Contains("boom", problem.GetProperty("detail").GetString());
    }

    // API-10 (#293): searching stores releaseIds, so it's a POST; the GET it replaced is gone.
    [Fact]
    public async Task Releases_TheOldGetRoute_IsGone()
    {
        var movie = await SeedAsync(new Movie { Code = "APIREL-8" });

        await (await factory.CreateApiClient().GetAsync($"/api/v1/movies/{movie.Id}/releases")).ProblemAsync(HttpStatusCode.NotFound);
    }

    // ---- queue ----

    [Fact]
    public async Task Queue_ListsActiveDownloads_WithLiveProgressWhenQBittorrentAnswers()
    {
        var movie = await SeedAsync(new Movie { Code = "APIQ-1" });
        var row = await SeedDownloadAsync(movie, "APIQ-1 live", d =>
        {
            d.Hash = "apiq1hash";
            d.SavePath = "/downloads/server-path";
        });
        await SeedDownloadAsync(movie, "APIQ-1 sorted", d => d.SortedAt = DateTime.UtcNow);
        var client = factory.CreateApiClient();

        var offline = await (await client.GetAsync("/api/v1/queue")).JsonAsync();
        Assert.False(offline.GetProperty("liveProgress").GetBoolean());

        factory.QBittorrent.GetTorrentsAsync(Arg.Any<CancellationToken>()).Returns(new QBittorrentTorrentsResult(true,
            [new QBittorrentTorrentDto { Hash = "APIQ1HASH", Progress = 0.5, DlSpeed = 1000, Eta = 60 }]));
        var live = await (await client.GetAsync("/api/v1/queue")).JsonAsync();

        Assert.True(live.GetProperty("liveProgress").GetBoolean());
        var item = live.GetProperty("items").EnumerateArray().Single(i => i.GetProperty("id").GetInt32() == row.Id);
        Assert.Equal(0.5, item.GetProperty("progress").GetDouble());
        Assert.Equal(60, item.GetProperty("etaSeconds").GetInt64());
        Assert.Equal("downloading", item.GetProperty("status").GetString());
        Assert.Equal("/movies/APIQ-1", item.GetProperty("webUrl").GetString());
        Assert.DoesNotContain(live.GetProperty("items").EnumerateArray(), i => i.GetProperty("releaseTitle").GetString() == "APIQ-1 sorted");
        Assert.DoesNotContain("server-path", live.ToString());
    }

    [Fact]
    public async Task QueueStatus_CountsByStatus()
    {
        var before = await (await factory.CreateApiClient().GetAsync("/api/v1/queue/status")).JsonAsync();
        var movie = await SeedAsync(new Movie { Code = "APIQ-2" });
        await SeedDownloadAsync(movie, "a", d => d.Status = TorrentDownloadStatus.Error);
        await SeedDownloadAsync(movie, "b", d => d.Status = TorrentDownloadStatus.Seeding);

        var after = await (await factory.CreateApiClient().GetAsync("/api/v1/queue/status")).JsonAsync();

        Assert.Equal(before.GetProperty("count").GetInt32() + 2, after.GetProperty("count").GetInt32());
        Assert.Equal(before.GetProperty("errors").GetInt32() + 1, after.GetProperty("errors").GetInt32());
        Assert.Equal(before.GetProperty("seeding").GetInt32() + 1, after.GetProperty("seeding").GetInt32());
    }

    [Fact]
    public async Task RemoveOne_TakesTheTorrentOutOfQBittorrent_KeepingItsFiles()
    {
        var movie = await SeedAsync(new Movie { Code = "APIQ-3" });
        var row = await SeedDownloadAsync(movie, "remove me", d => d.Hash = "apiq3hash");
        QBittorrentConfigured();
        factory.QBittorrent.DeleteTorrentAsync(Arg.Any<string>(), Arg.Any<bool>(), Arg.Any<CancellationToken>()).Returns(new QBittorrentDeleteResult(true));

        var removed = await (await factory.CreateApiClient().DeleteAsync($"/api/v1/queue/{row.Id}")).JsonAsync();

        Assert.Equal(row.Id, removed.GetProperty("removed")[0].GetInt32());
        await factory.QBittorrent.Received(1).DeleteTorrentAsync("apiq3hash", false, Arg.Any<CancellationToken>());
        await factory.QBittorrent.DidNotReceive().DeleteTorrentAsync(Arg.Any<string>(), true, Arg.Any<CancellationToken>());
        var stored = await ReadAsync(db => db.TorrentDownloads.SingleAsync(d => d.Id == row.Id));
        Assert.Equal(TorrentDownloadStatus.Removed, stored.Status);
    }

    [Fact]
    public async Task RemoveOne_WhenQBittorrentDoesNotDeleteTheTorrent_Is502_AndKeepsItInTheQueue()
    {
        var movie = await SeedAsync(new Movie { Code = "APIQ-3B" });
        var row = await SeedDownloadAsync(movie, "stuck", d => d.Hash = "apiq3bhash");
        QBittorrentConfigured();
        factory.QBittorrent.DeleteTorrentAsync(Arg.Any<string>(), Arg.Any<bool>(), Arg.Any<CancellationToken>()).Returns(new QBittorrentDeleteResult(false, "Request to qBittorrent timed out."));

        var problem = await (await factory.CreateApiClient().DeleteAsync($"/api/v1/queue/{row.Id}")).ProblemAsync(HttpStatusCode.BadGateway);
        Assert.Empty(problem.GetProperty("removed").EnumerateArray());
        var failed = Assert.Single(problem.GetProperty("failed").EnumerateArray());
        Assert.Equal((row.Id, "Request to qBittorrent timed out."), (failed.GetProperty("id").GetInt32(), failed.GetProperty("error").GetString()));

        var stored = await ReadAsync(db => db.TorrentDownloads.SingleAsync(d => d.Id == row.Id));
        Assert.Null(stored.RemovedFromClientAt);
        Assert.NotEqual(TorrentDownloadStatus.Removed, stored.Status);
        await factory.QBittorrent.DidNotReceive().DeleteTorrentAsync(Arg.Any<string>(), true, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task RemoveOne_RightAfterTheGrab_Is502UntilItsTorrentShowsUp_ThenRemovesIt()
    {
        var movie = await SeedAsync(new Movie { Code = "APIQ-3D" });
        var row = await SeedDownloadAsync(movie, "fresh");
        QBittorrentConfigured();
        factory.QBittorrent.DeleteTorrentAsync(Arg.Any<string>(), Arg.Any<bool>(), Arg.Any<CancellationToken>()).Returns(new QBittorrentDeleteResult(true));
        factory.QBittorrent.GetTorrentsAsync(Arg.Any<CancellationToken>()).Returns(
            new QBittorrentTorrentsResult(true, []),
            new QBittorrentTorrentsResult(true, [new QBittorrentTorrentDto { Hash = "apiq3dhash", Tags = "APIQ-3D", AddedOn = DateTimeOffset.UtcNow.ToUnixTimeSeconds() }]));
        var client = factory.CreateApiClient();

        var problem = await (await client.DeleteAsync($"/api/v1/queue/{row.Id}")).ProblemAsync(HttpStatusCode.BadGateway);
        Assert.Empty(problem.GetProperty("unfollowed").EnumerateArray());
        Assert.Contains("hasn't shown up", Assert.Single(problem.GetProperty("failed").EnumerateArray()).GetProperty("error").GetString());
        await factory.QBittorrent.DidNotReceiveWithAnyArgs().DeleteTorrentAsync(default!, default, default);

        var removed = await (await client.DeleteAsync($"/api/v1/queue/{row.Id}")).JsonAsync();
        Assert.Equal(row.Id, Assert.Single(removed.GetProperty("removed").EnumerateArray()).GetInt32());
        await factory.QBittorrent.Received(1).DeleteTorrentAsync("apiq3dhash", false, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task RemoveMany_WhenSomeTorrentsStay_Is502ListingBoth_AndRepeatingItChangesNothing()
    {
        var movie = await SeedAsync(new Movie { Code = "APIQ-3C" });
        var fine = await SeedDownloadAsync(movie, "fine", d => d.Hash = "apiq3cfine");
        var stuck = await SeedDownloadAsync(movie, "stuck", d => d.Hash = "apiq3cstuck");
        QBittorrentConfigured();
        factory.QBittorrent.DeleteTorrentAsync("apiq3cfine", Arg.Any<bool>(), Arg.Any<CancellationToken>()).Returns(new QBittorrentDeleteResult(true));
        factory.QBittorrent.DeleteTorrentAsync("apiq3cstuck", Arg.Any<bool>(), Arg.Any<CancellationToken>())
            .Returns(new QBittorrentDeleteResult(false, "qBittorrent answered 500 Internal Server Error."));
        var client = factory.CreateApiClient();
        var ids = new { ids = new[] { fine.Id, stuck.Id } };

        var problem = await (await client.PostAsync("/api/v1/queue/remove", Body(ids))).ProblemAsync(HttpStatusCode.BadGateway);

        Assert.Equal([fine.Id], problem.GetProperty("removed").EnumerateArray().Select(e => e.GetInt32()));
        var failed = Assert.Single(problem.GetProperty("failed").EnumerateArray());
        Assert.Equal(
            (stuck.Id, "qBittorrent answered 500 Internal Server Error."),
            (failed.GetProperty("id").GetInt32(), failed.GetProperty("error").GetString()));
        var removedAt = (await ReadAsync(db => db.TorrentDownloads.SingleAsync(d => d.Id == fine.Id))).RemovedFromClientAt;
        Assert.NotNull(removedAt);

        // The same ids again: the removed one is no longer in the queue, so nothing is touched.
        await (await client.PostAsync("/api/v1/queue/remove", Body(ids))).ProblemAsync(HttpStatusCode.NotFound);
        await factory.QBittorrent.Received(1).DeleteTorrentAsync("apiq3cstuck", false, Arg.Any<CancellationToken>());
        Assert.Equal(removedAt, (await ReadAsync(db => db.TorrentDownloads.SingleAsync(d => d.Id == fine.Id))).RemovedFromClientAt);
        Assert.Null((await ReadAsync(db => db.TorrentDownloads.SingleAsync(d => d.Id == stuck.Id))).RemovedFromClientAt);
    }

    [Fact]
    public async Task RemoveOne_ASortedDownload_Is404_AndLeavesItAlone()
    {
        var movie = await SeedAsync(new Movie { Code = "APIQ-4" });
        var sortedAt = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        var row = await SeedDownloadAsync(movie, "sorted", d => { d.Hash = "apiq4hash"; d.SortedAt = sortedAt; });
        QBittorrentConfigured();

        await (await factory.CreateApiClient().DeleteAsync($"/api/v1/queue/{row.Id}")).ProblemAsync(HttpStatusCode.NotFound);

        await factory.QBittorrent.DidNotReceiveWithAnyArgs().DeleteTorrentAsync(default!, default, default);
        Assert.Null((await ReadAsync(db => db.TorrentDownloads.SingleAsync(d => d.Id == row.Id))).RemovedFromClientAt);
    }

    [Fact]
    public async Task RemoveMany_IsAPostWithABody_AndIsAllOrNothing()
    {
        var movie = await SeedAsync(new Movie { Code = "APIQ-5" });
        var first = await SeedDownloadAsync(movie, "one", d => d.Hash = "apiq5one");
        var second = await SeedDownloadAsync(movie, "two", d => { d.Hash = "apiq5two"; d.AddedOutsideJavbuddy = true; });
        QBittorrentConfigured();
        factory.QBittorrent.DeleteTorrentAsync(Arg.Any<string>(), Arg.Any<bool>(), Arg.Any<CancellationToken>()).Returns(new QBittorrentDeleteResult(true));
        var client = factory.CreateApiClient();

        static HttpRequestMessage Remove(object body) => new(HttpMethod.Post, "/api/v1/queue/remove") { Content = Body(body) };

        var missing = await (await client.SendAsync(Remove(new { ids = new[] { first.Id, 999999 } }))).ProblemAsync(HttpStatusCode.NotFound);
        Assert.Contains("999999", missing.GetProperty("detail").GetString());
        Assert.Null((await ReadAsync(db => db.TorrentDownloads.SingleAsync(d => d.Id == first.Id))).RemovedFromClientAt);

        await (await client.SendAsync(Remove(new { ids = Array.Empty<int>() }))).ProblemAsync(HttpStatusCode.BadRequest);
        await (await client.SendAsync(Remove(new { ids = Enumerable.Range(1, 501).ToArray() }))).ProblemAsync(HttpStatusCode.BadRequest);

        var removed = await (await client.SendAsync(Remove(new { ids = new[] { first.Id, second.Id } }))).JsonAsync();
        Assert.Equal([first.Id, second.Id], removed.GetProperty("removed").EnumerateArray().Select(i => i.GetInt32()));
        Assert.Equal([second.Id], removed.GetProperty("unfollowed").EnumerateArray().Select(i => i.GetInt32()));
        await factory.QBittorrent.DidNotReceive().DeleteTorrentAsync("apiq5two", Arg.Any<bool>(), Arg.Any<CancellationToken>());

        // API-4 (#279): the bulk removal moved off DELETE-with-a-body; DELETE /queue itself isn't a route any more.
        var oldRoute = await client.SendAsync(new HttpRequestMessage(HttpMethod.Delete, "/api/v1/queue") { Content = Body(new { ids = new[] { first.Id } }) });
        Assert.Equal(HttpStatusCode.MethodNotAllowed, oldRoute.StatusCode);
    }

    [Fact]
    public async Task Remove_And_Refresh_QBittorrentNotConfigured_Is503()
    {
        var movie = await SeedAsync(new Movie { Code = "APIQ-6" });
        var row = await SeedDownloadAsync(movie, "kept");
        var client = factory.CreateApiClient();

        await (await client.DeleteAsync($"/api/v1/queue/{row.Id}")).ProblemAsync(HttpStatusCode.ServiceUnavailable);
        await (await client.PostAsync("/api/v1/queue/refresh", null)).ProblemAsync(HttpStatusCode.ServiceUnavailable);
        Assert.Null((await ReadAsync(db => db.TorrentDownloads.SingleAsync(d => d.Id == row.Id))).RemovedFromClientAt);
    }

    [Fact]
    public async Task Refresh_QBittorrentUnreachable_Is502_WhileTheQueueStillAnswers()
    {
        QBittorrentConfigured();
        factory.QBittorrent.GetTorrentsAsync(Arg.Any<CancellationToken>()).Returns(QBittorrentTorrentsResult.Failure("Request to qBittorrent timed out."));
        var client = factory.CreateApiClient();

        await (await client.PostAsync("/api/v1/queue/refresh", null)).ProblemAsync(HttpStatusCode.BadGateway);
        var queue = await (await client.GetAsync("/api/v1/queue")).JsonAsync();

        Assert.False(queue.GetProperty("liveProgress").GetBoolean());
    }

    // The answer is about the sync, not about the read of the live progress after it.
    [Theory]
    [InlineData(false, HttpStatusCode.BadGateway)]
    [InlineData(true, HttpStatusCode.OK)]
    public async Task Refresh_OnlyTheSyncDecides(bool syncAnswered, HttpStatusCode status)
    {
        QBittorrentConfigured();
        var answer = new QBittorrentTorrentsResult(true, []);
        var failure = QBittorrentTorrentsResult.Failure("Request to qBittorrent timed out.");
        // Other tests of the class may have left a taken-over torrent in the queue, which the sync looks up by its hash.
        factory.QBittorrent.GetTorrentsByHashAsync(Arg.Any<IReadOnlyCollection<string>>(), Arg.Any<CancellationToken>()).Returns(new QBittorrentTorrentsResult(true, []));
        factory.QBittorrent.GetTorrentsAsync(Arg.Any<CancellationToken>()).Returns(syncAnswered ? answer : failure, syncAnswered ? failure : answer);

        Assert.Equal(status, (await factory.CreateApiClient().PostAsync("/api/v1/queue/refresh", null)).StatusCode);
    }

    [Fact]
    public async Task Refresh_RunsTheSync_AndAnswersTheQueue()
    {
        QBittorrentConfigured();
        // Other tests of the class may have left a taken-over torrent in the queue, which the sync looks up by its hash.
        factory.QBittorrent.GetTorrentsByHashAsync(Arg.Any<IReadOnlyCollection<string>>(), Arg.Any<CancellationToken>()).Returns(new QBittorrentTorrentsResult(true, []));
        factory.QBittorrent.GetTorrentsAsync(Arg.Any<CancellationToken>()).Returns(new QBittorrentTorrentsResult(true, []));

        var queue = await (await factory.CreateApiClient().PostAsync("/api/v1/queue/refresh", null)).JsonAsync();

        Assert.Equal(JsonValueKind.Array, queue.GetProperty("items").ValueKind);
        // The sync asked qBittorrent for its torrents, then the queue read asked for live progress.
        await factory.QBittorrent.Received(2).GetTorrentsAsync(Arg.Any<CancellationToken>());
    }

    // ---- history ----

    [Fact]
    public async Task History_Since_And_SkipTake()
    {
        var movie = await SeedAsync(new Movie { Code = "APIH-1" });
        var since = new DateTime(2099, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        await SeedDownloadAsync(movie, "at", d => { d.RemovedFromClientAt = since; d.GrabbedAt = since.AddDays(-9); });
        await SeedDownloadAsync(movie, "after-1", d => { d.RemovedFromClientAt = since.AddSeconds(1); d.GrabbedAt = since.AddDays(-8); });
        await SeedDownloadAsync(movie, "after-2", d => { d.SortedAt = since.AddMinutes(1); d.GrabbedAt = since.AddDays(-7); });
        await SeedDownloadAsync(movie, "after-3", d => { d.SortedAt = since.AddMinutes(2); d.GrabbedAt = since.AddDays(-6); });
        var client = factory.CreateApiClient();

        var page = await (await client.GetAsync("/api/v1/history?since=2099-01-01T00:00:00Z&skip=1&take=1")).JsonAsync();

        Assert.Equal(3, page.GetProperty("total").GetInt32());
        Assert.Equal((1, 1), (page.GetProperty("skip").GetInt32(), page.GetProperty("take").GetInt32()));
        var item = Assert.Single(page.GetProperty("items").EnumerateArray());
        Assert.Equal("after-2", item.GetProperty("releaseTitle").GetString());
        Assert.EndsWith("Z", item.GetProperty("sortedAt").GetString());
    }

    [Theory]
    [InlineData("/api/v1/history?since=tomorrow")]
    [InlineData("/api/v1/history?skip=-1")]
    [InlineData("/api/v1/history?take=501")]
    [InlineData("/api/v1/history/deleted?take=0")]
    [InlineData("/api/v1/torrents?status=seeding")]
    public async Task BadQuery_Is400(string url) =>
        await (await factory.CreateApiClient().GetAsync(url)).ProblemAsync(HttpStatusCode.BadRequest);

    [Fact]
    public async Task DeletedHistory_PagesFromAnyOffset()
    {
        var baseTime = new DateTime(2098, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        foreach (var i in Enumerable.Range(1, 3))
        {
            await SeedAsync(new DeletedMovie { Code = $"APID-{i}", NormalizedCode = $"APID-{i}", CanonicalKey = $"APID{i}", DeletedAt = baseTime.AddMinutes(i), PreviousStatus = MovieStatus.Got });
        }

        var page = await (await factory.CreateApiClient().GetAsync("/api/v1/history/deleted?skip=1&take=1")).JsonAsync();

        var item = Assert.Single(page.GetProperty("items").EnumerateArray());
        Assert.Equal("APID-2", item.GetProperty("code").GetString());
        Assert.Equal("got", item.GetProperty("previousStatus").GetString());
        Assert.Equal("/movies/APID-2", item.GetProperty("webUrl").GetString());
        Assert.True(item.GetProperty("deletionId").GetInt32() > 0);
        Assert.False(item.TryGetProperty("id", out _));
    }

    // ---- client torrents and takeover ----

    private static QBittorrentTorrentDto LiveTorrent(string hash, string name, double progress, string state, long addedOn) =>
        new() { Hash = hash, Name = name, Progress = progress, State = state, Size = 100, AddedOn = addedOn, SavePath = "/downloads/server-path" };

    [Fact]
    public async Task Torrents_ListsAndFilters_WithoutServerPaths()
    {
        QBittorrentConfigured();
        factory.QBittorrent.GetAllTorrentsAsync(Arg.Any<CancellationToken>()).Returns(new QBittorrentTorrentsResult(true,
            [LiveTorrent("t1", "APIT-101 1080p", 1, "stalledUP", 1), LiveTorrent("t2", "APIT-2", 0.3, "downloading", 2)]));
        var client = factory.CreateApiClient();

        var all = await (await client.GetAsync("/api/v1/torrents")).JsonAsync();
        var finished = await (await client.GetAsync("/api/v1/torrents?status=finished&tracked=false")).JsonAsync();

        Assert.Equal(["t2", "t1"], all.GetProperty("items").EnumerateArray().Select(t => t.GetProperty("hash").GetString()));
        var only = Assert.Single(finished.GetProperty("items").EnumerateArray());
        Assert.Equal(("t1", "finished", "APIT-101"), (only.GetProperty("hash").GetString(), only.GetProperty("status").GetString(), only.GetProperty("suggestedCode").GetString()));
        Assert.DoesNotContain("server-path", all.ToString());
    }

    [Fact]
    public async Task Torrents_NotConfigured503_Unreachable502()
    {
        var client = factory.CreateApiClient();

        await (await client.GetAsync("/api/v1/torrents")).ProblemAsync(HttpStatusCode.ServiceUnavailable);

        QBittorrentConfigured();
        await (await client.GetAsync("/api/v1/torrents")).ProblemAsync(HttpStatusCode.BadGateway);
    }

    [Fact]
    public async Task Takeover_AFuzzyCode_LinksTheTrackedMovie_WithoutAddingAnother()
    {
        var movie = await SeedAsync(new Movie { Code = "APIFZ-1" });
        QBittorrentConfigured();
        factory.QBittorrent.GetTorrentsByHashAsync(Arg.Any<IReadOnlyCollection<string>>(), Arg.Any<CancellationToken>())
            .Returns(new QBittorrentTorrentsResult(true, [LiveTorrent("apifz1hash", "APIFZ-001.mp4", 1, "stalledUP", 1)]));
        var client = factory.CreateApiClient();

        var item = await (await client.PostAsync("/api/v1/torrents/apifz1hash/takeover", Body(new { code = "apifz-001" }))).JsonAsync();
        var again = await (await client.PostAsync("/api/v1/torrents/apifz1hash/takeover", Body(new { code = "APIFZ-1" }))).JsonAsync();

        Assert.Equal(movie.Id, item.GetProperty("movieId").GetInt32());
        Assert.True(item.GetProperty("addedOutsideJavbuddy").GetBoolean());
        Assert.Equal(item.GetProperty("id").GetInt32(), again.GetProperty("id").GetInt32());
        Assert.Equal(1, await ReadAsync(db => db.Movies.CountAsync(m => m.Code.StartsWith("APIFZ"))));
        await factory.QBittorrent.DidNotReceiveWithAnyArgs().DeleteTorrentAsync(default!, default, default);
        await factory.QBittorrent.DidNotReceiveWithAnyArgs().AddMagnetAsync(default!, default!, default);
    }

    [Fact]
    public async Task Takeover_SaysWhetherTheMovieWasAdded()
    {
        QBittorrentConfigured();
        factory.QBittorrent.GetTorrentsByHashAsync(Arg.Any<IReadOnlyCollection<string>>(), Arg.Any<CancellationToken>())
            .Returns(new QBittorrentTorrentsResult(true, [LiveTorrent("apiaddhash", "APIADD-101.mp4", 1, "stalledUP", 1)]));
        factory.Javinizer.ScrapeAsync("APIADD-101", Arg.Any<CancellationToken>()).Returns(new JavinizerScrapeResult(true, new MovieViewDto { Id = "APIADD-101", Title = "Scraped" }, null));
        var client = factory.CreateApiClient();

        var item = await (await client.PostAsync("/api/v1/torrents/apiaddhash/takeover", Body(new { code = "apiadd00101" }))).JsonAsync();
        var again = await (await client.PostAsync("/api/v1/torrents/apiaddhash/takeover", Body(new { code = "APIADD-101" }))).JsonAsync();

        Assert.Equal(("APIADD-101", true, false), (item.GetProperty("movieCode").GetString(), item.GetProperty("added").GetBoolean(), again.GetProperty("added").GetBoolean()));
        Assert.All([item, again], i => Assert.Equal(JsonValueKind.Null, i.GetProperty("sortedAt").ValueKind));
        Assert.All([item, again], i => Assert.False(i.TryGetProperty("warning", out _)));
        // The same values as in the queue, which also says whether a finished download can be sorted.
        var queued = (await (await client.GetAsync("/api/v1/queue")).JsonAsync()).GetProperty("items").EnumerateArray().Single(i => i.GetProperty("hash").GetString() == "apiaddhash");
        Assert.All(queued.EnumerateObject().Where(f => f.Name is not ("sortState" or "sortQuestions")), field => Assert.Equal(field.Value.GetRawText(), item.GetProperty(field.Name).GetRawText()));
    }

    [Fact]
    public async Task Takeover_ASortedTorrent_AnswersItsDownload_AndNamesItsMovieWhenTheCodeIsAnothers()
    {
        var movie = await SeedAsync(new Movie { Code = "APISRT-101", Status = MovieStatus.Got });
        var row = await SeedDownloadAsync(movie, "sorted", d =>
        {
            d.Hash = "apisrthash";
            d.Status = TorrentDownloadStatus.Seeding;
            d.SortedAt = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        });
        QBittorrentConfigured();
        factory.QBittorrent.GetTorrentsByHashAsync(Arg.Any<IReadOnlyCollection<string>>(), Arg.Any<CancellationToken>())
            .Returns(new QBittorrentTorrentsResult(true, [LiveTorrent("apisrthash", "APISRT-101.mp4", 1, "stalledUP", 1)]));
        var client = factory.CreateApiClient();

        var same = await (await client.PostAsync("/api/v1/torrents/apisrthash/takeover", Body(new { code = "apisrt00101" }))).JsonAsync();
        var other = await (await client.PostAsync("/api/v1/torrents/apisrthash/takeover", Body(new { code = "APISRT-102" }))).JsonAsync();

        Assert.All([same, other], i => Assert.Equal((row.Id, movie.Id, false), (i.GetProperty("id").GetInt32(), i.GetProperty("movieId").GetInt32(), i.GetProperty("added").GetBoolean())));
        Assert.Equal("2026-01-01T00:00:00Z", same.GetProperty("sortedAt").GetString());
        Assert.False(same.TryGetProperty("warning", out _));
        Assert.Equal("The torrent already follows a download of APISRT-101, not of APISRT-102. Nothing was changed.", other.GetProperty("warning").GetString());
        Assert.False(await ReadAsync(db => db.Movies.AnyAsync(m => m.Code == "APISRT-102")));
    }

    [Fact]
    public async Task Takeover_ATrackedMovieWithAnUnusualCode_LinksIt()
    {
        var movie = await SeedAsync(new Movie { Code = "API UNUSUAL TAKEOVER" });
        QBittorrentConfigured();
        factory.QBittorrent.GetTorrentsByHashAsync(Arg.Any<IReadOnlyCollection<string>>(), Arg.Any<CancellationToken>())
            .Returns(new QBittorrentTorrentsResult(true, [LiveTorrent("apiunusualhash", "A video", 1, "stalledUP", 1)]));

        var item = await (await factory.CreateApiClient().PostAsync("/api/v1/torrents/apiunusualhash/takeover", Body(new { code = "api unusual takeover" }))).JsonAsync();

        Assert.Equal(movie.Id, item.GetProperty("movieId").GetInt32());
    }

    [Fact]
    public async Task Takeover_Failures_AreTheirStatuses()
    {
        await SeedAsync(new Movie { Code = "APITO-2" });
        var client = factory.CreateApiClient();
        var url = "/api/v1/torrents/apito2hash/takeover";

        await (await client.PostAsync(url, Body(new { code = "APITO-2" }))).ProblemAsync(HttpStatusCode.ServiceUnavailable);

        QBittorrentConfigured();
        await (await client.PostAsync(url, Body(new { code = " " }))).ProblemAsync(HttpStatusCode.BadRequest);
        await (await client.PostAsync(url, Body(new { code = "hello world" }))).ProblemAsync(HttpStatusCode.BadRequest);
        await (await client.PostAsync(url, Body(new { code = "APITO-2" }))).ProblemAsync(HttpStatusCode.BadGateway);

        factory.QBittorrent.GetTorrentsByHashAsync(Arg.Any<IReadOnlyCollection<string>>(), Arg.Any<CancellationToken>())
            .Returns(new QBittorrentTorrentsResult(true, []));
        await (await client.PostAsync(url, Body(new { code = "APITO-2" }))).ProblemAsync(HttpStatusCode.NotFound);

        factory.QBittorrent.GetTorrentsByHashAsync(Arg.Any<IReadOnlyCollection<string>>(), Arg.Any<CancellationToken>())
            .Returns(new QBittorrentTorrentsResult(true, [LiveTorrent("apito2hash", "APITO-2", 0.4, "downloading", 1)]));
        await (await client.PostAsync(url, Body(new { code = "APITO-2" }))).ProblemAsync(HttpStatusCode.UnprocessableEntity);
    }
}
