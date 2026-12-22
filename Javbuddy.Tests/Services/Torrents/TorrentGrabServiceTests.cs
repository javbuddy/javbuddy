using Javbuddy.Models;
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

namespace Javbuddy.Tests.Services.Torrents;

public class TorrentGrabServiceTests
{
    private static TorrentGrabService CreateService(TestDbContextFactory factory, JavbuddyMetrics metrics, IQBittorrentClient? qBittorrentClient = null) =>
        new(
            qBittorrentClient ?? Substitute.For<IQBittorrentClient>(),
            new FakeHttpClientFactory(FakeHttpMessageHandler.ReturningStatus(System.Net.HttpStatusCode.NotFound)),
            factory,
            new TorrentChangeNotifier(),
            metrics);

    [Fact]
    public async Task GrabAsync_MovieHasNoCode_RecordsFailureOutcome()
    {
        using var metrics = new JavbuddyMetrics();
        using var recorder = new MetricsRecorder(metrics);
        using var factory = new TestDbContextFactory();

        var result = await CreateService(factory, metrics).GrabAsync(new Movie(), new ReleaseResourceDto());

        Assert.False(result.Success);
        var grab = Assert.Single(recorder.Measurements, m => m.InstrumentName == "javbuddy_torrent_grabs_total");
        Assert.Equal("failure", grab.Tags["outcome"]);
    }

    [Fact]
    public async Task GrabAsync_MagnetAccepted_RecordsSuccessOutcome()
    {
        using var metrics = new JavbuddyMetrics();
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
        Assert.Equal("success", grab.Tags["outcome"]);
    }

    [Fact]
    public async Task GrabAsync_CallerCancelsOnceQBittorrentAcceptedTheTorrent_StillTracksIt()
    {
        using var metrics = new JavbuddyMetrics();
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
        using var metrics = new JavbuddyMetrics();
        using var factory = new TestDbContextFactory();
        var service = new TorrentGrabService(Substitute.For<IQBittorrentClient>(), clients, factory, new TorrentChangeNotifier(), metrics);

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
}
