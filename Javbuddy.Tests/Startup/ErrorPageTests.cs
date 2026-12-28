using System.Net;
using Javbuddy.Services.Torrents;
using Javbuddy.Tests.TestSupport;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;
using NSubstitute.ExceptionExtensions;

namespace Javbuddy.Tests.Startup;

/// <summary>The Production error page, when what failed is the navigation menu that every other page shows.</summary>
public sealed class ErrorPageTests(ProductionApiAppFactory factory) : IClassFixture<ProductionApiAppFactory>
{
    [Fact]
    public async Task AFailingMenu_StillGetsTheErrorPage()
    {
        var queue = Substitute.For<ITorrentQueueService>();
        queue.GetActiveCountAsync().ThrowsAsyncForAnyArgs(new InvalidOperationException("database is gone"));
        using var app = factory.WithWebHostBuilder(b => b.ConfigureTestServices(s => s.AddScoped(_ => queue)));

        var response = await app.CreateClient().GetAsync("/settings");
        var html = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.Contains("Something went wrong", html);
        Assert.Contains("Request ID:", html);
        Assert.DoesNotContain("database is gone", html);
    }
}
