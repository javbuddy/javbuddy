using System.Diagnostics;
using System.Net;
using Javbuddy.Models;
using Javbuddy.Services.Common;
using Javbuddy.Services.Infrastructure;
using Javbuddy.Services.Metrics;
using Javbuddy.Services.Prowlarr;
using Javbuddy.Services.QBittorrent;
using Javbuddy.Services.Torrents;
using Javbuddy.Startup;
using Javbuddy.Tests.TestSupport;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using OpenTelemetry;
using OpenTelemetry.Trace;

namespace Javbuddy.Tests.Services.Torrents;

public class TorrentGrabServiceTests
{
    private static TorrentGrabService CreateService(TestDbContextFactory factory, JavbuddyMetrics metrics, IQBittorrentClient? qBittorrentClient = null, DatabaseMaintenanceGate? gate = null) =>
        new(
            qBittorrentClient ?? Substitute.For<IQBittorrentClient>(),
            new FakeHttpClientFactory(FakeHttpMessageHandler.ReturningStatus(System.Net.HttpStatusCode.NotFound)),
            factory,
            TestServices.TorrentChangeNotifier(),
            metrics,
            gate ?? new DatabaseMaintenanceGate(),
            NullLogger<TorrentGrabService>.Instance);

    [Fact]
    public async Task GrabAsync_MovieHasNoCode_RecordsFailureOutcome()
    {
        using var metrics = TestServices.JavbuddyMetrics();
        using var recorder = new MetricsRecorder(metrics);
        using var factory = new TestDbContextFactory();

        var result = await CreateService(factory, metrics).GrabAsync(new Movie(), new ReleaseResourceDto());

        Assert.False(result.Success);
        var grab = Assert.Single(recorder.Measurements, m => m.InstrumentName == "javbuddy_torrent_grabs_total");
        Assert.Equal("failed", grab.Tags["outcome"]);
    }

    [Fact]
    public async Task GrabAsync_MagnetAccepted_RecordsSuccessOutcome()
    {
        using var metrics = TestServices.JavbuddyMetrics();
        using var recorder = new MetricsRecorder(metrics);
        using var factory = new TestDbContextFactory();
        var qBittorrentClient = Substitute.For<IQBittorrentClient>();
        qBittorrentClient.AddMagnetAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(new OperationResult(true, null));

        var movie = new Movie { Code = "ABC-123" };
        await factory.AddAsync(movie);

        var release = new ReleaseResourceDto { MagnetUrl = "magnet:?xt=urn:btih:abc", Title = "Some Release", Indexer = "TestIndexer", Size = 1234 };

        var result = await CreateService(factory, metrics, qBittorrentClient).GrabAsync(movie, release);

        Assert.True(result.Success);
        var grab = Assert.Single(recorder.Measurements, m => m.InstrumentName == "javbuddy_torrent_grabs_total");
        Assert.Equal("succeeded", grab.Tags["outcome"]);
        await using var db = await factory.CreateDbContextAsync();
        Assert.Equal((await db.TorrentDownloads.SingleAsync()).Id, Assert.IsType<TorrentGrabbed>(result).DownloadId);
    }

    [Fact]
    public async Task GrabAsync_CallerCancelsOnceQBittorrentAcceptedTheTorrent_StillTracksIt()
    {
        using var metrics = TestServices.JavbuddyMetrics();
        using var factory = new TestDbContextFactory();
        using var cts = new CancellationTokenSource();
        var qBittorrentClient = Substitute.For<IQBittorrentClient>();
        qBittorrentClient.AddMagnetAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(_ =>
            {
                cts.Cancel(); // the client aborts right after qBittorrent took the torrent
                return new OperationResult(true, null);
            });
        var movie = new Movie { Code = "ABC-124" };
        await factory.AddAsync(movie);
        var release = new ReleaseResourceDto { MagnetUrl = "magnet:?xt=urn:btih:def", Title = "Release", Indexer = "Idx", Size = 1 };

        var result = await CreateService(factory, metrics, qBittorrentClient).GrabAsync(movie, release, cts.Token);

        Assert.True(result.Success);
        await using var read = await factory.CreateDbContextAsync();
        Assert.Equal(1, read.TorrentDownloads.Count(t => t.MovieId == movie.Id));
    }

