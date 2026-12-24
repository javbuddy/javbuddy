using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Javbuddy.Data;
using Javbuddy.Models;
using Javbuddy.Tests.TestSupport;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Javbuddy.Tests.Startup;

/// <summary>What the OpenAPI document says a request must hold is what the routes ask for: leaving out a required
/// field, query parameter or body, or sending null where the document doesn't allow it, is a 400, and anything else the
/// document allows isn't. The same goes for a number sent as a string. The routes and their fields come from the
/// document, so a new one is checked too.</summary>
public sealed partial class OpenApiRequiredFieldsTests(ApiAppFactory factory) : IClassFixture<ApiAppFactory>
{
    /// <summary>Bodies each schema's routes accept: the first with every required field, the others only where that one
    /// holds an optional field too, so that each optional field is left out of one of them. They name ids that don't
    /// exist, so nothing is merged or removed.</summary>
    private static readonly Dictionary<string, string[]> AcceptedBodies = new()
    {
        ["ActorAlbumRequest"] = ["""{"name":"Album"}"""],
        ["ActorAliasRequest"] = ["""{"name":"Alias"}"""],
        ["ActorCreateRequest"] = ["""{"firstName":"Sora"}"""],
        ["ActorMergeRequest"] = ["""{"targetActorId":999999}"""],
        ["ActorPatch"] = ["""{"cupSize":"C"}""", """{"heightCm":160}"""],
        ["ActorPhotoMoveRequest"] = ["""{"albumId":999999}"""],
        ["ActorPhotoUrlRequest"] = ["""{"url":"http://127.0.0.1:1/photo.jpg"}"""],
        ["ActorPortraitRequest"] = ["""{"photoId":999999}""", """{"url":"http://127.0.0.1:1/photo.jpg"}"""],
        ["CodeStatusRequest"] = ["""{"codes":["APIREQ-1"]}"""],
        ["FlagRequest"] = ["""{"value":true}"""],
        ["JavinizerApplyRequest"] = ["""{"fetchId":"none","fields":["title"]}"""],
        ["MovieActorRequest"] = ["""{"actorId":999999}"""],
        ["MovieAddRequest"] = ["""{"code":"APIREQ-1"}"""],
        ["MovieBulkEditRequest"] = ["""{"movieIds":[999999],"isFavorite":true}""", """{"movieIds":[999999],"status":"got"}"""],
        ["MovieFilePatch"] = ["""{"isPrimary":true}""", """{"vrType":null}"""],
        ["MovieMetadataPatch"] = ["""{"label":"Label"}""", """{"series":"Series"}"""],
        ["MovieQueryRequest"] = ["{}"],
        ["MovieStatusRequest"] = ["""{"status":"wanted"}"""],
        ["MovieTagRequest"] = ["""{"tagId":999999}"""],
        ["NfoPushRequest"] = ["""{"movieIds":[999999]}""", """{"filter":{"codePrefix":"NOTHING"}}"""],
        ["QueueRemoveRequest"] = ["""{"ids":[999999]}"""],
        ["ReleaseGrabRequest"] = ["""{"releaseId":"none"}"""],
        ["TagBulkRequest"] = ["""{"tagIds":[999999],"action":"approve"}"""],
        ["TagCreateRequest"] = ["""{"name":"Apireq tag"}"""],
        ["TagMergeRequest"] = ["""{"targetTagId":999999}"""],
        ["TagPatch"] = ["""{"name":"Apireq renamed"}""", """{"parentTagId":null}"""],
        ["TorrentTakeoverRequest"] = ["""{"code":"APIREQ-1"}"""],
    };

    private readonly List<string> failures = [];

    private HttpClient Client()
    {
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add("X-Api-Key", ApiAppFactory.Key);
        return client;
    }

    private async Task<T> SeedAsync<T>(T entity) where T : class
    {
        await using var db = await factory.Services.GetRequiredService<IDbContextFactory<AppDbContext>>().CreateDbContextAsync();
        db.Add(entity);
        await db.SaveChangesAsync();
        return entity;
    }

    private async Task<JsonNode> DocumentAsync() =>
        JsonNode.Parse(await factory.CreateClient().GetStringAsync("/api/v1/openapi.json"))!;

    private static List<(string Method, string Path, JsonNode Operation)> Operations(JsonNode document) =>
        [.. from path in document["paths"]!.AsObject()
            from operation in path.Value!.AsObject()
            select (operation.Key.ToUpperInvariant(), path.Key, operation.Value!)];

    /// <summary>The name of the component a schema refers to, also as the other half of "or null".</summary>
    private static string? ComponentOf(JsonNode? schema) =>
        ((string?)schema?["$ref"] ?? (string?)schema?["oneOf"]?.AsArray().Select(s => s!["$ref"]).FirstOrDefault(r => r is not null))?.Split('/')[^1];

