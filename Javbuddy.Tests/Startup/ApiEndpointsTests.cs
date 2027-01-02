using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Javbuddy.Data;
using Javbuddy.Models;
using Javbuddy.Services.Tasks;
using Javbuddy.Startup;
using Javbuddy.Tests.TestSupport;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Javbuddy.Tests.Startup;

/// <summary>The public API against the real app (in-memory TestServer): its key check, that it leaves the rest of the
/// app anonymous, each route's JSON shape, and the OpenAPI document.</summary>
public sealed class ApiEndpointsTests(ApiAppFactory factory) : IClassFixture<ApiAppFactory>
{
    private static void AssertUtc(JsonElement value) => Assert.EndsWith("Z", value.GetString());

    private async Task SeedAsync(Action<AppDbContext> seed)
    {
        var dbFactory = factory.Services.GetRequiredService<IDbContextFactory<AppDbContext>>();
        await using var db = await dbFactory.CreateDbContextAsync();
        seed(db);
        await db.SaveChangesAsync();
    }

    [Fact]
    public async Task NoKey_Is401ProblemDetails()
    {
        var response = await factory.CreateApiClient(key: null).GetAsync("/api/v1/system/status");

        await response.ProblemAsync(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task WrongKey_Is401_HoweverItIsSent()
    {
        var client = factory.CreateApiClient(key: null);

        await (await client.SendAsync(new HttpRequestMessage(HttpMethod.Get, "/api/v1/system/tasks") { Headers = { { "X-Api-Key", "wrong" } } })).ProblemAsync(HttpStatusCode.Unauthorized);
        await (await client.SendAsync(new HttpRequestMessage(HttpMethod.Get, "/api/v1/system/tasks") { Headers = { Authorization = new AuthenticationHeaderValue("Bearer", "wrong") } })).ProblemAsync(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task CorrectKey_IsAcceptedAsHeaderOrBearer()
    {
        var client = factory.CreateApiClient(key: null);

        var header = await client.SendAsync(new HttpRequestMessage(HttpMethod.Get, "/api/v1/system/tasks") { Headers = { { "X-Api-Key", ApiAppFactory.Key } } });
        var bearer = await client.SendAsync(new HttpRequestMessage(HttpMethod.Get, "/api/v1/system/tasks") { Headers = { Authorization = new AuthenticationHeaderValue("Bearer", ApiAppFactory.Key) } });

        Assert.Equal(HttpStatusCode.OK, header.StatusCode);
        Assert.Equal(HttpStatusCode.OK, bearer.StatusCode);
    }

    /// <summary>Every mapped /api/v1 route except the OpenAPI document, which is public.</summary>
    private List<RouteEndpoint> ApiRoutes() =>
        [.. factory.Services.GetRequiredService<EndpointDataSource>().Endpoints
            .OfType<RouteEndpoint>()
            .Where(e => e.RoutePattern.RawText?.StartsWith("/api/v1/", StringComparison.Ordinal) == true
                && !e.RoutePattern.RawText.EndsWith("openapi.json", StringComparison.Ordinal))];

    // API-7 (#293): a route mapped outside the group that requires the key would be public without anyone noticing.
    [Fact]
    public async Task EveryApiRoute_RequiresTheApiPolicy_AndAnswers401WithoutAKey()
    {
        var client = factory.CreateApiClient(key: null);
        var routes = ApiRoutes();
        Assert.NotEmpty(routes);

        foreach (var route in routes)
        {
            var pattern = route.RoutePattern.RawText!;
            Assert.True(route.Metadata.GetOrderedMetadata<IAuthorizeData>().Any(a => a.Policy == ApiEndpoints.AuthorizationPolicy), $"{pattern} doesn't require the Api policy");
            Assert.True(route.Metadata.GetMetadata<IAllowAnonymous>() is null, $"{pattern} allows anonymous calls");
            var url = System.Text.RegularExpressions.Regex.Replace(pattern, @"\{[^}]+\}", "1").TrimEnd('/');
            foreach (var method in route.Metadata.GetMetadata<IHttpMethodMetadata>()!.HttpMethods)
            {
                var response = await client.SendAsync(new HttpRequestMessage(new HttpMethod(method), url));
                Assert.True(response.StatusCode == HttpStatusCode.Unauthorized, $"{method} {url} answered {(int)response.StatusCode} without a key");
            }
        }
    }

    // API-2 (#279): the query-string key source was dropped before 1.0, so a key in the URL can't leak into proxy
    // logs; even the correct key there is a 401, and the 401 no longer advertises it.
    [Fact]
    public async Task KeyInTheQueryString_IsNotAccepted()
    {
        var response = await factory.CreateApiClient(key: null).GetAsync($"/api/v1/system/tasks?apikey={ApiAppFactory.Key}");

        await response.ProblemAsync(HttpStatusCode.Unauthorized);
        Assert.DoesNotContain("apikey", await response.Content.ReadAsStringAsync(), StringComparison.OrdinalIgnoreCase);
    }

    // API-11 (#279): a body or parameter minimal-API binding refuses (malformed JSON, an enum name the contract
    // doesn't have, a number that isn't one) is the documented 400 ValidationProblem naming the field, not a bare 400 or
    // the developer exception page.
    [Theory]
    [InlineData("PUT", "/api/v1/movies/1/status", """{"status":"owned"}""", "status")]
    [InlineData("PUT", "/api/v1/movies/1/status", """{"status":""", "")]
    [InlineData("PUT", "/api/v1/movies/1/favorite", """{"value":"yes"}""", "value")]
    [InlineData("POST", "/api/v1/movies/bulk", """{"movieIds":[1,"x"],"status":"got"}""", "movieIds[1]")]
    [InlineData("GET", "/api/v1/movies?take=abc", "", "take")]
    [InlineData("GET", "/api/v1/movies?favorite=maybe", "", "favorite")]
    public async Task BindingFailures_AreValidationProblems_NamingTheField(string method, string url, string json, string field)
    {
        var request = new HttpRequestMessage(new HttpMethod(method), url);
        if (json.Length > 0) request.Content = new StringContent(json, System.Text.Encoding.UTF8, "application/json");

        var response = await factory.CreateApiClient().SendAsync(request);

        await response.ProblemAsync(HttpStatusCode.BadRequest);
        using var problem = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var errors = problem.RootElement.GetProperty("errors");
        Assert.True(errors.TryGetProperty(field, out var messages), errors.GetRawText());
        Assert.DoesNotContain("System.", messages[0].GetString(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("take=abc", "take", "take must be a whole number; \"abc\" isn't.")]
    [InlineData("skip=1.5", "skip", "skip must be a whole number; \"1.5\" isn't.")]
    [InlineData("favorite=maybe", "favorite", "favorite must be true or false; \"maybe\" isn't.")]
    public async Task AQueryValueOfTheWrongType_SaysWhatTheParameterTakes(string query, string field, string message)
    {
        var problem = await (await factory.CreateApiClient().GetAsync($"/api/v1/movies?{query}")).ProblemAsync(HttpStatusCode.BadRequest);

        Assert.Equal(message, problem.GetProperty("errors").GetProperty(field)[0].GetString());
    }

    [Fact]
    public async Task ABodyThatIsntJson_Is415ProblemDetails()
    {
        var response = await factory.CreateApiClient().PutAsync("/api/v1/movies/1/status", new StringContent("status=got", System.Text.Encoding.UTF8, "text/plain"));

        await response.ProblemAsync(HttpStatusCode.UnsupportedMediaType);
    }

    [Fact]
    public async Task Docs_LoadWithoutAKey()
    {
        var client = factory.CreateApiClient(key: null);

        var document = await client.GetAsync("/api/v1/openapi.json");
        var scalar = await client.GetAsync("/api/docs");
        var scalarScript = await client.GetAsync("/api/docs/scalar.aspnetcore.js");

        Assert.Equal(HttpStatusCode.OK, document.StatusCode);
        Assert.Equal(HttpStatusCode.OK, scalar.StatusCode);
        Assert.Equal("text/html", scalar.Content.Headers.ContentType?.MediaType);
        var html = await scalar.Content.ReadAsStringAsync();
        Assert.Contains("api/v1/openapi.json", html);
        Assert.DoesNotContain(ApiAppFactory.Key, html);
        Assert.Equal(HttpStatusCode.OK, scalarScript.StatusCode);
    }

    [Fact]
    public async Task ApiKeyScheme_IsNotTheDefaultScheme_SoOnlyTheApiPolicyRunsIt()
    {
        var schemes = factory.Services.GetRequiredService<IAuthenticationSchemeProvider>();

        Assert.NotNull(await schemes.GetSchemeAsync("ApiKey"));
        Assert.Null(await schemes.GetDefaultAuthenticateSchemeAsync());
        Assert.Null(await schemes.GetDefaultChallengeSchemeAsync());
    }

    [Fact]
    public async Task MediaRoutesAndPages_StayAnonymous()
    {
        var client = factory.CreateApiClient(key: null);

        var stream = await client.GetAsync("/stream/movies/1");
        var page = await client.GetAsync("/system/tasks");

        Assert.Equal(HttpStatusCode.NotFound, stream.StatusCode);
        Assert.Equal(HttpStatusCode.OK, page.StatusCode);
        Assert.Equal("text/html", page.Content.Headers.ContentType?.MediaType);
    }

    [Fact]
    public async Task UnknownApiRoute_Is404ProblemDetails()
    {
        await (await factory.CreateApiClient().GetAsync("/api/v1/no-such-route")).ProblemAsync(HttpStatusCode.NotFound);
        await (await factory.CreateApiClient().GetAsync("/api/no-such-version/system/status")).ProblemAsync(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task WrongMethod_Is405ProblemDetails()
    {
        var response = await factory.CreateApiClient().PostAsync("/api/v1/system/status", content: null);

        await response.ProblemAsync(HttpStatusCode.MethodNotAllowed);
    }

    [Fact]
    public async Task UnknownPage_StillGetsTheHtmlNotFoundPage()
    {
        var response = await factory.CreateApiClient(key: null).GetAsync("/no-such-page");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal("text/html", response.Content.Headers.ContentType?.MediaType);
    }

    [Fact]
    public async Task SystemStatus_ReportsVersionMigrationsAndIntegrations()
    {
        var status = await (await factory.CreateApiClient().GetAsync("/api/v1/system/status")).JsonAsync();

        Assert.Matches(@"^\d+\.\d+\.\d+", status.GetProperty("version").GetString());
        AssertUtc(status.GetProperty("startedAt"));
        Assert.True(status.GetProperty("migrations").GetProperty("applied").GetInt32() > 0);
        Assert.Equal(0, status.GetProperty("migrations").GetProperty("pending").GetArrayLength());
        Assert.Contains(status.GetProperty("healthMessages").EnumerateArray(), m => m.GetString()!.StartsWith("Prowlarr is not configured", StringComparison.Ordinal));
        var prowlarr = status.GetProperty("integrations").EnumerateArray().Single(i => i.GetProperty("name").GetString() == "Prowlarr");
        Assert.False(prowlarr.GetProperty("configured").GetBoolean());
        Assert.False(prowlarr.GetProperty("healthy").GetBoolean());
    }

    [Fact]
    public async Task SystemTasks_ListsTasksBySlug_AndTheirRunsWithStatusNames()
    {
        var queued = new DateTime(2026, 1, 2, 3, 0, 0, DateTimeKind.Utc);
        await SeedAsync(db => db.ScheduledTaskRuns.Add(new ScheduledTaskRun
        {
            TaskName = "Movie Discovery Scan",
            QueuedAt = queued,
            StartedAt = queued.AddSeconds(1),
            EndedAt = queued.AddSeconds(31),
            Success = true,
            ResultSummary = "found 3",
        }));

        var tasks = await (await factory.CreateApiClient().GetAsync("/api/v1/system/tasks")).JsonAsync();

        var discovery = tasks.GetProperty("tasks").EnumerateArray().Single(t => t.GetProperty("slug").GetString() == "movie-discovery-scan");
        Assert.Equal("Movie Discovery Scan", discovery.GetProperty("name").GetString());
        Assert.True(discovery.GetProperty("intervalSeconds").GetInt64() > 0);
        Assert.Equal(30, discovery.GetProperty("lastDurationSeconds").GetDouble());
        AssertUtc(discovery.GetProperty("lastRunAt"));
        AssertUtc(discovery.GetProperty("nextRunAt"));
        var run = tasks.GetProperty("history").EnumerateArray().Single(r => r.GetProperty("summary").GetString() == "found 3");
        Assert.Equal("movie-discovery-scan", run.GetProperty("slug").GetString());
        Assert.Equal("succeeded", run.GetProperty("status").GetString());
        Assert.Equal("2026-01-02T03:00:00Z", run.GetProperty("queuedAt").GetString());
    }

    [Fact]
    public async Task SystemTask_GivesTheLatestAndLastCompletedRun()
    {
        var queued = new DateTime(2026, 1, 2, 3, 0, 0, DateTimeKind.Utc);
        await SeedAsync(db =>
        {
            db.ScheduledTaskRuns.Add(new ScheduledTaskRun { TaskName = "Trickplay Backfill", QueuedAt = queued, StartedAt = queued, EndedAt = queued.AddMinutes(1), ErrorMessage = "boom" });
            db.ScheduledTaskRuns.Add(new ScheduledTaskRun { TaskName = "Trickplay Backfill", QueuedAt = queued.AddHours(1), StartedAt = queued.AddHours(1), ProgressCurrent = 2, ProgressTotal = 5 });
        });

        var task = await (await factory.CreateApiClient().GetAsync("/api/v1/system/tasks/trickplay-backfill")).JsonAsync();

        Assert.Equal("trickplay-backfill", task.GetProperty("slug").GetString());
        Assert.Equal("Trickplay Backfill", task.GetProperty("name").GetString());
        Assert.Equal("running", task.GetProperty("latest").GetProperty("status").GetString());
        Assert.Equal(2, task.GetProperty("latest").GetProperty("progressCurrent").GetInt32());
        Assert.Equal("failed", task.GetProperty("lastCompleted").GetProperty("status").GetString());
        Assert.Equal("boom", task.GetProperty("lastCompleted").GetProperty("error").GetString());
    }

    [Fact]
    public async Task SystemTask_UnknownSlug_Is404ProblemDetails()
    {
        await (await factory.CreateApiClient().GetAsync("/api/v1/system/tasks/no-such-task")).ProblemAsync(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task SystemTaskRun_Is202_WithTheQueuedRun_AndLocationToPoll()
    {
        var tracker = factory.Services.GetRequiredService<ScheduledTaskRunTracker>();

        var response = await factory.CreateApiClient().PostAsync("/api/v1/system/tasks/jellyfin-link-sync/run", content: null);

        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        Assert.Equal("/api/v1/system/tasks/jellyfin-link-sync", response.Headers.Location?.OriginalString);
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal("jellyfin-link-sync", document.RootElement.GetProperty("slug").GetString());
        Assert.Equal("Jellyfin Link Sync", document.RootElement.GetProperty("latest").GetProperty("taskName").GetString());
        await tracker.WaitUntilIdleAsync("Jellyfin Link Sync").WaitAsync(TimeSpan.FromSeconds(30));
    }

    [Fact]
    public async Task SystemTaskRun_AlreadyRunning_Is409_AndUnknownSlug_Is404()
    {
        var tracker = factory.Services.GetRequiredService<ScheduledTaskRunTracker>();
        Assert.True(tracker.TryBegin("Library Maintenance"));
        try
        {
            await (await factory.CreateApiClient().PostAsync("/api/v1/system/tasks/library-maintenance/run", content: null)).ProblemAsync(HttpStatusCode.Conflict);
        }
        finally
        {
            tracker.Release("Library Maintenance");
        }

        await (await factory.CreateApiClient().PostAsync("/api/v1/system/tasks/no-such-task/run", content: null)).ProblemAsync(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task SystemDiskSpace_ListsLocationsWithTheirSpace()
    {
        var locations = (await (await factory.CreateApiClient().GetAsync("/api/v1/system/diskspace")).JsonAsync()).GetProperty("items");

        Assert.True(locations.GetArrayLength() > 0);
        var data = locations[0];
        Assert.Equal("Data", data.GetProperty("label").GetString());
        Assert.False(data.TryGetProperty("path", out _));
        Assert.True(data.GetProperty("totalBytes").GetInt64() > 0);
        Assert.Equal(
            data.GetProperty("totalBytes").GetInt64() - data.GetProperty("freeBytes").GetInt64(),
            data.GetProperty("usedBytes").GetInt64());
    }

    [Fact]
    public async Task Search_ReturnsMoviesAndActorsWithLinks()
    {
        await SeedAsync(db =>
        {
            db.Movies.Add(new Movie { Code = "APISRCH-001", MetaTitle = "Api Search Movie", MetaSourceName = "r18dev", Status = MovieStatus.Got, IsFavorite = true });
            db.Actors.Add(new Actor { FirstName = "Apisearch", LastName = "Actor" });
        });

        var results = await (await factory.CreateApiClient().GetAsync("/api/v1/search?q=apisrch")).JsonAsync();
        var actors = await (await factory.CreateApiClient().GetAsync("/api/v1/search?q=Apisearch&take=1")).JsonAsync();

        var movie = Assert.Single(results.GetProperty("movies").EnumerateArray());
        Assert.Equal("APISRCH-001", movie.GetProperty("code").GetString());
        Assert.Equal("Api Search Movie", movie.GetProperty("title").GetString());
        Assert.Equal("got", movie.GetProperty("status").GetString());
        Assert.True(movie.GetProperty("isFavorite").GetBoolean());
        Assert.Equal("/movies/APISRCH-001", movie.GetProperty("webUrl").GetString());
        Assert.StartsWith("/image-cache/APISRCH-001/poster/thumb", movie.GetProperty("posterUrl").GetString());
        var actor = Assert.Single(actors.GetProperty("actors").EnumerateArray());
        Assert.Equal("Actor Apisearch", actor.GetProperty("name").GetString());
        Assert.Equal("/actors/Actor%20Apisearch", actor.GetProperty("webUrl").GetString());
        Assert.Equal(JsonValueKind.Null, actor.GetProperty("imageUrl").ValueKind);
    }

    [Fact]
    public async Task Search_CountsAllMatches_NotOnlyThoseReturned()
    {
        await SeedAsync(db =>
        {
            db.Movies.AddRange(Enumerable.Range(1, 3).Select(i => new Movie { Code = $"APITOT-00{i}" }));
            db.Actors.AddRange(Enumerable.Range(1, 3).Select(i => new Actor { FirstName = $"Apitot{i}", LastName = "Actor" }));
        });

        var results = await (await factory.CreateApiClient().GetAsync("/api/v1/search?q=apitot&take=2")).JsonAsync();

        Assert.Equal(2, results.GetProperty("movies").GetArrayLength());
        Assert.Equal(3, results.GetProperty("movieTotal").GetInt32());
        Assert.Equal(2, results.GetProperty("actors").GetArrayLength());
        Assert.Equal(3, results.GetProperty("actorTotal").GetInt32());
    }

    [Theory]
    [InlineData("/api/v1/search")]
    [InlineData("/api/v1/search?q=%20")]
    [InlineData("/api/v1/search?q=abc&take=0")]
    [InlineData("/api/v1/search?q=abc&take=51")]
    public async Task Search_BadParameters_Is400ValidationProblem(string url)
    {
        await (await factory.CreateApiClient().GetAsync(url)).ProblemAsync(HttpStatusCode.BadRequest);
    }

    /// <summary>A route pattern as the OpenAPI document writes it: without route constraints ("{id:int}" → "{id}") or a
    /// trailing slash.</summary>
    private static string DocumentedPath(string pattern) =>
        System.Text.RegularExpressions.Regex.Replace(pattern, @"\{(\w+):[^}]+\}", "{$1}").TrimEnd('/');

    [Fact]
    public async Task OpenApi_GivesTheVersionSystemStatusReports()
    {
        var document = await (await factory.CreateApiClient(key: null).GetAsync("/api/v1/openapi.json")).JsonAsync();
        var status = await (await factory.CreateApiClient().GetAsync("/api/v1/system/status")).JsonAsync();

        Assert.Equal(status.GetProperty("version").GetString(), document.GetProperty("info").GetProperty("version").GetString());
    }

    [Fact]
    public async Task OpenApiDocument_ListsEveryApiRouteWithTheKeyRequirement()
    {
        var document = await (await factory.CreateApiClient(key: null).GetAsync("/api/v1/openapi.json")).JsonAsync();

        var mapped = ApiRoutes()
            .SelectMany(e => e.Metadata.GetMetadata<IHttpMethodMetadata>()!.HttpMethods.Select(m => (Path: DocumentedPath(e.RoutePattern.RawText!), Method: m.ToLowerInvariant())))
            .ToHashSet();
        var documented = document.GetProperty("paths").EnumerateObject()
            .SelectMany(path => path.Value.EnumerateObject().Select(op => (Path: path.Name, Method: op.Name, Operation: op.Value)))
            .ToList();

        Assert.NotEmpty(mapped);
        Assert.Equal(mapped.OrderBy(r => r.Path).ThenBy(r => r.Method), documented.Select(r => (r.Path, r.Method)).OrderBy(r => r.Path).ThenBy(r => r.Method));
        Assert.All(documented, route =>
        {
            var schemes = route.Operation.GetProperty("security").EnumerateArray().SelectMany(r => r.EnumerateObject().Select(s => s.Name)).ToList();
            Assert.Equal(["ApiKey", "Bearer"], schemes);
            Assert.NotEmpty(route.Operation.GetProperty("tags").EnumerateArray());
            Assert.False(string.IsNullOrEmpty(route.Operation.GetProperty("summary").GetString()));
            Assert.True(route.Operation.GetProperty("responses").TryGetProperty("401", out _));
        });
        var apiKey = document.GetProperty("components").GetProperty("securitySchemes").GetProperty("ApiKey");
        Assert.Equal("X-Api-Key", apiKey.GetProperty("name").GetString());
        Assert.Equal("header", apiKey.GetProperty("in").GetString());
        Assert.Equal("bearer", document.GetProperty("components").GetProperty("securitySchemes").GetProperty("Bearer").GetProperty("scheme").GetString());
    }

    [Theory]
    [InlineData("/api/v1/movies/status", "post")]
    [InlineData("/api/v1/movies", "get")]
    [InlineData("/api/v1/movies/query", "post")]
    [InlineData("/api/v1/movies/options", "get")]
    [InlineData("/api/v1/movies/missing", "get")]
    [InlineData("/api/v1/movies/cleanup-queue", "get")]
    [InlineData("/api/v1/movies/lookup", "get")]
    [InlineData("/api/v1/movies/by-code/{code}", "get")]
    [InlineData("/api/v1/movies/{id}", "get")]
    [InlineData("/api/v1/movies/{id}/files", "get")]
    [InlineData("/api/v1/movies/{id}/cast", "get")]
    [InlineData("/api/v1/movies/{id}/nfo", "get")]
    [InlineData("/api/v1/movies/{id}/delete-preview", "get")]
    [InlineData("/api/v1/parse", "get")]
    [InlineData("/api/v1/movies/{id}/clips", "get")]
    [InlineData("/api/v1/clips", "get")]
    [InlineData("/api/v1/clips/options", "get")]
    [InlineData("/api/v1/actors", "get")]
    [InlineData("/api/v1/actors/{id}", "get")]
    [InlineData("/api/v1/actors/{id}/movies", "get")]
    [InlineData("/api/v1/actors/{id}/missing-releases", "get")]
    [InlineData("/api/v1/actors/{id}/photos", "get")]
    [InlineData("/api/v1/tags", "get")]
    [InlineData("/api/v1/tags/{id}", "get")]
    [InlineData("/api/v1/tags/tree", "get")]
    [InlineData("/api/v1/tags/rules", "get")]
    [InlineData("/api/v1/statistics/{area}", "get")]
    [InlineData("/api/v1/catalog/releases", "get")]
    [InlineData("/api/v1/catalog/releases/{code}", "get")]
    [InlineData("/api/v1/catalog/releases/{code}/related", "get")]
    [InlineData("/api/v1/catalog/suggest", "get")]
    [InlineData("/api/v1/discover", "get")]
    [InlineData("/api/v1/discover/{candidateId}", "get")]
    [InlineData("/api/v1/nfo/push/{id}", "get")]
    [InlineData("/api/v1/queue", "get")]
    [InlineData("/api/v1/queue/status", "get")]
    [InlineData("/api/v1/history", "get")]
    [InlineData("/api/v1/history/deleted", "get")]
    [InlineData("/api/v1/torrents", "get")]
    public async Task OpenApiDocument_ListsTheReadRoutes(string path, string method)
    {
        var document = await (await factory.CreateApiClient(key: null).GetAsync("/api/v1/openapi.json")).JsonAsync();

        var operation = document.GetProperty("paths").GetProperty(path).GetProperty(method);

        Assert.False(string.IsNullOrEmpty(operation.GetProperty("summary").GetString()));
        Assert.True(operation.GetProperty("responses").TryGetProperty("200", out _));
    }

    [Theory]
    [InlineData("/api/v1/system/tasks/{slug}/run", "post", "202")]
    [InlineData("/api/v1/movies", "post", "201")]
    [InlineData("/api/v1/movies/bulk", "post", "200")]
    [InlineData("/api/v1/movies/{id}/status", "put", "200")]
    [InlineData("/api/v1/movies/{id}/favorite", "put", "200")]
    [InlineData("/api/v1/movies/{id}/metadata", "patch", "200")]
    [InlineData("/api/v1/movies/{id}/files/{fileId}", "patch", "200")]
    [InlineData("/api/v1/movies/{id}/review/snooze", "post", "200")]
    [InlineData("/api/v1/movies/{id}/review/unsnooze", "post", "200")]
    [InlineData("/api/v1/movies/{id}/review/blacklisted", "put", "200")]
    [InlineData("/api/v1/movies/{id}/review/reviewed", "post", "200")]
    [InlineData("/api/v1/movies/{id}/actors", "post", "200")]
    [InlineData("/api/v1/movies/{id}/actors/{actorId}", "delete", "200")]
    [InlineData("/api/v1/movies/{id}/cast", "delete", "200")]
    [InlineData("/api/v1/movies/{id}/tags", "post", "200")]
    [InlineData("/api/v1/movies/{id}/tags/{tagId}", "delete", "200")]
    [InlineData("/api/v1/movies/{id}/rescan", "post", "200")]
    [InlineData("/api/v1/movies/{id}/metadata/javinizer/fetch", "post", "200")]
    [InlineData("/api/v1/movies/{id}/metadata/javinizer/apply", "post", "200")]
    [InlineData("/api/v1/movies/{id}/nfo/sync", "post", "200")]
    [InlineData("/api/v1/movies/{id}/nfo/check", "post", "200")]
    [InlineData("/api/v1/nfo/push", "post", "202")]
    [InlineData("/api/v1/actors", "post", "201")]
    [InlineData("/api/v1/actors/{id}", "patch", "200")]
    [InlineData("/api/v1/actors/{id}/favorite", "put", "200")]
    [InlineData("/api/v1/actors/{id}/refresh", "post", "200")]
    [InlineData("/api/v1/actors/{id}/aliases", "post", "200")]
    [InlineData("/api/v1/actors/{id}/aliases/{aliasId}", "delete", "200")]
    [InlineData("/api/v1/tags", "post", "201")]
    [InlineData("/api/v1/tags/{id}", "patch", "200")]
    [InlineData("/api/v1/tags/{id}/approve", "post", "200")]
    [InlineData("/api/v1/tags/bulk", "post", "200")]
    [InlineData("/api/v1/movies/{id}", "delete", "204")]
    [InlineData("/api/v1/actors/{id}/merge", "post", "200")]
    [InlineData("/api/v1/actors/{id}", "delete", "204")]
    [InlineData("/api/v1/tags/{id}/ignore", "post", "200")]
    [InlineData("/api/v1/tags/{id}/merge", "post", "200")]
    [InlineData("/api/v1/tags/{id}", "delete", "200")]
    [InlineData("/api/v1/tags/rules/{kind}/{ruleId}", "delete", "204")]
    [InlineData("/api/v1/actors/{id}/photos", "post", "201")]
    [InlineData("/api/v1/actors/{id}/photos/{photoId}", "patch", "200")]
    [InlineData("/api/v1/actors/{id}/photos/{photoId}", "delete", "204")]
    [InlineData("/api/v1/actors/{id}/albums", "post", "201")]
    [InlineData("/api/v1/actors/{id}/albums/{albumId}", "patch", "200")]
    [InlineData("/api/v1/actors/{id}/albums/{albumId}", "delete", "204")]
    [InlineData("/api/v1/actors/{id}/portrait", "put", "200")]
    [InlineData("/api/v1/actors/{id}/portrait", "delete", "204")]
    [InlineData("/api/v1/discover/{candidateId}/add", "post", "201")]
    [InlineData("/api/v1/discover/{candidateId}/dismiss", "post", "204")]
    [InlineData("/api/v1/movies/{id}/releases/search", "post", "200")]
    [InlineData("/api/v1/movies/{id}/grab", "post", "200")]
    [InlineData("/api/v1/queue/{id}", "delete", "200")]
    [InlineData("/api/v1/queue/remove", "post", "200")]
    [InlineData("/api/v1/queue/refresh", "post", "200")]
    [InlineData("/api/v1/torrents/{hash}/takeover", "post", "200")]
    public async Task OpenApiDocument_ListsTheWriteRoutes_WithTheirSuccessCode(string path, string method, string success)
    {
        var document = await (await factory.CreateApiClient(key: null).GetAsync("/api/v1/openapi.json")).JsonAsync();

        var operation = document.GetProperty("paths").GetProperty(path).GetProperty(method);

        Assert.False(string.IsNullOrEmpty(operation.GetProperty("summary").GetString()));
        Assert.True(operation.GetProperty("responses").TryGetProperty(success, out _));
    }

    [Theory]
    [InlineData("/api/v1/actors/{id}/photos", "post", "413")]
    [InlineData("/api/v1/actors/{id}/portrait", "put", "413")]
    [InlineData("/api/v1/actors/{id}/aliases", "post", "409")]
    [InlineData("/api/v1/queue/{id}", "delete", "502")]
    [InlineData("/api/v1/queue/remove", "post", "502")]
    public async Task OpenApiDocument_ListsTheError(string path, string method, string status)
    {
        var document = await (await factory.CreateApiClient(key: null).GetAsync("/api/v1/openapi.json")).JsonAsync();

        var response = document.GetProperty("paths").GetProperty(path).GetProperty(method).GetProperty("responses").GetProperty(status);

        Assert.True(response.GetProperty("content").TryGetProperty("application/problem+json", out _));
    }

    [Fact]
    public async Task OpenApiDocument_DocumentsWhatAQueueRemovals502Lists()
    {
        var document = await (await factory.CreateApiClient(key: null).GetAsync("/api/v1/openapi.json")).JsonAsync();

        var properties = document.GetProperty("components").GetProperty("schemas").GetProperty("QueueRemovalProblem").GetProperty("properties");

        Assert.True(properties.TryGetProperty("removed", out _));
        Assert.True(properties.TryGetProperty("unfollowed", out _));
        Assert.True(properties.TryGetProperty("failed", out _));
    }

    [Theory]
    [InlineData("/api/v1/movies/{id}/metadata", "MovieMetadataPatch")]
    [InlineData("/api/v1/movies/{id}/files/{fileId}", "MovieFilePatch")]
    [InlineData("/api/v1/actors/{id}", "ActorPatch")]
    [InlineData("/api/v1/tags/{id}", "TagPatch")]
    [InlineData("/api/v1/actors/{id}/photos/{photoId}", "ActorPhotoMoveRequest")]
    public async Task OpenApiDocument_DocumentsThePatchBodies(string path, string schema)
    {
        var document = await (await factory.CreateApiClient(key: null).GetAsync("/api/v1/openapi.json")).JsonAsync();

        var body = document.GetProperty("paths").GetProperty(path).GetProperty("patch").GetProperty("requestBody").GetProperty("content");

        Assert.Equal($"#/components/schemas/{schema}", body.GetProperty("application/json").GetProperty("schema").GetProperty("$ref").GetString());
    }

    [Theory]
    [InlineData("/api/v1/actors/{id}/photos", "post", "ActorPhotoUrlRequest", "files")]
    [InlineData("/api/v1/actors/{id}/portrait", "put", "ActorPortraitRequest", "file")]
    public async Task OpenApiDocument_DocumentsTheUploadRoutes_AsJsonOrMultipartFiles(string path, string method, string jsonSchema, string fileField)
    {
        var document = await (await factory.CreateApiClient(key: null).GetAsync("/api/v1/openapi.json")).JsonAsync();

        var body = document.GetProperty("paths").GetProperty(path).GetProperty(method).GetProperty("requestBody").GetProperty("content");

        Assert.Equal($"#/components/schemas/{jsonSchema}", body.GetProperty("application/json").GetProperty("schema").GetProperty("$ref").GetString());
        var form = body.GetProperty("multipart/form-data").GetProperty("schema");
        Assert.Equal([fileField], form.GetProperty("required").EnumerateArray().Select(r => r.GetString()));
        Assert.False(form.GetProperty("additionalProperties").GetBoolean());
        Assert.Contains("binary", form.GetProperty("properties").GetProperty(fileField).GetRawText(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task OpenApiDocument_DocumentsTheBulkQueueRemovalBody()
    {
        var document = await (await factory.CreateApiClient(key: null).GetAsync("/api/v1/openapi.json")).JsonAsync();

        var body = document.GetProperty("paths").GetProperty("/api/v1/queue/remove").GetProperty("post").GetProperty("requestBody").GetProperty("content");

        Assert.Equal("#/components/schemas/QueueRemoveRequest", body.GetProperty("application/json").GetProperty("schema").GetProperty("$ref").GetString());
    }

    [Theory]
    [InlineData("/api/v1/tags", "PageOfTagItem")]
    [InlineData("/api/v1/discover", "PageOfDiscoverCandidateItem")]
    [InlineData("/api/v1/discover/{candidateId}", "DiscoverCandidate")]
    [InlineData("/api/v1/movies/{id}", "MovieDetail")]
    public async Task OpenApiDocument_DocumentsTheReadResponses(string path, string schema)
    {
        var document = await (await factory.CreateApiClient(key: null).GetAsync("/api/v1/openapi.json")).JsonAsync();

        var content = document.GetProperty("paths").GetProperty(path).GetProperty("get").GetProperty("responses").GetProperty("200").GetProperty("content");

        Assert.Equal($"#/components/schemas/{schema}", content.GetProperty("application/json").GetProperty("schema").GetProperty("$ref").GetString());
    }

    [Fact]
    public async Task OpenApiDocument_ShowsTheMoviesReviewState_AndASlimDiscoverListEntry()
    {
        var document = await (await factory.CreateApiClient(key: null).GetAsync("/api/v1/openapi.json")).JsonAsync();
        var schemas = document.GetProperty("components").GetProperty("schemas");

        Assert.Equal("#/components/schemas/MovieReviewState", schemas.GetProperty("MovieDetail").GetProperty("properties").GetProperty("review").GetProperty("$ref").GetString());
        Assert.Equal(["blacklisted", "lastReviewedAt", "snoozedUntil"], schemas.GetProperty("MovieReviewState").GetProperty("properties").EnumerateObject().Select(p => p.Name).Order());
        var item = schemas.GetProperty("DiscoverCandidateItem").GetProperty("properties");
        Assert.True(item.TryGetProperty("studio", out _));
        Assert.False(item.TryGetProperty("galleryUrls", out _));
        Assert.True(schemas.GetProperty("DiscoverCandidate").GetProperty("properties").TryGetProperty("galleryUrls", out _));
    }

    [Fact]
    public async Task OpenApiDocument_ShowsCodeStatusesLowercase()
    {
        var document = await (await factory.CreateApiClient(key: null).GetAsync("/api/v1/openapi.json")).JsonAsync();

        var values = document.GetProperty("components").GetProperty("schemas").GetProperty("CodeLibraryStatus")
            .GetProperty("enum").EnumerateArray().Select(v => v.GetString());

        Assert.Equal(["untracked", "wanted", "downloading", "got", "deleted"], values);
    }

    [Theory]
    [InlineData("ClipType", new[] { "scene", "highlight", "apex" })]
    [InlineData("ClipTagSource", new[] { "own", "inherited", "rolledUp" })]
    [InlineData("ClipActorSource", new[] { "own", "scene", "highlight", "cast" })]
    [InlineData("TagBulkAction", new[] { "approve", "ignore", "merge" })]
    [InlineData("DownloadStatus", new[] { "queued", "downloading", "seeding", "completed", "removed", "error" })]
    [InlineData("ClientTorrentState", new[] { "downloading", "finished", "paused", "error", "other" })]
    [InlineData("ApiMovieStatus", new[] { "wanted", "got" })]
    [InlineData("ApiContentType", new[] { "censored", "uncensored", "decensored" })]
    [InlineData("ApiNfoDrift", new[] { "none", "javbuddyChanged", "externalEdit", "bothChanged", "unreadable" })]
    [InlineData("ApiDiscoverStatus", new[] { "new", "dismissed", "added" })]
    [InlineData("TaskRunStatus", new[] { "queued", "running", "succeeded", "failed" })]
    [InlineData("StatusFilter", new[] { "wanted", "got" })]
    [InlineData("FeatureFilter", new[] { "hasSubtitles", "hasTrailers", "multipleVersions", "unmatchedActors", "missingCast", "favorites", "hasFavoriteScene", "vr", "hasFavoriteActor", "hasRetiredActor", "metadataIncomplete", "hasUnidentifiedActor", "hasTrickplay", "unplayableInBrowser", "blacklistedFromCleanup", "snoozedInCleanup" })]
    public async Task OpenApiDocument_ShowsClipEnumsAsTheirJsonNames(string schema, string[] expected)
    {
        var document = await (await factory.CreateApiClient(key: null).GetAsync("/api/v1/openapi.json")).JsonAsync();

        // A nullable property's enum (actorsFrom) also lists null.
        var values = document.GetProperty("components").GetProperty("schemas").GetProperty(schema)
            .GetProperty("enum").EnumerateArray().Where(v => v.ValueKind != JsonValueKind.Null).Select(v => v.GetString());

        Assert.Equal(expected, values);
    }

    /// <summary>A list of an API enum still says what its items are (the enum's names, under its own schema).</summary>
    [Theory]
    [InlineData("MovieQueryFilter", "features", "FeatureFilter")]
    [InlineData("MovieQueryFilter", "resolutions", "ResolutionFilter")]
    [InlineData("JavinizerApplyRequest", "fields", "JavinizerField")]
    public async Task OpenApiDocument_ListsOfEnums_KeepTheirItemSchema(string schema, string property, string itemSchema)
    {
        var schemas = (await (await factory.CreateApiClient(key: null).GetAsync("/api/v1/openapi.json")).JsonAsync()).GetProperty("components").GetProperty("schemas");

        var items = schemas.GetProperty(schema).GetProperty("properties").GetProperty(property).GetProperty("items");
        var resolved = items.TryGetProperty("$ref", out var reference) ? schemas.GetProperty(reference.GetString()!.Split('/')[^1]) : items;

        Assert.Equal(
            schemas.GetProperty(itemSchema).GetProperty("enum").EnumerateArray().Select(v => v.GetString()),
            resolved.GetProperty("enum").EnumerateArray().Select(v => v.GetString()));
    }
}

/// <summary>With no API key configured the whole API answers 404, docs included, whatever key a caller sends.</summary>
public sealed class ApiDisabledTests(NoApiKeyAppFactory factory) : IClassFixture<NoApiKeyAppFactory>
{
    [Theory]
    [InlineData("/api/v1/system/status")]
    [InlineData("/api/v1/search?q=abc")]
    [InlineData("/api/v1/openapi.json")]
    [InlineData("/api/docs")]
    [InlineData("/api/docs/")]
    public async Task EveryApiRoute_Is404(string url)
    {
        var client = factory.CreateApiClient();

        var response = await client.GetAsync(url);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
    }
}
