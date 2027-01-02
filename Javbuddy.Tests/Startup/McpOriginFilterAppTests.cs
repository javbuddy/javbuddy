using System.Net;
using System.Text;
using System.Text.Json;
using Javbuddy.Data;
using Javbuddy.Startup;
using Javbuddy.Tests.TestSupport;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Javbuddy.Tests.Startup;

/// <summary>Which <c>Origin</c> headers <c>/mcp</c> answers to, on the app wired for real: none and Javbuddy's own address. Every
/// request here calls a tool that adds a tag, so a refused one can be checked to have changed nothing.</summary>
public sealed class McpOriginFilterAppTests(McpOriginFilterAppTests.OriginAppFixture fixture) : IClassFixture<McpOriginFilterAppTests.OriginAppFixture>
{
    private const string Proxy = "172.18.0.2";
    private const string Outsider = "8.8.8.8";

    public sealed class OriginAppFixture : IDisposable
    {
        public ProxiedAppFactory App { get; } = new();

        public void Dispose() => App.Dispose();
    }

    private static HttpRequestMessage Call(
        string tag, string[]? origins, string host = "localhost", string? key = ApiAppFactory.Key,
        string? remote = null, string? forwardedProto = null, string? forwardedHost = null)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, McpEndpoints.Route)
        {
            Content = new StringContent(
                JsonSerializer.Serialize(new { jsonrpc = "2.0", id = 1, method = "tools/call", @params = new { name = "create_tag", arguments = new { name = tag } } }),
                Encoding.UTF8, "application/json"),
        };
        request.Headers.Host = host;
        request.Headers.Accept.ParseAdd("application/json, text/event-stream");
        request.Headers.Add("MCP-Protocol-Version", "2025-06-18");
        if (key is not null) request.Headers.Add("X-Api-Key", key);
        if (origins is not null) Assert.True(request.Headers.TryAddWithoutValidation("Origin", origins));
        if (remote is not null) request.Headers.Add(ProxiedAppFactory.RemoteHeader, remote);
        if (forwardedProto is not null) request.Headers.Add("X-Forwarded-Proto", forwardedProto);
        if (forwardedHost is not null) request.Headers.Add("X-Forwarded-Host", forwardedHost);
        return request;
    }

    private static string NewTag() => $"Origin {Guid.NewGuid():N}";

    private async Task<bool> TagExistsAsync(string tag)
    {
        await using var db = await fixture.App.Services.GetRequiredService<IDbContextFactory<AppDbContext>>().CreateDbContextAsync();
        return await db.Tags.AnyAsync(t => t.Name == tag);
    }

    private async Task AssertAnsweredAsync(string tag, HttpRequestMessage request)
    {
        using var response = await fixture.App.CreateClient().SendAsync(request);

        Assert.True(response.StatusCode == HttpStatusCode.OK, $"{(int)response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
        Assert.True(await TagExistsAsync(tag));
    }

    private async Task<string> AssertRefusedAsync(string tag, HttpRequestMessage request)
    {
        using var response = await fixture.App.CreateClient().SendAsync(request);
        var body = await response.Content.ReadAsStringAsync();

        Assert.True(response.StatusCode == HttpStatusCode.Forbidden, $"{(int)response.StatusCode}: {body}");
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        Assert.False(response.Headers.Contains("Access-Control-Allow-Origin"));
        Assert.Equal(("nosniff", "same-origin"), (response.Headers.GetValues("X-Content-Type-Options").Single(), response.Headers.GetValues("Referrer-Policy").Single()));
        Assert.False(await TagExistsAsync(tag));
        using var problem = JsonDocument.Parse(body);
        Assert.Equal(403, problem.RootElement.GetProperty("status").GetInt32());
        return problem.RootElement.GetProperty("detail").GetString()!;
    }

    [Fact]
    public async Task WithoutTheHeader_TheToolRuns()
    {
        var tag = NewTag();

        await AssertAnsweredAsync(tag, Call(tag, origins: null));
    }

    [Theory]
    [InlineData("localhost", "http://localhost")]
    [InlineData("localhost", "http://localhost:80")]
    [InlineData("localhost:80", "http://localhost")]
    [InlineData("localhost:8080", "http://localhost:8080")]
    [InlineData("NAS.local:8080", "HTTP://nas.LOCAL:8080")]
    [InlineData("192.168.1.10:8080", "http://192.168.1.10:8080")]
    [InlineData("[::1]:8080", "http://[::1]:8080")]
    [InlineData("[fd00:0:0::5]", "http://[FD00::5]:80")]
    public async Task ThePageOnTheOwnAddress_IsAnswered(string host, string origin)
    {
        var tag = NewTag();

        await AssertAnsweredAsync(tag, Call(tag, [origin], host));
    }

    [Theory]
    // Another site, also one that only looks like the own one.
    [InlineData("localhost:8080", "https://other-site.example")]
    [InlineData("localhost:8080", "http://localhost.other-site.example:8080")]
    [InlineData("nas.local", "http://nas.local.")]
    [InlineData("[::1]:8080", "http://[::2]:8080")]
    // Another port or scheme.
    [InlineData("localhost:8080", "http://localhost")]
    [InlineData("localhost:8080", "http://localhost:8081")]
    [InlineData("localhost", "http://localhost:443")]
    [InlineData("localhost", "https://localhost")]
    [InlineData("localhost", "https://localhost:80")]
    // Not an address as a browser sends it.
    [InlineData("localhost", "null")]
    [InlineData("localhost", "localhost")]
    [InlineData("localhost", "//localhost")]
    [InlineData("localhost", "http://")]
    [InlineData("localhost", "http://localhost/")]
    [InlineData("localhost", "http://localhost/mcp")]
    [InlineData("localhost", "http://localhost?x")]
    [InlineData("localhost", "http://localhost:")]
    [InlineData("localhost", "http://localhost:080")]
    [InlineData("localhost", "http://localhost:99999")]
    [InlineData("localhost", "http://localhost@other-site.example")]
    [InlineData("localhost", "http://user@localhost")]
    [InlineData("localhost", "http://localhost http://localhost")]
    [InlineData("localhost", "http://localhost, http://localhost")]
    [InlineData("localhost", "http:\\\\localhost")]
    [InlineData("localhost", "ftp://localhost")]
    [InlineData("localhost", "app://localhost")]
    [InlineData("[::1]", "http://::1")]
    [InlineData("[::1]", "http://[:::1]")]
    [InlineData("localhost", "<script>alert(1)</script>")]
    public async Task AnyOtherOrigin_IsRefused_AndNoToolRuns(string host, string origin)
    {
        var tag = NewTag();

        var detail = await AssertRefusedAsync(tag, Call(tag, [origin], host));

        // The same text for all, which says what to do and repeats nothing of the header.
        Assert.Contains("Use a client that doesn't send it", detail);
        Assert.Contains("X-Forwarded-Proto", detail);
        Assert.DoesNotContain("other-site", detail);
        Assert.DoesNotContain("script", detail);
    }

    /// <summary>HttpClient leaves an empty header out, Kestrel passes it on.</summary>
    [Fact]
    public async Task AnEmptyHeader_IsRefused()
    {
        async Task<int> SendAsync(bool withHeader)
        {
            var context = await fixture.App.Server.SendAsync(context =>
            {
                context.Request.Method = HttpMethods.Post;
                context.Request.Path = McpEndpoints.Route;
                context.Request.Headers.Host = "localhost";
                context.Request.Headers["X-Api-Key"] = ApiAppFactory.Key;
                if (withHeader) context.Request.Headers.Origin = "";
            });
            return context.Response.StatusCode;
        }

        Assert.Equal(StatusCodes.Status403Forbidden, await SendAsync(withHeader: true));
        Assert.NotEqual(StatusCodes.Status403Forbidden, await SendAsync(withHeader: false));
    }

    [Fact]
    public async Task TheHeaderTwice_IsRefused_EvenWithTheOwnAddress()
    {
        var tag = NewTag();

        await AssertRefusedAsync(tag, Call(tag, ["http://localhost", "http://localhost"]));
        await AssertRefusedAsync(tag, Call(tag, ["http://localhost", "https://other-site.example"]));
    }

    [Theory]
    [InlineData("jav.example.com", "https://jav.example.com")]
    [InlineData("jav.example.com", "https://jav.example.com:443")]
    [InlineData("jav.example.com:443", "https://jav.example.com")]
    [InlineData("jav.example.com:8443", "https://jav.example.com:8443")]
    // An international name, as browsers and proxies send it.
    [InlineData("xn--bcher-kva.example", "https://xn--bcher-kva.example")]
    public async Task BehindATrustedProxy_TheForwardedAddressIsTheOwnOne(string forwardedHost, string origin)
    {
        var tag = NewTag();

        await AssertAnsweredAsync(tag, Call(tag, [origin], remote: Proxy, forwardedProto: "https", forwardedHost: forwardedHost));
    }

    [Theory]
    [InlineData("https://other-site.example")]
    [InlineData("http://jav.example.com")]
    [InlineData("https://jav.example.com:8443")]
    // The address the proxy connects to isn't the one that was opened.
    [InlineData("http://localhost")]
    public async Task BehindATrustedProxy_AnyOtherOrigin_IsRefused(string origin)
    {
        var tag = NewTag();

        await AssertRefusedAsync(tag, Call(tag, [origin], remote: Proxy, forwardedProto: "https", forwardedHost: "jav.example.com"));
    }

    [Fact]
    public async Task ForwardedHeadersFromAnUntrustedSender_DontHelp()
    {
        var tag = NewTag();

        await AssertRefusedAsync(tag, Call(tag, ["https://jav.example.com"], remote: Outsider, forwardedProto: "https", forwardedHost: "jav.example.com"));

        // The address it really came in on still counts.
        await AssertAnsweredAsync(tag, Call(tag, ["http://localhost"], remote: Outsider, forwardedProto: "https", forwardedHost: "jav.example.com"));
    }

    /// <summary>The page is on https, but Javbuddy only sees the proxy's http request.</summary>
    [Fact]
    public async Task AProxyThatDoesntSendTheScheme_MakesTheOwnAddressAnotherOne()
    {
        var tag = NewTag();

        var detail = await AssertRefusedAsync(tag, Call(tag, ["https://nas.local"], host: "nas.local", remote: Proxy));

        Assert.Contains("X-Forwarded-Proto", detail);
    }

    [Fact]
    public async Task TheAnswerToAnotherSite_DoesntDependOnTheKey()
    {
        var tag = NewTag();
        string[] other = ["https://other-site.example"];

        var right = await AssertRefusedAsync(tag, Call(tag, other));

        Assert.Equal(right, await AssertRefusedAsync(tag, Call(tag, other, key: "wrong-key")));
        Assert.Equal(right, await AssertRefusedAsync(tag, Call(tag, other, key: null)));
        // Without the header, and from the own address, a wrong key is a 401 as before.
        foreach (var origins in new string[]?[] { null, ["http://localhost"] })
        {
            using var response = await fixture.App.CreateClient().SendAsync(Call(tag, origins, key: "wrong-key"));
            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        }
    }

    [Theory]
    [InlineData("GET", "/mcp")]
    [InlineData("DELETE", "/mcp")]
    [InlineData("OPTIONS", "/mcp")]
    [InlineData("POST", "/MCP/")]
    public async Task EveryMethod_IsCheckedOnMcp(string method, string path)
    {
        async Task<HttpResponseMessage> SendAsync(string? origin)
        {
            var request = new HttpRequestMessage(new HttpMethod(method), path);
            request.Headers.Add("X-Api-Key", ApiAppFactory.Key);
            if (origin is not null) request.Headers.Add("Origin", origin);
            return await fixture.App.CreateClient().SendAsync(request);
        }

        using var other = await SendAsync("https://other-site.example");
        using var none = await SendAsync(null);
        using var own = await SendAsync("http://localhost");

        Assert.Equal(HttpStatusCode.Forbidden, other.StatusCode);
        Assert.NotEqual(HttpStatusCode.Forbidden, none.StatusCode);
        Assert.Equal(none.StatusCode, own.StatusCode);
    }

    [Theory]
    [InlineData("/api/v1/system/tasks")]
    [InlineData("/system/status")]
    [InlineData("/healthz/live")]
    [InlineData("/mcpx", HttpStatusCode.NotFound)]
    public async Task EverythingElse_AnswersAsBefore(string path, HttpStatusCode expected = HttpStatusCode.OK)
    {
        foreach (var origin in new[] { "https://other-site.example", "null" })
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, path);
            request.Headers.Add("X-Api-Key", ApiAppFactory.Key);
            request.Headers.Add("Origin", origin);
            using var response = await fixture.App.CreateClient().SendAsync(request);

            Assert.Equal(expected, response.StatusCode);
        }
    }

    [Fact]
    public async Task AWriteOverTheApi_AnswersAsBefore()
    {
        var tag = NewTag();
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/tags")
        {
            Content = new StringContent(JsonSerializer.Serialize(new { name = tag }), Encoding.UTF8, "application/json"),
        };
        request.Headers.Add("X-Api-Key", ApiAppFactory.Key);
        request.Headers.Add("Origin", "https://other-site.example");

        using var response = await fixture.App.CreateClient().SendAsync(request);

        Assert.True(response.IsSuccessStatusCode, $"{(int)response.StatusCode}");
        Assert.True(await TagExistsAsync(tag));
    }

    private sealed class LoggingAppFactory(bool mcpEnabled = true) : ApiAppFactory
    {
        private readonly FilterLoggerProvider provider = new();

        public IEnumerable<string> Messages => provider.Logger.Entries.Select(entry => entry.Message);

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            base.ConfigureWebHost(builder);
            if (!mcpEnabled) builder.UseSetting("Mcp:Enabled", "false");
            builder.ConfigureServices(services => services.AddSingleton<ILoggerProvider>(provider));
        }
    }

    /// <summary>Keeps only what the filter and the key check log.</summary>
    private sealed class FilterLoggerProvider : ILoggerProvider
    {
        private readonly ListLogger<McpOriginFilterAppTests> others = new();

        public ListLogger<McpOriginFilterAppTests> Logger { get; } = new();

        public ILogger CreateLogger(string categoryName) =>
            categoryName.EndsWith(nameof(McpOriginFilter), StringComparison.Ordinal) || categoryName.EndsWith("ApiKeyAuthenticationHandler", StringComparison.Ordinal) ? Logger : others;

        public void Dispose() { }
    }

    [Fact]
    public async Task Refusals_AreLoggedOncePerOriginAndOwnAddress_UpToALimit_WithoutRepeatingGarbage()
    {
        await using var app = new LoggingAppFactory();
        var client = app.CreateClient();
        async Task RefuseAsync(string origin, string host = "localhost")
        {
            using var response = await client.SendAsync(Call(NewTag(), [origin], host, key: "wrong-key"));
            Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        }

        await RefuseAsync("https://other-site.example");
        await RefuseAsync("https://OTHER-site.example:443");
        await RefuseAsync("garbage one");
        await RefuseAsync("garbage two");

        Assert.Equal(2, app.Messages.Count());
        Assert.Contains("https://other-site.example:443", app.Messages.First());
        Assert.Contains("asked on http://localhost:80,", app.Messages.First());
        Assert.DoesNotContain(app.Messages, message => message.Contains("garbage", StringComparison.Ordinal));

        // The same origin, but Javbuddy is asked on another address, as after a change to the proxy.
        await RefuseAsync("https://other-site.example", "nas.local");
        await RefuseAsync("https://other-site.example", "nas.local");

        Assert.Equal(3, app.Messages.Count());
        Assert.Contains("asked on http://nas.local:80,", app.Messages.Last());

        for (var i = 0; i < McpOriginFilter.MaxLoggedRefusals + 5; i++) await RefuseAsync($"https://site{i}.example");

        // One line each, and one that says there won't be more.
        Assert.Equal(McpOriginFilter.MaxLoggedRefusals + 1, app.Messages.Count());
    }

    [Fact]
    public async Task WithMcpOff_ItIsStillA404()
    {
        await using var app = new LoggingAppFactory(mcpEnabled: false);

        using var response = await app.CreateClient().SendAsync(Call(NewTag(), ["https://other-site.example"]));

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }
}