    private static bool AllowsNull(JsonNode schema) => schema["type"] switch
    {
        JsonArray types => types.Any(type => (string?)type == "null"),
        JsonValue type => (string?)type == "null",
        _ => schema["oneOf"] is JsonArray either && either.Any(s => AllowsNull(s!)),
    };

    private static bool HasType(JsonNode? schema, string name) => schema?["type"] switch
    {
        JsonArray types => types.Any(type => (string?)type == name),
        JsonValue type => (string?)type == name,
        _ => false,
    };

    private static HashSet<string> RequiredOf(JsonNode schema) =>
        [.. schema["required"]?.AsArray().Select(name => (string)name!) ?? []];

    /// <summary>Sends the request and notes it when it's a 400 but shouldn't be, or the other way round.
    /// <paramref name="field"/> is what a 400 must name. A body that isn't there may also be a 415.</summary>
    private async Task CheckAsync(HttpClient client, string method, string url, string? body, bool refused, string? field, string why)
    {
        using var request = new HttpRequestMessage(new HttpMethod(method), url);
        if (body is not null) request.Content = new StringContent(body, Encoding.UTF8, "application/json");
        using var response = await client.SendAsync(request);
        var answer = await response.Content.ReadAsStringAsync();

        var wasRefused = response.StatusCode == HttpStatusCode.BadRequest || body is null && response.StatusCode == HttpStatusCode.UnsupportedMediaType;
        var problem = (int)response.StatusCode >= 400 ? JsonNode.Parse(answer) : null;
        if (wasRefused != refused || (int)response.StatusCode == 500 || refused && field is not null && problem?["errors"]?[field] is null)
        {
            failures.Add($"{method} {url} {body}: {why}, but the answer was {(int)response.StatusCode} {answer}");
        }
        // The members the document says every problem has.
        if (problem is not null && ((int?)problem["status"] != (int)response.StatusCode || response.StatusCode == HttpStatusCode.BadRequest && problem["errors"] is null))
        {
            failures.Add($"{method} {url} {body}: the problem lacks its status or errors: {answer}");
        }
    }

    [GeneratedRegex(@"\{(?<name>\w+)\}")]
    private static partial Regex RouteParameter();

