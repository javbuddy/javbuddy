using System.Net;
using System.Net.Http.Headers;
using Javbuddy.Services.Images;
using Javbuddy.Services.Javinizer;
using Javbuddy.Services.Prowlarr;
using Javbuddy.Services.QBittorrent;
using Javbuddy.Services.R18Dev;
using Javbuddy.Services.Tasks;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using NSubstitute;

namespace Javbuddy.Tests.TestSupport;

/// <summary><see cref="ApiAppFactory"/> with everything an MCP tool reaches outside the app replaced: javinizer-go,
/// Prowlarr, qBittorrent, the r18.dev catalog and filmography, and the download of an image from a URL (which answers a
/// PNG). The database, the .nfo service, rescan and the rest are real. The task scheduler is off.</summary>
public class McpToolsAppFactory : ApiAppFactory
{
    public IJavinizerClient Javinizer { get; } = Substitute.For<IJavinizerClient>();

    public IProwlarrClient Prowlarr { get; } = Substitute.For<IProwlarrClient>();

    public IQBittorrentClient QBittorrent { get; } = Substitute.For<IQBittorrentClient>();

    public IR18DevReleaseBrowseService Browse { get; } = Substitute.For<IR18DevReleaseBrowseService>();

    public IActorFilmographyService Filmography { get; } = Substitute.For<IActorFilmographyService>();

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        base.ConfigureWebHost(builder);
        builder.ConfigureTestServices(services =>
        {
            services.AddScoped(_ => Javinizer);
            services.AddScoped(_ => Prowlarr);
            services.AddScoped(_ => QBittorrent);
            services.AddScoped(_ => Browse);
            services.AddScoped(_ => Filmography);
            // The last primary handler wins, so this replaces the public-address guard's real connections.
            services.AddHttpClient(RemoteImageDownloader.ImportClientName)
                .ConfigurePrimaryHttpMessageHandler(() => new FakeHttpMessageHandler((_, _) => Task.FromResult(Png())));
            services.Remove(services.Single(d => d.ServiceType == typeof(IHostedService) && d.ImplementationType == typeof(ScheduledTaskHostedService)));
        });
    }

    private static HttpResponseMessage Png()
    {
        var content = new ByteArrayContent(TestImages.Png());
        content.Headers.ContentType = new MediaTypeHeaderValue("image/png");
        return new HttpResponseMessage(HttpStatusCode.OK) { Content = content };
    }
}

/// <summary><see cref="McpToolsAppFactory"/> with <c>Mcp__AllowDestructive=true</c> and <c>Mcp__AllowWatchHistory=true</c>, so
/// that every tool there is can be called, with every argument.</summary>
public sealed class McpAllToolsAppFactory : McpToolsAppFactory
{
    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        base.ConfigureWebHost(builder);
        // Without a folder to sort to, nothing is looked up.
        builder.UseSetting("Javinizer:DestinationAliases:0:Name", "Movies");
        builder.UseSetting("Javinizer:DestinationAliases:0:Path", "/nowhere/library/jav");
        builder.UseSetting("Mcp:AllowDestructive", "true");
        builder.UseSetting("Mcp:AllowWatchHistory", "true");
    }
}

/// <summary>The same settings over <see cref="FakeIntegrationsApiAppFactory"/>.</summary>
public sealed class McpAllSettingsAppFactory : FakeIntegrationsApiAppFactory
{
    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        base.ConfigureWebHost(builder);
        builder.UseSetting("Mcp:AllowDestructive", "true");
        builder.UseSetting("Mcp:AllowWatchHistory", "true");
    }
}
