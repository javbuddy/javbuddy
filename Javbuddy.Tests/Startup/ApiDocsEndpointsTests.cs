using System.Net;
using Javbuddy.Tests.TestSupport;

namespace Javbuddy.Tests.Startup;

/// <summary>The Scalar reference page at /api/docs: it loads without a key, and it's configured without Scalar's own
/// services (no developer toolbar with its deploy promotion, no telemetry, no AI agent or MCP integration).</summary>
public sealed class ApiDocsEndpointsTests(ApiAppFactory factory) : IClassFixture<ApiAppFactory>
{
    [Fact]
    public async Task DocsPage_TurnsOffScalarsOwnServices()
    {
        var response = await factory.CreateClient().GetAsync("/api/docs/");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var html = await response.Content.ReadAsStringAsync();
        Assert.Contains("\"showDeveloperTools\":\"never\"", html);
        Assert.Contains("\"telemetry\":false", html);
        Assert.Contains("\"agent\":{\"disabled\":true}", html);
        Assert.Contains("\"mcp\":{\"disabled\":true}", html);
    }
}