    /// <summary>Through the app's own HttpClient registration: a Prowlarr link has its API key in the query, and a private
    /// tracker it redirects to can have the user's passkey in the path.</summary>
    [Fact]
    public async Task GrabAsync_LogsNoSecretOfTheReleaseLinkOrItsRedirect()
    {
        var logs = new CapturingLoggerProvider();
        var handler = new FakeHttpMessageHandler((request, _) =>
        {
            if (request.RequestUri!.Host != "prowlarr.test") return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.NotFound));
            var redirect = new HttpResponseMessage(System.Net.HttpStatusCode.Found);
            redirect.Headers.Location = new Uri("https://tracker.test/download/passkey-secret/1.torrent");
            return Task.FromResult(redirect);
        });
        var services = new ServiceCollection();
        services.AddLogging(logging => logging.SetMinimumLevel(LogLevel.Trace).AddProvider(logs));
        services.AddJavbuddyHttpClients();
        services.AddHttpClient("NoRedirect").ConfigurePrimaryHttpMessageHandler(() => handler);
        services.AddHttpClient("logged").ConfigurePrimaryHttpMessageHandler(() => handler);
        await using var provider = services.BuildServiceProvider();
        var clients = provider.GetRequiredService<IHttpClientFactory>();
        using var metrics = TestServices.JavbuddyMetrics();
        using var factory = new TestDbContextFactory();
        var service = new TorrentGrabService(Substitute.For<IQBittorrentClient>(), clients, factory, TestServices.TorrentChangeNotifier(), metrics, new DatabaseMaintenanceGate(), NullLogger<TorrentGrabService>.Instance);

        var result = await service.GrabAsync(new Movie { Code = "ABC-125" },
            new ReleaseResourceDto { DownloadUrl = "http://prowlarr.test/1/download?apikey=key-secret", Title = "Release" });

        Assert.Equal("https://tracker.test/download/passkey-secret/1.torrent", handler.LastRequest!.RequestUri!.AbsoluteUri);
        Assert.False(result.Success);
        Assert.DoesNotContain("secret", result.ErrorMessage);
        Assert.DoesNotContain(logs.Messages, m => m.Contains("secret", StringComparison.Ordinal));
        // The provider does capture what HttpClient logs.
        using var other = await clients.CreateClient("logged").GetAsync("https://other.test/logged");
        Assert.Contains(logs.Messages, m => m.Contains("other.test/logged", StringComparison.Ordinal));
    }

    /// <summary>A trace keeps a URL's path too, masking only its query.</summary>
    [Fact]
    public async Task GrabAsync_KeepsTheLinkOutOfTraces()
    {
        var spans = new SpanCollector();
        using var tracing = Sdk.CreateTracerProviderBuilder().AddHttpClientInstrumentation().AddProcessor(spans).Build();
        var services = new ServiceCollection();
        services.AddJavbuddyHttpClients();
        await using var provider = services.BuildServiceProvider();
        var clients = provider.GetRequiredService<IHttpClientFactory>();
        using var metrics = TestServices.JavbuddyMetrics();
        using var factory = new TestDbContextFactory();
        var service = new TorrentGrabService(Substitute.For<IQBittorrentClient>(), clients, factory, TestServices.TorrentChangeNotifier(), metrics, new DatabaseMaintenanceGate(), NullLogger<TorrentGrabService>.Instance);

        // Nothing listens on port 1; the span is made, with its URL, before the connection is refused.
        var result = await service.GrabAsync(new Movie { Code = "ABC-126" },
            new ReleaseResourceDto { DownloadUrl = "http://127.0.0.1:1/download/passkey-secret/1.torrent", Title = "Release" });

        // The connection was tried, and the answer doesn't say where to.
        Assert.Equal("Could not reach the indexer.", result.ErrorMessage);
        Assert.DoesNotContain(spans.Urls, url => url.Contains("passkey-secret", StringComparison.Ordinal));
        // Other requests are still traced.
        await Assert.ThrowsAsync<HttpRequestException>(() => clients.CreateClient().GetAsync("http://127.0.0.1:1/traced-after-a-grab"));
        Assert.Contains(spans.Urls, url => url.Contains("traced-after-a-grab", StringComparison.Ordinal));
    }

    private sealed class SpanCollector : BaseProcessor<Activity>
    {
        public System.Collections.Concurrent.ConcurrentQueue<string> Urls { get; } = new();

        public override void OnEnd(Activity data) => Urls.Enqueue(data.GetTagItem("url.full") as string ?? "");
    }

    private sealed class CapturingLoggerProvider : ILoggerProvider, ILogger
    {
        public System.Collections.Concurrent.ConcurrentQueue<string> Messages { get; } = new();

        public ILogger CreateLogger(string categoryName) => this;

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull
        {
            Messages.Enqueue(state.ToString() ?? "");
            return null;
        }

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            Messages.Enqueue($"{formatter(state, exception)} {exception}");

        public void Dispose()
        {
        }
    }

    private static async Task<OperationResult> GrabLinkAsync(string url, HttpMessageHandler handler, IQBittorrentClient? qBittorrentClient = null) =>
        (await GrabReleaseAsync(new ReleaseResourceDto { Title = "r", DownloadUrl = url }, new FakeHttpClientFactory(handler), qBittorrentClient)).Result;

    /// <summary>Also returns the saved download, if there is one.</summary>
    private static async Task<(OperationResult Result, TorrentDownload? Saved)> GrabReleaseAsync(ReleaseResourceDto release, IHttpClientFactory clients, IQBittorrentClient? qBittorrentClient = null)
    {
        using var metrics = TestServices.JavbuddyMetrics();
        using var factory = new TestDbContextFactory();
        var movie = await factory.AddAsync(new Movie { Code = "ABC-127" });
        var service = new TorrentGrabService(
            qBittorrentClient ?? Substitute.For<IQBittorrentClient>(),
            clients,
            factory,
            TestServices.TorrentChangeNotifier(),
            metrics,
            new DatabaseMaintenanceGate(),
            NullLogger<TorrentGrabService>.Instance);
        var result = await service.GrabAsync(movie, release);
        await using var db = await factory.CreateDbContextAsync();
        var saved = await db.TorrentDownloads.AsNoTracking().SingleOrDefaultAsync();
        Assert.Equal(result.Success ? movie.Id : null, saved?.MovieId);
        return (result, saved);
    }

    private static IQBittorrentClient AcceptingQBittorrent()
    {
        var client = Substitute.For<IQBittorrentClient>();
        client.AddMagnetAsync(default!, default!, default).ReturnsForAnyArgs(OperationResult.Ok());
        client.AddTorrentFileAsync(default!, default!, default!, default).ReturnsForAnyArgs(OperationResult.Ok());
        return client;
    }

    private static HttpResponseMessage RedirectTo(string location)
    {
        var response = new HttpResponseMessage(System.Net.HttpStatusCode.MovedPermanently);
        response.Headers.TryAddWithoutValidation("Location", location);
        return response;
    }

    /// <summary>What Prowlarr does for an indexer without .torrent files: its own http link in both fields, which redirects to
    /// the magnet.</summary>
    [Fact]
    public async Task GrabAsync_ALinkThatRedirectsToAMagnet_AddsThatMagnetUnchanged_AndTracksIt()
    {
        // The raw space shows a magnet that was escaped again.
        const string magnet = "magnet:?xt=urn:btih:ABCDEF0123456789ABCDEF0123456789ABCDEF01&dn=Demo Release&tr=udp%3A%2F%2Ftracker.test%3A80%2Fannounce";
        const string link = "http://prowlarr.test/3/download?apikey=k&link=x";
        var handler = new FakeHttpMessageHandler((_, _) => Task.FromResult(RedirectTo(magnet)));
        var qBittorrentClient = AcceptingQBittorrent();

        var (result, saved) = await GrabReleaseAsync(
            new ReleaseResourceDto { MagnetUrl = link, DownloadUrl = link, Title = "Demo Release", Indexer = "Idx", Size = 1234 }, new FakeHttpClientFactory(handler), qBittorrentClient);

        Assert.True(result.Success, result.ErrorMessage);
        Assert.Equal(link, handler.LastRequest!.RequestUri!.AbsoluteUri);
        await qBittorrentClient.Received(1).AddMagnetAsync("ABC-127", magnet, Arg.Any<CancellationToken>());
        Assert.Single(qBittorrentClient.ReceivedCalls());
        Assert.Equal(("ABC-127", "Demo Release", "Idx", 1234L, TorrentDownloadStatus.Queued, null),
            (saved!.MovieCode, saved.ReleaseTitle, saved.Indexer, saved.Size, saved.Status, saved.Hash));
    }

    [Theory]
    [InlineData("attachment; filename=\"from header.torrent\"", "from header.torrent")]
    [InlineData("attachment; filename=plain.torrent; filename*=UTF-8''%E4%BE%8B.torrent", "\u4F8B.torrent")]
    [InlineData(null, "Demo_Release.torrent")]
    public async Task GrabAsync_ATorrentFile_IsUploadedWithItsName(string? contentDisposition, string expectedName)
    {
        byte[] file = [0x64, 0x00, 0xFF, 0x65];
        var handler = new FakeHttpMessageHandler((_, _) =>
        {
            var content = new ByteArrayContent(file);
            if (contentDisposition is not null) content.Headers.TryAddWithoutValidation("Content-Disposition", contentDisposition);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = content });
        });
        var qBittorrentClient = AcceptingQBittorrent();

        var (result, _) = await GrabReleaseAsync(
            new ReleaseResourceDto { DownloadUrl = "http://indexer.test/1", Title = "Demo/Release" }, new FakeHttpClientFactory(handler), qBittorrentClient);

        Assert.True(result.Success, result.ErrorMessage);
        await qBittorrentClient.Received(1).AddTorrentFileAsync("ABC-127", expectedName, Arg.Is<byte[]>(b => b.SequenceEqual(file)), Arg.Any<CancellationToken>());
        Assert.Single(qBittorrentClient.ReceivedCalls());
    }

    [Theory]
    [InlineData(4, true)]
    [InlineData(5, false)]
    public async Task GrabAsync_FollowsRelativeRedirects_ButNotEndlessly(int redirects, bool success)
    {
        var requested = new List<string>();
        var handler = new FakeHttpMessageHandler((request, _) =>
        {
            requested.Add(request.RequestUri!.AbsoluteUri);
            return Task.FromResult(requested.Count <= redirects
                ? RedirectTo($"/hop/{requested.Count}")
                : new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent([1]) });
        });
        var qBittorrentClient = AcceptingQBittorrent();

        var result = await GrabLinkAsync("http://indexer.test/dl/r.torrent", handler, qBittorrentClient);

        Assert.Equal(["http://indexer.test/dl/r.torrent", .. Enumerable.Range(1, 4).Select(i => $"http://indexer.test/hop/{i}")], requested);
        if (success) Assert.IsType<TorrentGrabbed>(result);
        else Assert.Equal(OperationResult.IntegrationFailure("Too many redirects while resolving the download URL."), result);
        Assert.Equal(success ? 1 : 0, qBittorrentClient.ReceivedCalls().Count());
    }

    /// <summary>Only how a cancelled download is reported when the caller didn't cancel it. That the grab's own time limit
    /// cancels it isn't tested: the limit runs on the real clock.</summary>
    [Fact]
    public async Task GrabAsync_DownloadCancelledButNotByTheCaller_CountsAsATimeout()
    {
        var result = await GrabLinkAsync("http://indexer.test/r.torrent", FakeHttpMessageHandler.Throwing(new TaskCanceledException()));

        Assert.Equal(OperationResult.IntegrationFailure("Timed out downloading the .torrent file from the indexer."), result);
    }

    // TOR-10 (#625): each of these escaped as an exception. The real handler, since it is what refuses a scheme; none of
    // the links reaches the network.
    [Theory]
    [InlineData("ftp://indexer.test/r.torrent")]
    [InlineData("/download/r.torrent")]
    [InlineData("download/r.torrent")]
    [InlineData("http://")]
    public async Task GrabAsync_ALinkThatCantBeFetched_IsRefused(string url)
    {
        using var handler = new SocketsHttpHandler();

        var result = await GrabLinkAsync(url, handler);

        Assert.Equal(new OperationResult(false, TorrentGrabService.UnusableLinkMessage), result);
    }

    [Fact]
    public async Task GrabAsync_TheConnectionCutWhileTheFileIsRead_IsAnIntegrationFailure()
    {
        var result = await GrabLinkAsync("http://indexer.test/r.torrent", new FakeHttpMessageHandler((_, _) =>
            Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = new StreamContent(new CutOffStream()) })));

        Assert.False(result.Success);
        Assert.True(result.IsIntegrationFailure);
        Assert.DoesNotContain("cut off", result.ErrorMessage);
    }

    private sealed class CutOffStream : MemoryStream
    {
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
            throw new IOException("cut off");
    }

    // API-3 (#625): only what is wrong with the release itself is a refusal.
    [Theory]
    [InlineData(System.Net.HttpStatusCode.NotFound, false)]
    [InlineData(System.Net.HttpStatusCode.Gone, false)]
    [InlineData(System.Net.HttpStatusCode.Unauthorized, true)]
    [InlineData(System.Net.HttpStatusCode.TooManyRequests, true)]
    [InlineData(System.Net.HttpStatusCode.ServiceUnavailable, true)]
    public async Task GrabAsync_TheIndexerAnswersAnError_SaysWhetherItMayWorkLater(System.Net.HttpStatusCode status, bool integrationFailure)
    {
        var result = await GrabLinkAsync("http://indexer.test/r.torrent", FakeHttpMessageHandler.ReturningStatus(status));

        Assert.False(result.Success);
        Assert.Equal(integrationFailure, result.IsIntegrationFailure);
    }

    [Fact]
    public async Task GrabAsync_TheIndexerCantBeReached_IsAnIntegrationFailure()
    {
        var result = await GrabLinkAsync("http://indexer.test/r.torrent", FakeHttpMessageHandler.Throwing(new HttpRequestException("Connection refused (indexer.test:80)")));

        Assert.Equal(OperationResult.IntegrationFailure("Could not reach the indexer."), result);
    }

    [Fact]
    public async Task GrabAsync_AFileOverTheSizeLimit_IsRefused()
    {
        var result = await GrabLinkAsync("http://indexer.test/r.torrent", new FakeHttpMessageHandler((_, _) =>
            Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = new ByteArrayContent(new byte[(10 * 1024 * 1024) + 1]) })));

        Assert.False(result.Success);
        Assert.False(result.IsIntegrationFailure);
        Assert.Contains("10 MB", result.ErrorMessage);
    }

    [Fact]
    public async Task GrabAsync_QBittorrentFails_PassesItsKindOfFailureOn()
    {
        var qBittorrentClient = Substitute.For<IQBittorrentClient>();
        qBittorrentClient.AddTorrentFileAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<byte[]>(), Arg.Any<CancellationToken>())
            .Returns(OperationResult.IntegrationFailure("Request to qBittorrent timed out."));

        var result = await GrabLinkAsync("http://indexer.test/r.torrent", FakeHttpMessageHandler.ReturningStatus(System.Net.HttpStatusCode.OK, "d4:infoe"), qBittorrentClient);

        Assert.Equal(OperationResult.IntegrationFailure("Request to qBittorrent timed out."), result);
    }

    [Theory]
    [InlineData("http://indexer.test/r.torrent", false)]
    [InlineData("magnet:?xt=urn:btih:abc", true)]
    public async Task GrabAsync_Cancelled_SaysWhetherQBittorrentWasAsked(string url, bool asked)
    {
        using var metrics = TestServices.JavbuddyMetrics();
        using var factory = new TestDbContextFactory();
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        var qBittorrentClient = Substitute.For<IQBittorrentClient>();
        qBittorrentClient.AddMagnetAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromCanceled<OperationResult>(cts.Token));
        var download = new FakeHttpMessageHandler((_, ct) => Task.FromCanceled<HttpResponseMessage>(ct));
        var service = new TorrentGrabService(qBittorrentClient, new FakeHttpClientFactory(download), factory, TestServices.TorrentChangeNotifier(), metrics, new DatabaseMaintenanceGate(), NullLogger<TorrentGrabService>.Instance);
        var sending = false;

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => service.GrabAsync(new Movie { Code = "ABC-128" }, new ReleaseResourceDto { DownloadUrl = url }, cts.Token, () => sending = true));

        Assert.Equal(asked, sending);
    }

    [Fact]
    public async Task GrabAsync_DuringDatabaseMaintenance_IsRefusedBeforeQBittorrentGetsTheTorrent()
    {
        using var metrics = TestServices.JavbuddyMetrics();
        using var factory = new TestDbContextFactory();
        var qBittorrentClient = Substitute.For<IQBittorrentClient>();
        var gate = new DatabaseMaintenanceGate();
        using var vacuum = await gate.EnterExclusiveAsync();

        await Assert.ThrowsAsync<DatabaseMaintenanceException>(() => CreateService(factory, metrics, qBittorrentClient, gate)
            .GrabAsync(new Movie { Code = "ABC-126" }, new ReleaseResourceDto { MagnetUrl = "magnet:?xt=urn:btih:abc" }));

        Assert.Empty(qBittorrentClient.ReceivedCalls());
    }
}
