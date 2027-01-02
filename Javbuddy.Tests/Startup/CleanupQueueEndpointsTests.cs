using System.Net;
using System.Text.Json;
using Javbuddy.Data;
using Javbuddy.Services.Movies;
using Javbuddy.Tests.TestSupport;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace Javbuddy.Tests.Startup;

/// <summary>GET /movies/cleanup-queue and list_cleanup_queue over the real app: both give the Cleanup page's queue, and the
/// same answer for the same arguments. Each test has its own app, so the library holds only its movies.</summary>
public sealed class CleanupQueueEndpointsTests : IDisposable
{
    private const string Route = "/api/v1/movies/cleanup-queue";

    private readonly ApiAppFactory app = new();

    public void Dispose() => app.Dispose();

    private IDbContextFactory<AppDbContext> Db => app.Services.GetRequiredService<IDbContextFactory<AppDbContext>>();

    private async Task<JsonElement> RestAsync(string query = "") => await (await app.CreateApiClient().GetAsync($"{Route}{query}")).JsonAsync();

    private static async Task<CallToolResult> CallAsync(McpClient client, Dictionary<string, object?> args) =>
        await client.CallToolAsync("list_cleanup_queue", args, cancellationToken: CancellationToken.None);

    private static string Text(CallToolResult result) => Assert.IsType<TextContentBlock>(result.Content[0]).Text;

    private static JsonElement Structured(CallToolResult result)
    {
        Assert.True(result.IsError is not true, Text(result));
        return Assert.IsType<JsonElement>(result.StructuredContent);
    }

    private static IEnumerable<string?> Codes(JsonElement queue) => queue.GetProperty("items").EnumerateArray().Select(m => m.GetProperty("code").GetString());

    [Fact]
    public async Task TheRoute_GivesEachMovie_AndTheQueuesTotals()
    {
        var library = await CleanupQueueLibrary.SeedAsync(Db);

        var queue = await RestAsync("?skip=1&take=2");

        Assert.Equal(["items", "total", "skip", "take", "totalSizeBytes"], queue.EnumerateObject().Select(p => p.Name));
        Assert.Equal((7, 1, 2, 24_000_000_000), (queue.GetProperty("total").GetInt32(), queue.GetProperty("skip").GetInt32(), queue.GetProperty("take").GetInt32(), queue.GetProperty("totalSizeBytes").GetInt64()));
        Assert.Equal(
            $$"""{"id":{{library.MovieIds["CLN-01"]}},"code":"CLN-01","title":null,"isFavorite":true,"castNames":["Example Jane"],"castCount":1,"sizeBytes":5000000000,"addedAt":"2024-03-01T00:00:00Z","lastReviewedAt":"2024-06-01T00:00:00Z","cumulativeSizeBytes":14000000000}""",
            queue.GetProperty("items")[0].GetRawText());
        Assert.Equal(19_000_000_000, queue.GetProperty("items")[1].GetProperty("cumulativeSizeBytes").GetInt64());
        Assert.False(queue.GetProperty("items")[1].GetProperty("isFavorite").GetBoolean());
    }

    [Fact]
    public async Task TheRoute_TakesEveryFilter_AndRefusesWrongOnes()
    {
        var library = await CleanupQueueLibrary.SeedAsync(Db);
        var http = app.CreateApiClient();

        Assert.Equal(CleanupQueueLibrary.LargestFirst, Codes(await RestAsync()));
        Assert.Equal(CleanupQueueLibrary.OldestFirst, Codes(await RestAsync("?order=oldest")));
        Assert.Equal(["CLN-02"], Codes(await RestAsync($"?actorId={library.PlainActorId}&unreviewedOnly=true")));
        // A favorite's movies are only there when asked for.
        Assert.Equal(["CLN-07", "CLN-13"], Codes(await RestAsync($"?actorId={library.FavoriteActorId}")));
        foreach (var query in new[] { "order=random", "order=0", "actorId=987654", "skip=-1", "take=0", "take=501", "unreviewedOnly=maybe" })
        {
            var problem = await (await http.GetAsync($"{Route}?{query}")).ProblemAsync(HttpStatusCode.BadRequest);
            Assert.Contains(query[..query.IndexOf('=')], problem.GetRawText());
        }
        Assert.Equal(HttpStatusCode.Unauthorized, (await app.CreateClient().GetAsync(Route)).StatusCode);
    }

    [Fact]
    public async Task TheTool_AnswersAsTheRouteDoes()
    {
        var library = await CleanupQueueLibrary.SeedAsync(Db);
        await using var client = await app.ConnectMcpAsync();

        foreach (var order in new[] { null, "largest", "oldest" })
        {
            foreach (var actorId in new int?[] { null, library.PlainActorId, library.FavoriteActorId })
            {
                foreach (var unreviewedOnly in new bool?[] { null, true, false })
                {
                    foreach (var (skip, take) in new[] { (0, 25), (1, 2) })
                    {
                        var args = new Dictionary<string, object?> { ["skip"] = skip, ["take"] = take };
                        if (order is not null) args["order"] = order;
                        if (actorId is not null) args["actorId"] = actorId;
                        if (unreviewedOnly is not null) args["unreviewedOnly"] = unreviewedOnly;
                        var query = string.Join('&', args.Select(a => $"{a.Key}={a.Value}"));

                        var (tool, route) = (Structured(await CallAsync(client, args)), await RestAsync($"?{query}"));

                        Assert.True(JsonElement.DeepEquals(tool, route), $"{query}: {tool} isn't {route}");
                    }
                }
            }
        }
    }

