using System.Text.Json;
using Javbuddy.Services.Mcp;

namespace Javbuddy.Tests.Services.Mcp;

public sealed class McpEnumArgumentsTests
{
    private static readonly JsonElement Schema = JsonDocument.Parse("""
        {
          "type": "object",
          "properties": {
            "id": { "type": "integer" },
            "status": { "type": "string", "enum": ["wanted", "got"] },
            "sort": { "type": ["string", "null"], "enum": ["name", "mostUsed", null] },
            "fields": { "type": ["array", "null"], "items": { "type": "string", "enum": ["title", "releaseDate"] } },
            "text": { "type": "string" }
          }
        }
        """).RootElement;

    private static Dictionary<string, JsonElement> Args(string json) =>
        JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(json)!;

    private static Dictionary<string, JsonElement> Normalized(string json)
    {
        var args = Args(json);
        Assert.Empty(McpEnumArguments.Normalize(Schema, args));
        return args;
    }

    [Fact]
    public void ExactNames_AndNonEnumArguments_PassUnchanged()
    {
        var args = Normalized("""{"id": 3, "status": "got", "sort": "mostUsed", "fields": ["title"], "text": "GOT", "extra": 1}""");

        Assert.Equal(3, args["id"].GetInt32());
        Assert.Equal("got", args["status"].GetString());
        Assert.Equal("mostUsed", args["sort"].GetString());
        Assert.Equal(["title"], args["fields"].EnumerateArray().Select(f => f.GetString()));
        Assert.Equal("GOT", args["text"].GetString());
    }

    [Fact]
    public void AnotherCaseOrSpaces_AreSpelledAsTheSchemaListsThem()
    {
        var args = Normalized("""{"status": " GOT ", "sort": "MostUsed", "fields": ["ReleaseDate", "title"]}""");

        Assert.Equal("got", args["status"].GetString());
        Assert.Equal("mostUsed", args["sort"].GetString());
        Assert.Equal(["releaseDate", "title"], args["fields"].EnumerateArray().Select(f => f.GetString()));
    }

    [Fact]
    public void Null_IsTakenOnlyWhereTheEnumListsIt()
    {
        Assert.Equal(JsonValueKind.Null, Normalized("""{"sort": null}""")["sort"].ValueKind);
        Assert.Equal(JsonValueKind.Null, Normalized("""{"fields": null}""")["fields"].ValueKind);
        Assert.Equal(["status"], McpEnumArguments.Normalize(Schema, Args("""{"status": null}""")).Keys);
    }

    [Theory]
    [InlineData("""{"status": 1}""", "status must be one of wanted, got.")]
    [InlineData("""{"status": "1"}""", "status must be one of wanted, got.")]
    [InlineData("""{"status": "missing"}""", "status must be one of wanted, got.")]
    [InlineData("""{"status": "wanted,got"}""", "status must be one of wanted, got.")]
    [InlineData("""{"status": "\ud800"}""", "status must be one of wanted, got.")]
    [InlineData("""{"sort": "most-used"}""", "sort must be one of name, mostUsed.")]
    [InlineData("""{"fields": ["title", "cover"]}""", "Each of fields must be one of title, releaseDate.")]
    [InlineData("""{"fields": [null]}""", "Each of fields must be one of title, releaseDate.")]
    [InlineData("""{"fields": "title"}""", "fields must be a list, each item one of title, releaseDate.")]
    public void AnythingElse_IsRefused_NamingTheValues(string json, string message)
    {
        var error = Assert.Single(McpEnumArguments.Normalize(Schema, Args(json)));

        Assert.Equal(Args(json).Keys.Single(), error.Key);
        Assert.Equal([message], error.Value);
    }

    [Fact]
    public void EveryWrongArgument_IsNamed() =>
        Assert.Equal(["status", "sort", "fields"], McpEnumArguments.Normalize(Schema, Args("""{"status": 1, "sort": "x", "fields": 2}""")).Keys);
}
