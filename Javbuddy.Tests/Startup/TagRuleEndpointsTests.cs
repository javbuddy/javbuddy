using System.Net;
using System.Text.Json;
using Javbuddy.Data;
using Javbuddy.Models;
using Javbuddy.Services.Javinizer;
using Javbuddy.Tests.TestSupport;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using NSubstitute;

namespace Javbuddy.Tests.Startup;

/// <summary>GET /tags/rules with list_tag_rules, and DELETE /tags/rules/{kind}/{ruleId} with remove_tag_rule, over the real
/// app: both of a pair do the same, and metadata read after a removal goes without the rule. Each test has its own app, so
/// the library holds only its rules.</summary>
public sealed class TagRuleEndpointsTests : IDisposable
{
    private const string Route = "/api/v1/tags/rules";

    // With the destructive tools, which make the rules.
    private readonly McpAllToolsAppFactory app = new();

    public void Dispose() => app.Dispose();

    private IDbContextFactory<AppDbContext> Db => app.Services.GetRequiredService<IDbContextFactory<AppDbContext>>();

    private async Task<T> ReadAsync<T>(Func<AppDbContext, Task<T>> read)
    {
        await using var db = await Db.CreateDbContextAsync();
        return await read(db);
    }

    private async Task<JsonElement> RestAsync(string query = "") => await (await app.CreateApiClient().GetAsync($"{Route}{query}")).JsonAsync();

    private static async Task<CallToolResult> CallAsync(McpClient client, string tool, Dictionary<string, object?> args) =>
        await client.CallToolAsync(tool, args, cancellationToken: CancellationToken.None);

    private static string Text(CallToolResult result) => Assert.IsType<TextContentBlock>(result.Content[0]).Text;

    private static JsonElement Structured(CallToolResult result)
    {
        Assert.True(result.IsError is not true, Text(result));
        return Assert.IsType<JsonElement>(result.StructuredContent);
    }

    private static IEnumerable<string?> Names(JsonElement page) => page.GetProperty("items").EnumerateArray().Select(r => r.GetProperty("name").GetString());

    /// <summary>Two ignored names and two replacements, one of them by a subtag. The first of each kind has the same
    /// id.</summary>
    private async Task<(IgnoredTag Sample, TagReplacementRule Solowork, Tag Solo, Tag Long)> SeedAsync()
    {
        var solo = await Db.AddAsync(new Tag { Name = "Solo" });
        var hair = await Db.AddAsync(new Tag { Name = "Hair" });
        var longHair = await Db.AddAsync(new Tag { Name = "Long", ParentTagId = hair.Id });
        var sample = await Db.AddAsync(new IgnoredTag { Value = "Sample" });
        await Db.AddAsync(new IgnoredTag { Value = "HD 100%", MatchMode = TagMatchMode.Exact });
        var solowork = await Db.AddAsync(new TagReplacementRule { SourceValue = "Solowork", TargetTagId = solo.Id });
        await Db.AddAsync(new TagReplacementRule { SourceValue = "Flowing", MatchMode = TagMatchMode.Exact, TargetTagId = longHair.Id });
        Assert.Equal(sample.Id, solowork.Id);
        return (sample, solowork, solo, longHair);
    }

    [Fact]
    public async Task TheRoute_GivesEachRule_WithATargetOnlyForAReplacement()
    {
        var seeded = await SeedAsync();

        var page = await RestAsync();

        Assert.Equal(
            $$"""
            {"items":[{"kind":"ignored","ruleId":{{seeded.Sample.Id + 1}},"name":"HD 100%","matchMode":"exact"},
            {"kind":"ignored","ruleId":{{seeded.Sample.Id}},"name":"Sample","matchMode":"caseInsensitive"},
            {"kind":"replacement","ruleId":{{seeded.Solowork.Id + 1}},"name":"Flowing","matchMode":"exact","targetTagId":{{seeded.Long.Id}},"targetTagLabel":"Hair › Long"},
            {"kind":"replacement","ruleId":{{seeded.Solowork.Id}},"name":"Solowork","matchMode":"caseInsensitive","targetTagId":{{seeded.Solo.Id}},"targetTagLabel":"Solo"}],"total":4,"skip":0,"take":50}
            """.ReplaceLineEndings(""),
            page.GetRawText().Replace("\\u203A", "›", StringComparison.Ordinal));
    }