    [Fact]
    public async Task RequestBodies_NeedWhatTheDocumentSaysIsRequired_AndTakeNullOrANumberAsAStringWhereItSaysSo()
    {
        // A route that reads its body itself looks up what its address names first.
        var movie = await SeedAsync(new Movie { Code = "APIREQ-9", MovieFiles = { new MovieFile { FileName = "APIREQ-9.mp4", IsPrimary = true } } });
        var actor = await SeedAsync(new Actor { FirstName = "Apireq", LastName = "Field" });
        var tag = await SeedAsync(new Tag { Name = "Apireq Field" });
        var actorTag = await SeedAsync(new Tag { Name = "Apireq Actor Field", IsActorTag = true });
        // A filter refuses an id that names nothing, so its lists get one that does.
        string FilterId(string list) => list.ToLowerInvariant() switch
        {
            var name when name.EndsWith("actortagids") => $"{actorTag.Id}",
            var name when name.EndsWith("actorids") => $"{actor.Id}",
            var name when name.EndsWith("tagids") => $"{tag.Id}",
            _ => "160",
        };
        string Url(string path) => RouteParameter().Replace(path, match => (match.Groups["name"].Value, path.Split('/')[3]) switch
        {
            ("id", "movies") => $"{movie.Id}",
            ("id", "actors") => $"{actor.Id}",
            ("id", "tags") => $"{tag.Id}",
            ("fileId", _) => $"{movie.MovieFiles.Single().Id}",
            ("hash", _) => new string('a', 40),
            _ => "1",
        });
        var document = await DocumentAsync();
        var schemas = document["components"]!["schemas"]!;
        var client = Client();
        var routes = Operations(document).Where(o => o.Operation["requestBody"] is not null).ToList();
        Assert.NotEmpty(routes);

        foreach (var (method, path, operation) in routes)
        {
            var url = Url(path);
            var requestBody = operation["requestBody"]!;
            var bodySchema = requestBody["content"]!["application/json"]!["schema"]!;
            var name = ComponentOf(bodySchema)!;
            var required = RequiredOf(schemas[name]!);
            Assert.True(AcceptedBodies.TryGetValue(name, out var accepted), $"Add a body {method} {path} accepts, for {name}.");
            var bodies = accepted!.Select(json => JsonNode.Parse(json)!.AsObject()).ToList();

            var bodyRequired = (bool?)requestBody["required"] == true;
            await CheckAsync(client, method, url, null, bodyRequired, null, $"the body is {(bodyRequired ? "required" : "optional")}");
            await CheckAsync(client, method, url, "null", !AllowsNull(bodySchema), null, $"the body {(AllowsNull(bodySchema) ? "may" : "can't")} be null");
            foreach (var body in bodies)
            {
                await CheckAsync(client, method, url, body.ToJsonString(), false, null, "it has all it needs");
            }
            foreach (var (field, schema) in schemas[name]!["properties"]!.AsObject())
            {
                if (required.Contains(field))
                {
                    var without = bodies[0].DeepClone().AsObject();
                    without.Remove(field);
                    await CheckAsync(client, method, url, without.ToJsonString(), true, field, $"{field} is required");
                }
                else if (bodies.All(body => body.ContainsKey(field)))
                {
                    failures.Add($"{method} {path}: {field} is optional, but no accepted body leaves it out");
                }
                // In a body that's accepted without the field, so that a "send one of these" rule still holds.
                await CheckNullsAsync(bodies.Find(body => !body.ContainsKey(field)) ?? bodies[0], [field], schema!);
                await CheckNumbersAsync([field], schema!);
            }

            // The field as null in the body, then, for an object, each of that one's fields.
            async Task CheckNullsAsync(JsonObject body, string[] fields, JsonNode schema)
            {
                await CheckAsync(client, method, url, With(body, fields, null).ToJsonString(), !AllowsNull(schema), string.Join('.', fields),
                    $"{string.Join('.', fields)} {(AllowsNull(schema) ? "may" : "can't")} be null");
                if (ComponentOf(schema) is { } nested && schemas[nested]!["properties"] is JsonObject properties)
                {
                    Assert.Empty(RequiredOf(schemas[nested]!));
                    var parent = bodies.Find(b => b.ContainsKey(fields[0])) ?? body;
                    foreach (var (child, childSchema) in properties)
                    {
                        await CheckNullsAsync(parent, [.. fields, child], childSchema!);
                    }
                }
            }

            // A number, or a list of them, as a string, in a body that's accepted with the field.
            async Task CheckNumbersAsync(string[] fields, JsonNode schema)
            {
                var number = schema["items"] ?? schema;
                if (HasType(number, "integer") || HasType(number, "number"))
                {
                    var allowed = HasType(number, "string");
                    JsonNode value = schema["items"] is null ? "160" : new JsonArray(fields[0] == "filter" ? FilterId(fields[^1]) : "160");
                    var body = bodies.Find(b => b.ContainsKey(fields[0])) ?? bodies[0];
                    await CheckAsync(client, method, url, With(body, fields, value).ToJsonString(), !allowed, string.Join('.', fields),
                        $"{string.Join('.', fields)} {(allowed ? "may" : "can't")} be a number as a string");
                }
                else if (ComponentOf(schema) is { } nested && schemas[nested]!["properties"] is JsonObject properties)
                {
                    foreach (var (child, childSchema) in properties)
                    {
                        await CheckNumbersAsync([.. fields, child], childSchema!);
                    }
                }
            }
        }

        Assert.True(failures.Count == 0, string.Join('\n', failures));
    }

    private static JsonObject With(JsonObject body, string[] fields, JsonNode? value)
    {
        var copy = body.DeepClone().AsObject();
        var target = copy;
        foreach (var field in fields[..^1])
        {
            if (target[field] is not JsonObject inner) target[field] = inner = [];
            target = inner;
        }
        target[fields[^1]] = value;
        return copy;
    }

    [Fact]
    public async Task QueryParameters_AreRequiredWhereTheDocumentSaysSo()
    {
        var values = new Dictionary<string, string> { ["q"] = "abc", ["title"] = "ABC-123", ["code"] = "ABC-123", ["name"] = "Nobody", ["kind"] = "scene" };
        var client = Client();
        var seen = new List<string>();

        foreach (var (method, path, operation) in Operations(await DocumentAsync()))
        {
            var query = operation["parameters"]?.AsArray().Where(p => (string?)p!["in"] == "query").ToList() ?? [];
            if (query.Count == 0) continue;
            // Ids that don't exist, so nothing is deleted.
            var url = RouteParameter().Replace(path, "999999");
            var required = query.Where(p => (bool?)p!["required"] == true).Select(p => (string)p!["name"]!).ToList();
            seen.AddRange(required.Select(name => $"{path} {name}"));

            string Query(IEnumerable<string> names) => $"{url}?{string.Join('&', names.Select(n => $"{n}={values[n]}"))}";
            await CheckAsync(client, method, Query(required), null, false, null, "it has every required parameter");
            foreach (var name in required)
            {
                await CheckAsync(client, method, Query(required.Where(n => n != name)), null, true, name, $"{name} is required");
            }
        }

        Assert.Contains("/api/v1/search q", seen);
        Assert.True(failures.Count == 0, string.Join('\n', failures));
    }

    // A client generated from the document names the enum's type, so taking null out must not spell its values out.
    [Fact]
    public async Task ARequiredEnumField_StaysAReferenceToItsType()
    {
        var schemas = (await DocumentAsync())["components"]!["schemas"]!;

        Assert.Equal("#/components/schemas/ApiMovieStatus", (string?)schemas["MovieStatusRequest"]!["properties"]!["status"]!["$ref"]);
        Assert.Equal("#/components/schemas/TagBulkAction", (string?)schemas["TagBulkRequest"]!["properties"]!["action"]!["$ref"]);
    }
}
