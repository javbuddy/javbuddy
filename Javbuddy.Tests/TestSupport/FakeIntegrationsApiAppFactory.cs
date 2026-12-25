using Javbuddy.Services.ActorEnrichment;
using Javbuddy.Services.Common;
using Javbuddy.Services.Javinizer;
using Javbuddy.Services.Nfo;
using Javbuddy.Services.Prowlarr;
using Javbuddy.Services.QBittorrent;
using Javbuddy.Services.Tasks;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using NSubstitute;
using NSubstitute.ClearExtensions;

namespace Javbuddy.Tests.TestSupport;

/// <summary><see cref="ApiAppFactory"/> with the javinizer-go client (<see cref="IJavinizerClient"/>), the .nfo
/// service (<see cref="INfoSyncService"/>), actor enrichment (<see cref="IActorEnrichmentService"/>), and the Prowlarr
/// and qBittorrent clients (<see cref="IProwlarrClient"/>, <see cref="IQBittorrentClient"/>) replaced by substitutes,
/// for the API routes that go through them: a scrape to return or fail, a bulk .nfo push that can be held running, an
/// actor refresh's outcome, a release search, and qBittorrent's torrents, adds and removals. Tests set what they
/// return; the rest of the app is real, and nothing reaches a real javinizer-go, Prowlarr, qBittorrent or .nfo file.
/// Prowlarr and qBittorrent start out not configured (no base URL), and every qBittorrent read fails until a test says
/// otherwise, so a qBittorrent sync run by a test (POST /queue/refresh) skips rather than reconciling against an empty
/// list. The once-a-minute task scheduler is off, so no sync runs on its own mid-test.</summary>
public class FakeIntegrationsApiAppFactory : ApiAppFactory
{
    public IJavinizerClient Javinizer { get; } = Substitute.For<IJavinizerClient>();

    public INfoSyncService NfoSync { get; } = Substitute.For<INfoSyncService>();

    public IActorEnrichmentService ActorEnrichment { get; } = Substitute.For<IActorEnrichmentService>();

    public IProwlarrClient Prowlarr { get; } = Substitute.For<IProwlarrClient>();

    public IQBittorrentClient QBittorrent { get; } = Substitute.For<IQBittorrentClient>();

    public FakeIntegrationsApiAppFactory() => ResetDownloadClients();

    /// <summary>Puts the Prowlarr and qBittorrent substitutes back to their starting state: not configured, every read
    /// failing, every add and delete refused.</summary>
    public void ResetDownloadClients()
    {
        Prowlarr.ClearSubstitute();
        Prowlarr.GetBaseUrlAsync(Arg.Any<CancellationToken>()).Returns((string?)null);
        Prowlarr.GetDisabledIndexersAsync(Arg.Any<CancellationToken>()).Returns([]);
        Prowlarr.SearchAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(new ProwlarrSearchResult(false, null, "Prowlarr is not configured."));

        QBittorrent.ClearSubstitute();
        QBittorrent.GetBaseUrlAsync(Arg.Any<CancellationToken>()).Returns((string?)null);
        QBittorrent.GetTorrentsAsync(Arg.Any<CancellationToken>()).Returns(QBittorrentTorrentsResult.Failure("qBittorrent is not configured."));
        QBittorrent.GetAllTorrentsAsync(Arg.Any<CancellationToken>()).Returns(QBittorrentTorrentsResult.Failure("qBittorrent is not configured."));
        QBittorrent.GetTorrentsByHashAsync(Arg.Any<IReadOnlyCollection<string>>(), Arg.Any<CancellationToken>()).Returns(QBittorrentTorrentsResult.Failure("qBittorrent is not configured."));
        QBittorrent.AddMagnetAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(new OperationResult(false, "qBittorrent is not configured."));
        QBittorrent.DeleteTorrentAsync(Arg.Any<string>(), Arg.Any<bool>(), Arg.Any<CancellationToken>()).Returns(new QBittorrentDeleteResult(false));
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        base.ConfigureWebHost(builder);
        builder.ConfigureTestServices(services =>
        {
            services.AddScoped(_ => Javinizer);
            services.AddScoped(_ => NfoSync);
            services.AddScoped(_ => ActorEnrichment);
            services.AddScoped(_ => Prowlarr);
            services.AddScoped(_ => QBittorrent);

            var scheduler = services.Single(d => d.ServiceType == typeof(IHostedService) && d.ImplementationType == typeof(ScheduledTaskHostedService));
            services.Remove(scheduler);
        });
    }
}