    [Fact]
    public async Task TheRoute_TakesEveryFilter_AndRefusesWrongOnes()
    {
        await SeedAsync();
        var http = app.CreateApiClient();

        Assert.Equal(["HD 100%", "Sample"], Names(await RestAsync("?kind=ignored")));
        Assert.Equal(["Flowing", "Solowork"], Names(await RestAsync("?kind=REPLACEMENT")));
        Assert.Equal(["HD 100%"], Names(await RestAsync("?q=%25")));
        Assert.Equal(["Flowing"], Names(await RestAsync("?q=hair")));
        foreach (var query in new[] { "kind=merge", "kind=0", "skip=-1", "take=0", "take=501" })
        {
            var problem = await (await http.GetAsync($"{Route}?{query}")).ProblemAsync(HttpStatusCode.BadRequest);
            Assert.Contains(query[..query.IndexOf('=')], problem.GetRawText());
        }
        Assert.Equal(HttpStatusCode.Unauthorized, (await app.CreateClient().GetAsync(Route)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await app.CreateClient().DeleteAsync($"{Route}/ignored/1")).StatusCode);
    }

    [Fact]
    public async Task ListTagRules_AnswersAsTheRouteDoes()
    {
        await SeedAsync();
        await using var client = await app.ConnectMcpAsync();

        foreach (var kind in new[] { null, "ignored", "replacement" })
        {
            foreach (var query in new[] { null, "SOLO", "hair", "100%", "o", "nothing" })
            {
                foreach (var (skip, take) in new[] { (0, 25), (1, 2), (3, 2), (9, 1) })
                {
                    var args = new Dictionary<string, object?> { ["skip"] = skip, ["take"] = take };
                    if (kind is not null) args["kind"] = kind;
                    if (query is not null) args["query"] = query;
                    var url = string.Join('&', args.Select(a => $"{(a.Key == "query" ? "q" : a.Key)}={Uri.EscapeDataString($"{a.Value}")}"));

                    var (tool, route) = (Structured(await CallAsync(client, "list_tag_rules", args)), await RestAsync($"?{url}"));

                    Assert.True(JsonElement.DeepEquals(tool, route), $"{url}: {tool} isn't {route}");
                }
            }
        }
        Assert.Equal("2 of 4 tag rules (from 1).", Text(await CallAsync(client, "list_tag_rules", new() { ["skip"] = 1, ["take"] = 2 })));
    }

    /// <summary>The same removals over REST and MCP: each ends with the same rules left and the same errors.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ARemoval_TakesOnlyThatRule_AndAnUnknownIdOrTheOtherKindsIsNotFound(bool mcp)
    {
        var seeded = await SeedAsync();
        // An id only a replacement has.
        var onlyReplacement = await Db.AddAsync(new TagReplacementRule { SourceValue = "Third", TargetTagId = seeded.Solo.Id });
        await using var client = await app.ConnectMcpAsync();
        var http = app.CreateApiClient();
        var id = seeded.Sample.Id;

        var wrongKind = await RefusedAsync("ignored", onlyReplacement.Id);
        var unknown = await RefusedAsync("replacement", 987654);
        Assert.Equal(5, (await RestAsync()).GetProperty("total").GetInt32());
        await RemoveAsync("ignored", id);
        Assert.Equal(["HD 100%", "Flowing", "Solowork", "Third"], Names(await RestAsync()));
        var again = await RefusedAsync("ignored", id);
        await RemoveAsync("replacement", id);

        Assert.Equal(["HD 100%", "Flowing", "Third"], Names(await RestAsync()));
        Assert.Equal($"No rule of the kind \"ignored\" has the id {onlyReplacement.Id}. Each kind has its own ids.", wrongKind);
        Assert.Equal("No rule of the kind \"replacement\" has the id 987654. Each kind has its own ids.", unknown);
        Assert.Equal($"No rule of the kind \"ignored\" has the id {id}. Each kind has its own ids.", again);
        // The tags are as they were.
        Assert.Equal(["Hair", "Long", "Solo"], await ReadAsync(db => db.Tags.OrderBy(t => t.Name).Select(t => t.Name).ToListAsync()));

        async Task RemoveAsync(string kind, int ruleId)
        {
            if (mcp) Structured(await CallAsync(client, "remove_tag_rule", new() { ["kind"] = kind, ["ruleId"] = ruleId }));
            else Assert.Equal(HttpStatusCode.NoContent, (await http.DeleteAsync($"{Route}/{kind}/{ruleId}")).StatusCode);
        }

        async Task<string> RefusedAsync(string kind, int ruleId)
        {
            if (!mcp) return (await (await http.DeleteAsync($"{Route}/{kind}/{ruleId}")).ProblemAsync(HttpStatusCode.NotFound)).GetProperty("detail").GetString()!;
            var result = await CallAsync(client, "remove_tag_rule", new() { ["kind"] = kind, ["ruleId"] = ruleId });
            Assert.True(result.IsError);
            Assert.StartsWith("Not found: ", Text(result));
            return Text(result)["Not found: ".Length..];
        }
    }

