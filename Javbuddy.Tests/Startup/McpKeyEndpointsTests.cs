using System.Net;
using System.Net.Http.Headers;
using System.Text;
using Javbuddy.Startup;
using Javbuddy.Tests.TestSupport;
using Microsoft.AspNetCore.Hosting;

namespace Javbuddy.Tests.Startup;

/// <summary>Which key opens which endpoint once <c>Mcp__Key</c> is set: <c>/mcp</c> takes only the MCP key, and
/// <c>/api/v1</c> never takes it, so a client holding just the MCP key can't reach the REST routes MCP withholds
/// (such as deleting a movie's folder). With <c>Mcp__Key</c> unset, <c>/mcp</c> takes <c>Api__Key</c> as before
/// (covered by McpEndpointsTests).</summary>
public static class McpKeyRequests
{
    public const string McpKey = "test-mcp-key";

    public static HttpRequestMessage Initialize(string? key, bool bearer = false)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, McpEndpoints.Route)
        {
            Content = new StringContent(
                """{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-06-18","capabilities":{},"clientInfo":{"name":"key-test","version":"1"}}}""",
                Encoding.UTF8, "application/json"),
        };
        request.Headers.Accept.ParseAdd("application/json, text/event-stream");
        AddKey(request, key, bearer);
        return request;
    }

    public static HttpRequestMessage RestGet(string? key, bool bearer = false)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, "/api/v1/system/tasks");
        AddKey(request, key, bearer);
        return request;
    }

    private static void AddKey(HttpRequestMessage request, string? key, bool bearer)
    {
        if (key is null) return;
        if (bearer) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
        else request.Headers.Add("X-Api-Key", key);
    }

    public static async Task AssertStatusAsync(HttpStatusCode expected, HttpResponseMessage response)
    {
        var body = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == expected, $"expected {(int)expected}, got {(int)response.StatusCode}: {body}");
        if (expected == HttpStatusCode.Unauthorized)
        {
            Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        }
    }
}

/// <summary>Both <c>Api__Key</c> and a different <c>Mcp__Key</c> set.</summary>
public sealed class McpKeyEndpointsTests(McpKeyEndpointsTests.McpKeyAppFactory factory) : IClassFixture<McpKeyEndpointsTests.McpKeyAppFactory>
{
    public sealed class McpKeyAppFactory : ApiAppFactory
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            base.ConfigureWebHost(builder);
            builder.UseSetting("Mcp:Key", McpKeyRequests.McpKey);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task McpKey_OpensMcp(bool bearer) =>
        await McpKeyRequests.AssertStatusAsync(HttpStatusCode.OK,
            await factory.CreateClient().SendAsync(McpKeyRequests.Initialize(McpKeyRequests.McpKey, bearer)));

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task McpKey_IsRefusedByTheRestApi(bool bearer) =>
        await McpKeyRequests.AssertStatusAsync(HttpStatusCode.Unauthorized,
            await factory.CreateClient().SendAsync(McpKeyRequests.RestGet(McpKeyRequests.McpKey, bearer)));

    [Fact]
    public async Task McpKey_CantDeleteAMoviesFolderThroughTheRestApi()
    {
        var request = new HttpRequestMessage(HttpMethod.Delete, "/api/v1/movies/1?deleteFiles=true");
        request.Headers.Add("X-Api-Key", McpKeyRequests.McpKey);

        await McpKeyRequests.AssertStatusAsync(HttpStatusCode.Unauthorized, await factory.CreateClient().SendAsync(request));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ApiKey_IsRefusedByMcp_OnceMcpKeyIsSet(bool bearer) =>
        await McpKeyRequests.AssertStatusAsync(HttpStatusCode.Unauthorized,
            await factory.CreateClient().SendAsync(McpKeyRequests.Initialize(ApiAppFactory.Key, bearer)));

    [Fact]
    public async Task ApiKey_StillOpensTheRestApi() =>
        await McpKeyRequests.AssertStatusAsync(HttpStatusCode.OK,
            await factory.CreateClient().SendAsync(McpKeyRequests.RestGet(ApiAppFactory.Key)));

    [Fact]
    public async Task NoKey_Is401_OnBoth()
    {
        var client = factory.CreateClient();

        await McpKeyRequests.AssertStatusAsync(HttpStatusCode.Unauthorized, await client.SendAsync(McpKeyRequests.Initialize(null)));
        await McpKeyRequests.AssertStatusAsync(HttpStatusCode.Unauthorized, await client.SendAsync(McpKeyRequests.RestGet(null)));
    }
}

/// <summary>Only <c>Mcp__Key</c> set, no <c>Api__Key</c>: the MCP server runs on its own and the REST API stays
/// off.</summary>
public sealed class McpKeyOnlyEndpointsTests(McpKeyOnlyEndpointsTests.McpKeyOnlyAppFactory factory) : IClassFixture<McpKeyOnlyEndpointsTests.McpKeyOnlyAppFactory>
{
    public sealed class McpKeyOnlyAppFactory : ApiAppFactory
    {
        protected override string ConfiguredKey => "";

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            base.ConfigureWebHost(builder);
            builder.UseSetting("Mcp:Key", McpKeyRequests.McpKey);
        }
    }

    [Fact]
    public async Task McpKey_OpensMcp() =>
        await McpKeyRequests.AssertStatusAsync(HttpStatusCode.OK,
            await factory.CreateClient().SendAsync(McpKeyRequests.Initialize(McpKeyRequests.McpKey)));

    [Fact]
    public async Task WrongKey_Is401() =>
        await McpKeyRequests.AssertStatusAsync(HttpStatusCode.Unauthorized,
            await factory.CreateClient().SendAsync(McpKeyRequests.Initialize("wrong-key")));

    [Fact]
    public async Task RestApi_StaysOff()
    {
        var response = await factory.CreateClient().SendAsync(McpKeyRequests.RestGet(McpKeyRequests.McpKey));

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }
}
