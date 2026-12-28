using System.Diagnostics;
using Javbuddy.Models;
using Javbuddy.Services.Common;
using Javbuddy.Services.Infrastructure;
using Javbuddy.Services.Metrics;
using Javbuddy.Services.Prowlarr;
using Javbuddy.Services.QBittorrent;
using Javbuddy.Services.Torrents;
using Javbuddy.Startup;
using Javbuddy.Tests.TestSupport;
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

    private static async Task<OperationResult> GrabLinkAsync(string url, HttpMessageHandler handler, IQBittorrentClient? qBittorrentClient = null)
    {
        using var metrics = TestServices.JavbuddyMetrics();
        using var factory = new TestDbContextFactory();
        var service = new TorrentGrabService(
            qBittorrentClient ?? Substitute.For<IQBittorrentClient>(),
            new FakeHttpClientFactory(handler),
            factory,
            TestServices.TorrentChangeNotifier(),
            metrics,
            new DatabaseMaintenanceGate(),
            NullLogger<TorrentGrabService>.Instance);
        return await service.GrabAsync(new Movie { Code = "ABC-127" }, new ReleaseResourceDto { Title = "r", DownloadUrl = url });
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
