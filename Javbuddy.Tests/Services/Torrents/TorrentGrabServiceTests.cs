using System.Diagnostics;
using Javbuddy.Models;
using Javbuddy.Services.Infrastructure;
using Javbuddy.Services.Metrics;
using Javbuddy.Services.Prowlarr;
using Javbuddy.Services.QBittorrent;
using Javbuddy.Services.Torrents;
using Javbuddy.Startup;
using Javbuddy.Tests.TestSupport;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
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
            gate ?? new DatabaseMaintenanceGate());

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
            .Returns(new QBittorrentAddResult(true, null));

        var movie = new Movie { Code = "ABC-123" };
        await using (var db = await factory.CreateDbContextAsync())
        {
            db.Movies.Add(movie);
            await db.SaveChangesAsync();
        }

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
                return new QBittorrentAddResult(true, null);
            });
        var movie = new Movie { Code = "ABC-124" };
        await using (var db = await factory.CreateDbContextAsync())
        {
            db.Movies.Add(movie);
            await db.SaveChangesAsync();
        }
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
        services.AddJavbuddyHttpClients(new ConfigurationBuilder().Build());
        services.AddHttpClient("NoRedirect").ConfigurePrimaryHttpMessageHandler(() => handler);
        services.AddHttpClient("logged").ConfigurePrimaryHttpMessageHandler(() => handler);
        await using var provider = services.BuildServiceProvider();
        var clients = provider.GetRequiredService<IHttpClientFactory>();
        using var metrics = TestServices.JavbuddyMetrics();
        using var factory = new TestDbContextFactory();
        var service = new TorrentGrabService(Substitute.For<IQBittorrentClient>(), clients, factory, TestServices.TorrentChangeNotifier(), metrics, new DatabaseMaintenanceGate());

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
        services.AddJavbuddyHttpClients(new ConfigurationBuilder().Build());
        await using var provider = services.BuildServiceProvider();
        var clients = provider.GetRequiredService<IHttpClientFactory>();
        using var metrics = TestServices.JavbuddyMetrics();
        using var factory = new TestDbContextFactory();
        var service = new TorrentGrabService(Substitute.For<IQBittorrentClient>(), clients, factory, TestServices.TorrentChangeNotifier(), metrics, new DatabaseMaintenanceGate());

        // Nothing listens on port 1; the span is made, with its URL, before the connection is refused.
        var result = await service.GrabAsync(new Movie { Code = "ABC-126" },
            new ReleaseResourceDto { DownloadUrl = "http://127.0.0.1:1/download/passkey-secret/1.torrent", Title = "Release" });

        Assert.False(result.Success);
        Assert.Contains("127.0.0.1:1", result.ErrorMessage);
        Assert.DoesNotContain("secret", result.ErrorMessage);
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
