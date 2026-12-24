using System.Text.Json;
using System.Text.Json.Nodes;
using Javbuddy.Startup;
using Javbuddy.Tests.TestSupport;
using ModelContextProtocol;
using ModelContextProtocol.Client;

namespace Javbuddy.Tests.Startup;

/// <summary>Holds /api/v1 and the MCP tools to the contract in docs/compatibility.md: a route, parameter, field, tool or
/// argument that is renamed, removed or retyped fails here. How to accept an intended change is in the failure message
/// and in CONTRIBUTING.md, "Contract snapshots".</summary>
public sealed class ContractSnapshotTests(ApiAppFactory factory, McpAllowDestructiveEndpointsTests.AllowDestructiveAppFactory destructiveFactory)
    : IClassFixture<ApiAppFactory>, IClassFixture<McpAllowDestructiveEndpointsTests.AllowDestructiveAppFactory>
{
    [Fact]
    public async Task OpenApiDocument_IsTheCommittedOne()
    {
        var document = JsonNode.Parse(await factory.CreateClient().GetStringAsync("/api/v1/openapi.json"))!;

        // Not the server's address, which is the one the request came in on, nor the document's own version and title.
        ContractSnapshot.Verify("openapi.json", new JsonObject
        {
            ["paths"] = document["paths"]!.DeepClone(),
            ["components"] = document["components"]!.DeepClone(),
        });
    }

    [Fact]
    public async Task McpTools_AreTheCommittedOnes()
    {
        var tools = await ToolsAsync(factory);
        var withDestructive = await ToolsAsync(destructiveFactory);

        // Apart, because moving a tool from one to the other is a breaking change too.
        ContractSnapshot.Verify("mcp-tools.json", new JsonObject
        {
            ["tools"] = new JsonObject(tools),
            ["destructiveTools"] = new JsonObject(withDestructive.ExceptBy(tools.Select(t => t.Key), t => t.Key)),
        });
    }

    /// <summary>The tools as the server lists them, by name. Every one has an output schema, which the SDK derives from
    /// the result type with the options the result is written with, so it pins the result's fields.</summary>
    private static async Task<List<KeyValuePair<string, JsonNode?>>> ToolsAsync(ApiAppFactory app)
    {
        var transport = new HttpClientTransport(
            new HttpClientTransportOptions
            {
                Endpoint = new Uri(app.Server.BaseAddress, McpEndpoints.Route),
                TransportMode = HttpTransportMode.StreamableHttp,
                AdditionalHeaders = new Dictionary<string, string> { ["X-Api-Key"] = ApiAppFactory.Key },
            },
            app.CreateClient(),
            loggerFactory: null,
            ownsHttpClient: true);
        await using var client = await McpClient.CreateAsync(transport, cancellationToken: CancellationToken.None);
        var tools = await client.ListToolsAsync(cancellationToken: CancellationToken.None);
        Assert.All(tools, tool => Assert.True(tool.ProtocolTool.OutputSchema is not null, $"{tool.Name} has no output schema, so nothing pins its result fields."));
        return [.. tools.Select(tool => KeyValuePair.Create(tool.Name, JsonSerializer.SerializeToNode(tool.ProtocolTool, McpJsonUtilities.DefaultOptions)))];
    }
}
