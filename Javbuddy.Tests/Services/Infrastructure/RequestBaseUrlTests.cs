using Javbuddy.Services.Infrastructure;

namespace Javbuddy.Tests.Services.Infrastructure;

public class RequestBaseUrlTests
{
    [Theory]
    [InlineData("http", null, "http://jb.lan:8080/app")]
    [InlineData("http", "https", "https://jb.lan:8080/app")]
    [InlineData("http", "HTTPS, http", "https://jb.lan:8080/app")]
    [InlineData("https", "http", "http://jb.lan:8080/app")]
    [InlineData("http", "", "http://jb.lan:8080/app")]
    [InlineData("http", "javascript", "http://jb.lan:8080/app")]
    public void From_UsesTheForwardedProto_WhenItIsHttpOrHttps(string scheme, string? forwardedProto, string expected) =>
        Assert.Equal(expected, RequestBaseUrl.From(scheme, "jb.lan:8080", "/app", forwardedProto));
}
