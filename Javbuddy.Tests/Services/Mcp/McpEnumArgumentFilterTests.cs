using System.Text.Json;
using Javbuddy.Services.Api;
using Javbuddy.Services.Mcp;

namespace Javbuddy.Tests.Services.Mcp;

public sealed class McpEnumArgumentFilterTests
{
    private static readonly JsonElement Schema = JsonDocument.Parse("""
        {
          "type": "object",
          "properties": {
            "id": { "type": "integer" },
            "status": { "type": "string", "enum": ["wanted", "got"] },
            "sort": { "type": ["string", "null"], "enum": ["name", "most-used", null] },
            "fields": { "type": "array", "items": { "type": "string", "enum": ["title", "releaseDate"] } },
            "text": { "type": "string" }
          }
        }
        """).RootElement;

    private static Dictionary<string, JsonElement> Args(string json) =>
        JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(json)!;

    [Fact]
    public void ExactNames_AndNonEnumArguments_PassUnchanged()
    {
        var outcome = McpEnumArgumentFilter.Check(Schema, Args("""{"id": 3, "status": "got", "sort": "most-used", "fields": ["title"], "text": "GOT", "extra": 1}"""));

        var args = outcome.Value!;
        Assert.Equal(3, args["id"].GetInt32());
        Assert.Equal("got", args["status"].GetString());
        Assert.Equal("most-used", args["sort"].GetString());
        Assert.Equal(["title"], args["fields"].EnumerateArray().Select(f => f.GetString()));
        Assert.Equal("GOT", args["text"].GetString());
    }

    [Fact]
    public void AnotherCaseOrSpaces_AreSpelledAsTheSchemaListsThem()
    {
        var args = McpEnumArgumentFilter.Check(Schema, Args("""{"status": " GOT ", "sort": "Most-Used", "fields": ["ReleaseDate", "title"]}""")).Value!;

        Assert.Equal("got", args["status"].GetString());
        Assert.Equal("most-used", args["sort"].GetString());
        Assert.Equal(["releaseDate", "title"], args["fields"].EnumerateArray().Select(f => f.GetString()));
    }

    [Fact]
    public void Null_IsTakenOnlyWhereTheEnumListsIt()
    {
        Assert.Equal(JsonValueKind.Null, McpEnumArgumentFilter.Check(Schema, Args("""{"sort": null}""")).Value!["sort"].ValueKind);
        Assert.Equal(ApiErrorKind.Invalid, McpEnumArgumentFilter.Check(Schema, Args("""{"status": null}""")).Error!.Kind);
    }

    [Theory]
    [InlineData("""{"status": 1}""", "status must be one of wanted, got.")]
    [InlineData("""{"status": "1"}""", "status must be one of wanted, got.")]
    [InlineData("""{"status": "missing"}""", "status must be one of wanted, got.")]
    [InlineData("""{"status": "wanted,got"}""", "status must be one of wanted, got.")]
    [InlineData("""{"sort": "mostused"}""", "sort must be one of name, most-used.")]
    [InlineData("""{"fields": ["title", "cover"]}""", "Each of fields must be one of title, releaseDate.")]
    public void AnythingElse_IsAnInvalidArgument_NamingTheValues(string json, string message)
    {
        var error = McpEnumArgumentFilter.Check(Schema, Args(json)).Error!;

        Assert.Equal(ApiErrorKind.Invalid, error.Kind);
        Assert.Equal(message, error.Message);
        Assert.Equal(Args(json).Keys.Single(), Assert.Single(error.FieldErrors!).Key);
    }
}
