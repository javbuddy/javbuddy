using System.Net;
using System.Text.Json.Nodes;
using Javbuddy.Tests.TestSupport;

namespace Javbuddy.Tests.Startup;

/// <summary>The API always sends a number as a number, and the OpenAPI document shows it as one. A bound JSON body may
/// hold it as a string, so there the document keeps "or a string".</summary>
public sealed class OpenApiNumberTests(ApiAppFactory factory) : IClassFixture<ApiAppFactory>
{
    private async Task<JsonNode> DocumentAsync() =>
        JsonNode.Parse(await factory.CreateClient().GetStringAsync("/api/v1/openapi.json"))!;

    private static IEnumerable<(string Name, JsonNode Operation)> Operations(JsonNode document) =>
        from path in document["paths"]!.AsObject()
        from operation in path.Value!.AsObject()
        select ($"{operation.Key} {path.Key}", operation.Value!);

    /// <summary>Every number schema within the node, with where it is. Follows references, each once, and looks into
    /// everything a schema can hold, so no kind of nesting is missed.</summary>
    private static IEnumerable<(string Where, JsonNode Schema)> Numbers(JsonNode document, JsonNode? node, string where, HashSet<string> seen)
    {
        if (node is JsonArray items)
        {
            return items.SelectMany((item, i) => Numbers(document, item, $"{where}[{i}]", seen));
        }
        if (node is not JsonObject schema)
        {
            return [];
        }
        if (schema["$ref"] is JsonValue reference)
        {
            var name = ((string)reference!).Split('/')[^1];
            return seen.Add(name) ? Numbers(document, document["components"]!["schemas"]![name], name, seen) : [];
        }
        var within = schema.SelectMany(member => Numbers(document, member.Value, $"{where}.{member.Key}", seen));
        return Types(schema).Any(type => type is "integer" or "number") ? within.Prepend((where, schema)) : within;
    }

    private static List<string> Types(JsonNode schema) => schema["type"] switch
    {
        JsonArray types => [.. types.Select(type => (string)type!)],
        JsonValue type => [(string)type!],
        _ => [],
    };

    [Fact]
    public async Task ANumberInAResponse_IsNeverShownAsAString()
    {
        var document = await DocumentAsync();
        var seen = new HashSet<string>();

        var numbers = Operations(document).SelectMany(o => Numbers(document, o.Operation["responses"], o.Name, seen)).ToList();

        Assert.Contains(numbers, n => n.Where == "MovieDetail.properties.id");
        var wrong = numbers.Where(n => Types(n.Schema).Contains("string") || n.Schema["pattern"] is not null).Select(n => $"{n.Where}: {n.Schema.ToJsonString()}").ToList();
        Assert.True(wrong.Count == 0, "Shown as a string too. A type that a request body uses as well keeps the string, so give the response a record of its own: " + string.Join('\n', wrong));
    }

    [Fact]
    public async Task ANumberInABoundBody_MayBeAString_AsTheDocumentSays()
    {
        var document = await DocumentAsync();
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add("X-Api-Key", ApiAppFactory.Key);

        var answer = await client.PostAsJsonAsync("/api/v1/movies/query", new { take = "5" });

        Assert.Equal(HttpStatusCode.OK, answer.StatusCode);
        Assert.Equal(5, (int)JsonNode.Parse(await answer.Content.ReadAsStringAsync())!["take"]!);
        Assert.Contains("string", Types(document["components"]!["schemas"]!["MovieQueryRequest"]!["properties"]!["take"]!));
    }
}
