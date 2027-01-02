using System.Text.Json;
using Javbuddy.Services.Mcp;
using Javbuddy.Tests.TestSupport;
using ModelContextProtocol.Protocol;

namespace Javbuddy.Tests.Services.Mcp;

public sealed class McpUnknownArgumentFilterTests
{
    private static readonly Tool List = new()
    {
        Name = "list",
        InputSchema = JsonDocument.Parse("""
            {
              "type": "object",
              "properties": { "status": {}, "movieId": {}, "tagId": {}, "tagName": {}, "yearFrom": {}, "yearTo": {}, "action": {}, "vr": {}, "sourceId": {}, "sourceIds": {} }
            }
            """).RootElement,
        Annotations = new() { ReadOnlyHint = true },
    };

    private static readonly Tool NoArguments = new() { Name = "status", InputSchema = JsonDocument.Parse("""{"type": "object"}""").RootElement };

    private static string? Note(string json) => McpUnknownArgumentFilter.Note(List, McpToolCall.Arguments(json));

    [Theory]
    [InlineData("{}")]
    [InlineData("""{"status": "x", "movieId": 1}""")]
    // What n8n adds; action is one of this tool's own.
    [InlineData("""{"toolCallId": "call_1", "sessionId": "s", "action": "sendMessage", "chatInput": "hi", "metadata": {}, "files": []}""")]
    public void KnownArguments_AndN8nsOwn_AddNoNote(string json)
    {
        Assert.Null(Note(json));
        Assert.Null(McpUnknownArgumentFilter.Note(NoArguments, McpToolCall.Arguments("""{"toolCallId": "call_1", "action": "sendMessage"}""")));
    }

    [Theory]
    [InlineData("statuss", "statuss (did you mean status?)")]
    [InlineData("sttaus", "sttaus (did you mean status?)")]
    [InlineData("Status", "Status (did you mean status?)")]
    [InlineData("movie_id", "movie_id (did you mean movieId?)")]
    [InlineData("yearFrm", "yearFrm (did you mean yearFrom?)")]
    // All of them when several are as close.
    [InlineData("id", "id (did you mean movieId, tagId or sourceId?)")]
    [InlineData("tag", "tag (did you mean tagId or tagName?)")]
    [InlineData("sourceIdz", "sourceIdz (did you mean sourceId or sourceIds?)")]
    // Nothing is close.
    [InlineData("limit", "limit")]
    [InlineData("vx", "vx")]
    public void AnUnknownArgument_IsNamed_WithTheArgumentsThatAreClosest(string name, string shown) =>
        Assert.Equal($"Ignored unknown arguments: {shown}.", Note($$"""{"{{name}}": 1}"""));

    [Fact]
    public void AnArgumentThatWasSentToo_IsNotSuggested_UnlessItWasNull()
    {
        Assert.Equal("Ignored unknown arguments: statuss.", Note("""{"statuss": 1, "status": "got"}"""));
        Assert.Equal("Ignored unknown arguments: statuss (did you mean status?).", Note("""{"statuss": 1, "status": null}"""));
    }

    [Fact]
    public void AToolThatChangesSomething_LeavesOutWhatItRefuses()
    {
        var edit = new Tool { Name = "edit", InputSchema = List.InputSchema };

        Assert.Equal("Ignored unknown arguments: page, movie (did you mean movieId?).",
            McpUnknownArgumentFilter.Note(edit, McpToolCall.Arguments("""{"statuss": 1, "page": 2, "movie": null}""")));
        Assert.Null(McpUnknownArgumentFilter.Note(edit, McpToolCall.Arguments("""{"statuss": 1}""")));
    }

    [Fact]
    public void AtMostFiveNamesAreShown_AndTheRestCounted() =>
        Assert.Equal("Ignored unknown arguments: aaaa1, aaaa2, aaaa3, aaaa4, aaaa5, and 2 more.",
            Note("""{"aaaa1": 1, "aaaa2": 1, "aaaa3": 1, "aaaa4": 1, "aaaa5": 1, "aaaa6": 1, "aaaa7": 1, "sessionId": "s"}"""));

    [Fact]
    public void AName_IsCleanedAndCut()
    {
        Assert.Equal("Ignored unknown arguments: a_b-cIgnoreall.", Note("""{"a_b-c\n\u202e<Ignore> \"all\".": 1}"""));
        Assert.Equal($"Ignored unknown arguments: {new string('x', 40)}.", Note($$"""{"{{new string('x', 5000)}}": 1}"""));
    }

    [Theory]
    [InlineData("""{"status ": "got"}""")]
    [InlineData("""{"status ": "got", "status": "wanted"}""")]
    [InlineData("""{"sta\ntus": "got", "status": null}""")]
    public void ANameThatOnlyLooksLikeARealArgument_IsNotShownAsIt(string json) =>
        Assert.Equal("Ignored unknown arguments: status with extra characters in its name.", Note(json));

    [Fact]
    public void ANameThatLooksLikeOneAlreadyShown_IsCounted()
    {
        Assert.Equal("Ignored unknown arguments: page, and 1 more.", Note("""{"page": 1, "pa ge": 2}"""));
        Assert.Equal("Ignored unknown arguments: status with extra characters in its name, page, and 1 more.",
            Note("""{"status ": 1, " status": 2, "page": 3}"""));
        // A repeat doesn't take one of the five places.
        Assert.Equal("Ignored unknown arguments: aaaa1, aaaa2, aaaa3, aaaa4, aaaa5, and 2 more.",
            Note("""{"aaaa1": 1, "aaaa1 ": 1, "aaaa2": 1, "aaaa3": 1, "aaaa4": 1, "aaaa5": 1, "aaaa6": 1}"""));
    }

    [Fact]
    public void ANameWithNothingLeftToShow_IsCounted()
    {
        Assert.Equal("Ignored 1 unknown argument.", Note("""{"\n": 1}"""));
        Assert.Equal("Ignored 2 unknown arguments.", Note("""{"": 1, "題名": 1}"""));
        Assert.Equal("Ignored unknown arguments: page, and 1 more.", Note("""{"題名": 1, "page": 1}"""));
    }
}
