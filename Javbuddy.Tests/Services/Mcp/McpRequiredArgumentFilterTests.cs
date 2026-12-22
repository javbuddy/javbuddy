using System.Text.Json;
using Javbuddy.Services.Mcp;
using ModelContextProtocol.Protocol;

namespace Javbuddy.Tests.Services.Mcp;

public sealed class McpRequiredArgumentFilterTests
{
    private static readonly Tool Move = new()
    {
        Name = "move",
        InputSchema = JsonDocument.Parse("""
            {
              "type": "object",
              "properties": { "photoId": { "type": "integer" }, "albumId": { "type": ["integer", "null"] } },
              "required": ["photoId"]
            }
            """).RootElement,
    };

    private static readonly Tool NoArguments = new() { Name = "status", InputSchema = JsonDocument.Parse("""{"type": "object"}""").RootElement };

    private static Dictionary<string, JsonElement> Args(string json) => JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(json)!;

    [Theory]
    [InlineData("""{"photoId": 1}""")]
    [InlineData("""{"photoId": 1, "albumId": 2}""")]
    [InlineData("""{"photoId": 1, "albumId": null}""")]
    public void KnownArguments_WithTheRequiredOnes_Pass(string json) => Assert.Null(McpRequiredArgumentFilter.Check(Move, Args(json)));

    // n8n's AI Agent adds its own arguments to every call unless the schema has additionalProperties false.
    [Theory]
    [InlineData("""{"photoId": 1, "toolCallId": "x", "sessionId": "y", "action": "sendMessage", "chatInput": "z"}""")]
    [InlineData("""{"photoId": 1, "_meta": {}}""")]
    public void AnArgumentTheToolDoesntHave_IsIgnored(string json)
    {
        Assert.Null(McpRequiredArgumentFilter.Check(Move, Args(json)));
        Assert.Null(McpRequiredArgumentFilter.Check(NoArguments, Args(json)));
    }

    // Names match exactly, as the SDK binds them. What the caller sent is never repeated.
    [Theory]
    [InlineData("{}")]
    [InlineData("""{"albumId": 2}""")]
    [InlineData("""{"photoId": null}""")]
    [InlineData("""{"PhotoId": 1}""")]
    [InlineData("""{"id": 1}""")]
    public void AMissingRequiredArgument_IsNamed_WithTheOnesTheToolTakes(string json)
    {
        var error = McpRequiredArgumentFilter.Check(Move, Args(json))!;

        Assert.Equal("move requires photoId; it takes photoId, albumId.", error.Message);
        Assert.Equal(["photoId"], error.FieldErrors!.Keys);
    }

    [Fact]
    public void NoArgumentsAtAll_AreCheckedToo()
    {
        Assert.NotNull(McpRequiredArgumentFilter.Check(Move, null));
        Assert.Null(McpRequiredArgumentFilter.Check(NoArguments, null));
    }
}
