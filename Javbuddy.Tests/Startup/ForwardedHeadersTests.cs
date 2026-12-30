using System.Net;
using System.Text.Json;
using Javbuddy.Startup;
using Javbuddy.Tests.TestSupport;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Javbuddy.Tests.Startup;

/// <summary>X-Forwarded-Proto/Host are believed only from a trusted proxy (loopback and private networks by default),
/// so links built from the request (the OpenAPI server) are https behind a TLS-terminating proxy, and a header from
/// any other address is ignored.</summary>
public sealed class ForwardedHeadersTests
{
    /// <summary>Runs the real middleware, configured from <paramref name="configuration"/>, for a request from
    /// <paramref name="remote"/> carrying the given headers, and returns the resulting scheme and host.</summary>
    private static async Task<(string Scheme, string Host, bool IsHttps)> RunAsync(
        IConfiguration configuration, string remote, string? proto, string? host = null)
    {
        var options = new ForwardedHeadersOptions();
        ForwardedHeadersSetup.Configure(options, configuration);
        var context = new DefaultHttpContext();
        context.Connection.RemoteIpAddress = IPAddress.Parse(remote);
        context.Request.Scheme = "http";
        context.Request.Host = new HostString("jb.lan:8080");
        if (proto is not null) context.Request.Headers["X-Forwarded-Proto"] = proto;
        if (host is not null) context.Request.Headers["X-Forwarded-Host"] = host;

        await new ForwardedHeadersMiddleware(_ => Task.CompletedTask, NullLoggerFactory.Instance, Options.Create(options)).Invoke(context);
        return (context.Request.Scheme, context.Request.Host.Value!, context.Request.IsHttps);
    }

    [Theory]
    [InlineData("127.0.0.1")]
    [InlineData("::1")]
    [InlineData("10.1.2.3")]
    [InlineData("172.18.0.2")]
    [InlineData("192.168.1.10")]
    [InlineData("fd12::5")]
    [InlineData("::ffff:172.17.0.1")]
    public async Task ByDefault_AProxyOnALoopbackOrPrivateAddress_IsBelieved(string remote)
    {
        var result = await RunAsync(TestConfig.Empty, remote, "https", "jav.example.com");

        Assert.Equal(("https", "jav.example.com", true), result);
    }

    [Theory]
    [InlineData("8.8.8.8")]
    [InlineData("172.32.0.1")]
    [InlineData("2001:db8::1")]
    public async Task ByDefault_APublicAddress_IsIgnored(string remote)
    {
        var result = await RunAsync(TestConfig.Empty, remote, "https", "evil.example");

        Assert.Equal(("http", "jb.lan:8080", false), result);
    }

    [Fact]
    public async Task ConfiguredProxies_ReplaceTheDefaults()
    {
        var config = TestConfig.Of(("ForwardedHeaders:KnownProxies", "192.168.1.5, 10.0.0.9"));

        Assert.Equal("https", (await RunAsync(config, "10.0.0.9", "https")).Scheme);
        Assert.Equal("http", (await RunAsync(config, "10.0.0.10", "https")).Scheme);
        Assert.Equal("http", (await RunAsync(config, "127.0.0.1", "https")).Scheme);
    }

    [Fact]
    public async Task ConfiguredNetworks_ReplaceTheDefaults()
    {
        var config = TestConfig.Of(("ForwardedHeaders:KnownNetworks", "100.64.0.0/10"));

        Assert.Equal("https", (await RunAsync(config, "100.100.1.1", "https")).Scheme);
        Assert.Equal("http", (await RunAsync(config, "192.168.1.1", "https")).Scheme);
    }

    [Fact]
    public async Task OnlyUnparsableEntries_FallBackToTheDefaults_NotToTrustingEveryone()
    {
        var config = TestConfig.Of(("ForwardedHeaders:KnownNetworks", "not-a-network"));

        Assert.Equal("http", (await RunAsync(config, "8.8.8.8", "https")).Scheme);
        Assert.Equal("https", (await RunAsync(config, "10.0.0.1", "https")).Scheme);
    }

    [Theory]
    [InlineData(null, true)]
    [InlineData("false", false)]
    [InlineData("true", true)]
    public void Enabled_DefaultsToOn(string? value, bool expected) =>
        Assert.Equal(expected, ForwardedHeadersSetup.IsEnabled(value is null ? TestConfig.Empty : TestConfig.Of(("ForwardedHeaders:Enabled", value))));

