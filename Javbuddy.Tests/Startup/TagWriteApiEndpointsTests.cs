using System.Net;
using System.Text;
using System.Text.Json;
using Javbuddy.Data;
using Javbuddy.Models;
using Javbuddy.Tests.TestSupport;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Javbuddy.Tests.Startup;

/// <summary>The /api/v1 tag write routes against the real app (in-memory TestServer): each route's success shape and its
/// 400s, 404s (actor tags included), 409s and 422s. Each test seeds its own names, since the class shares one app and
/// database.</summary>
public sealed class TagWriteApiEndpointsTests(ApiAppFactory factory) : IClassFixture<ApiAppFactory>
{
    private HttpClient Client()
    {
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add("X-Api-Key", ApiAppFactory.Key);
        return client;
    }

    private static HttpContent Body(string json) => new StringContent(json, Encoding.UTF8, "application/json");

    private static async Task<JsonElement> JsonAsync(HttpResponseMessage response, HttpStatusCode status = HttpStatusCode.OK)
    {
        var body = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == status, $"{(int)response.StatusCode}: {body}");
        Assert.Equal("application/json", response.Content.Headers.ContentType?.MediaType);
        using var document = JsonDocument.Parse(body);
        return document.RootElement.Clone();
    }

    private static async Task<JsonElement> ProblemAsync(HttpResponseMessage response, HttpStatusCode status)
    {
        var body = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == status, $"{(int)response.StatusCode}: {body}");
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        using var problem = JsonDocument.Parse(body);
        return problem.RootElement.Clone();
    }

    private async Task<Tag> SeedAsync(Tag tag)
    {
        var dbFactory = factory.Services.GetRequiredService<IDbContextFactory<AppDbContext>>();
        await using var db = await dbFactory.CreateDbContextAsync();
        db.Tags.Add(tag);
        await db.SaveChangesAsync();
        return tag;
    }

    private async Task<Tag> ReadAsync(int id)
    {
        var dbFactory = factory.Services.GetRequiredService<IDbContextFactory<AppDbContext>>();
        await using var db = await dbFactory.CreateDbContextAsync();
        return await db.Tags.AsNoTracking().SingleAsync(t => t.Id == id);
    }

    // ---- POST /tags ----

    [Fact]
    public async Task Create_Is201_WithTheTag_AsASubtagWhenAsked()
    {
        var parent = await SeedAsync(new Tag { Name = "Tagcreate Parent" });

        var json = await JsonAsync(
            await Client().PostAsync("/api/v1/tags", Body($$"""{"name":" Tagcreate Child ","parentTagId":{{parent.Id}}}""")),
            HttpStatusCode.Created);

        Assert.Equal("Tagcreate Child", json.GetProperty("name").GetString());
        Assert.Equal(parent.Id, json.GetProperty("parentId").GetInt32());
        Assert.Equal("Tagcreate Parent › Tagcreate Child", json.GetProperty("label").GetString());
        Assert.False(json.GetProperty("needsReview").GetBoolean());
    }

    [Fact]
    public async Task Create_NameAnotherTagHas_Is409_NamingThatTag()
    {
        var existing = await SeedAsync(new Tag { Name = "Tagcreate Dup" });

        var problem = await ProblemAsync(await Client().PostAsync("/api/v1/tags", Body("""{"name":"Tagcreate Dup"}""")), HttpStatusCode.Conflict);

        Assert.Equal(existing.Id, problem.GetProperty("tagId").GetInt32());
    }

    [Fact]
    public async Task Create_UnderAParentAwaitingReview_Is422_ABlankName_Is400()
    {
        var unapproved = await SeedAsync(new Tag { Name = "Tagcreate Unapproved", NeedsReview = true });

        await ProblemAsync(await Client().PostAsync("/api/v1/tags", Body($$"""{"name":"Tagcreate Under","parentTagId":{{unapproved.Id}}}""")), HttpStatusCode.UnprocessableEntity);
        await ProblemAsync(await Client().PostAsync("/api/v1/tags", Body("""{"name":"  "}""")), HttpStatusCode.BadRequest);
        await ProblemAsync(await Client().PostAsync("/api/v1/tags", Body("{}")), HttpStatusCode.BadRequest);
    }

    // ---- PATCH /tags/{id} ----

    [Fact]
    public async Task Patch_RenamesAndApproves_ThenSetsAndClearsTheParent()
    {
        var parent = await SeedAsync(new Tag { Name = "Tagpatch Parent" });
        var tag = await SeedAsync(new Tag { Name = "Tagpatch Old", NeedsReview = true });
        var client = Client();

        var renamed = await JsonAsync(await client.PatchAsync($"/api/v1/tags/{tag.Id}", Body($$"""{"name":"Tagpatch New","parentTagId":{{parent.Id}}}""")));
        Assert.Equal("Tagpatch New", renamed.GetProperty("name").GetString());
        Assert.Equal(parent.Id, renamed.GetProperty("parentId").GetInt32());
        Assert.False(renamed.GetProperty("needsReview").GetBoolean());

        var topLevel = await JsonAsync(await client.PatchAsync($"/api/v1/tags/{tag.Id}", Body("""{"parentTagId":null}""")));
        Assert.Equal(JsonValueKind.Null, topLevel.GetProperty("parentId").ValueKind);
    }

    [Fact]
    public async Task Patch_TheNameItAlreadyHas_DoesntApproveIt()
    {
        var tag = await SeedAsync(new Tag { Name = "Tagpatch Same", NeedsReview = true });

        var json = await JsonAsync(await Client().PatchAsync($"/api/v1/tags/{tag.Id}", Body("""{"name":"Tagpatch Same"}""")));

        Assert.True(json.GetProperty("needsReview").GetBoolean());
    }

    [Fact]
    public async Task Patch_ARefusedParent_Is422_AndLeavesTheNameAlone()
    {
        var subtagParent = await SeedAsync(new Tag { Name = "Tagpatch Top" });
        var subtag = await SeedAsync(new Tag { Name = "Tagpatch Sub", ParentTagId = subtagParent.Id });
        var tag = await SeedAsync(new Tag { Name = "Tagpatch Keep" });

        await ProblemAsync(
            await Client().PatchAsync($"/api/v1/tags/{tag.Id}", Body($$"""{"name":"Tagpatch Changed","parentTagId":{{subtag.Id}}}""")),
            HttpStatusCode.UnprocessableEntity);

        var saved = await ReadAsync(tag.Id);
        Assert.Equal("Tagpatch Keep", saved.Name);
        Assert.Null(saved.ParentTagId);
    }

    [Fact]
    public async Task Patch_ToAnotherTagsName_Is409()
    {
        var taken = await SeedAsync(new Tag { Name = "Tagpatch Taken" });
        var tag = await SeedAsync(new Tag { Name = "Tagpatch Free" });

        var problem = await ProblemAsync(await Client().PatchAsync($"/api/v1/tags/{tag.Id}", Body("""{"name":"Tagpatch Taken"}""")), HttpStatusCode.Conflict);

        Assert.Equal(taken.Id, problem.GetProperty("tagId").GetInt32());
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("{}")]
    [InlineData("""{"name":null}""")]
    [InlineData("""{"isActorTag":true}""")]
    public async Task Patch_BadBody_Is400(string json)
    {
        var tag = await SeedAsync(new Tag { Name = "Tagpatch Bad " + Guid.NewGuid().ToString("N")[..6] });

        await ProblemAsync(await Client().PatchAsync($"/api/v1/tags/{tag.Id}", Body(json)), HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Writes_ToAnActorTagOrNoTag_Are404()
    {
        var actorTag = await SeedAsync(new Tag { Name = "Tagwrite Actor Tag", IsActorTag = true, NeedsReview = true });
        var client = Client();

        await ProblemAsync(await client.PatchAsync($"/api/v1/tags/{actorTag.Id}", Body("""{"name":"Renamed"}""")), HttpStatusCode.NotFound);
        await ProblemAsync(await client.PostAsync($"/api/v1/tags/{actorTag.Id}/approve", null), HttpStatusCode.NotFound);
        await ProblemAsync(await client.PatchAsync("/api/v1/tags/999999", Body("""{"name":"Renamed"}""")), HttpStatusCode.NotFound);
        await ProblemAsync(await client.PostAsync("/api/v1/tags/999999/approve", null), HttpStatusCode.NotFound);
        Assert.Equal("Tagwrite Actor Tag", (await ReadAsync(actorTag.Id)).Name);
        Assert.True((await ReadAsync(actorTag.Id)).NeedsReview);
    }

    // ---- approve ----

    [Fact]
    public async Task Approve_ApprovesIt_AndApprovingAgainIsTheSame()
    {
        var tag = await SeedAsync(new Tag { Name = "Tagapprove One", NeedsReview = true });
        var client = Client();

        var json = await JsonAsync(await client.PostAsync($"/api/v1/tags/{tag.Id}/approve", null));
        var again = await JsonAsync(await client.PostAsync($"/api/v1/tags/{tag.Id}/approve", null));

        Assert.False(json.GetProperty("needsReview").GetBoolean());
        Assert.False(again.GetProperty("needsReview").GetBoolean());
        Assert.False((await ReadAsync(tag.Id)).NeedsReview);
    }

    // ---- POST /tags/bulk ----

    [Fact]
    public async Task Bulk_Approve_ApprovesEach_CountingOnlyTheTagsItChanged()
    {
        var first = await SeedAsync(new Tag { Name = "Tagbulk One", NeedsReview = true });
        var second = await SeedAsync(new Tag { Name = "Tagbulk Two", NeedsReview = true });
        var approved = await SeedAsync(new Tag { Name = "Tagbulk Approved" });

        var json = await JsonAsync(await Client().PostAsync(
            "/api/v1/tags/bulk",
            Body($$"""{"tagIds":[{{first.Id}},{{second.Id}},{{first.Id}},{{approved.Id}},999999],"action":"approve"}""")));
        var again = await JsonAsync(await Client().PostAsync(
            "/api/v1/tags/bulk",
            Body($$"""{"tagIds":[{{first.Id}}],"action":"approve"}""")));

        Assert.Equal("approve", json.GetProperty("action").GetString());
        Assert.Equal(2, json.GetProperty("updated").GetInt32());
        Assert.Equal(0, again.GetProperty("updated").GetInt32());
        Assert.False((await ReadAsync(first.Id)).NeedsReview);
        Assert.False((await ReadAsync(second.Id)).NeedsReview);
    }

    [Theory]
    [InlineData("""{"tagIds":[1],"action":"ignore"}""")]
    [InlineData("""{"tagIds":[1],"action":"merge"}""")]
    [InlineData("""{"tagIds":[1]}""")]
    [InlineData("""{"tagIds":[],"action":"approve"}""")]
    [InlineData("""{"action":"approve"}""")]
    public async Task Bulk_BadBody_Is400(string json)
    {
        await ProblemAsync(await Client().PostAsync("/api/v1/tags/bulk", Body(json)), HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Bulk_MoreThan500Tags_Is400()
    {
        var ids = string.Join(",", Enumerable.Range(1, 501));

        await ProblemAsync(await Client().PostAsync("/api/v1/tags/bulk", Body($$"""{"tagIds":[{{ids}}],"action":"approve"}""")), HttpStatusCode.BadRequest);
    }
}
