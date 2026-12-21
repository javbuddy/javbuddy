using System.Text.Json;
using Javbuddy.Services.Api;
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
        var structured = Assert.IsType<JsonElement>(result.StructuredContent);
        Assert.Equal("unprocessable", structured.GetProperty("kind").GetString());
        Assert.Equal(text["Refused: ".Length..], structured.GetProperty("message").GetString());
        Assert.False(structured.TryGetProperty("arguments", out _));
        Assert.False(structured.TryGetProperty("details", out _));
    }

    [Fact]
    public void Error_NamesTheIdAConflictPointsAt_InTheTextAndAsStructuredContent()
    {
        var result = McpToolResults.Error(ApiError.Conflict(
            "The actor already has an album with this name.",
            new Dictionary<string, object?> { ["albumId"] = 12, ["matchedCode"] = "ABP-123", ["none"] = null }));

        Assert.Equal("Conflict: The actor already has an album with this name. (albumId 12, matchedCode ABP-123)", Assert.IsType<TextContentBlock>(Assert.Single(result.Content)).Text);
        var structured = Assert.IsType<JsonElement>(result.StructuredContent);
        Assert.Equal("conflict", structured.GetProperty("kind").GetString());
        Assert.Equal(12, structured.GetProperty("details").GetProperty("albumId").GetInt32());
        Assert.Equal("ABP-123", structured.GetProperty("details").GetProperty("matchedCode").GetString());
        Assert.False(structured.GetProperty("details").TryGetProperty("none", out _));
    }

    [Fact]
    public void Error_NamesTheInvalidArguments_LeavingOutAnUnnamedOne()
    {
        var result = McpToolResults.Error(ApiError.Invalid(new Dictionary<string, string[]>
        {
            ["skip"] = ["skip must be 0 or more."],
            ["take"] = ["take must be between 1 and 100."],
            [""] = ["Send either id or code."],
        }));

        Assert.Equal(
            "Invalid arguments: skip must be 0 or more. take must be between 1 and 100. Send either id or code. (arguments: skip, take)",
            Assert.IsType<TextContentBlock>(Assert.Single(result.Content)).Text);
        var structured = Assert.IsType<JsonElement>(result.StructuredContent);
        Assert.Equal("invalid", structured.GetProperty("kind").GetString());
        Assert.Equal(["skip", "take"], structured.GetProperty("arguments").EnumerateArray().Select(a => a.GetString()));
    }

    [Fact]
    public void Error_WithOnlyAnUnnamedField_AddsNothingToTheText()
    {
        var result = McpToolResults.Error(ApiError.Invalid("", "Send either id or code, not both."));

        Assert.Equal("Invalid arguments: Send either id or code, not both.", Assert.IsType<TextContentBlock>(Assert.Single(result.Content)).Text);
    }

    [Theory]
    [MemberData(nameof(Kinds))]
    public void EveryErrorKindHasAStructuredKind(ApiErrorKind kind) =>
        Assert.NotEqual("error", McpToolResults.KindName(kind));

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
