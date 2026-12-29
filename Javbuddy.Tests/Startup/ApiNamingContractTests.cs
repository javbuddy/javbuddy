using System.Collections;
using System.Reflection;
using System.Text.Json;
using System.Text.RegularExpressions;
using Javbuddy.Services.Api;
using Javbuddy.Startup;
using Javbuddy.Tests.TestSupport;
using ModelContextProtocol.Client;

namespace Javbuddy.Tests.Startup;

/// <summary>The naming rules docs/compatibility.md and docs/architecture.md promise, checked over everything the
/// OpenAPI document and the schemas of every MCP tool (the destructive ones included) say: enum values are camelCase,
/// and one thing has one field name.</summary>
public sealed partial class ApiNamingContractTests(McpAllowDestructiveEndpointsTests.AllowDestructiveAppFactory factory)
    : IClassFixture<McpAllowDestructiveEndpointsTests.AllowDestructiveAppFactory>
{
    /// <summary>Names a field or argument mustn't have, with the one used for the same thing.</summary>
    private static readonly IReadOnlyDictionary<string, string> RetiredNames = new Dictionary<string, string>
    {
        ["drift"] = "nfoDrift",
        ["direction"] = "nfoDrift",
        ["errorMessage"] = "error",
        ["parent"] = "parentName",
        ["favoriteOnly"] = "favorite",
        ["fileSizeGb"] = "fileSizeGib",
        ["text"] = "q",
    };

    [GeneratedRegex("^[a-z][a-zA-Z0-9]*$")]
    private static partial Regex CamelCase();

    [Fact]
    public async Task EveryEnumValue_IsCamelCase()
    {
        var values = (await SchemasAsync()).SelectMany(s => EnumValues(s.Schema, s.Source)).ToList();

        // Both surfaces were really read.
        Assert.Contains(values, v => v.Path.StartsWith("openapi", StringComparison.Ordinal) && v.Name == "javbuddyChanged");
        Assert.Contains(values, v => v.Path.StartsWith("list_tags input", StringComparison.Ordinal) && v.Name == "newest");
        // docs/compatibility.md names vrType as the exception.
        Assert.Empty(values.Where(v => !v.Path.EndsWith("/vrType", StringComparison.Ordinal) && !CamelCase().IsMatch(v.Name)).Select(v => $"{v.Path}: {v.Name}"));
    }

    /// <summary>The same where the values of query parameters and route segments are defined, so one the OpenAPI document
    /// doesn't list is checked too: every public set, or dictionary by name, of an <c>Api…Operations</c> class. Found by
    /// type, so a new one is checked too.</summary>
    [Fact]
    public void EveryFixedParameterValue_IsCamelCase()
    {
        var values = typeof(ApiTagOperations).Assembly.GetTypes()
            .Where(t => t.Namespace == typeof(ApiTagOperations).Namespace && t.Name.EndsWith("Operations", StringComparison.Ordinal))
            .SelectMany(t => t.GetFields(BindingFlags.Public | BindingFlags.Static))
            .SelectMany(f => NamesIn(f.GetValue(null)).Select(name => $"{f.DeclaringType!.Name}.{f.Name}: {name}"))
            .ToList();

        // The sets and the dictionaries were really found.
        Assert.Contains("ApiMovieOperations.SortFields: added", values);
        Assert.Contains("ApiTagOperations.Sorts: mostUsed", values);
        Assert.Contains("ApiMovieWriteOperations.ReviewActions: snooze", values);
        Assert.DoesNotContain(values, v => !CamelCase().IsMatch(v[(v.IndexOf(": ", StringComparison.Ordinal) + 2)..]));
    }

    private static IEnumerable<string> NamesIn(object? value) => value switch
    {
        IReadOnlySet<string> names => names,
        IDictionary { Keys: IEnumerable<string> names } => names,
        _ => [],
    };

    [Fact]
    public async Task NoFieldOrArgument_HasARetiredName()
    {
        var names = (await SchemasAsync()).SelectMany(s => FieldNames(s.Schema, s.Source)).ToList();

        Assert.All(RetiredNames.Values, name => Assert.Contains(names, n => n.Name == name));
        Assert.Empty(names.Where(n => RetiredNames.ContainsKey(n.Name)).Select(n => $"{n.Path}: use {RetiredNames[n.Name]}"));
    }

    /// <summary>A bare array could never gain a field, so a list comes in an object with <c>items</c>.</summary>
    [Fact]
    public async Task NoSuccessfulResponse_IsABareArray()
    {
        var document = JsonSerializer.Deserialize<JsonElement>(await factory.CreateClient().GetStringAsync("/api/v1/openapi.json"));

        var schemas = (
            from path in document.GetProperty("paths").EnumerateObject()
            from operation in path.Value.EnumerateObject()
            where operation.Value.ValueKind == JsonValueKind.Object && operation.Value.TryGetProperty("responses", out _)
            from response in operation.Value.GetProperty("responses").EnumerateObject()
            where response.Name.StartsWith('2') && response.Value.TryGetProperty("content", out _)
            from content in response.Value.GetProperty("content").EnumerateObject()
            where content.Value.TryGetProperty("schema", out _)
            select (Route: $"{operation.Name} {path.Name}", Schema: Resolve(content.Value.GetProperty("schema")))).ToList();

        Assert.Contains(schemas, s => s.Route == "get /api/v1/tags/tree" && s.Schema.GetProperty("properties").TryGetProperty("items", out _));
        Assert.Empty(schemas.Where(s => s.Schema.TryGetProperty("type", out var type) && type.ToString().Contains("array", StringComparison.Ordinal)).Select(s => s.Route));

        JsonElement Resolve(JsonElement schema) =>
            schema.TryGetProperty("$ref", out var reference)
                ? document.GetProperty("components").GetProperty("schemas").GetProperty(reference.GetString()!.Split('/')[^1])
                : schema;
    }

    private async Task<List<(string Source, JsonElement Schema)>> SchemasAsync()
    {
        var openApi = await factory.CreateClient().GetStringAsync("/api/v1/openapi.json");
        var schemas = new List<(string, JsonElement)> { ("openapi", JsonSerializer.Deserialize<JsonElement>(openApi)) };

        var transport = new HttpClientTransport(
            new HttpClientTransportOptions
            {
                Endpoint = new Uri(factory.Server.BaseAddress, McpEndpoints.Route),
                TransportMode = HttpTransportMode.StreamableHttp,
                AdditionalHeaders = new Dictionary<string, string> { ["X-Api-Key"] = ApiAppFactory.Key },
            },
            factory.CreateClient(),
            loggerFactory: null,
            ownsHttpClient: true);
        await using var client = await McpClient.CreateAsync(transport, cancellationToken: CancellationToken.None);
        foreach (var tool in await client.ListToolsAsync(cancellationToken: CancellationToken.None))
        {
            schemas.Add(($"{tool.Name} input", tool.JsonSchema));
            if (tool.ReturnJsonSchema is { } output) schemas.Add(($"{tool.Name} output", output));
        }
        return schemas;
    }

    private static IEnumerable<(string Path, string Name)> EnumValues(JsonElement element, string path) =>
        Walk(element, path).SelectMany(o => o.Element.TryGetProperty("enum", out var values) && values.ValueKind == JsonValueKind.Array
            ? values.EnumerateArray().Where(v => v.ValueKind != JsonValueKind.Null).Select(v => (o.Path, v.ToString()))
            : []);

    /// <summary>The properties of every object schema, and the names of the OpenAPI parameters.</summary>
    private static IEnumerable<(string Path, string Name)> FieldNames(JsonElement element, string path) =>
        Walk(element, path).SelectMany(o =>
        {
            var names = new List<(string, string)>();
            if (o.Element.TryGetProperty("properties", out var properties) && properties.ValueKind == JsonValueKind.Object)
            {
                names.AddRange(properties.EnumerateObject().Select(p => ($"{o.Path}/{p.Name}", p.Name)));
            }
            if (o.Element.TryGetProperty("in", out var location) && location.ValueKind == JsonValueKind.String
                && o.Element.TryGetProperty("name", out var name) && name.ValueKind == JsonValueKind.String)
            {
                names.Add(($"{o.Path}/{name}", name.GetString()!));
            }
            return names;
        });

    /// <summary>Every JSON object in the document, with where it is.</summary>
    private static IEnumerable<(string Path, JsonElement Element)> Walk(JsonElement element, string path)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                yield return (path, element);
                foreach (var nested in element.EnumerateObject().SelectMany(p => Walk(p.Value, $"{path}/{p.Name}"))) yield return nested;
                break;
            case JsonValueKind.Array:
                foreach (var nested in element.EnumerateArray().SelectMany((item, i) => Walk(item, $"{path}/{i}"))) yield return nested;
                break;
        }
    }
}
