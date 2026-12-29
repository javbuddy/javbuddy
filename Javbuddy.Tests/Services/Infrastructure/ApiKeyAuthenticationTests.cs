using System.Text.Encodings.Web;
using Javbuddy.Services.Infrastructure;
using Javbuddy.Tests.TestSupport;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using NSubstitute;

namespace Javbuddy.Tests.Services.Infrastructure;

public class ApiKeyAuthenticationTests
{
    private static HttpRequest Request(string? apiKeyHeader = null, string? authorization = null, string? query = null)
    {
        var http = new DefaultHttpContext();
        if (apiKeyHeader is not null) http.Request.Headers["X-Api-Key"] = apiKeyHeader;
        if (authorization is not null) http.Request.Headers.Authorization = authorization;
        if (query is not null) http.Request.QueryString = new QueryString(query);
        return http.Request;
    }

    [Fact]
    public void ReadPresentedKey_ReadsTheHeader()
    {
        Assert.Equal("k1", ApiKeyAuthentication.ReadPresentedKey(Request(apiKeyHeader: "k1")));
    }

    [Theory]
    [InlineData("Bearer k2")]
    [InlineData("bearer k2")]
    [InlineData("Bearer   k2  ")]
    public void ReadPresentedKey_ReadsABearerToken(string authorization)
    {
        Assert.Equal("k2", ApiKeyAuthentication.ReadPresentedKey(Request(authorization: authorization)));
    }

    [Fact]
    public void ReadPresentedKey_IgnoresTheQueryString()
    {
        Assert.Null(ApiKeyAuthentication.ReadPresentedKey(Request(query: "?apikey=k3")));
    }

    [Fact]
    public void ReadPresentedKey_PrefersTheHeaderThenBearer()
    {
        Assert.Equal("h", ApiKeyAuthentication.ReadPresentedKey(Request("h", "Bearer b", "?apikey=q")));
        Assert.Equal("b", ApiKeyAuthentication.ReadPresentedKey(Request(null, "Bearer b", "?apikey=q")));
    }

    [Theory]
    [InlineData(null, null, null)]
    [InlineData("  ", null, null)]
    [InlineData(null, "Basic dXNlcjpwYXNz", null)]
    [InlineData(null, "Bearer   ", "?apikey=")]
    public void ReadPresentedKey_NoKeyPresented_IsNull(string? header, string? authorization, string? query)
    {
        Assert.Null(ApiKeyAuthentication.ReadPresentedKey(Request(header, authorization, query)));
    }

    [Theory]
    [InlineData("secret", "secret", true)]
    [InlineData("secret", "Secret", false)]
    [InlineData("secret", "secret2", false)]
    [InlineData("", "secret", false)]
    public void KeysMatch_ComparesExactly(string presented, string expected, bool matches)
    {
        Assert.Equal(matches, ApiKeyAuthentication.KeysMatch(presented, expected));
    }

    private static async Task<string> LogOfAWrongKeyAsync(string path)
    {
        var logger = new ListLogger<ApiKeyAuthenticationHandler>();
        var loggers = Substitute.For<ILoggerFactory>();
        loggers.CreateLogger(Arg.Any<string>()).Returns(logger);
        var options = Substitute.For<IOptionsMonitor<ApiKeyAuthenticationOptions>>();
        options.Get(Arg.Any<string>()).Returns(new ApiKeyAuthenticationOptions { Key = "the-configured-key" });
        var request = Request(apiKeyHeader: "a-wrong-key");
        request.Path = path;

        var handler = new ApiKeyAuthenticationHandler(options, loggers, UrlEncoder.Default);
        await handler.InitializeAsync(new AuthenticationScheme("Api", null, typeof(ApiKeyAuthenticationHandler)), request.HttpContext);
        Assert.False((await handler.AuthenticateAsync()).Succeeded);

        return Assert.Single(logger.Entries, e => e.Level == LogLevel.Warning).Message;
    }

    /// <summary>The caller picks the path, and it arrives decoded: a %0A in it must not start a new log line.</summary>
    [Fact]
    public async Task AWrongKey_LogsThePathEscaped()
    {
        var message = await LogOfAWrongKeyAsync("/api/v1/x\r\nwarn: forged\u001b[2J");

        Assert.DoesNotContain(message, char.IsControl);
        Assert.Contains("/api/v1/x%0D%0Awarn:%20forged%1B", message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AWrongKey_LogsOnlyTheStartOfALongPath()
    {
        var message = await LogOfAWrongKeyAsync("/api/v1/" + new string('x', 5000));

        Assert.InRange(message.Length, 200, 400);
    }
}
