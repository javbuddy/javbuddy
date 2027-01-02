using System.Net;
using Javbuddy.Startup;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;

namespace Javbuddy.Tests.TestSupport;

/// <summary>The app wired for real, with the connection's remote address taken from <see cref="RemoteHeader"/> (TestServer
/// has none), for tests of what a trusted proxy and anybody else can forward.</summary>
public sealed class ProxiedAppFactory(string? knownProxies = null, bool frameworkFlag = false) : ApiAppFactory
{
    public const string RemoteHeader = "X-Test-Remote";

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        base.ConfigureWebHost(builder);
        if (knownProxies is not null) builder.UseSetting("ForwardedHeaders:KnownProxies", knownProxies);
        // What ASPNETCORE_FORWARDEDHEADERS_ENABLED=true sets.
        if (frameworkFlag) builder.UseSetting(ForwardedHeadersSetup.FrameworkEnabledKey, "true");
        // First, so the address is in place before the framework's own forwarded-headers startup filter runs.
        builder.ConfigureServices(services => services.Insert(0, ServiceDescriptor.Transient<IStartupFilter, RemoteAddressFilter>()));
    }

    private sealed class RemoteAddressFilter : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Use((context, nextMiddleware) =>
            {
                if (context.Request.Headers.TryGetValue(RemoteHeader, out var remote))
                    context.Connection.RemoteIpAddress = IPAddress.Parse(remote.ToString());
                return nextMiddleware();
            });
            next(app);
        };
    }
}