    /// <summary>The app wired for real, with the connection's remote address taken from a test header (TestServer has none).</summary>
    private sealed class ProxiedAppFactory(string? knownProxies = null, bool frameworkFlag = false) : ApiAppFactory
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            base.ConfigureWebHost(builder);
            if (knownProxies is not null) builder.UseSetting("ForwardedHeaders:KnownProxies", knownProxies);
            // What ASPNETCORE_FORWARDEDHEADERS_ENABLED=true sets.
            if (frameworkFlag) builder.UseSetting(ForwardedHeadersSetup.FrameworkEnabledKey, "true");
            // First, so the address is in place before the framework's own forwarded-headers startup filter runs.
            builder.ConfigureServices(services => services.Insert(0, ServiceDescriptor.Transient<IStartupFilter, RemoteAddressFilter>()));
        }
    }

    private sealed class RemoteAddressFilter : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Use((context, nextMiddleware) =>
            {
                if (context.Request.Headers.TryGetValue("X-Test-Remote", out var remote))
                    context.Connection.RemoteIpAddress = IPAddress.Parse(remote.ToString());
                return nextMiddleware();
            });
            next(app);
        };
    }

    private static async Task<string?> ServerUrlAsync(
        ApiAppFactory factory, string remote, string proto, string forwardedHost = "jav.example.com", string? forwardedFor = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/v1/openapi.json");
        request.Headers.Add("X-Test-Remote", remote);
        request.Headers.Add("X-Forwarded-Proto", proto);
        request.Headers.Add("X-Forwarded-Host", forwardedHost);
        if (forwardedFor is not null) request.Headers.Add("X-Forwarded-For", forwardedFor);
        using var response = await factory.CreateClient().SendAsync(request);
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return document.RootElement.GetProperty("servers")[0].GetProperty("url").GetString();
    }

    [Fact]
    public async Task OpenApiServer_BehindATrustedProxy_IsTheForwardedHttpsAddress()
    {
        await using var factory = new ProxiedAppFactory();

        Assert.Equal("https://jav.example.com", await ServerUrlAsync(factory, "172.18.0.2", "https"));
    }

    [Fact]
    public async Task TheStatusPagesMcpAddress_BehindATrustedProxy_IsTheForwardedHttpsAddress_AndNoKeyIsInThePage()
    {
        await using var factory = new ProxiedAppFactory();
        using var request = new HttpRequestMessage(HttpMethod.Get, "/system/status");
        request.Headers.Add("X-Test-Remote", "172.18.0.2");
        request.Headers.Add("X-Forwarded-Proto", "https");
        request.Headers.Add("X-Forwarded-Host", "jav.example.com");

        using var response = await factory.CreateClient().SendAsync(request);
        var html = await response.Content.ReadAsStringAsync();

        Assert.Contains(">https://jav.example.com/mcp</code>", html);
        Assert.DoesNotContain(ApiAppFactory.Key, html);
    }

    [Fact]
    public async Task OpenApiServer_FromAnUntrustedSource_IgnoresTheForwardedHeaders()
    {
        await using var factory = new ProxiedAppFactory();

        Assert.Equal("http://localhost", await ServerUrlAsync(factory, "8.8.8.8", "https"));
    }

    [Fact]
    public async Task OpenApiServer_WithConfiguredProxies_TrustsOnlyThose()
    {
        await using var factory = new ProxiedAppFactory(knownProxies: "10.9.9.9");

        Assert.Equal("https://jav.example.com", await ServerUrlAsync(factory, "10.9.9.9", "https"));
        Assert.Equal("http://localhost", await ServerUrlAsync(factory, "172.18.0.2", "https"));
    }

    [Fact]
    public async Task WithTheFrameworkFlag_JavbuddysTrustStillApplies_AndTheHeadersAreAppliedOnce()
    {
        await using var factory = new ProxiedAppFactory(frameworkFlag: true);

        // The flag alone would trust every address; Javbuddy's options replace that.
        Assert.Equal("http://localhost", await ServerUrlAsync(factory, "8.8.8.8", "https"));
        Assert.Equal("https://jav.example.com", await ServerUrlAsync(factory, "172.18.0.2", "https"));
        // A LAN client's own X-Forwarded-* entries, which the proxy appended to: only the proxy's hop is applied. A
        // second middleware would believe the client's entries too, since the client's address is private as well.
        Assert.Equal("https://jav.example.com", await ServerUrlAsync(
            factory, "172.18.0.2", "http, https", forwardedHost: "spoof.example, jav.example.com", forwardedFor: "8.8.4.4, 192.168.1.5"));
    }

    [Fact]
    public async Task ConfiguredProxies_BindFromIndexedEnvironmentKeys()
    {
        var config = TestConfig.Of(("ForwardedHeaders:KnownProxies:0", "10.0.0.9"), ("ForwardedHeaders:KnownProxies:1", "10.0.0.10"));

        Assert.Equal("https", (await RunAsync(config, "10.0.0.10", "https")).Scheme);
        Assert.Equal("http", (await RunAsync(config, "192.168.1.1", "https")).Scheme);
    }
}
