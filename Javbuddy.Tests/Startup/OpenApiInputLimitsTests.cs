using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Javbuddy.Data;
using Javbuddy.Models;
using Javbuddy.Services.Api;
using Javbuddy.Tests.TestSupport;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Javbuddy.Tests.Startup;

/// <summary>The values and limits the OpenAPI document gives a query parameter or a body field are the ones the route goes
/// by. Every one in the document is tried, so an attribute (<see cref="ApiValuesAttribute"/>,
/// <see cref="ApiLimitsAttribute"/>) that names the wrong constant fails here; <see cref="ContractSnapshotTests"/> then
/// fails when a right one changes. The defaults are <see cref="ContractDefaultsTests"/>'.</summary>
public sealed partial class OpenApiInputLimitsTests(ApiAppFactory factory) : IClassFixture<ApiAppFactory>
{
    private readonly HttpClient client = CreateClient(factory);

    private static HttpClient CreateClient(ApiAppFactory factory)
    {
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add("X-Api-Key", ApiAppFactory.Key);
        return client;
    }

    private async Task<JsonNode> DocumentAsync() => JsonNode.Parse(await client.GetStringAsync("/api/v1/openapi.json"))!;

    private sealed record QueryParameter(string Path, string Method, string Name, JsonObject Schema, string RequiredQuery)
    {
        public override string ToString() => $"{Method} {Path} {Name}";
    }

    /// <summary>Every query parameter in the document, with a value for each other one its route requires.</summary>
    private async Task<List<QueryParameter>> QueryParametersAsync() =>
    [
        .. from path in (await DocumentAsync())["paths"]!.AsObject()
           from operation in path.Value!.AsObject()
           let query = (operation.Value!["parameters"]?.AsArray() ?? []).Where(p => (string?)p!["in"] == "query").ToList()
           from parameter in query
           let others = query.Where(p => p != parameter && (bool?)p!["required"] == true)
           select new QueryParameter(
               path.Key,
               operation.Key,
               (string)parameter["name"]!,
               parameter["schema"]!.AsObject(),
               string.Concat(others.Select(p => $"{p!["name"]}={p["schema"]!["enum"]?[0] ?? "a"}&"))),
    ];

    [Fact]
    public async Task EverySortStatusAndPagingParameter_SaysWhatItTakes()
    {
        var parameters = await QueryParametersAsync();

        string[] fixedValues = ["sort", "status", "kind", "vr", "compilation"];
        Assert.All(fixedValues, name => Assert.Contains(parameters, p => p.Name == name));
        Assert.DoesNotContain(parameters, p => fixedValues.Contains(p.Name) && p.Schema["enum"] is null);
        Assert.DoesNotContain(parameters, p => p.Name == "sort" && p.Schema["default"] is null);
        Assert.DoesNotContain(parameters, p => p.Name == "skip" && (p.Schema["minimum"] is null || p.Schema["default"] is null));
        Assert.DoesNotContain(parameters, p => p.Name == "take" && (p.Schema["minimum"] is null || p.Schema["maximum"] is null || p.Schema["default"] is null));
    }

    [Fact]
    public async Task EveryQueryParametersValuesAndLimits_AreTheRoutesOwn()
    {
        var parameters = (await QueryParametersAsync()).Where(p => p.Method == "get").ToList();

        foreach (var parameter in parameters)
        {
            if (parameter.Schema["enum"] is JsonArray values)
            {
                foreach (var value in values.Select(v => (string)v!))
                {
                    Assert.False(await IsRefusedAsync(parameter, value), $"{parameter} refuses {value}");
                    Assert.False(await IsRefusedAsync(parameter, value.ToUpperInvariant()), $"{parameter} refuses {value} in capitals");
                }
                Assert.True(await IsRefusedAsync(parameter, "notAValue"), $"{parameter} takes a value it doesn't list");
            }
            if ((int?)parameter.Schema["minimum"] is { } min)
            {
                Assert.False(await IsRefusedAsync(parameter, $"{min}"), $"{parameter} refuses its minimum");
                Assert.True(await IsRefusedAsync(parameter, $"{min - 1}"), $"{parameter} takes less than its minimum");
            }
            if ((int?)parameter.Schema["maximum"] is { } max)
            {
                Assert.False(await IsRefusedAsync(parameter, $"{max}"), $"{parameter} refuses its maximum");
                Assert.True(await IsRefusedAsync(parameter, $"{max + 1}"), $"{parameter} takes more than its maximum");
            }
        }
        Assert.Contains(parameters, p => p.Schema["enum"] is not null);
        Assert.Contains(parameters, p => p.Schema["maximum"] is not null);
    }

    [Fact]
    public async Task ReleaseDateParameters_AreDates_InTheOneFormTheDocumentNames()
    {
        var dates = (await QueryParametersAsync()).Where(p => p.Name is "releasedFrom" or "releasedTo").ToList();

        Assert.Equal(2, dates.Count);
        foreach (var parameter in dates)
        {
            Assert.Equal("date", (string?)parameter.Schema["format"]);
            Assert.False(await IsRefusedAsync(parameter, "2024-05-01"), $"{parameter} refuses a date");
            Assert.True(await IsRefusedAsync(parameter, "05/01/2024"), $"{parameter} takes another form of a date");
        }
        var body = (await DocumentAsync())["components"]!["schemas"]!["MovieQueryFilter"]!["properties"]!;
        Assert.Equal(("date", "date"), ((string?)body["releasedFrom"]!["format"], (string?)body["releasedTo"]!["format"]));
    }

