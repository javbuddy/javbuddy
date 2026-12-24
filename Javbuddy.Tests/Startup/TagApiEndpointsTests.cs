using System.Net;
using System.Text.Json;
using Javbuddy.Data;
using Javbuddy.Models;
using Javbuddy.Tests.TestSupport;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Javbuddy.Tests.Startup;

/// <summary>The /api/v1 tag routes against the real app (in-memory TestServer). Each test seeds its own tags, since the
/// class shares one app and database.</summary>
public sealed class TagApiEndpointsTests(ApiAppFactory factory) : IClassFixture<ApiAppFactory>
{
    private HttpClient Client()
    {
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add("X-Api-Key", ApiAppFactory.Key);
        return client;
    }

    private static async Task<JsonElement> JsonAsync(HttpResponseMessage response)
    {
        var body = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"{(int)response.StatusCode}: {body}");
        using var document = JsonDocument.Parse(body);
        return document.RootElement.Clone();
    }

    /// <summary>"{prefix}" with a subtag "{prefix} Sub" (on two movies) and an actor tag, which is never listed.</summary>
    private async Task<(int ParentId, int SubId)> SeedAsync(string prefix)
    {
        var dbFactory = factory.Services.GetRequiredService<IDbContextFactory<AppDbContext>>();
        await using var db = await dbFactory.CreateDbContextAsync();
        var parent = new Tag { Name = prefix };
        var sub = new Tag { Name = $"{prefix} Sub", ParentTag = parent, NeedsReview = true };
        var actorTag = new Tag { Name = $"{prefix} Actor", IsActorTag = true };
        var first = new Movie { Code = $"{prefix}-001" };
        var second = new Movie { Code = $"{prefix}-002" };
        db.AddRange(parent, sub, actorTag, first, second);
        await db.SaveChangesAsync();
        db.MovieTags.AddRange(new MovieTag { MovieId = first.Id, TagId = sub.Id }, new MovieTag { MovieId = second.Id, TagId = sub.Id });
        await db.SaveChangesAsync();
        return (parent.Id, sub.Id);
    }

    [Fact]
    public async Task List_SearchesAndSorts_WithoutActorTags()
    {
        var (parentId, subId) = await SeedAsync("Taglist");
        var client = Client();

        var byName = (await JsonAsync(await client.GetAsync("/api/v1/tags?q=taglist"))).GetProperty("items").EnumerateArray().ToList();
        var byUse = (await JsonAsync(await client.GetAsync("/api/v1/tags?q=taglist&sort=mostUsed"))).GetProperty("items").EnumerateArray().ToList();

        Assert.Equal([parentId, subId], byName.Select(t => t.GetProperty("id").GetInt32()));
        var sub = byName[1];
        Assert.Equal("Taglist Sub", sub.GetProperty("name").GetString());
        Assert.Equal("Taglist › Taglist Sub", sub.GetProperty("label").GetString());
        Assert.Equal(parentId, sub.GetProperty("parentTagId").GetInt32());
        Assert.Equal(2, sub.GetProperty("movieCount").GetInt32());
        Assert.True(sub.GetProperty("needsReview").GetBoolean());
        Assert.Equal(1, byName[0].GetProperty("subtagCount").GetInt32());
        Assert.EndsWith("Z", sub.GetProperty("addedAt").GetString());
        Assert.Equal([subId, parentId], byUse.Select(t => t.GetProperty("id").GetInt32()));
    }

    /// <summary>As every query parameter, in any case; the hyphenated names from before 1.0 aren't sorts.</summary>
    [Theory]
    [InlineData("leastUsed", HttpStatusCode.OK)]
    [InlineData("LEASTUSED", HttpStatusCode.OK)]
    [InlineData("most-used", HttpStatusCode.BadRequest)]
    [InlineData("least-used", HttpStatusCode.BadRequest)]
    public async Task List_TakesTheUsageSorts_ByTheirCamelCaseNames(string sort, HttpStatusCode expected)
    {
        var response = await Client().GetAsync($"/api/v1/tags?sort={sort}");

        Assert.Equal(expected, response.StatusCode);
        if (expected == HttpStatusCode.BadRequest)
        {
            Assert.Contains("sort must be one of name, mostUsed, leastUsed, newest.", await response.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        }
    }

    // API-4 (#279): a tag names its parent parentTagId and its creation time addedAt, as requests and movies and
    // actors do, in the list, the tree and GET /tags/{id}.
    [Fact]
    public async Task Tags_UseParentTagIdAndAddedAt_Everywhere()
    {
        var (parentId, subId) = await SeedAsync("Tagnames");
        var client = Client();

        var one = await JsonAsync(await client.GetAsync($"/api/v1/tags/{subId}"));
        var tree = (await JsonAsync(await client.GetAsync("/api/v1/tags/tree"))).EnumerateArray().Single(t => t.GetProperty("id").GetInt32() == parentId);

        Assert.Equal(parentId, one.GetProperty("parentTagId").GetInt32());
        Assert.EndsWith("Z", one.GetProperty("addedAt").GetString());
        Assert.False(one.TryGetProperty("parentId", out _));
        Assert.False(one.TryGetProperty("createdAt", out _));
        Assert.EndsWith("Z", tree.GetProperty("addedAt").GetString());
        Assert.EndsWith("Z", tree.GetProperty("subtags")[0].GetProperty("addedAt").GetString());
        Assert.False(tree.TryGetProperty("createdAt", out _));
        var missing = await client.GetAsync("/api/v1/tags/999999");
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        Assert.Equal("application/problem+json", missing.Content.Headers.ContentType?.MediaType);
    }

    [Fact]
    public async Task List_PagesWithSkipAndTake_CountingEveryMatch()
    {
        var (parentId, subId) = await SeedAsync("Tagpage");
        var client = Client();

        var first = await JsonAsync(await client.GetAsync("/api/v1/tags?q=tagpage&take=1"));
        var second = await JsonAsync(await client.GetAsync("/api/v1/tags?q=tagpage&skip=1&take=1"));
        var defaults = await JsonAsync(await client.GetAsync("/api/v1/tags?q=tagpage"));

        Assert.Equal([parentId], first.GetProperty("items").EnumerateArray().Select(t => t.GetProperty("id").GetInt32()));
        Assert.Equal(2, first.GetProperty("total").GetInt32());
        Assert.Equal(1, first.GetProperty("take").GetInt32());
        Assert.Equal([subId], second.GetProperty("items").EnumerateArray().Select(t => t.GetProperty("id").GetInt32()));
        Assert.Equal(1, second.GetProperty("skip").GetInt32());
        Assert.Equal(0, defaults.GetProperty("skip").GetInt32());
        Assert.Equal(50, defaults.GetProperty("take").GetInt32());
    }

    [Theory]
    [InlineData("take=0")]
    [InlineData("take=501")]
    [InlineData("skip=-1")]
    public async Task List_BadPaging_Is400(string query)
    {
        var response = await Client().GetAsync($"/api/v1/tags?{query}");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
    }

    [Fact]
    public async Task Tree_NestsSubtagsUnderTheirParent()
    {
        var (parentId, subId) = await SeedAsync("Tagtree");

        var tree = (await JsonAsync(await Client().GetAsync("/api/v1/tags/tree"))).EnumerateArray().ToList();

        var parent = Assert.Single(tree, t => t.GetProperty("id").GetInt32() == parentId);
        Assert.Equal(0, parent.GetProperty("movieCount").GetInt32());
        Assert.Equal(2, parent.GetProperty("totalMovieCount").GetInt32());
        var sub = Assert.Single(parent.GetProperty("subtags").EnumerateArray());
        Assert.Equal(subId, sub.GetProperty("id").GetInt32());
        Assert.Empty(sub.GetProperty("subtags").EnumerateArray());
        Assert.DoesNotContain(tree, t => t.GetProperty("id").GetInt32() == subId);
        Assert.DoesNotContain(tree, t => t.GetProperty("name").GetString() == "Tagtree Actor");
    }

    [Fact]
    public async Task List_BadSort_Is400()
    {
        var response = await Client().GetAsync("/api/v1/tags?sort=popular");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
    }

    [Fact]
    public async Task TagRoutes_NeedTheKey()
    {
        Assert.Equal(HttpStatusCode.Unauthorized, (await factory.CreateClient().GetAsync("/api/v1/tags")).StatusCode);
    }
}
