using Javbuddy.Services.R18Dev;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;

namespace Javbuddy.Tests.TestSupport;

/// <summary><see cref="ApiAppFactory"/> with the r18.dev catalog reads (<see cref="IR18DevReleaseBrowseService"/>) and the
/// actor filmography (<see cref="IActorFilmographyService"/>) replaced by substitutes, since the test host has no r18.dev
/// dump. Tests set what they return; the rest of the app is real.</summary>
public sealed class FakeCatalogApiAppFactory : ApiAppFactory
{
    public IR18DevReleaseBrowseService Browse { get; } = Substitute.For<IR18DevReleaseBrowseService>();

    public IActorFilmographyService Filmography { get; } = Substitute.For<IActorFilmographyService>();

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        base.ConfigureWebHost(builder);
        builder.ConfigureTestServices(services =>
        {
            services.AddScoped(_ => Browse);
            services.AddScoped(_ => Filmography);
        });
    }
}
