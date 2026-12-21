using Javbuddy.Services.Infrastructure;

namespace Javbuddy.Tests.Services.Infrastructure;

public class AppUserAgentTests
{
    [Fact]
    public void TheUserAgent_CarriesTheAppVersion()
    {
        var version = typeof(AppUserAgent).Assembly.GetName().Version!;

        Assert.Equal($"{version.Major}.{version.Minor}.{version.Build}", AppUserAgent.ProductVersion);
        Assert.Equal($"Javbuddy/{AppUserAgent.ProductVersion} (+https://github.com/javbuddy/javbuddy)", AppUserAgent.Value);
        Assert.True(System.Net.Http.Headers.ProductInfoHeaderValue.TryParse(AppUserAgent.Value.Split(' ')[0], out _));
    }
}
