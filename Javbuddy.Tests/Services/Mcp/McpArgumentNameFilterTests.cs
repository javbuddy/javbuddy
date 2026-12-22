using System.Text.Json;
using Javbuddy.Services.Mcp;
using ModelContextProtocol.Protocol;

namespace Javbuddy.Tests.Services.Mcp;

public sealed class McpArgumentNameFilterTests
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
    public void KnownArguments_WithTheRequiredOnes_Pass(string json) => Assert.Null(McpArgumentNameFilter.Check(Move, Args(json)));

    // An ignored "album" would move the photo out of its album, as leaving albumId out does.
    [Theory]
    [InlineData("""{"photoId": 1, "album": 2}""", "album")]
    [InlineData("""{"id": 1}""", "id")]
    [InlineData("""{"PhotoId": 1}""", "PhotoId")]
    [InlineData("""{"photoId": 1, "id": null, "album": 2}""", "id, album")]
    public void AnUnknownArgument_IsRefused_ListingTheToolsOwn(string json, string unknown)
    {
        var error = McpArgumentNameFilter.Check(Move, Args(json))!;

        Assert.Equal($"move has no argument named {unknown}; it takes photoId, albumId.", error.Message);
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("""{"albumId": 2}""")]
    [InlineData("""{"photoId": null}""")]
    public void AMissingRequiredArgument_IsNamed(string json) =>
        Assert.Equal("move requires photoId.", McpArgumentNameFilter.Check(Move, Args(json))!.Message);

    [Fact]
    public void NoArgumentsAtAll_AreCheckedToo()
    {
        Assert.Equal("move requires photoId.", McpArgumentNameFilter.Check(Move, null)!.Message);
        Assert.Null(McpArgumentNameFilter.Check(NoArguments, null));
        Assert.Equal("status has no argument named id; it takes no arguments.", McpArgumentNameFilter.Check(NoArguments, Args("""{"id": 1}"""))!.Message);
    }
}
