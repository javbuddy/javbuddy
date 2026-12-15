using Javbuddy.Services.Infrastructure;
using Microsoft.AspNetCore.Http;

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
    public void ReadPresentedKey_ReadsTheQueryParameter()
    {
        Assert.Equal("k3", ApiKeyAuthentication.ReadPresentedKey(Request(query: "?apikey=k3")));
    }

    [Fact]
    public void ReadPresentedKey_PrefersTheHeaderThenBearerThenQuery()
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
}
