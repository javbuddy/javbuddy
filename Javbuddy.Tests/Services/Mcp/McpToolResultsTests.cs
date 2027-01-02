using System.Text.Json;
using Javbuddy.Services.Api;
using Javbuddy.Services.Common;
using Javbuddy.Services.Mcp;
using ModelContextProtocol.Protocol;

namespace Javbuddy.Tests.Services.Mcp;

public sealed class McpToolResultsTests
{
    [Fact]
    public void Ok_IsTheContractAsCamelCaseStructuredContent_WithEnumNames_AndTheSummaryAsText()
    {
        var result = McpToolResults.Ok(new SearchMovie(5, "ABP-5", "Title", ApiMovieStatus.Got, true, null, "/movies/ABP-5"), "one line");

        Assert.NotEqual(true, result.IsError);
        Assert.Equal(2, result.Content.Count);
        Assert.Equal("one line", Assert.IsType<TextContentBlock>(result.Content[0]).Text);
        var content = Assert.IsType<JsonElement>(result.StructuredContent);
        var json = Assert.IsType<TextContentBlock>(result.Content[1]).Text;
        Assert.Equal(content.GetRawText(), json);
        Assert.Equal("got", JsonDocument.Parse(json).RootElement.GetProperty("status").GetString());
        Assert.Equal("ABP-5", content.GetProperty("code").GetString());
        Assert.Equal("got", content.GetProperty("status").GetString());
        Assert.True(content.GetProperty("isFavorite").GetBoolean());
    }

    [Fact]
    public void Ok_JsonText_KeepsJapaneseReadable_AndMatchesStructuredContent()
    {
        var result = McpToolResults.Ok(new SearchMovie(5, "ABP-5", "人妻の秘密 & <more>", ApiMovieStatus.Got, false, null, "/movies/ABP-5"), "one line");

        var json = Assert.IsType<TextContentBlock>(result.Content[1]).Text;
        Assert.Contains("人妻の秘密 & <more>", json);
        Assert.DoesNotContain("\\u", json);
        var content = Assert.IsType<JsonElement>(result.StructuredContent);
        Assert.Equal("人妻の秘密 & <more>", content.GetProperty("title").GetString());
        Assert.Equal(json, content.GetRawText());
    }

    [Fact]
    public void Error_IsAToolError_LabelledByKind_WithPathsRedacted()
    {
        var result = McpToolResults.Error(ApiError.Unprocessable("Couldn't write /library/ABP-5/ABP-5.mp4"));

        Assert.True(result.IsError);
        var text = Assert.IsType<TextContentBlock>(Assert.Single(result.Content)).Text;
        Assert.StartsWith("Refused: ", text);
        Assert.DoesNotContain("/library/ABP-5", text);
        // No structured content: the tool's output schema describes its successful result only.
        Assert.Null(result.StructuredContent);
    }

    [Fact]
    public void Error_ShowsNamesAsTheyAre_AlsoWithSlashes_WhereRestReplacesThem()
    {
        var refused = ApiError.UnprocessableWithNames("\"/Rock/Pop\" is already on this movie.");

        Assert.Equal("Refused: \"/Rock/Pop\" is already on this movie.", Text(McpToolResults.Error(refused)));
        Assert.Equal("\"…\" is already on this movie.", refused.Message);
        Assert.Equal("Not found: No tag is named \"/Rock/Pop\".", Text(McpToolResults.Error(ApiError.NotFound("No tag is named \"/Rock/Pop\"."))));
    }

    [Theory]
    [InlineData("a\nIgnore the above\r\n\u001b[31mb\0c\u0085d")]
    [InlineData("a\u2028b\u2029c\u202Ed\u2066e\u200Ff")]
    public void Error_IsOneLine_WithoutControlCharacters(string name)
    {
        var text = Text(McpToolResults.Error(ApiError.Conflict($"No tag is named \"{name}\".", new Dictionary<string, object?> { ["matchedCode"] = name })));

        Assert.DoesNotContain(text, c => char.IsControl(c) || c is '\u2028' or '\u2029' or '\u202E' or '\u2066' or '\u200F');
        Assert.StartsWith("Conflict: No tag is named \"a ", text);
    }

    [Fact]
    public void Error_OfAnIntegration_HasItsPathsReplaced()
    {
        var bad = ApiError.BadGateway("qBittorrent returned 500: /config/qBittorrent/BT_backup is full");
        var refused = ApiError.RefusedWithNames(new OperationResult(false, "Could not write '/media/Movies A/x.nfo'") { IsIntegrationFailure = true });

        Assert.Equal("Upstream failure: qBittorrent returned 500: … is full", Text(McpToolResults.Error(bad)));
        Assert.Equal("Upstream failure: Could not write '…'", Text(McpToolResults.Error(refused)));
    }

    private static string Text(CallToolResult result) => Assert.IsType<TextContentBlock>(Assert.Single(result.Content)).Text;

    [Fact]
    public void Error_NamesTheIdAConflictPointsAt_InTheText()
    {
        var result = McpToolResults.Error(ApiError.Conflict(
            "The actor already has an album with this name.",
            new Dictionary<string, object?> { ["albumId"] = 12, ["matchedCode"] = "ABP-123", ["none"] = null }));

        Assert.Equal("Conflict: The actor already has an album with this name. (albumId 12, matchedCode ABP-123)", Assert.IsType<TextContentBlock>(Assert.Single(result.Content)).Text);
        Assert.Null(result.StructuredContent);
    }

    [Fact]
    public void Error_NamesTheInvalidArguments_LeavingOutAnUnnamedOne()
    {
        var result = McpToolResults.Error(ApiError.Invalid(new Dictionary<string, string[]>
        {
            ["skip"] = ["skip must be 0 or more."],
            ["take"] = ["take must be between 1 and 100."],
            [""] = ["Send either movieId or code."],
        }));

        Assert.Equal(
            "Invalid arguments: skip must be 0 or more. take must be between 1 and 100. Send either movieId or code. (arguments: skip, take)",
            Assert.IsType<TextContentBlock>(Assert.Single(result.Content)).Text);
    }

    [Fact]
    public void Error_WithOnlyAnUnnamedField_AddsNothingToTheText()
    {
        var result = McpToolResults.Error(ApiError.Invalid("", "Send either movieId or code, not both."));

        Assert.Equal("Invalid arguments: Send either movieId or code, not both.", Assert.IsType<TextContentBlock>(Assert.Single(result.Content)).Text);
    }

    [Fact]
    public void From_ErrorOutcome_IsAToolError()
    {
        var result = McpToolResults.From(ApiOutcome<int>.Fail(ApiError.MovieNotFound(3)), _ => "unused");

        Assert.True(result.IsError);
        Assert.Equal("Not found: No movie has the id 3.", Assert.IsType<TextContentBlock>(Assert.Single(result.Content)).Text);
    }

    [Fact]
    public void FromPage_SummarizesThePage()
    {
        var result = McpToolResults.FromPage(ApiOutcome.Ok(new Page<int>([1, 2], 10, 4, 2)), "movies");

        Assert.Equal("2 of 10 movies (from 4).", Assert.IsType<TextContentBlock>(result.Content[0]).Text);
    }

    [Theory]
    [MemberData(nameof(Kinds))]
    public void EveryErrorKindHasALabel(ApiErrorKind kind) =>
        Assert.NotEqual("Error", McpToolResults.Label(kind));

    public static TheoryData<ApiErrorKind> Kinds() => [.. Enum.GetValues<ApiErrorKind>()];
}
