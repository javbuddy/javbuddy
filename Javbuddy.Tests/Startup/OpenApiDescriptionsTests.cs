using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Javbuddy.Tests.TestSupport;

namespace Javbuddy.Tests.Startup;

/// <summary>The XML comments of the API's routes and records reach the OpenAPI document. The contract snapshot leaves
/// descriptions out, so it wouldn't notice them gone.</summary>
public sealed partial class OpenApiDescriptionsTests(ApiAppFactory factory) : IClassFixture<ApiAppFactory>
{
    [GeneratedRegex("""&\w+;|</?(see|c|para|paramref|summary)\b""")]
    private static partial Regex MarkupLeftovers { get; }

    [Fact]
    public async Task CommentsAreTheDescriptions_OfParametersAndSchemas()
    {
        var document = JsonNode.Parse(await factory.CreateClient().GetStringAsync("/api/v1/openapi.json"))!;
        var parameters = document["paths"]!.AsObject().SelectMany(path => path.Value!.AsObject())
            .SelectMany(operation => operation.Value!["parameters"]?.AsArray() ?? [])
            .Where(parameter => (string?)parameter!["in"] == "query")
            .ToList();
        var schemas = document["components"]!["schemas"]!;

        Assert.NotEmpty(parameters);
        Assert.All(parameters, parameter => Assert.False(string.IsNullOrEmpty((string?)parameter!["description"]), $"{parameter["name"]} has no <param> comment."));
        Assert.StartsWith("A movie in a list.", (string?)schemas["MovieSummary"]!["description"]);
        // Only ever used as nullable, so its schema is made in ApiDocsEndpoints.
        Assert.StartsWith("How a finished run ended.", (string?)schemas["TaskRunOutcome"]!["description"]);
    }

    /// <summary>The generator turns <c>&lt;c&gt;</c> into Markdown but passes an escaped character on as it is written.</summary>
    [Fact]
    public async Task Descriptions_HoldNoMarkupOfTheComments()
    {
        var document = JsonNode.Parse(await factory.CreateClient().GetStringAsync("/api/v1/openapi.json"))!;

        Assert.DoesNotContain(Descriptions(document), MarkupLeftovers.IsMatch);
    }

    private static IEnumerable<string> Descriptions(JsonNode? node) => node switch
    {
        JsonObject members => members.SelectMany(m => m is { Key: "description" or "summary", Value: JsonValue text } ? [(string)text!] : Descriptions(m.Value)),
        JsonArray items => items.SelectMany(Descriptions),
        _ => [],
    };
}
