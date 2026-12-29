using System.Net;
using System.Text.Json;
using Javbuddy.Startup;
using Javbuddy.Tests.TestSupport;
using Microsoft.AspNetCore.Hosting;

namespace Javbuddy.Tests.Startup;

/// <summary>Which <c>Host</c> headers the app, wired for real, answers to. A page on the internet that points its own
/// name at Javbuddy's address (DNS rebinding) must not get in.</summary>
public sealed class HostNameFilterAppTests
{
    private sealed class HostsAppFactory(string? allowedHosts = null, bool frameworkForwardedHeaders = false) : ApiAppFactory
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            base.ConfigureWebHost(builder);
            if (allowedHosts is not null) builder.UseSetting("AllowedHosts", allowedHosts);
            // What ASPNETCORE_FORWARDEDHEADERS_ENABLED=true sets.
            if (frameworkForwardedHeaders) builder.UseSetting(ForwardedHeadersSetup.FrameworkEnabledKey, "true");
        }
    }

    private static async Task<HttpResponseMessage> GetAsync(
        ApiAppFactory factory, string host, string path = "/healthz/live", string? forwardedHost = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, path);
        request.Headers.Host = host;
        if (forwardedHost is not null) request.Headers.Add("X-Forwarded-Host", forwardedHost);
        return await factory.CreateClient().SendAsync(request);
    }

    [Fact]
    public async Task ByDefault_AnInternetNameIsRefusedOnEveryRoute()
    {
        await using var factory = new HostsAppFactory();

        foreach (var path in new[]
        {
            "/", "/_blazor", "/_blazor/negotiate", "/downloads/backups/x.zip", "/stream/movies/1", "/deovr", "/metrics",
            "/healthz/live", "/healthz/ready", "/favicon.png", "/api/v1/system/status", "/mcp",
        })
        {
            using var response = await GetAsync(factory, "evil.example", path);
            Assert.True(response.StatusCode == HttpStatusCode.BadRequest, $"{path} answered {(int)response.StatusCode}");
            Assert.Contains("AllowedHosts=evil.example", await response.Content.ReadAsStringAsync());
        }
    }

    [Fact]
    public async Task ByDefault_AddressesAndLocalNamesAreAccepted()
    {
        await using var factory = new HostsAppFactory();

        foreach (var host in new[] { "localhost:8080", "127.0.0.1:8080", "192.168.1.10:8080", "[::1]:8080", "[fd00::5]", "javbuddy:8080", "nas.local", "jb.home.arpa" })
        {
            using var response = await GetAsync(factory, host);
            Assert.True(response.StatusCode == HttpStatusCode.OK, $"{host} answered {(int)response.StatusCode}");
        }
    }

    /// <summary>A rebound page may set any other header on its own requests, and its connection comes from the LAN.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AForwardedHost_DoesNotStandInForTheRealOne(bool frameworkForwardedHeaders)
    {
        await using var factory = new HostsAppFactory(frameworkForwardedHeaders: frameworkForwardedHeaders);

        using var response = await GetAsync(factory, "evil.example", forwardedHost: "localhost");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    /// <summary>nginx without <c>proxy_set_header Host</c> sends the address it connects to.</summary>
    [Fact]
    public async Task AProxyThatRewritesTheHost_NeedsNoSetting()
    {
        await using var factory = new HostsAppFactory();

        using var response = await GetAsync(factory, "127.0.0.1:8080", forwardedHost: "jav.example.com");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task AConfiguredList_AddsToTheDefault()
    {
        await using var factory = new HostsAppFactory("jav.example.com");

        // The image's health check asks 127.0.0.1 from inside the container, a Kubernetes probe the pod's address.
        foreach (var host in new[] { "jav.example.com", "JAV.example.com:443", "127.0.0.1:8080", "[::1]:8080", "10.42.0.7:8080", "javbuddy:8080", "nas.local" })
        {
            using var response = await GetAsync(factory, host);
            Assert.True(response.StatusCode == HttpStatusCode.OK, $"{host} answered {(int)response.StatusCode}");
        }
        using var refused = await GetAsync(factory, "evil.example");
        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
    }

    [Fact]
    public async Task AStar_AcceptsEveryName()
    {
        await using var factory = new HostsAppFactory("*");

        using var response = await GetAsync(factory, "anything.example");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task ARefusal_IsPlainText_AndProblemDetailsForApiClients()
    {
        await using var factory = new HostsAppFactory();

        using var page = await GetAsync(factory, "jav.example.com:8443", "/");
        Assert.Equal("text/plain", page.Content.Headers.ContentType?.MediaType);
        Assert.Equal("nosniff", page.Headers.GetValues("X-Content-Type-Options").Single());

        using var api = await GetAsync(factory, "jav.example.com:8443", "/api/v1/system/status");
        Assert.Equal("application/problem+json", api.Content.Headers.ContentType?.MediaType);
        using var problem = JsonDocument.Parse(await api.Content.ReadAsStringAsync());
        Assert.Equal(400, problem.RootElement.GetProperty("status").GetInt32());
        Assert.Contains("AllowedHosts=jav.example.com", problem.RootElement.GetProperty("detail").GetString());
    }
}