    [Fact]
    public async Task ARouteWithAnotherKind_IsNotFound_AndNamesTheKinds()
    {
        var seeded = await SeedAsync();
        var http = app.CreateApiClient();

        foreach (var kind in new[] { "rules", "Ignored", "0" })
        {
            var problem = await (await http.DeleteAsync($"{Route}/{kind}/{seeded.Sample.Id}")).ProblemAsync(HttpStatusCode.NotFound);
            Assert.Equal($"No kind of tag rule has the name \"{kind}\". The kinds are ignored and replacement.", problem.GetProperty("detail").GetString());
        }
        Assert.Equal(4, (await RestAsync()).GetProperty("total").GetInt32());
    }

    [Fact]
    public async Task RemoveTagRule_ReturnsTheRuleAsListed_AndNeedsBothArguments()
    {
        await SeedAsync();
        await using var client = await app.ConnectMcpAsync();
        var listed = Structured(await CallAsync(client, "list_tag_rules", [])).GetProperty("items").EnumerateArray().ToList();

        var withoutKind = await CallAsync(client, "remove_tag_rule", new() { ["ruleId"] = listed[0].GetProperty("ruleId").GetInt32() });
        var removed = new List<CallToolResult>();
        foreach (var rule in listed)
        {
            removed.Add(await CallAsync(client, "remove_tag_rule", new() { ["kind"] = rule.GetProperty("kind").GetString(), ["ruleId"] = rule.GetProperty("ruleId").GetInt32() }));
        }

        Assert.StartsWith("Invalid arguments:", Text(withoutKind));
        Assert.Contains("kind", Text(withoutKind));
        Assert.Equal(listed.Select(r => r.GetRawText()), removed.Select(r => Structured(r).GetRawText()));
        Assert.Equal("Removed the rule that ignored HD 100%. This only affects metadata read from now on: tags already taken off movies don't come back by themselves.", Text(removed[0]));
        Assert.Equal("Removed the rule that replaced Flowing with Hair › Long. This only affects metadata read from now on: tags already taken off movies don't come back by themselves.", Text(removed[2]));
        Assert.Equal(0, (await RestAsync()).GetProperty("total").GetInt32());
    }

    // ---- what a removal changes ----

    /// <summary>A movie with the tag Rooftop, which javinizer-go lists for it as its only genre.</summary>
    private async Task<(Movie Movie, Tag Rooftop)> SeedTaggedMovieAsync()
    {
        var rooftop = await Db.AddAsync(new Tag { Name = "Rooftop" });
        var movie = await Db.AddAsync(new Movie
        {
            Code = "TAGR-101",
            MetaTitle = "Title",
            MetaSourceName = "javinizer-go",
            MetaGenres = "Rooftop",
            MovieTags = { new MovieTag { TagId = rooftop.Id, IsExplicit = true } },
        });
        app.Javinizer.GetBaseUrlAsync(Arg.Any<CancellationToken>()).Returns("http://javinizer.test");
        app.Javinizer.ScrapeAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(new JavinizerScrapeResult(true,
            new MovieViewDto { Id = movie.Code, Title = "Title", Genres = [new GenreViewDto { Name = "Rooftop" }] }, null));
        return (movie, rooftop);
    }