    private async Task<string> AnswerAsync(QueryParameter parameter, string query)
    {
        using var response = await client.GetAsync($"{RouteParameter().Replace(parameter.Path, "1")}?{parameter.RequiredQuery}{query}");
        return $"{(int)response.StatusCode} {await response.Content.ReadAsStringAsync()}";
    }

    private async Task<bool> IsRefusedAsync(QueryParameter parameter, string value)
    {
        var answer = await AnswerAsync(parameter, $"{parameter.Name}={value}");
        return answer.StartsWith("400 ", StringComparison.Ordinal) && answer.Contains($"\"{parameter.Name}\":[", StringComparison.Ordinal);
    }

    /// <summary>The fields directly in a body; a range inside a filter is <c>ApiMovieOperations.CheckFilterRanges</c>'
    /// own test.</summary>
    [Fact]
    public async Task EveryBodyFieldsValuesAndLimits_AreTheRoutesOwn()
    {
        var document = await DocumentAsync();
        var url = await SeedUrlsAsync();
        var tried = new List<string>();

        foreach (var (path, operations) in document["paths"]!.AsObject())
        {
            foreach (var (method, operation) in operations!.AsObject())
            {
                if (operation!["requestBody"]?["content"]?["application/json"]?["schema"] is not { } schema)
                {
                    continue;
                }
                var reference = (string?)(schema["$ref"] ?? schema["oneOf"]?.AsArray().Select(s => s!["$ref"]).FirstOrDefault(r => r is not null));
                var fields = document["components"]!["schemas"]![reference!.Split('/')[^1]]!["properties"]!.AsObject();
                foreach (var (name, field) in fields)
                {
                    foreach (var (value, allowed) in Probes(field!))
                    {
                        using var request = new HttpRequestMessage(new HttpMethod(method), url(path))
                        {
                            Content = new StringContent(new JsonObject { [name] = value }.ToJsonString(), Encoding.UTF8, "application/json"),
                        };
                        using var response = await client.SendAsync(request);
                        var answer = await response.Content.ReadAsStringAsync();
                        var refused = response.StatusCode == HttpStatusCode.BadRequest && answer.Contains($"\"{name}\":[", StringComparison.Ordinal);
                        Assert.True(refused != allowed, $"{method} {path}: {name} {(allowed ? "refuses" : "takes")} {value?.ToJsonString()}: {(int)response.StatusCode} {answer}");
                        tried.Add($"{method} {path} {name}");
                    }
                }
            }
        }

        Assert.Contains("post /api/v1/movies/query sort", tried);
        Assert.Contains("post /api/v1/tags/bulk tagIds", tried);
        Assert.Contains("patch /api/v1/actors/{id} heightCm", tried);
        Assert.Contains("patch /api/v1/movies/{id}/files/{fileId} vrType", tried);
    }

    /// <summary>Values at and just past each limit of a field, and whether the route should take them.</summary>
    private static IEnumerable<(JsonNode? Value, bool Allowed)> Probes(JsonNode field)
    {
        if (field["maxLength"] is { } maxLength)
        {
            // Letters and digits, since a movie's code must look like one.
            yield return ("ABCD".PadRight((int)maxLength, '1'), true);
            yield return ("ABCD".PadRight((int)maxLength + 1, '1'), false);
        }
        if (field["maxItems"] is { } maxItems)
        {
            yield return (List((int)maxItems), true);
            yield return (List((int)maxItems + 1), false);
        }
        if (field["minItems"] is { } minItems)
        {
            yield return (List((int)minItems - 1), false);
        }
        if (field["minimum"] is { } minimum)
        {
            yield return ((int)minimum, true);
            yield return ((int)minimum - 1, false);
        }
        if (field["maximum"] is { } maximum)
        {
            yield return ((int)maximum, true);
            yield return ((int)maximum + 1, false);
        }
        if (field["enum"] is JsonArray values)
        {
            foreach (var value in values)
            {
                yield return (value?.DeepClone(), true);
            }
            yield return ("notAValue", false);
        }

        JsonArray List(int count) => new([.. Enumerable.Range(1, count).Select(i => (JsonNode)(field["items"]!["type"]?.ToJsonString() == "\"string\"" ? $"LIM-{i}" : 1_000_000 + i))]);
    }

    /// <summary>Fills a path's parameters with rows that exist: a <c>PATCH</c> looks up what its address names before it
    /// reads its body.</summary>
    private async Task<Func<string, string>> SeedUrlsAsync()
    {
        var movie = new Movie { Code = "APILIM-1", MovieFiles = { new MovieFile { FileName = "APILIM-1.mp4", IsPrimary = true } } };
        var actor = new Actor { FirstName = "Apilim", LastName = "One" };
        var tag = new Tag { Name = "Apilim" };
        await using (var db = await factory.Services.GetRequiredService<IDbContextFactory<AppDbContext>>().CreateDbContextAsync())
        {
            db.AddRange(movie, actor, tag);
            await db.SaveChangesAsync();
        }
        return path => RouteParameter().Replace(path, match => (match.Value, path.Split('/')[3]) switch
        {
            ("{id}", "movies") => $"{movie.Id}",
            ("{id}", "actors") => $"{actor.Id}",
            ("{id}", "tags") => $"{tag.Id}",
            ("{fileId}", _) => $"{movie.MovieFiles.Single().Id}",
            _ => "1",
        });
    }

    [GeneratedRegex(@"\{\w+\}")]
    private static partial Regex RouteParameter();
}
