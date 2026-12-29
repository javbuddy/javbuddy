using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Javbuddy.Data;
using Javbuddy.Models;
using Javbuddy.Services.Api;
using Javbuddy.Services.Nfo;
using Javbuddy.Startup.Api;
using Javbuddy.Tests.TestSupport;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Metadata;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using HttpJsonOptions = Microsoft.AspNetCore.Http.Json.JsonOptions;

namespace Javbuddy.Tests.Startup;

/// <summary>A field the contract doesn't have, anywhere in a JSON body or in a multipart form, is a 400 naming it on
/// every /api/v1 route that takes one. The routes and what they take come from the app's endpoint list, so a new route
/// is covered as soon as it's mapped.</summary>
public sealed partial class ApiUnknownFieldTests(ApiAppFactory factory) : IClassFixture<ApiAppFactory>
{
    private const string Unknown = "notAField";

    private static StringContent Body(string json) => new(json, Encoding.UTF8, "application/json");

    private async Task<T> SeedAsync<T>(T entity) where T : class
    {
        await using var db = await factory.Services.GetRequiredService<IDbContextFactory<AppDbContext>>().CreateDbContextAsync();
        db.Add(entity);
        await db.SaveChangesAsync();
        return entity;
    }

    private static async Task<JsonElement> ErrorsAsync(HttpResponseMessage response, string request)
    {
        var body = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.BadRequest, $"{request} answered {(int)response.StatusCode}: {body}");
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        using var problem = JsonDocument.Parse(body);
        return problem.RootElement.GetProperty("errors").Clone();
    }

    /// <summary>Every /api/v1 route and method that takes a JSON body, with the body's type.</summary>
    private List<(string Method, string Pattern, Type Body)> JsonBodyRoutes() =>
        [.. from endpoint in factory.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
            where endpoint.RoutePattern.RawText?.StartsWith("/api/v1/", StringComparison.Ordinal) == true
            let accepts = endpoint.Metadata.GetMetadata<IAcceptsMetadata>()
            where accepts?.RequestType is not null && accepts.ContentTypes.Contains("application/json")
            from method in endpoint.Metadata.GetMetadata<IHttpMethodMetadata>()!.HttpMethods
            select (method, endpoint.RoutePattern.RawText!, accepts.RequestType!)];

    /// <summary>Bodies of <paramref name="type"/> with one unknown field each: at the top, and in every object the type
    /// holds, however deep, with the path a 400 names it by.</summary>
    private static IEnumerable<(string Field, JsonObject Body)> BodiesWithAnUnknownField(Type type)
    {
        yield return (Unknown, new JsonObject { [Unknown] = 1 });
        foreach (var property in type.GetProperties())
        {
            var name = JsonNamingPolicy.CamelCase.ConvertName(property.Name);
            if (IsContract(property.PropertyType))
            {
                foreach (var (field, body) in BodiesWithAnUnknownField(property.PropertyType))
                {
                    yield return ($"{name}.{field}", new JsonObject { [name] = body });
                }
            }
            else if (property.PropertyType.IsGenericType && property.PropertyType.GetGenericArguments() is [var item] && IsContract(item))
            {
                foreach (var (field, body) in BodiesWithAnUnknownField(item))
                {
                    yield return ($"{name}[0].{field}", new JsonObject { [name] = new JsonArray(body) });
                }
            }
        }
    }

    private static bool IsContract(Type type) => type.IsClass && type.Namespace == typeof(MovieQueryFilter).Namespace;

    [GeneratedRegex(@"\{(?<name>\w+)[^}]*\}")]
    private static partial Regex RouteParameter();

    /// <summary>Fills a route pattern's parameters with rows that exist: a route that reads its body itself looks up what
    /// its address names first.</summary>
    private async Task<Func<string, string>> SeedUrlsAsync()
    {
        var movie = await SeedAsync(new Movie { Code = $"APIUNK-{Guid.NewGuid():N}", MovieFiles = { new MovieFile { FileName = "APIUNK-1.mp4", IsPrimary = true } } });
        var actor = await SeedAsync(new Actor { FirstName = "Apiunk", LastName = $"{Guid.NewGuid():N}" });
        var tag = await SeedAsync(new Tag { Name = $"Apiunk {Guid.NewGuid():N}" });
        return pattern => RouteParameter().Replace(pattern, match => (match.Groups["name"].Value, pattern.Split('/')[3]) switch
        {
            ("id", "movies") => $"{movie.Id}",
            ("id", "actors") => $"{actor.Id}",
            ("id", "tags") => $"{tag.Id}",
            ("fileId", _) => $"{movie.MovieFiles.Single().Id}",
            _ => "1",
        }).TrimEnd('/');
    }

    [Fact]
    public async Task EveryRouteWithAJsonBody_RefusesAnUnknownField_NamingIt()
    {
        var url = await SeedUrlsAsync();
        var routes = JsonBodyRoutes();
        Assert.Contains(routes, r => r is { Method: "POST", Pattern: "/api/v1/nfo/push" });
        Assert.Contains(routes, r => r is { Method: "PATCH", Pattern: "/api/v1/movies/{id:int}/metadata" });
        Assert.Contains(routes, r => r is { Method: "PUT", Pattern: "/api/v1/actors/{id:int}/portrait" });
        var client = factory.CreateApiClient();
        var failures = new List<string>();

        foreach (var (method, pattern, type) in routes)
        {
            foreach (var (field, body) in BodiesWithAnUnknownField(type))
            {
                var response = await client.SendAsync(new HttpRequestMessage(new HttpMethod(method), url(pattern)) { Content = Body(body.ToJsonString()) });
                var answer = await response.Content.ReadAsStringAsync();
                if (response.StatusCode != HttpStatusCode.BadRequest
                    || JsonNode.Parse(answer)?["errors"]?[field]?[0]?.GetValue<string>().StartsWith("Unknown field.", StringComparison.Ordinal) != true)
                {
                    failures.Add($"{method} {pattern} {body.ToJsonString()}: {(int)response.StatusCode} {answer}");
                }
            }
        }

        Assert.True(failures.Count == 0, string.Join('\n', failures));
    }

    // From the endpoint list too. A new multipart route needs a valid file to be refused for nothing but the field.
    [Fact]
    public async Task EveryRouteWithAFormBody_RefusesAnUnknownField_NamingIt()
    {
        var url = await SeedUrlsAsync();
        var routes = (from endpoint in factory.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
                      where endpoint.RoutePattern.RawText?.StartsWith("/api/v1/", StringComparison.Ordinal) == true
                      where endpoint.Metadata.GetOrderedMetadata<IAcceptsMetadata>().Any(a => a.ContentTypes.Contains("multipart/form-data"))
                      from method in endpoint.Metadata.GetMetadata<IHttpMethodMetadata>()!.HttpMethods
                      select (Method: method, Pattern: endpoint.RoutePattern.RawText!, Form: endpoint.Metadata.GetMetadata<ApiFormBody>())).ToList();
        Assert.Contains(routes, r => r is { Method: "POST", Pattern: "/api/v1/actors/{id:int}/photos" });
        Assert.Contains(routes, r => r is { Method: "PUT", Pattern: "/api/v1/actors/{id:int}/portrait" });

        foreach (var (method, pattern, declared) in routes)
        {
            Assert.True(declared is not null, $"{method} {pattern} doesn't declare its form with WithFormBody.");
            using var form = new MultipartFormDataContent
            {
                { new ByteArrayContent(TestImages.Png()), declared.FileField, "a.png" },
                { new StringContent("1"), Unknown },
            };

            var response = await factory.CreateApiClient().SendAsync(new HttpRequestMessage(new HttpMethod(method), url(pattern)) { Content = form });

            var error = Assert.Single((await ErrorsAsync(response, $"{method} {pattern}")).EnumerateObject());
            Assert.Equal(Unknown, error.Name);
            Assert.StartsWith("Unknown field.", error.Value[0].GetString(), StringComparison.Ordinal);
        }
    }

    // The finding (API-1): with the filter's field misspelled, the push took every movie with changes to write.
    [Theory]
    [InlineData("""{"filter":{"studio":["Nobody"]}}""", "filter.studio")]
    [InlineData("""{"filter":{"ranges":{"releaseYear":{"from":2020}}}}""", "filter.ranges.releaseYear.from")]
    [InlineData("""{"filter":{},"includeExternals":true}""", "includeExternals")]
    // The names these had until #626.
    [InlineData("""{"filter":{"text":"ABC"}}""", "filter.text")]
    [InlineData("""{"filter":{"ranges":{"fileSizeGb":{"min":5}}}}""", "filter.ranges.fileSizeGb")]
    [InlineData("""{"filter":{"actorAttributes":{"height":{"min":160}}}}""", "filter.actorAttributes.height")]
    public async Task NfoPush_WithAMisspelledField_StartsNothing(string json, string field)
    {
        var launcher = factory.Services.GetRequiredService<NfoDriftPushLauncher>();

        var errors = await ErrorsAsync(await factory.CreateApiClient().PostAsync("/api/v1/nfo/push", Body(json)), json);

        Assert.Equal(field, Assert.Single(errors.EnumerateObject()).Name);
        Assert.False(launcher.IsRunning);
    }

    // Request schemas say no other field is taken. Response schemas must not: a client generated from the document would
    // then refuse a field a later version adds.
    [Fact]
    public async Task OpenApiDocument_ClosesTheRequestSchemas_AndLeavesTheResponsesOpen()
    {
        var document = JsonNode.Parse(await factory.CreateClient().GetStringAsync("/api/v1/openapi.json"))!;
        var schemas = document["components"]!["schemas"]!;
        var operations = document["paths"]!.AsObject().SelectMany(path => path.Value!.AsObject()).Select(operation => operation.Value!).ToList();

        var requests = Reachable(operations.Select(o => o["requestBody"]?["content"]?["application/json"]));
        var responses = Reachable(operations.Select(o => o["responses"]));

        Assert.Contains("NumberRange", requests);
        Assert.Contains("MovieVersion", responses);
        Assert.Contains("ProblemDetails", responses);
        Assert.DoesNotContain(requests, name => schemas[name]!["properties"] is not null && !IsClosed(name));
        Assert.DoesNotContain(responses, IsClosed);

        bool IsClosed(string name) => schemas[name]!["additionalProperties"] is JsonValue value && value.TryGetValue<bool>(out var allowed) && !allowed;

        HashSet<string> Reachable(IEnumerable<JsonNode?> roots)
        {
            var found = new HashSet<string>();
            var queue = new Queue<JsonNode?>(roots);
            while (queue.TryDequeue(out var node))
            {
                if (node is null) continue;
                foreach (Match match in SchemaReference().Matches(node.ToJsonString()))
                {
                    if (found.Add(match.Groups["name"].Value)) queue.Enqueue(schemas[match.Groups["name"].Value]);
                }
            }
            return found;
        }
    }

    [GeneratedRegex("#/components/schemas/(?<name>\\w+)")]
    private static partial Regex SchemaReference();

    [Fact]
    public async Task FieldNames_AreStillTakenInAnyCase()
    {
        var movie = await SeedAsync(new Movie { Code = "APIUNK-2" });

        var set = await factory.CreateApiClient().PutAsync($"/api/v1/movies/{movie.Id}/favorite", Body("""{"VALUE":true}"""));
        var query = await factory.CreateApiClient().PostAsync("/api/v1/movies/query", Body("""{"Filter":{"CODEPREFIX":"APIUNK-2"},"take":5}"""));

        Assert.Equal(HttpStatusCode.OK, set.StatusCode);
        Assert.Equal(1, JsonNode.Parse(await query.Content.ReadAsStringAsync())!["total"]!.GetValue<int>());
    }

    private sealed record ListBody(IReadOnlyList<NumberRange>? Items, Dictionary<string, NumberRange>? Named);

    // No route takes a list of objects today; one that does names the item too.
    [Theory]
    [InlineData("""{"items":[{"min":1},{"mim":1}]}""", "items[1].mim")]
    [InlineData("""{"items":[{"min":1},{"odd.name":1}]}""", "items[1].odd.name")]
    [InlineData("""{"odd name":1}""", "odd name")]
    [InlineData("""{"named":{"it's [odd]":{"mim":1}}}""", "named.it's [odd].mim")]
    [InlineData("""{"":1}""", "")]
    [InlineData("""{"named":{"a":{"mim":1}}}""", "named.a.mim")]
    public void ToErrors_NamesTheUnknownField(string json, string field)
    {
        var options = factory.Services.GetRequiredService<Microsoft.Extensions.Options.IOptions<HttpJsonOptions>>().Value.SerializerOptions;
        var exception = Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<ListBody>(json, options));

        var error = Assert.Single(ApiBindingErrors.ToErrors(new BadHttpRequestException("Failed to read the body.", exception)));

        Assert.Equal((field, "Unknown field."), (error.Key, Assert.Single(error.Value)));
    }
}