    /// <summary>The movie's tags and its genre text.</summary>
    private async Task<(string Tags, string? Genres)> TagsAsync(Movie movie) => (
        string.Join(", ", await ReadAsync(db => db.MovieTags.Where(t => t.MovieId == movie.Id).OrderBy(t => t.Tag.Name).Select(t => t.Tag.Name).ToListAsync())),
        await ReadAsync(db => db.Movies.Where(m => m.Id == movie.Id).Select(m => m.MetaGenres).SingleAsync()));

    private static async Task RemoveTheOnlyRuleAsync(McpClient client, string kind, string name)
    {
        var rule = Assert.Single(Structured(await CallAsync(client, "list_tag_rules", [])).GetProperty("items").EnumerateArray());
        Assert.Equal((kind, name), (rule.GetProperty("kind").GetString(), rule.GetProperty("name").GetString()));
        Structured(await CallAsync(client, "remove_tag_rule", new() { ["kind"] = kind, ["ruleId"] = rule.GetProperty("ruleId").GetInt32() }));
    }

    [Fact]
    public async Task AfterIgnoringATagAndRemovingTheRule_TheNextMetadataImportAddsTheTagAgain()
    {
        var (movie, rooftop) = await SeedTaggedMovieAsync();
        await using var client = await app.ConnectMcpAsync();
        async Task ImportAsync() => Structured(await CallAsync(client, "rescan_movie", new() { ["movieId"] = movie.Id }));

        Structured(await CallAsync(client, "ignore_tags", new() { ["tagIds"] = new[] { rooftop.Id } }));
        await ImportAsync();
        var ignored = await TagsAsync(movie);
        await RemoveTheOnlyRuleAsync(client, "ignored", "Rooftop");
        var removed = await TagsAsync(movie);
        await ImportAsync();
        var imported = await TagsAsync(movie);

        Assert.Equal(("", null), ignored);
        Assert.Equal(("", null), removed);
        Assert.Equal(("Rooftop", "Rooftop"), imported);
    }

    [Fact]
    public async Task AfterMergingATagAndRemovingTheRule_TheNextMetadataImportAddsTheTagAgain()
    {
        var (movie, rooftop) = await SeedTaggedMovieAsync();
        var outdoor = await Db.AddAsync(new Tag { Name = "Outdoor" });
        await using var client = await app.ConnectMcpAsync();
        // A rescan only takes javinizer-go's genres for a movie that has none, and this one has the merge's target.
        async Task ImportAsync()
        {
            var fetchId = Structured(await CallAsync(client, "fetch_movie_metadata", new() { ["movieId"] = movie.Id })).GetProperty("fetchId").GetString();
            Structured(await CallAsync(client, "apply_movie_metadata", new() { ["fetchId"] = fetchId, ["fields"] = new[] { "genres" } }));
        }

        Structured(await CallAsync(client, "merge_tags", new() { ["sourceTagIds"] = new[] { rooftop.Id }, ["targetTagId"] = outdoor.Id, ["createReplacementRule"] = true }));
        await ImportAsync();
        var merged = await TagsAsync(movie);
        await RemoveTheOnlyRuleAsync(client, "replacement", "Rooftop");
        var removed = await TagsAsync(movie);
        var tagsAfterRemoval = await ReadAsync(db => db.Tags.Select(t => t.Name).ToListAsync());
        await ImportAsync();
        var imported = await TagsAsync(movie);

        Assert.Equal(("Outdoor", "Outdoor"), merged);
        Assert.Equal(("Outdoor", "Outdoor"), removed);
        // The merged tag isn't restored by the removal.
        Assert.Equal(["Outdoor"], tagsAfterRemoval);
        Assert.Equal(("Rooftop", "Rooftop"), imported);
    }
}
