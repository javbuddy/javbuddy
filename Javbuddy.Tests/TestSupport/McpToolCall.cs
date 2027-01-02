using System.Text.Json;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using NSubstitute;

namespace Javbuddy.Tests.TestSupport;

/// <summary>A call of one MCP tool without a server, for testing the call-tool filters and the SDK's own binding.</summary>
internal static class McpToolCall
{
    public static RequestContext<CallToolRequestParams> Create(McpServerTool tool, string argumentsJson) =>
        new(
            Substitute.For<McpServer>(),
            new JsonRpcRequest { Method = RequestMethods.ToolsCall, Id = new RequestId(1) },
            new CallToolRequestParams { Name = tool.ProtocolTool.Name, Arguments = Arguments(argumentsJson) })
        {
            MatchedPrimitive = tool,
        };

    public static Dictionary<string, JsonElement> Arguments(string json) =>
        JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(json)!;
}
