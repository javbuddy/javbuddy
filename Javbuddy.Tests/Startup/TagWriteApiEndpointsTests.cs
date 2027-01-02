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
    private static HttpContent Body(string json) => new StringContent(json, Encoding.UTF8, "application/json");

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

        var response = await factory.CreateApiClient().PostAsync("/api/v1/tags", Body($$"""{"name":" Tagcreate Child ","parentTagId":{{parent.Id}}}"""));
        var json = await response.JsonAsync(HttpStatusCode.Created);

        Assert.Equal("Tagcreate Child", json.GetProperty("name").GetString());
        // API-4 (#279): a 201 names the new tag's address, as movies, actors and photos do, and the response calls the
        // parent parentTagId, as the request does.
        var id = json.GetProperty("id").GetInt32();
        Assert.Equal($"/api/v1/tags/{id}", response.Headers.Location?.OriginalString);
        Assert.Equal(id, (await (await factory.CreateApiClient().GetAsync(response.Headers.Location)).JsonAsync()).GetProperty("id").GetInt32());
        Assert.Equal(parent.Id, json.GetProperty("parentTagId").GetInt32());
        Assert.False(json.TryGetProperty("parentId", out _));
        Assert.Equal("Tagcreate Parent › Tagcreate Child", json.GetProperty("label").GetString());
        Assert.False(json.GetProperty("needsReview").GetBoolean());
    }

    [Fact]
    public async Task Create_NameAnotherTagHas_Is409_NamingThatTag()
    {
        var existing = await SeedAsync(new Tag { Name = "Tagcreate Dup" });

        var problem = await (await factory.CreateApiClient().PostAsync("/api/v1/tags", Body("""{"name":"Tagcreate Dup"}"""))).ProblemAsync(HttpStatusCode.Conflict);

        Assert.Equal(existing.Id, problem.GetProperty("tagId").GetInt32());
    }

    [Fact]
    public async Task Create_UnderAParentAwaitingReview_Is422_ABlankName_Is400()
    {
        var unapproved = await SeedAsync(new Tag { Name = "Tagcreate Unapproved", NeedsReview = true });

        await (await factory.CreateApiClient().PostAsync("/api/v1/tags", Body($$"""{"name":"Tagcreate Under","parentTagId":{{unapproved.Id}}}"""))).ProblemAsync(HttpStatusCode.UnprocessableEntity);
        await (await factory.CreateApiClient().PostAsync("/api/v1/tags", Body("""{"name":"  "}"""))).ProblemAsync(HttpStatusCode.BadRequest);
        await (await factory.CreateApiClient().PostAsync("/api/v1/tags", Body("{}"))).ProblemAsync(HttpStatusCode.BadRequest);
    }

    // API-7 (#625): a parent id that names no tag /tags lists is an unknown id, not a refusal.
    [Fact]
    public async Task CreateAndPatch_AnUnknownOrActorTagAsParent_Is404_AndChangesNothing()
    {
        var actorTag = await SeedAsync(new Tag { Name = "Tagparent404 Actor Tag", IsActorTag = true });
        var tag = await SeedAsync(new Tag { Name = "Tagparent404 Kept" });
        var client = factory.CreateApiClient();

        foreach (var parentId in new[] { 999999, actorTag.Id })
        {
            var created = await (await client.PostAsync("/api/v1/tags", Body($$"""{"name":"Tagparent404 New","parentTagId":{{parentId}}}"""))).ProblemAsync(HttpStatusCode.NotFound);
            var patched = await (await client.PatchAsync($"/api/v1/tags/{tag.Id}", Body($$"""{"name":"Tagparent404 Renamed","parentTagId":{{parentId}}}"""))).ProblemAsync(HttpStatusCode.NotFound);

            Assert.All([created, patched], p => Assert.Equal($"No tag has the id {parentId}.", p.GetProperty("detail").GetString()));
        }

        Assert.False(await QueryAsync(db => db.Tags.AnyAsync(t => t.Name == "Tagparent404 New")));
        Assert.Equal("Tagparent404 Kept", (await ReadAsync(tag.Id)).Name);
    }

    [Theory]
    [InlineData("Tagname##Sub", "\"##\"", "parentTagId")]
    [InlineData("Tagname › Sub", "\"›\"", "parentTagId")]
    [InlineData("Tagname\\nSub", "a line break", "")]
    [InlineData("Tagname\\u0007Sub", "a control character (U+0007)", "")]
    public async Task CreateAndPatch_ANameWithASeparatorOrControlCharacter_Is400_NamingTheCharacter(string jsonName, string character, string hint)
    {
        var parent = await SeedAsync(new Tag { Name = "Tagname Parent " + Guid.NewGuid().ToString("N")[..6] });
        var tag = await SeedAsync(new Tag { Name = "Tagname Kept " + Guid.NewGuid().ToString("N")[..6] });
        var client = factory.CreateApiClient();

        var created = await (await client.PostAsync("/api/v1/tags", Body($$"""{"name":"{{jsonName}}"}"""))).ProblemAsync(HttpStatusCode.BadRequest);
        var patched = await (await client.PatchAsync($"/api/v1/tags/{tag.Id}", Body($$"""{"name":"{{jsonName}}","parentTagId":{{parent.Id}}}"""))).ProblemAsync(HttpStatusCode.BadRequest);

        Assert.All([created, patched], problem =>
        {
            var message = problem.GetProperty("errors").GetProperty("name")[0].GetString()!;
            Assert.StartsWith($"A tag's name can't contain {character}", message);
            Assert.Contains(hint, message);
            Assert.DoesNotContain(message, char.IsControl);
        });
        var kept = await ReadAsync(tag.Id);
        Assert.Equal((tag.Name, null), (kept.Name, kept.ParentTagId));
    }

    [Fact]
    public async Task Create_AnIgnoredName_LiftsTheIgnore_AndSaysSo_OnlyInThatAnswer()
    {
        var dbFactory = factory.Services.GetRequiredService<IDbContextFactory<AppDbContext>>();
        await using (var db = await dbFactory.CreateDbContextAsync())
        {
            db.IgnoredTags.Add(new IgnoredTag { Value = "tagignore back", MatchMode = TagMatchMode.CaseInsensitive });
            await db.SaveChangesAsync();
        }
        var client = factory.CreateApiClient();

        var created = await (await client.PostAsync("/api/v1/tags", Body("""{"name":"Tagignore Back"}"""))).JsonAsync(HttpStatusCode.Created);
        var other = await (await client.PostAsync("/api/v1/tags", Body("""{"name":"Tagignore Other"}"""))).JsonAsync(HttpStatusCode.Created);
        var read = await (await client.GetAsync($"/api/v1/tags/{created.GetProperty("id").GetInt32()}")).JsonAsync();

        Assert.True(created.GetProperty("ignoreLifted").GetBoolean());
        Assert.False(created.TryGetProperty("warning", out _));
        Assert.All([other, read], tag => Assert.False(tag.TryGetProperty("ignoreLifted", out _)));
        Assert.False(await QueryAsync(db => db.IgnoredTags.AnyAsync(i => i.Value == "tagignore back")));
    }

    [Fact]
    public async Task Create_ANameAReplacementRuleTurnsIntoAnotherTag_HasAWarning()
    {
        var target = await SeedAsync(new Tag { Name = "Tagwarning Target" });
        var dbFactory = factory.Services.GetRequiredService<IDbContextFactory<AppDbContext>>();
        await using (var db = await dbFactory.CreateDbContextAsync())
        {
            db.TagReplacementRules.Add(new TagReplacementRule { SourceValue = "Tagwarning Source", MatchMode = TagMatchMode.CaseInsensitive, TargetTagId = target.Id });
            await db.SaveChangesAsync();
        }

        var created = await (await factory.CreateApiClient().PostAsync("/api/v1/tags", Body("""{"name":"Tagwarning Source"}"""))).JsonAsync(HttpStatusCode.Created);

        Assert.StartsWith("Metadata won't add this tag:", created.GetProperty("warning").GetString());
    }

    // ---- PATCH /tags/{id} ----

    [Fact]
    public async Task Patch_ATagWithASeparatorInItsName_CanBeMoved_WithThatNameSentAlong()
    {
        var parent = await SeedAsync(new Tag { Name = "Tagmove Parent" });
        var tag = await SeedAsync(new Tag { Name = "Tagmove##Odd" });

        var moved = await (await factory.CreateApiClient().PatchAsync($"/api/v1/tags/{tag.Id}", Body($$"""{"name":"Tagmove##Odd","parentTagId":{{parent.Id}}}"""))).JsonAsync();

        Assert.Equal(("Tagmove##Odd", parent.Id), (moved.GetProperty("name").GetString(), moved.GetProperty("parentTagId").GetInt32()));
    }

    [Fact]
    public async Task Patch_RenamesAndApproves_ThenSetsAndClearsTheParent()
    {
        var parent = await SeedAsync(new Tag { Name = "Tagpatch Parent" });
        var tag = await SeedAsync(new Tag { Name = "Tagpatch Old", NeedsReview = true });
        var client = factory.CreateApiClient();

        var renamed = await (await client.PatchAsync($"/api/v1/tags/{tag.Id}", Body($$"""{"name":"Tagpatch New","parentTagId":{{parent.Id}}}"""))).JsonAsync();
        Assert.Equal("Tagpatch New", renamed.GetProperty("name").GetString());
        Assert.Equal(parent.Id, renamed.GetProperty("parentTagId").GetInt32());
        Assert.False(renamed.GetProperty("needsReview").GetBoolean());

        var topLevel = await (await client.PatchAsync($"/api/v1/tags/{tag.Id}", Body("""{"parentTagId":null}"""))).JsonAsync();
        Assert.Equal(JsonValueKind.Null, topLevel.GetProperty("parentTagId").ValueKind);
    }

    [Fact]
    public async Task Patch_TheNameItAlreadyHas_DoesntApproveIt()
    {
        var tag = await SeedAsync(new Tag { Name = "Tagpatch Same", NeedsReview = true });

        var json = await (await factory.CreateApiClient().PatchAsync($"/api/v1/tags/{tag.Id}", Body("""{"name":"Tagpatch Same"}"""))).JsonAsync();

        Assert.True(json.GetProperty("needsReview").GetBoolean());
    }

    [Fact]
    public async Task Patch_ARefusedParent_Is422_AndLeavesTheNameAlone()
    {
        var subtagParent = await SeedAsync(new Tag { Name = "Tagpatch Top" });
        var subtag = await SeedAsync(new Tag { Name = "Tagpatch Sub", ParentTagId = subtagParent.Id });
        var tag = await SeedAsync(new Tag { Name = "Tagpatch Keep" });

        await (await factory.CreateApiClient().PatchAsync($"/api/v1/tags/{tag.Id}", Body($$"""{"name":"Tagpatch Changed","parentTagId":{{subtag.Id}}}"""))).ProblemAsync(HttpStatusCode.UnprocessableEntity);

        var saved = await ReadAsync(tag.Id);
        Assert.Equal("Tagpatch Keep", saved.Name);
        Assert.Null(saved.ParentTagId);
    }

    [Fact]
    public async Task Patch_ToAnotherTagsName_Is409()
    {
        var taken = await SeedAsync(new Tag { Name = "Tagpatch Taken" });
        var tag = await SeedAsync(new Tag { Name = "Tagpatch Free" });

        var problem = await (await factory.CreateApiClient().PatchAsync($"/api/v1/tags/{tag.Id}", Body("""{"name":"Tagpatch Taken"}"""))).ProblemAsync(HttpStatusCode.Conflict);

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

        await (await factory.CreateApiClient().PatchAsync($"/api/v1/tags/{tag.Id}", Body(json))).ProblemAsync(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Writes_ToAnActorTagOrNoTag_Are404()
    {
        var actorTag = await SeedAsync(new Tag { Name = "Tagwrite Actor Tag", IsActorTag = true, NeedsReview = true });
        var client = factory.CreateApiClient();

        await (await client.PatchAsync($"/api/v1/tags/{actorTag.Id}", Body("""{"name":"Renamed"}"""))).ProblemAsync(HttpStatusCode.NotFound);
        await (await client.PostAsync($"/api/v1/tags/{actorTag.Id}/approve", null)).ProblemAsync(HttpStatusCode.NotFound);
        await (await client.PatchAsync("/api/v1/tags/999999", Body("""{"name":"Renamed"}"""))).ProblemAsync(HttpStatusCode.NotFound);
        await (await client.PostAsync("/api/v1/tags/999999/approve", null)).ProblemAsync(HttpStatusCode.NotFound);
        Assert.Equal("Tagwrite Actor Tag", (await ReadAsync(actorTag.Id)).Name);
        Assert.True((await ReadAsync(actorTag.Id)).NeedsReview);
    }

    // ---- approve ----

    [Fact]
    public async Task Approve_ApprovesIt_AndApprovingAgainIsTheSame()
    {
        var tag = await SeedAsync(new Tag { Name = "Tagapprove One", NeedsReview = true });
        var client = factory.CreateApiClient();

        var json = await (await client.PostAsync($"/api/v1/tags/{tag.Id}/approve", null)).JsonAsync();
        var again = await (await client.PostAsync($"/api/v1/tags/{tag.Id}/approve", null)).JsonAsync();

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

        var json = await (await factory.CreateApiClient().PostAsync(
            "/api/v1/tags/bulk",
            Body($$"""{"tagIds":[{{first.Id}},{{second.Id}},{{first.Id}},{{approved.Id}}],"action":"approve"}"""))).JsonAsync();
        var again = await (await factory.CreateApiClient().PostAsync(
            "/api/v1/tags/bulk",
            Body($$"""{"tagIds":[{{first.Id}}],"action":"approve"}"""))).JsonAsync();

        Assert.Equal("approve", json.GetProperty("action").GetString());
        // Only a merge names a target: approve answers what it did before merge existed.
        Assert.False(json.TryGetProperty("targetTagId", out _));
        Assert.Equal(2, json.GetProperty("updated").GetInt32());
        Assert.Equal(0, again.GetProperty("updated").GetInt32());
        Assert.False((await ReadAsync(first.Id)).NeedsReview);
        Assert.False((await ReadAsync(second.Id)).NeedsReview);
    }

    // API-11 (#625): the unknown id used to be skipped, and the actor tag approved.
    [Fact]
    public async Task Bulk_Approve_AnUnknownOrActorTag_Is404_AndApprovesNothing()
    {
        var tag = await SeedAsync(new Tag { Name = "Tagbulkapprove404 One", NeedsReview = true });
        var actorTag = await SeedAsync(new Tag { Name = "Tagbulkapprove404 Actor Tag", IsActorTag = true, NeedsReview = true });

        foreach (var badId in new[] { 999999, actorTag.Id })
        {
            var problem = await (await factory.CreateApiClient().PostAsync("/api/v1/tags/bulk", Body($$"""{"tagIds":[{{tag.Id}},{{badId}}],"action":"approve"}"""))).ProblemAsync(HttpStatusCode.NotFound);
            Assert.Equal($"No tag has the id {badId}.", problem.GetProperty("detail").GetString());
        }

        Assert.True((await ReadAsync(tag.Id)).NeedsReview);
        Assert.True((await ReadAsync(actorTag.Id)).NeedsReview);
    }

    [Theory]
    [InlineData("""{"tagIds":[1],"action":"delete"}""")]
    [InlineData("""{"tagIds":[1],"action":"merge"}""")]
    [InlineData("""{"tagIds":[1]}""")]
    [InlineData("""{"tagIds":[],"action":"approve"}""")]
    [InlineData("""{"action":"approve"}""")]
    public async Task Bulk_BadBody_Is400(string json)
    {
        await (await factory.CreateApiClient().PostAsync("/api/v1/tags/bulk", Body(json))).ProblemAsync(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Bulk_MoreThan500Tags_Is400()
    {
        var ids = string.Join(",", Enumerable.Range(1, 501));

        await (await factory.CreateApiClient().PostAsync("/api/v1/tags/bulk", Body($$"""{"tagIds":[{{ids}}],"action":"approve"}"""))).ProblemAsync(HttpStatusCode.BadRequest);
    }

    private async Task<bool> ExistsAsync(int id)
    {
        var dbFactory = factory.Services.GetRequiredService<IDbContextFactory<AppDbContext>>();
        await using var db = await dbFactory.CreateDbContextAsync();
        return await db.Tags.AnyAsync(t => t.Id == id);
    }

    private async Task<T> QueryAsync<T>(Func<AppDbContext, Task<T>> read)
    {
        var dbFactory = factory.Services.GetRequiredService<IDbContextFactory<AppDbContext>>();
        await using var db = await dbFactory.CreateDbContextAsync();
        return await read(db);
    }

    // ---- ignore ----

    [Fact]
    public async Task Ignore_Is200_WithWhatTheTagCameOff_DeletesTheTagAndRecordsItIgnored()
    {
        var tag = await SeedAsync(new Tag { Name = "Tagignore One", NeedsReview = true });
        var movieId = await SeedTaggedMovieAsync("TAGIGNORE-1", tag.Id);

        var json = await (await factory.CreateApiClient().PostAsync($"/api/v1/tags/{tag.Id}/ignore", null)).JsonAsync();

        AssertTakenOff(json, tag, 1, 2, [movieId]);
        Assert.False(await ExistsAsync(tag.Id));
        Assert.True(await QueryAsync(db => db.IgnoredTags.AnyAsync(i => i.Value == "Tagignore One")));
        await (await factory.CreateApiClient().PostAsync($"/api/v1/tags/{tag.Id}/ignore", null)).ProblemAsync(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Ignore_ACategoryWithSubtags_Is422()
    {
        var parent = await SeedAsync(new Tag { Name = "Tagignore Parent" });
        await SeedAsync(new Tag { Name = "Tagignore Child", ParentTagId = parent.Id });

        await (await factory.CreateApiClient().PostAsync($"/api/v1/tags/{parent.Id}/ignore", null)).ProblemAsync(HttpStatusCode.UnprocessableEntity);

        Assert.True(await ExistsAsync(parent.Id));
    }

    // ---- merge ----

    [Fact]
    public async Task Merge_Is200_WithTheTarget_MovingTheMovies()
    {
        var movie = await SeedMovieAsync("TAGMERGE-1");
        var source = await SeedAsync(new Tag { Name = "Tagmerge Source" });
        var target = await SeedAsync(new Tag { Name = "Tagmerge Target", NeedsReview = true });
        await QueryAsync(async db =>
        {
            db.MovieTags.Add(new MovieTag { MovieId = movie.Id, TagId = source.Id, IsExplicit = true });
            return await db.SaveChangesAsync();
        });

        var json = await (await factory.CreateApiClient().PostAsync($"/api/v1/tags/{source.Id}/merge", Body($$"""{"targetTagId":{{target.Id}},"createReplacementRule":true}"""))).JsonAsync();

        Assert.Equal(target.Id, json.GetProperty("id").GetInt32());
        Assert.Equal(1, json.GetProperty("movieCount").GetInt32());
        Assert.False(json.GetProperty("needsReview").GetBoolean());
        AssertTakenOff(json.GetProperty("merged"), source, 1, 0, null);
        var read = await (await factory.CreateApiClient().GetAsync($"/api/v1/tags/{target.Id}")).JsonAsync();
        Assert.False(read.TryGetProperty("merged", out _));
        Assert.False(await ExistsAsync(source.Id));
        Assert.True(await QueryAsync(db => db.TagReplacementRules.AnyAsync(r => r.SourceValue == "Tagmerge Source" && r.TargetTagId == target.Id)));
    }

    [Fact]
    public async Task Merge_IntoItself_Is422_NoTarget_Is400_AnUnknownOrActorTag_Is404()
    {
        var tag = await SeedAsync(new Tag { Name = "Tagmerge Self" });
        var actorTag = await SeedAsync(new Tag { Name = "Tagmerge Actor Tag", IsActorTag = true });
        var client = factory.CreateApiClient();

        await (await client.PostAsync($"/api/v1/tags/{tag.Id}/merge", Body($$"""{"targetTagId":{{tag.Id}}}"""))).ProblemAsync(HttpStatusCode.UnprocessableEntity);
        await (await client.PostAsync($"/api/v1/tags/{tag.Id}/merge", Body("{}"))).ProblemAsync(HttpStatusCode.BadRequest);
        await (await client.PostAsync($"/api/v1/tags/{tag.Id}/merge", Body($$"""{"targetTagId":{{actorTag.Id}}}"""))).ProblemAsync(HttpStatusCode.NotFound);
        await (await client.PostAsync($"/api/v1/tags/{actorTag.Id}/merge", Body($$"""{"targetTagId":{{tag.Id}}}"""))).ProblemAsync(HttpStatusCode.NotFound);
        await (await client.PostAsync("/api/v1/tags/999999/merge", Body($$"""{"targetTagId":{{tag.Id}}}"""))).ProblemAsync(HttpStatusCode.NotFound);
        Assert.True(await ExistsAsync(tag.Id));
        Assert.True(await ExistsAsync(actorTag.Id));
    }

    // ---- DELETE /tags/{id} ----

    [Fact]
    public async Task Delete_Is200_WithWhatTheTagCameOff_WithSubtags_Is422_AnActorTag_Is404()
    {
        var tag = await SeedAsync(new Tag { Name = "Tagdelete One" });
        var movieId = await SeedTaggedMovieAsync("TAGDELETE-1", tag.Id);
        var parent = await SeedAsync(new Tag { Name = "Tagdelete Parent" });
        await SeedAsync(new Tag { Name = "Tagdelete Child", ParentTagId = parent.Id });
        var actorTag = await SeedAsync(new Tag { Name = "Tagdelete Actor Tag", IsActorTag = true });
        var client = factory.CreateApiClient();

        var json = await (await client.DeleteAsync($"/api/v1/tags/{tag.Id}")).JsonAsync();
        await (await client.DeleteAsync($"/api/v1/tags/{parent.Id}")).ProblemAsync(HttpStatusCode.UnprocessableEntity);
        await (await client.DeleteAsync($"/api/v1/tags/{actorTag.Id}")).ProblemAsync(HttpStatusCode.NotFound);
        await (await client.DeleteAsync($"/api/v1/tags/{tag.Id}")).ProblemAsync(HttpStatusCode.NotFound);

        AssertTakenOff(json, tag, 1, 2, [movieId]);
        Assert.False(await ExistsAsync(tag.Id));
        Assert.False(await QueryAsync(db => db.IgnoredTags.AnyAsync(i => i.Value == "Tagdelete One")));
        Assert.True(await ExistsAsync(parent.Id));
        Assert.True(await ExistsAsync(actorTag.Id));
    }

    // ---- POST /tags/bulk: ignore and merge ----

    [Fact]
    public async Task Bulk_Ignore_IgnoresEach_SkippingACategoryWithSubtags()
    {
        var first = await SeedAsync(new Tag { Name = "Tagbulkignore One" });
        var second = await SeedAsync(new Tag { Name = "Tagbulkignore Two" });
        var parent = await SeedAsync(new Tag { Name = "Tagbulkignore Parent" });
        await SeedAsync(new Tag { Name = "Tagbulkignore Child", ParentTagId = parent.Id });
        var movieId = await SeedTaggedMovieAsync("TAGBULKIGNORE-1", second.Id);

        var json = await (await factory.CreateApiClient().PostAsync(
            "/api/v1/tags/bulk",
            Body($$"""{"tagIds":[{{first.Id}},{{second.Id}},{{first.Id}},{{parent.Id}}],"action":"ignore"}"""))).JsonAsync();

        Assert.Equal("ignore", json.GetProperty("action").GetString());
        Assert.False(json.TryGetProperty("targetTagId", out _));
        Assert.Equal(2, json.GetProperty("updated").GetInt32());
        var skipped = Assert.Single(json.GetProperty("skipped").EnumerateArray());
        Assert.Equal((parent.Id, "It has subtags."), (skipped.GetProperty("id").GetInt32(), skipped.GetProperty("reason").GetString()));
        Assert.Equal(["id", "reason"], skipped.EnumerateObject().Select(p => p.Name));
        var gone = json.GetProperty("tags").EnumerateArray().ToList();
        Assert.Equal(2, gone.Count);
        AssertTakenOff(gone[0], first, 0, 0, []);
        AssertTakenOff(gone[1], second, 1, 2, [movieId]);
        Assert.False(await ExistsAsync(first.Id));
        Assert.False(await ExistsAsync(second.Id));
        Assert.True(await ExistsAsync(parent.Id));
    }

    [Fact]
    public async Task Bulk_IgnoreOrMerge_AnUnknownOrActorTag_Is404_AndChangesNothing()
    {
        var tag = await SeedAsync(new Tag { Name = "Tagbulk404 One" });
        var target = await SeedAsync(new Tag { Name = "Tagbulk404 Target" });
        var actorTag = await SeedAsync(new Tag { Name = "Tagbulk404 Actor Tag", IsActorTag = true });
        var client = factory.CreateApiClient();

        await (await client.PostAsync("/api/v1/tags/bulk", Body($$"""{"tagIds":[{{tag.Id}},{{actorTag.Id}}],"action":"ignore"}"""))).ProblemAsync(HttpStatusCode.NotFound);
        await (await client.PostAsync("/api/v1/tags/bulk", Body($$"""{"tagIds":[{{tag.Id}},999999],"action":"merge","targetTagId":{{target.Id}}}"""))).ProblemAsync(HttpStatusCode.NotFound);
        await (await client.PostAsync("/api/v1/tags/bulk", Body($$"""{"tagIds":[{{tag.Id}}],"action":"merge","targetTagId":{{actorTag.Id}}}"""))).ProblemAsync(HttpStatusCode.NotFound);

        Assert.True(await ExistsAsync(tag.Id));
        Assert.True(await ExistsAsync(actorTag.Id));
    }

    [Fact]
    public async Task Bulk_Merge_MergesEachIntoTheTarget_SkippingTheTarget_OnlyTheTarget_Is422()
    {
        var first = await SeedAsync(new Tag { Name = "Tagbulkmerge One" });
        var second = await SeedAsync(new Tag { Name = "Tagbulkmerge Two" });
        var target = await SeedAsync(new Tag { Name = "Tagbulkmerge Target" });
        await SeedTaggedMovieAsync("TAGBULKMERGE-1", second.Id);
        var client = factory.CreateApiClient();

        var json = await (await client.PostAsync(
            "/api/v1/tags/bulk",
            Body($$"""{"tagIds":[{{first.Id}},{{second.Id}},{{target.Id}},{{first.Id}}],"action":"merge","targetTagId":{{target.Id}}}"""))).JsonAsync();
        await (await client.PostAsync("/api/v1/tags/bulk", Body($$"""{"tagIds":[{{target.Id}}],"action":"merge","targetTagId":{{target.Id}}}"""))).ProblemAsync(HttpStatusCode.UnprocessableEntity);

        Assert.Equal("merge", json.GetProperty("action").GetString());
        Assert.Equal(2, json.GetProperty("updated").GetInt32());
        Assert.Equal(target.Id, json.GetProperty("targetTagId").GetInt32());
        var gone = json.GetProperty("tags").EnumerateArray().ToList();
        Assert.Equal(2, gone.Count);
        AssertTakenOff(gone[0], first, 0, 0, null);
        AssertTakenOff(gone[1], second, 1, 2, null);
        Assert.False(await ExistsAsync(first.Id));
        Assert.False(await ExistsAsync(second.Id));
        Assert.True(await ExistsAsync(target.Id));
    }

    /// <summary>A movie with the tag as its own and on two scenes.</summary>
    private async Task<int> SeedTaggedMovieAsync(string code, int tagId)
    {
        var movie = await SeedMovieAsync(code);
        await QueryAsync(async db =>
        {
            db.MovieTags.Add(new MovieTag { MovieId = movie.Id, TagId = tagId });
            db.Scenes.AddRange(
                new Scene { MovieId = movie.Id, StartSeconds = 0, SceneTags = { new SceneTag { TagId = tagId } } },
                new Scene { MovieId = movie.Id, StartSeconds = 60, SceneTags = { new SceneTag { TagId = tagId } } });
            return await db.SaveChangesAsync();
        });
        return movie.Id;
    }

    /// <summary>Without <paramref name="movieIds"/>, the field has to be missing.</summary>
    private static void AssertTakenOff(JsonElement json, Tag tag, int movies, int scenes, int[]? movieIds)
    {
        Assert.Equal(
            (tag.Id, tag.Name, movies, scenes),
            (json.GetProperty("id").GetInt32(), json.GetProperty("name").GetString(), json.GetProperty("movieCount").GetInt32(), json.GetProperty("sceneCount").GetInt32()));
        Assert.Equal(movieIds is not null, json.TryGetProperty("movieIds", out var ids));
        if (movieIds is not null) Assert.Equal(movieIds, ids.EnumerateArray().Select(id => id.GetInt32()));
    }

    private async Task<Movie> SeedMovieAsync(string code)
    {
        var dbFactory = factory.Services.GetRequiredService<IDbContextFactory<AppDbContext>>();
        await using var db = await dbFactory.CreateDbContextAsync();
        var movie = new Movie { Code = code };
        db.Movies.Add(movie);
        await db.SaveChangesAsync();
        return movie;
    }
}
