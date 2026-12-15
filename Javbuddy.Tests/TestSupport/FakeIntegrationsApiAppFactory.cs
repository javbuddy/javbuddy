using Javbuddy.Services.Javinizer;
using Javbuddy.Services.Nfo;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;

namespace Javbuddy.Tests.TestSupport;

/// <summary><see cref="ApiAppFactory"/> with the javinizer-go client (<see cref="IJavinizerClient"/>) and the .nfo
/// service (<see cref="INfoSyncService"/>) replaced by substitutes, for the API routes that go through them: a scrape
/// to return or fail, and a bulk .nfo push that can be held running. Tests set what they return; the rest of the app
/// is real, and nothing reaches a real javinizer-go or .nfo file.</summary>
public sealed class FakeIntegrationsApiAppFactory : ApiAppFactory
{
    public IJavinizerClient Javinizer { get; } = Substitute.For<IJavinizerClient>();

    public INfoSyncService NfoSync { get; } = Substitute.For<INfoSyncService>();

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        base.ConfigureWebHost(builder);
        builder.ConfigureTestServices(services =>
        {
            services.AddScoped(_ => Javinizer);
            services.AddScoped(_ => NfoSync);
        });
    }
}
