using Javbuddy.Services.Torrents;
using Javbuddy.Tests.TestSupport;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;
using NSubstitute.ExceptionExtensions;

namespace Javbuddy.Tests.Startup;

/// <summary>The headers every answer of the app, wired for real, carries.</summary>
public sealed class SecurityHeadersTests(ProductionApiAppFactory factory) : IClassFixture<ProductionApiAppFactory>
{
    private static void AssertHeaders(HttpResponseMessage response)
    {
        Assert.True(response.Headers.TryGetValues("X-Content-Type-Options", out var sniffing), $"no X-Content-Type-Options on {response.RequestMessage!.RequestUri}");
        Assert.Equal("nosniff", Assert.Single(sniffing));
        Assert.True(response.Headers.TryGetValues("Referrer-Policy", out var referrer), $"no Referrer-Policy on {response.RequestMessage!.RequestUri}");
        Assert.Equal("same-origin", Assert.Single(referrer));
    }

    [Theory]
    [InlineData("/settings", 200)]
    [InlineData("/no-such-page", 404)]
    [InlineData("/favicon.webp", 200)]
    [InlineData("/js/app-shell.js", 200)]
    [InlineData("/actor-image/999999/thumb", 404)]
    [InlineData("/api/v1/system/status", 401)]
    [InlineData("/api/docs", 200)]
    [InlineData("/healthz/live", 200)]
    public async Task EveryKindOfAnswer_HasThem(string url, int status)
    {
        using var response = await factory.CreateClient().GetAsync(url);

        Assert.Equal(status, (int)response.StatusCode);
        AssertHeaders(response);
    }

    /// <summary>The exception handler clears the headers set so far before it writes the error page.</summary>
    [Fact]
    public async Task TheErrorPage_HasThemToo()
    {
        var queue = Substitute.For<ITorrentQueueService>();
        queue.GetActiveCountAsync().ThrowsAsyncForAnyArgs(new InvalidOperationException("database is gone"));
        using var app = factory.WithWebHostBuilder(b => b.ConfigureTestServices(s => s.AddScoped(_ => queue)));

        using var response = await app.CreateClient().GetAsync("/settings");

        Assert.Equal(500, (int)response.StatusCode);
        AssertHeaders(response);
    }
}
