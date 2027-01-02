using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Javbuddy.Data;
using Javbuddy.Models;
using Javbuddy.Services.Api;
using Javbuddy.Tests.TestSupport;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol.Protocol;

namespace Javbuddy.Tests.Startup;

/// <summary>GET /api/v1/statistics/{area} and the MCP tool get_library_statistics over the real app. The figures themselves are
/// <see cref="Services.Api.ApiStatisticsOperationsTests"/>'.</summary>
public sealed partial class StatisticsApiEndpointsTests(ApiAppFactory factory) : IClassFixture<ApiAppFactory>
{
    public static TheoryData<string> Areas => new(ApiEnum.Names<StatisticsArea>());

    private async Task SeedAsync()
    {
        var dbFactory = factory.Services.GetRequiredService<IDbContextFactory<AppDbContext>>();
        await using var db = await dbFactory.CreateDbContextAsync();
        if (await db.Movies.AnyAsync()) return;
        var movie = new Movie { Code = "STAT-001", Status = MovieStatus.Got, LocalFileSizeBytes = 2_500_000_000, LocalRootPath = "/srv/elsewhere", MediaDurationSeconds = 7200, MetaStudio = "Studio North" };
        movie.Scenes.Add(new Scene { StartSeconds = 0, EndSeconds = 90 });
        db.AddRange(movie, new Movie { Code = "STAT-002" }, new MovieActor { Movie = movie, Actor = new Actor { FirstName = "Sample", LastName = "Actor" } });
        await db.SaveChangesAsync();
    }

    /// <summary>The two share the cache too, so even <c>computedAt</c> is the same.</summary>
    [Theory]
    [MemberData(nameof(Areas))]
    public async Task RestAndMcp_GiveTheSame(string area)
    {
        await SeedAsync();
        await using var client = await factory.ConnectMcpAsync();

        var rest = await (await factory.CreateApiClient().GetAsync($"/api/v1/statistics/{area}")).JsonAsync();
        var tool = await client.CallToolAsync("get_library_statistics", new Dictionary<string, object?> { ["area"] = area }, cancellationToken: CancellationToken.None);

        Assert.True(JsonElement.DeepEquals(rest, Assert.IsType<JsonElement>(tool.StructuredContent)));
        Assert.Equal(["area", "computedAt", area], rest.EnumerateObject().Select(p => p.Name));
        Assert.Equal(area, rest.GetProperty("area").GetString());
        Assert.EndsWith("Z", rest.GetProperty("computedAt").GetString());
        Assert.DoesNotContain("/srv", rest.GetRawText(), StringComparison.Ordinal);
        Assert.Equal(
            area switch
            {
                "overview" => "2 movies (1 got, 1 wanted), 2.5 GB, 2 hours, 1 actor.",
                "storage" => "2.5 GB in all. Removing scenes freed 0 bytes, deleting movies 0 bytes.",
                "library" => "1 movie with a file, 0 with several versions.",
                "actors" => "1 actor with at least one movie, and the top actors.",
                _ => "A scene lasts 90 seconds on average.",
            },
            Assert.IsType<TextContentBlock>(tool.Content[0]).Text);
    }

    [Theory]
    [InlineData("nothing")]
    [InlineData("Overview")]
    public async Task AnUnknownArea_Is404_NamingTheValidOnes(string area)
    {
        var problem = await (await factory.CreateApiClient().GetAsync($"/api/v1/statistics/{area}")).ProblemAsync(HttpStatusCode.NotFound);

        Assert.Equal($"No statistics area has the name \"{area}\". The areas are overview, storage, library, actors, scenes.", problem.GetProperty("detail").GetString());
    }

    [Fact]
    public async Task TheTool_TakesAnAreaInAnyCase_AndRefusesAnotherOne()
    {
        // The tests share the cache, so the library has to be there before the first figures are computed.
        await SeedAsync();
        await using var client = await factory.ConnectMcpAsync();
        async Task<CallToolResult> CallAsync(Dictionary<string, object?> args) => await client.CallToolAsync("get_library_statistics", args, cancellationToken: CancellationToken.None);

        var upper = await CallAsync(new() { ["area"] = "STORAGE" });
        var unknown = await CallAsync(new() { ["area"] = "nothing" });
        var missing = await CallAsync([]);

        Assert.Equal("storage", Assert.IsType<JsonElement>(upper.StructuredContent).GetProperty("area").GetString());
        Assert.Equal("Invalid arguments: area must be one of overview, storage, library, actors, scenes, watched. (arguments: area)", Assert.IsType<TextContentBlock>(unknown.Content[0]).Text);
        Assert.True(missing.IsError);
    }

    [GeneratedRegex("watch|viewed|viewing|play(s|ed|ing|back)?\\b", RegexOptions.IgnoreCase)]
    private static partial Regex AboutViewing();

    /// <summary>What was played in Javbuddy is private, so nothing here as much as mentions it: not the route, its schemas or the
    /// errors. The tool has an area for it, behind a setting, and mentions it only there.</summary>
    [Fact]
    public async Task TheContract_DoesNotMentionViewingData()
    {
        var document = await (await factory.CreateApiClient(key: null).GetAsync("/api/v1/openapi.json")).JsonAsync();
        var schemas = document.GetProperty("components").GetProperty("schemas").EnumerateObject().Where(s => s.Name == "LibraryStatistics" || s.Name.StartsWith("Statistics", StringComparison.Ordinal)).ToList();
        await using var client = await factory.ConnectMcpAsync();
        var tool = (await client.ListToolsAsync(cancellationToken: CancellationToken.None)).Single(t => t.Name == "get_library_statistics").ProtocolTool;
        var output = JsonNode.Parse(tool.OutputSchema!.Value.GetRawText())!;
        Assert.True(output["properties"]!.AsObject().Remove("watched"));
        Assert.True(output["properties"]!.AsObject().Remove("watchHistoryNote"));
        // The value of area, which the result repeats.
        var areas = output["properties"]!["area"]!["enum"]!.AsArray();
        Assert.Equal([.. ApiEnum.Names<StatisticsArea>(), "watched"], areas.Select(a => (string)a!));
        areas.RemoveAt(areas.Count - 1);

        Assert.True(schemas.Count > 10);
        string[] texts =
        [
            document.GetProperty("paths").GetProperty("/api/v1/statistics/{area}").GetRawText(),
            .. schemas.Select(s => s.Value.GetRawText()),
            output.ToJsonString(),
            await (await factory.CreateApiClient().GetAsync("/api/v1/statistics/nothing")).Content.ReadAsStringAsync(),
        ];
        Assert.All(texts, text => Assert.DoesNotMatch(AboutViewing(), text));
    }
}