    [Fact]
    public async Task TheTool_TakesAnActorsName_AndSumsUp()
    {
        var library = await CleanupQueueLibrary.SeedAsync(Db);
        await using var client = await app.ConnectMcpAsync();

        var all = await CallAsync(client, new() { ["take"] = 2, ["skip"] = 1 });
        var named = await CallAsync(client, new() { ["actorName"] = "mia alias" });
        var byId = await CallAsync(client, new() { ["actorId"] = library.FavoriteActorId });
        var nobody = await CallAsync(client, new() { ["actorName"] = "Nobody" });
        var unknown = await CallAsync(client, new() { ["actorId"] = 987654 });
        var both = await CallAsync(client, new() { ["actorId"] = library.PlainActorId, ["actorName"] = "Jane Example" });
        var random = await CallAsync(client, new() { ["order"] = "random" });
        var tooMany = await CallAsync(client, new() { ["take"] = 101 });

        Assert.Equal("2 of 7 movies in the Cleanup queue (from 1). The whole queue is 24 GB, and 19 GB up to the last movie here. 1 of these is a favorite.", Text(all));
        Assert.Equal(["CLN-07", "CLN-13"], Codes(Structured(named)));
        Assert.Equal(Structured(byId).GetRawText(), Structured(named).GetRawText());
        // Only the one found by name is named.
        Assert.StartsWith($"{Text(byId)} The actor is ", Text(named));
        Assert.EndsWith($" (id {library.FavoriteActorId}).", Text(named));
        Assert.Equal("Not found: No actor matches \"Nobody\".", Text(nobody));
        Assert.Equal("Not found: No actor has the id 987654.", Text(unknown));
        Assert.Equal("Invalid arguments: Send either actorId or actorName, not both.", Text(both));
        Assert.Contains("order must be one of largest, oldest.", Text(random));
        Assert.Equal("Invalid arguments: take must be between 1 and 100. (arguments: take)", Text(tooMany));
    }

    [Fact]
    public async Task TheTool_MarksFavoriteMovies_AndCountsThoseOfThePage()
    {
        await CleanupQueueLibrary.SeedAsync(Db);
        await using var client = await app.ConnectMcpAsync();

        var whole = await CallAsync(client, []);
        var rest = await CallAsync(client, new() { ["skip"] = 2 });

        Assert.Equal(["CLN-02", "CLN-01"], Structured(whole).GetProperty("items").EnumerateArray().Where(m => m.GetProperty("isFavorite").GetBoolean()).Select(m => m.GetProperty("code").GetString()));
        Assert.EndsWith(" up to the last movie here. 2 of these are favorites.", Text(whole));
        Assert.EndsWith(" up to the last movie here.", Text(rest));
        var description = (await client.ListToolsAsync()).Single(t => t.Name == "list_cleanup_queue").Description;
        Assert.Contains("Favorite movies are included and marked (isFavorite).", description);
    }

    [Fact]
    public async Task AnEmptyQueue_IsAnEmptyPage()
    {
        await using var client = await app.ConnectMcpAsync();

        var result = await CallAsync(client, []);

        Assert.Equal("0 of 0 movies in the Cleanup queue (from 0). The whole queue is 0 bytes.", Text(result));
        Assert.Equal("""{"items":[],"total":0,"skip":0,"take":25,"totalSizeBytes":0}""", Structured(result).GetRawText());
        Assert.Equal("""{"items":[],"total":0,"skip":0,"take":50,"totalSizeBytes":0}""", (await RestAsync()).GetRawText());
    }

    /// <summary>The use of the tool: what it lists is what review_movie takes out of the queue.</summary>
    [Fact]
    public async Task AMovieSnoozedWithReviewMovie_LeavesTheQueue()
    {
        await CleanupQueueLibrary.SeedAsync(Db);
        await using var client = await app.ConnectMcpAsync();
        var first = Structured(await CallAsync(client, new() { ["take"] = 1 })).GetProperty("items")[0].GetProperty("id").GetInt32();

        await client.CallToolAsync("review_movie", new Dictionary<string, object?> { ["movieId"] = first, ["action"] = "snooze" }, cancellationToken: CancellationToken.None);

        Assert.Equal(CleanupQueueLibrary.LargestFirst[1..], Codes(Structured(await CallAsync(client, []))));
    }

    [Fact]
    public async Task AReviewSessionUnderWayOnThePage_StaysAsItIs()
    {
        await CleanupQueueLibrary.SeedAsync(Db);
        await using var scope = app.Services.CreateAsyncScope();
        var cleanup = scope.ServiceProvider.GetRequiredService<IMovieCleanupService>();
        cleanup.StartSession(await cleanup.BuildQueueAsync(CleanupOrder.Random, unreviewedOnly: true), CleanupOrder.Random, unreviewedOnly: true);
        cleanup.AdvanceSession((await cleanup.GetQueueMovieAsync(cleanup.ActiveSession!.Queue[0]))!, CleanupOutcome.Kept);
        var session = cleanup.ActiveSession;
        var before = JsonSerializer.Serialize(session);
        await using var client = await app.ConnectMcpAsync();

        await RestAsync("?order=oldest");
        Structured(await CallAsync(client, new() { ["unreviewedOnly"] = true }));

        Assert.Same(session, app.Services.GetRequiredService<IMovieCleanupSessionTracker>().ActiveSession);
        Assert.Equal(before, JsonSerializer.Serialize(session));
    }
}
