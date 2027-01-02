using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Javbuddy.Data;
using Javbuddy.Models;
using Javbuddy.Services.Actors;
using Javbuddy.Services.Common;
using Javbuddy.Services.Movies;
using Javbuddy.Services.QBittorrent;
using Javbuddy.Services.R18Dev;
using Javbuddy.Services.Tags;
using Javbuddy.Startup.Api;
using Javbuddy.Tests.TestSupport;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using NSubstitute;

namespace Javbuddy.Tests.Startup;

/// <summary>A library in which every sort of the movies, tags and clips gives another order, in either direction, and
/// integrations whose answer says what they were asked for, so a wrong default shows in the answer.</summary>
public sealed class ContractDefaultsFixture : IAsyncLifetime
{
    private const int Movies = 12;

    public McpToolsAppFactory App { get; } = new McpAllToolsAppFactory();

    public int ActorId { get; private set; }

    public int MovieId { get; private set; }

    public async Task InitializeAsync()
    {
        var start = new DateTime(2024, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        var everywhere = new Actor { FirstName = "Contract", LastName = "Default" };
        var others = Enumerable.Range(1, Movies).Select(i => new Actor { FirstName = $"Contract{i}", LastName = "Other" }).ToList();
        var movies = Enumerable.Range(0, Movies).Select(i =>
        {
            var movie = new Movie
            {
                Code = $"CONTRACT-{100 + i}",
                Status = i % 2 == 0 ? MovieStatus.Got : MovieStatus.Missing,
                // Every other key grows with i, so this one has to jump around to give an order of its own.
                FileAddedAt = start.AddDays(i * 5 % Movies),
                MetaReleaseDate = start.AddYears(-1).AddDays(i),
                LocalFileSizeBytes = 1000 + i,
                LastReviewedAt = i % 4 == 0 ? start : null,
                MediaVideoBitRateKbps = 100 + i,
                MetaRuntimeMinutes = 60 + i,
                IsFavorite = true,
                FavoritedAt = start.AddHours(i),
            };
            movie.MovieActors.Add(new MovieActor { Actor = everywhere });
            for (var j = 0; j < i; j++)
            {
                movie.MovieActors.Add(new MovieActor { Actor = others[j] });
                var created = start.AddDays(i * 5 % Movies).AddMinutes(j);
                movie.Scenes.Add(new Scene { StartSeconds = j * 100, EndSeconds = j * 100 + 50, CreatedAt = created });
                movie.Highlights.Add(new MovieHighlight { StartSeconds = j * 100, EndSeconds = j * 100 + 50, CreatedAt = created });
                movie.Apexes.Add(new MovieApex { Seconds = j * 100, CreatedAt = created });
            }
            return movie;
        }).ToList();

        await using (var db = await DbFactory.CreateDbContextAsync())
        {
            db.AddRange(movies);
            foreach (var (name, uses, age) in new[] { ("A", 1, 2), ("B", 3, 1), ("C", 0, 4), ("D", 2, 3) })
            {
                var tag = new Tag { Name = $"Contract {name}", CreatedAt = start.AddDays(age) };
                db.Tags.Add(tag);
                db.MovieTags.AddRange(movies.Take(uses).Select(movie => new MovieTag { Movie = movie, Tag = tag }));
                var actorTag = new Tag { Name = $"Contract actor {name}", IsActorTag = true, CreatedAt = start.AddDays(age) };
                db.Tags.Add(actorTag);
                db.MovieActorTags.AddRange(movies.Take(uses).Select(movie => new MovieActorTag { MovieActor = movie.MovieActors.Single(a => a.Actor == everywhere), Tag = actorTag }));
            }
            await db.SaveChangesAsync();
        }
        (ActorId, MovieId) = (everywhere.Id, movies[0].Id);

        App.QBittorrent.GetBaseUrlAsync(Arg.Any<CancellationToken>()).Returns("http://qbittorrent.test");
        App.QBittorrent.GetAllTorrentsAsync(Arg.Any<CancellationToken>()).Returns(new QBittorrentTorrentsResult(true,
            [.. new[] { "downloading", "stalledUP", "pausedDL", "error" }.Select((state, i) => new QBittorrentTorrentDto { Hash = new string((char)('a' + i), 40), Name = state, State = state, AddedOn = 1 + i })]));

        App.Browse.GetStateAsync(default).ReturnsForAnyArgs(new R18DevCatalogState(true, R18DevCatalogAvailability.Ready));
        App.Browse.CountAsync(default!, default).ReturnsForAnyArgs(new R18DevCatalogCounts(10, 10, 10, 10));
        App.Browse.BrowseRangeAsync(default!, default, default, default).ReturnsForAnyArgs(call =>
        {
            var filter = call.Arg<R18DevCatalogFilter>();
            return new R18DevReleaseBrowseResult(true, R18DevCatalogAvailability.Ready,
                [Row($"{filter.Status} vr:{filter.Vr} compilation:{filter.Compilation} hideDeleted:{filter.HidePreviouslyDeleted} {call.ArgAt<int>(1)}+{call.ArgAt<int>(2)}")]);
        });
        App.Browse.GetPreviewAsync(default!, default).ReturnsForAnyArgs(new R18DevMovieDetail("CONTRACT-900", "Contract", null, null, null, 120, null, null, null, null, null, null, [], [], null, []));
        App.Browse.GetRelatedAsync(default!, default, default).ReturnsForAnyArgs(call => new R18DevRelatedReleases(new R18DevCatalogRef(1, "Series"), null, [Row($"limit {call.ArgAt<int>(1)}")], 1));
        App.Browse.SuggestAsync(default!, default, default).ReturnsForAnyArgs(call => [Row($"limit {call.ArgAt<int>(1)}")]);
        App.Filmography.GetFilmographyAsync(default, default!, default, default).ReturnsForAnyArgs(new ActorFilmographyResult(true, 1, [Row("filmography")]));
    }

    private static R18DevReleaseRow Row(string asked) =>
        new(new R18DevFilmographyEntry("CONTRACT-900", asked, null, new DateOnly(2021, 1, 2), null), "missing", "Missing", "/movies/CONTRACT-900", "CONTRACT900");

    public IDbContextFactory<AppDbContext> DbFactory => App.Services.GetRequiredService<IDbContextFactory<AppDbContext>>();

    public async Task DisposeAsync() => await App.DisposeAsync();
}

/// <summary>What a route or tool does when something is left out is what the contract says it does: the default in the
/// OpenAPI document, the <c>take</c> in the committed <c>mcp-tools.json</c>, and the direction of each sort in the
/// committed <c>contract-values.json</c>. Each default's answer also has to differ from the other values', so a library
/// or an integration that answers everything alike can't hide a wrong one.</summary>
public sealed partial class ContractDefaultsTests(ContractDefaultsFixture fixture, McpAllSettingsAppFactory allSettingsFactory)
    : IClassFixture<ContractDefaultsFixture>, IClassFixture<McpAllSettingsAppFactory>
{
    private readonly HttpClient client = fixture.App.CreateApiClient();

    private static JsonNode Committed(string file) =>
        JsonNode.Parse(File.ReadAllText(Path.Combine(RepositoryRoot.Find(), "Javbuddy.Tests", "Snapshots", file)))!;

    private async Task<JsonNode> DocumentAsync() => JsonNode.Parse(await client.GetStringAsync("/api/v1/openapi.json"))!;

    private static IEnumerable<JsonNode> QueryParameters(JsonNode operation) =>
        (operation["parameters"]?.AsArray() ?? []).Where(p => (string?)p!["in"] == "query").Select(p => p!);

    private async Task<string> GetAsync(string url)
    {
        using var response = await client.GetAsync($"/api/v1{url}");
        var body = await response.Content.ReadAsStringAsync();
        Assert.True(response.IsSuccessStatusCode, $"{url}: {body}");
        return body;
    }

    private async Task<string> PostAsync(string url, JsonObject body)
    {
        using var response = await client.PostAsync($"/api/v1{url}", Json(body));
        // A problem's traceId is each request's own.
        return $"{(int)response.StatusCode} {TraceId().Replace(await response.Content.ReadAsStringAsync(), "")}";
    }

    private static StringContent Json(JsonObject body) => new(body.ToJsonString(), Encoding.UTF8, "application/json");

    private static async Task<string> CallAsync(McpClient mcp, string tool, params (string Name, object? Value)[] arguments)
    {
        var result = await mcp.CallToolAsync(tool, arguments.ToDictionary(a => a.Name, a => a.Value), cancellationToken: CancellationToken.None);
        Assert.True(result.IsError is not true, $"{tool}: {(result.Content[0] as TextContentBlock)?.Text}");
        return Assert.IsType<JsonElement>(result.StructuredContent).GetRawText();
    }

    /// <summary>Some values other than <paramref name="fallback"/> that a parameter or field takes.</summary>
    private static List<JsonNode> Others(JsonNode schema, JsonNode fallback) => fallback.GetValueKind() switch
    {
        JsonValueKind.True or JsonValueKind.False => [!(bool)fallback],
        JsonValueKind.Number => [(int)fallback + 1],
        _ => [.. schema["enum"]!.AsArray().Where(v => v is not null && (string)v! != (string)fallback!).Select(v => v!.DeepClone())],
    };

    [Fact]
    public async Task EveryDefaultOfAGetParameter_IsWhatTheRouteDoesWithoutIt()
    {
        var tried = new List<string>();
        foreach (var (path, operations) in (await DocumentAsync())["paths"]!.AsObject().Where(p => p.Value!["get"] is not null))
        {
            var query = QueryParameters(operations!["get"]!).ToList();
            foreach (var parameter in query.Where(p => p["schema"]!["default"] is not null))
            {
                var required = string.Concat(query.Where(p => p != parameter && (bool?)p["required"] == true)
                    .Select(p => $"{p["name"]}={p["schema"]!["enum"]?[0] ?? "contract"}&"));
                var url = $"{path["/api/v1".Length..].Replace("{id}", $"{fixture.ActorId}").Replace("{code}", "CONTRACT-900")}?{required}";
                var schema = parameter["schema"]!;
                var fallback = schema["default"]!;

                var without = await GetAsync(url);

                Assert.Equal(await GetAsync($"{url}{parameter["name"]}={fallback}"), without);
                foreach (var other in Others(schema, fallback))
                {
                    Assert.True(await GetAsync($"{url}{parameter["name"]}={other}") != without, $"GET {url} answers {parameter["name"]}={other} as its default {fallback}, so nothing shows which one it uses.");
                }
                tried.Add($"{path} {parameter["name"]}");
            }
        }
        Assert.Contains("/api/v1/clips sort", tried);
        Assert.Contains("/api/v1/movies/cleanup-queue unreviewedOnly", tried);
        Assert.Contains("/api/v1/tags sort", tried);
        Assert.Contains("/api/v1/catalog/releases includeDeleted", tried);
    }

    /// <summary>The defaults the test above can't try. One more in the document needs a test too.</summary>
    [Fact]
    public async Task EveryOtherDefault_HasATest()
    {
        var document = await DocumentAsync();
        var defaults = document["paths"]!.AsObject()
            .SelectMany(p => p.Value!.AsObject().Where(o => o.Key != "get").SelectMany(o => QueryParameters(o.Value!).Where(q => q["schema"]!["default"] is not null).Select(q => $"{o.Key} {p.Key} {q["name"]}")))
            .Concat(document["components"]!["schemas"]!.AsObject().SelectMany(s => (s.Value!["properties"]?.AsObject() ?? []).Where(f => f.Value!["default"] is not null).Select(f => $"{s.Key}.{f.Key}")));

        Assert.Equal(
            [
                "ActorAttributesFilter.transgender",
                "ActorMergeRequest.updateNfoOnDisk",
                "MovieQueryFilter.matchAllActorTags",
                "MovieQueryFilter.matchAllGenres",
                "MovieQueryRequest.skip",
                "MovieQueryRequest.sort",
                "MovieQueryRequest.take",
                // MovieWriteApiEndpointsTests has this one, whose default is the contract record's own.
                "NfoPushRequest.includeExternal",
                "TagBulkRequest.createReplacementRule",
                "TagMergeRequest.createReplacementRule",
                "delete /api/v1/movies/{id} deleteFiles",
                "delete /api/v1/movies/{id}/tags/{tagId} includeClips",
            ],
            defaults.Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task MovieQuery_WithoutAField_UsesTheDocumentsDefault()
    {
        var fields = (await DocumentAsync())["components"]!["schemas"]!["MovieQueryRequest"]!["properties"]!.AsObject();
        var without = await PostAsync("/movies/query", []);

        foreach (var (name, schema) in fields.Where(f => f.Value!["default"] is not null))
        {
            var fallback = schema!["default"]!;
            Assert.Equal(await PostAsync("/movies/query", new JsonObject { [name] = fallback.DeepClone() }), without);
            Assert.All(await Task.WhenAll(Others(schema, fallback).Select(other => PostAsync("/movies/query", new JsonObject { [name] = other }))), answer => Assert.NotEqual(without, answer));
        }
    }

    [Theory]
    [InlineData("matchAllGenres", "genres", "Contract B", "Contract D")]
    [InlineData("matchAllActorTags", null, null, null)]
    [InlineData("transgender", null, null, null)]
    public async Task MovieFilter_WithoutAFlag_IsItsDefault(string field, string? list, string? first, string? second)
    {
        // Only the genres have rows that tell the two apart; the other two are the contract record's own defaults.
        JsonObject Filter(JsonNode? value)
        {
            var filter = new JsonObject();
            if (list is not null) filter[list] = new JsonArray(first, second);
            var holder = field == "transgender" ? new JsonObject() : filter;
            if (field == "transgender") filter["actorAttributes"] = holder;
            if (value is not null) holder[field] = value;
            return new JsonObject { ["filter"] = filter };
        }
        var fallback = field == "transgender" ? (JsonNode)"any" : false;

        var without = await PostAsync("/movies/query", Filter(null));

        Assert.StartsWith("200 ", without, StringComparison.Ordinal);
        Assert.Equal(await PostAsync("/movies/query", Filter(fallback)), without);
        if (list is not null)
        {
            Assert.NotEqual(await PostAsync("/movies/query", Filter(true)), without);
        }
    }

    /// <summary>Everywhere movies are sorted, without <c>desc</c> each sort goes the committed way.</summary>
    [Fact]
    public async Task WithoutDesc_EverySortGoesTheCommittedWay_Everywhere()
    {
        await using var mcp = await fixture.App.ConnectMcpAsync();
        var lists = new Dictionary<string, Func<string?, bool?, Task<string>>>
        {
            ["GET /movies"] = (sort, desc) => GetAsync($"/movies?{Query(sort, desc)}"),
            ["GET /actors/{id}/movies"] = (sort, desc) => GetAsync($"/actors/{fixture.ActorId}/movies?{Query(sort, desc)}"),
            ["POST /movies/query"] = (sort, desc) => PostAsync("/movies/query", new JsonObject { ["sort"] = sort, ["desc"] = desc }),
            ["list_movies"] = (sort, desc) => CallAsync(mcp, "list_movies", ("sort", sort), ("desc", desc)),
        };
        var directions = Committed("contract-values.json")["api"]!["descendingByDefault"]!.AsObject();
        var defaultSort = (string)(await DocumentAsync())["components"]!["schemas"]!["MovieQueryRequest"]!["properties"]!["sort"]!["default"]!;

        foreach (var (name, list) in lists)
        {
            foreach (var (sort, descending) in directions.Select(d => ((string?)d.Key, (bool)d.Value!)).Append((null, (bool)directions[defaultSort]!)))
            {
                var without = await list(sort, null);
                Assert.True(without == await list(sort, descending), $"{name} doesn't sort by {sort ?? "its default"} {(descending ? "descending" : "ascending")} when desc is left out.");
                Assert.True(without != await list(sort, !descending), $"{name} sorts by {sort ?? "its default"} the same in both directions, so nothing shows which one it uses.");
            }
        }

        static string Query(string? sort, bool? desc) => $"{(sort is null ? "" : $"sort={sort}&")}{(desc is { } value ? $"desc={(value ? "true" : "false")}" : "")}";
    }

    /// <summary>Every tool with a <c>take</c>, without it, answers a page of the committed default size from the
    /// start.</summary>
    [Fact]
    public async Task EveryToolWithoutTakeAndSkip_UsesTheCommittedDefaults()
    {
        var tools = Committed("mcp-tools.json")["tools"]!.AsObject().Concat(Committed("mcp-tools.json")["destructiveTools"]!.AsObject())
            .Concat(Committed("mcp-tools.json")["watchHistoryTools"]!.AsObject())
            .Where(t => t.Value!["inputSchema"]!["properties"]!["take"] is not null).ToList();
        await using var mcp = await fixture.App.ConnectMcpAsync();
        Assert.NotEmpty(tools);

        foreach (var (name, tool) in tools)
        {
            (string, object?)[] required = [.. (tool!["inputSchema"]!["required"]?.AsArray() ?? []).Select(r => (string)r!).Select(argument => (argument, argument switch
            {
                "actorId" => (object?)fixture.ActorId,
                "kind" => name == "list_filter_options" ? "studio" : "scene",
                "query" => "contract",
                _ => throw new InvalidOperationException($"{name} needs a value for {argument} here."),
            }))];
            // Named by actorId or actorName, so its schema requires neither.
            if (name == "get_actor_missing_releases" && required.Length == 0) required = [("actorId", fixture.ActorId)];
            var expected = (int)tool["inputSchema"]!["properties"]!["take"]!["default"]!;

            var answer = JsonNode.Parse(await CallAsync(mcp, name, required))!;

            if (name == "search_library")
            {
                Assert.Equal(expected, answer["movies"]!.AsArray().Count);
                continue;
            }
            var page = name == "get_actor_photos" ? answer["photos"]! : answer;
            Assert.True((int)page["take"]! == expected && (int)page["skip"]! == 0, $"{name} answers {page["take"]} from {page["skip"]} without take and skip, not {expected} from 0.");
        }
    }

    /// <summary>A tool's other defaults are its REST route's. (Actor tags have no route of their own; list_actor_tags
    /// sorts as the tags' route does.)</summary>
    [Theory]
    [InlineData("list_movies", "/api/v1/movies")]
    [InlineData("list_cleanup_queue", "/api/v1/movies/cleanup-queue")]
    [InlineData("find_clips", "/api/v1/clips")]
    [InlineData("list_tags", "/api/v1/tags")]
    [InlineData("list_actor_tags", "/api/v1/tags")]
    [InlineData("list_client_torrents", "/api/v1/torrents")]
    [InlineData("browse_catalog", "/api/v1/catalog/releases")]
    public async Task AToolsDefaults_AreItsRoutes(string tool, string path)
    {
        var parameters = QueryParameters((await DocumentAsync())["paths"]![path]!["get"]!)
            .Where(p => p["schema"]!["default"] is not null && (string?)p["name"] is not ("take" or "skip")).ToList();
        await using var mcp = await fixture.App.ConnectMcpAsync();
        (string, object?)[] required = tool == "find_clips" ? [("kind", "scene")] : [];
        var without = await CallAsync(mcp, tool, required);

        Assert.NotEmpty(parameters);
        foreach (var parameter in parameters)
        {
            var name = (string)parameter["name"]!;
            var fallback = parameter["schema"]!["default"]!;
            Assert.Equal(await CallAsync(mcp, tool, [.. required, (name, fallback)]), without);
            foreach (var other in Others(parameter["schema"]!, fallback))
            {
                Assert.True(await CallAsync(mcp, tool, [.. required, (name, other)]) != without, $"{tool} answers {name}={other} as it does without {name}.");
            }
        }
    }

    [Theory]
    [InlineData("POST /tags/bulk")]
    [InlineData("POST /tags/{id}/merge")]
    [InlineData("merge_tags")]
    public async Task MergingTags_AddsAReplacementRuleOnlyWhenAsked(string how)
    {
        var app = allSettingsFactory;
        var dbFactory = app.Services.GetRequiredService<IDbContextFactory<AppDbContext>>();
        foreach (var asked in new bool?[] { null, true })
        {
            var source = await dbFactory.AddAsync(new Tag { Name = $"{how} {asked} source" });
            var target = await dbFactory.AddAsync(new Tag { Name = $"{how} {asked} target" });

            if (how == "merge_tags")
            {
                await using var mcp = await app.ConnectMcpAsync();
                (string, object?)[] flag = asked is null ? [] : [("createReplacementRule", asked)];
                await CallAsync(mcp, how, [("sourceTagIds", new[] { source.Id }), ("targetTagId", target.Id), .. flag]);
            }
            else
            {
                var body = new JsonObject { ["targetTagId"] = target.Id };
                if (asked is not null) body["createReplacementRule"] = asked;
                if (how == "POST /tags/bulk")
                {
                    body["action"] = "merge";
                    body["tagIds"] = new JsonArray(source.Id);
                }
                using var http = app.CreateApiClient();
                using var response = await http.PostAsync(how == "POST /tags/bulk" ? "/api/v1/tags/bulk" : $"/api/v1/tags/{source.Id}/merge", Json(body));
                Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
            }

            await using var db = await dbFactory.CreateDbContextAsync();
            Assert.False(await db.Tags.AnyAsync(t => t.Id == source.Id));
            Assert.Equal(asked == true, await db.TagReplacementRules.AnyAsync(r => r.TargetTagId == target.Id));
        }
    }

    [Fact]
    public async Task DeletingAMovie_KeepsItsFiles_UnlessAsked()
    {
        var movies = Substitute.For<IMovieService>();
        var details = Substitute.For<IMovieDetailQueryService>();
        details.GetByIdAsync(1, Arg.Any<CancellationToken>()).Returns(new Movie { Id = 1, Code = "CONTRACT-1" });
        movies.DeleteAsync(default).ReturnsForAnyArgs(OperationResult.Ok());

        await MovieWriteApiEndpoints.DeleteAsync(1, null, movies, details, CancellationToken.None);

        await movies.Received(1).DeleteAsync(1, false, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task TakingATagOffAMovie_LeavesItsClips_UnlessAsked()
    {
        var tags = Substitute.For<ITagService>();
        var details = Substitute.For<IMovieDetailQueryService>();
        details.ExistsAsync(1, Arg.Any<CancellationToken>()).Returns(true);
        tags.GetByIdAsync(2, Arg.Any<CancellationToken>()).Returns(new Tag { Id = 2, Name = "Contract" });
        tags.RemoveTagFromMovieAsync(1, 2, Arg.Any<CancellationToken>()).Returns(new OperationResult(false, "Stop here."));

        await MovieWriteApiEndpoints.RemoveTagAsync(1, 2, null, tags, details, CancellationToken.None);

        await tags.Received(1).RemoveTagFromMovieAsync(1, 2, Arg.Any<CancellationToken>());
        await tags.DidNotReceiveWithAnyArgs().RemoveTagFromMovieAndClipsAsync(default, default, default);
    }

    [Fact]
    public async Task MergingActors_LeavesTheNfoFiles_UnlessAsked()
    {
        var actors = Substitute.For<IActorService>();
        var merges = Substitute.For<IActorMergeService>();
        actors.GetByIdAsync(1, Arg.Any<CancellationToken>()).Returns(new Actor { Id = 1, FirstName = "Contract" });
        actors.ExistsAsync(2, Arg.Any<CancellationToken>()).Returns(true);
        merges.MergeAsync(default, default, default, default).ReturnsForAnyArgs(new ActorOperationResult(false, "Stop here."));

        await ActorWriteApiEndpoints.MergeAsync(1, new(2), actors, merges, CancellationToken.None);

        await merges.Received(1).MergeAsync(1, 2, false, Arg.Any<CancellationToken>());
    }

    /// <summary>A list the document gives no <c>maxItems</c> has no limit: many times the same value is answered as one
    /// is.</summary>
    [Fact]
    public async Task EveryListWithoutALimitInTheDocument_HasNone()
    {
        var requests = new Dictionary<string, (string Url, Func<JsonObject, JsonObject> Body)>
        {
            ["MovieQueryFilter"] = ("/movies/query", fields => new JsonObject { ["filter"] = fields }),
            ["ActorAttributesFilter"] = ("/movies/query", fields => new JsonObject { ["filter"] = new JsonObject { ["actorAttributes"] = fields } }),
            ["MovieBulkEditRequest"] = ("/movies/bulk", fields => { fields["movieIds"] = new JsonArray(fixture.MovieId); return fields; }),
            ["JavinizerApplyRequest"] = ($"/movies/{fixture.MovieId}/metadata/javinizer/apply", fields => { fields["fetchId"] = "none"; return fields; }),
        };
        var document = await DocumentAsync();
        foreach (var (schema, definition) in document["components"]!["schemas"]!.AsObject().Where(s => s.Value!["additionalProperties"] is JsonValue))
        {
            foreach (var (field, list) in (definition!["properties"]?.AsObject() ?? []).Where(f => f.Value!["items"] is not null && f.Value["maxItems"] is null))
            {
                Assert.True(requests.TryGetValue(schema, out var request), $"{schema}.{field} has no maxItems: give this test a request to try it with.");
                var item = Resolve(document, list!["items"]!);
                JsonNode value = item["enum"] is { } values ? values[0]!.DeepClone() : item["type"]!.ToJsonString() == "\"string\"" ? "E" : 1_000_001;

                async Task<string> AnswerAsync(int count) =>
                    await PostAsync(request.Url, request.Body(new JsonObject { [field] = new JsonArray([.. Enumerable.Range(0, count).Select(_ => value.DeepClone())]) }));

                Assert.Equal(await AnswerAsync(1), await AnswerAsync(1000));
            }
        }
    }

    private static JsonNode Resolve(JsonNode document, JsonNode schema) =>
        (string?)schema["$ref"] is { } reference ? document["components"]!["schemas"]![reference.Split('/')[^1]]! : schema;

    [GeneratedRegex("\"traceId\":\"[^\"]*\"")]
    private static partial Regex TraceId();
}
