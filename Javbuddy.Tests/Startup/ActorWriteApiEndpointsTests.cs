using System.Net;
using System.Text;
using System.Text.Json;
using Javbuddy.Data;
using Javbuddy.Models;
using Javbuddy.Tests.TestSupport;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Javbuddy.Tests.Startup;

/// <summary>The /api/v1 actor write routes against the real app (in-memory TestServer, no library roots, every
/// integration blank): each route's success shape and its 400s, 404s, 409s and 422s. A refresh finds nothing here (no
/// library); its other outcomes are in ActorWriteIntegrationApiEndpointsTests. Each test seeds its own names, since the
/// class shares one app and database.</summary>
public sealed class ActorWriteApiEndpointsTests(ApiAppFactory factory) : IClassFixture<ApiAppFactory>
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
        Assert.Equal((int)status, problem.RootElement.GetProperty("status").GetInt32());
        return problem.RootElement.Clone();
    }

    private async Task<T> SeedAsync<T>(T entity) where T : class
    {
        var dbFactory = factory.Services.GetRequiredService<IDbContextFactory<AppDbContext>>();
        await using var db = await dbFactory.CreateDbContextAsync();
        db.Add(entity);
        await db.SaveChangesAsync();
        return entity;
    }

    private async Task<Actor> ReadActorAsync(int id)
    {
        var dbFactory = factory.Services.GetRequiredService<IDbContextFactory<AppDbContext>>();
        await using var db = await dbFactory.CreateDbContextAsync();
        return await db.Actors.Include(a => a.Aliases).Include(a => a.CupSizePeriods).AsNoTracking().SingleAsync(a => a.Id == id);
    }

    // ---- POST /actors ----

    [Fact]
    public async Task Create_Is201_WithLocationAndTheActor()
    {
        var response = await Client().PostAsync("/api/v1/actors", Body("""{"firstName":" Yua ","lastName":"Actcreate"}"""));

        var actor = await JsonAsync(response, HttpStatusCode.Created);
        var id = actor.GetProperty("id").GetInt32();
        Assert.Equal($"/api/v1/actors/{id}", response.Headers.Location?.OriginalString);
        Assert.Equal("Actcreate Yua", actor.GetProperty("name").GetString());
        Assert.Equal(0, actor.GetProperty("movieCount").GetInt32());
        Assert.Equal("Yua", (await ReadActorAsync(id)).FirstName);
    }

    [Fact]
    public async Task Create_OneName_Is201()
    {
        var actor = await JsonAsync(await Client().PostAsync("/api/v1/actors", Body("""{"firstName":"Actonename"}""")), HttpStatusCode.Created);

        Assert.Equal("Actonename", actor.GetProperty("name").GetString());
        Assert.Equal(JsonValueKind.Null, actor.GetProperty("lastName").ValueKind);
    }

    [Fact]
    public async Task Create_NameAnotherActorHas_Is409_NamingThatActor()
    {
        var existing = await SeedAsync(new Actor { FirstName = "Rin", LastName = "Actdup" });

        var problem = await ProblemAsync(
            await Client().PostAsync("/api/v1/actors", Body("""{"firstName":"Rin","lastName":"Actdup"}""")),
            HttpStatusCode.Conflict);

        Assert.Equal(existing.Id, problem.GetProperty("actorId").GetInt32());
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("""{"firstName":"  ","lastName":"Actbad"}""")]
    [InlineData("""{"firstName":"xxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxx"}""")]
    public async Task Create_BadBody_Is400(string json)
    {
        await ProblemAsync(await Client().PostAsync("/api/v1/actors", Body(json)), HttpStatusCode.BadRequest);
    }

    // ---- PATCH /actors/{id} ----

    [Fact]
    public async Task Patch_ChangesOnlyTheFieldsSent_AndKeepsTheDatedCupSizes()
    {
        var seeded = new Actor { FirstName = "Mei", LastName = "Actpatch", JapaneseNameKanji = "芽衣", HeightCm = 150, Bust = 80, IsRetired = true, R18DevName = "Mei Actpatch" };
        seeded.CupSizePeriods.Add(new ActorCupSizePeriod { EffectiveFrom = new DateTime(2021, 1, 1), CupSize = "D" });
        var actor = await SeedAsync(seeded);

        var json = await JsonAsync(await Client().PatchAsync(
            $"/api/v1/actors/{actor.Id}",
            Body("""{"heightCm":160,"bustCm":null,"birthDate":"1995-02-03","isRetired":false,"cupSize":"e"}""")));

        Assert.Equal(160, json.GetProperty("heightCm").GetInt32());
        Assert.Equal(JsonValueKind.Null, json.GetProperty("bustCm").ValueKind);
        Assert.Equal("1995-02-03", json.GetProperty("birthDate").GetString());
        Assert.False(json.GetProperty("isRetired").GetBoolean());
        Assert.Equal("芽衣", json.GetProperty("japaneseNameKanji").GetString());
        var saved = await ReadActorAsync(actor.Id);
        Assert.Equal("E", saved.CupSize);
        Assert.Equal("Mei Actpatch", saved.R18DevName);
        Assert.Equal("D", Assert.Single(saved.CupSizePeriods).CupSize);
    }

    [Fact]
    public async Task Patch_Rename_KeepsTheOldNameAsAnAlias()
    {
        var actor = await SeedAsync(new Actor { FirstName = "Old", LastName = "Actrename" });

        var json = await JsonAsync(await Client().PatchAsync($"/api/v1/actors/{actor.Id}", Body("""{"firstName":"New"}""")));

        Assert.Equal("Actrename New", json.GetProperty("name").GetString());
        Assert.Contains("Actrename Old", json.GetProperty("aliases").EnumerateArray().Select(a => a.GetProperty("name").GetString()));
    }

    [Fact]
    public async Task Patch_RenameToAnotherActorsName_Is409_NamingThatActor()
    {
        var taken = await SeedAsync(new Actor { FirstName = "Taken", LastName = "Actpatchdup" });
        var actor = await SeedAsync(new Actor { FirstName = "Free", LastName = "Actpatchdup" });

        var problem = await ProblemAsync(
            await Client().PatchAsync($"/api/v1/actors/{actor.Id}", Body("""{"firstName":"Taken"}""")),
            HttpStatusCode.Conflict);

        Assert.Equal(taken.Id, problem.GetProperty("actorId").GetInt32());
        Assert.Equal("Free", (await ReadActorAsync(actor.Id)).FirstName);
    }

    [Fact]
    public async Task Patch_ACupSizeTheAppDoesntOffer_Is422()
    {
        var actor = await SeedAsync(new Actor { FirstName = "Cup", LastName = "Actcup" });

        await ProblemAsync(await Client().PatchAsync($"/api/v1/actors/{actor.Id}", Body("""{"cupSize":"Z"}""")), HttpStatusCode.UnprocessableEntity);
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("{}")]
    [InlineData("""{"firstName":null}""")]
    [InlineData("""{"heightCm":-1}""")]
    [InlineData("""{"isFavorite":true}""")]
    public async Task Patch_BadBody_Is400(string json)
    {
        var actor = await SeedAsync(new Actor { FirstName = "Bad", LastName = "Actpatchbad" + Guid.NewGuid().ToString("N")[..6] });

        await ProblemAsync(await Client().PatchAsync($"/api/v1/actors/{actor.Id}", Body(json)), HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Patch_UnknownActor_Is404()
    {
        await ProblemAsync(await Client().PatchAsync("/api/v1/actors/999999", Body("""{"heightCm":150}""")), HttpStatusCode.NotFound);
    }

    // ---- PUT /actors/{id}/favorite ----

    [Fact]
    public async Task SetFavorite_SetsIt_AndSettingItAgainIsTheSame()
    {
        var actor = await SeedAsync(new Actor { FirstName = "Fav", LastName = "Actfav" });
        var client = Client();

        var first = await JsonAsync(await client.PutAsync($"/api/v1/actors/{actor.Id}/favorite", Body("""{"value":true}""")));
        var favoritedAt = (await ReadActorAsync(actor.Id)).FavoritedAt;
        var again = await JsonAsync(await client.PutAsync($"/api/v1/actors/{actor.Id}/favorite", Body("""{"value":true}""")));

        Assert.True(first.GetProperty("isFavorite").GetBoolean());
        Assert.True(again.GetProperty("isFavorite").GetBoolean());
        Assert.NotNull(favoritedAt);
        Assert.Equal(favoritedAt, (await ReadActorAsync(actor.Id)).FavoritedAt);

        var cleared = await JsonAsync(await client.PutAsync($"/api/v1/actors/{actor.Id}/favorite", Body("""{"value":false}""")));
        Assert.False(cleared.GetProperty("isFavorite").GetBoolean());
    }

    [Fact]
    public async Task SetFavorite_AnUnidentifiedPerformer_Is422()
    {
        var movie = await SeedAsync(new Movie { Code = "ACTFAVPH-1" });
        var placeholder = await SeedAsync(new Actor { FirstName = "Unidentified 1", LastName = "ACTFAVPH-1", PlaceholderMovieId = movie.Id });

        await ProblemAsync(await Client().PutAsync($"/api/v1/actors/{placeholder.Id}/favorite", Body("""{"value":true}""")), HttpStatusCode.UnprocessableEntity);
    }

    [Fact]
    public async Task SetFavorite_NoValue_Is400_UnknownActor_Is404()
    {
        var actor = await SeedAsync(new Actor { FirstName = "Nofav", LastName = "Actfav" });

        await ProblemAsync(await Client().PutAsync($"/api/v1/actors/{actor.Id}/favorite", Body("{}")), HttpStatusCode.BadRequest);
        await ProblemAsync(await Client().PutAsync("/api/v1/actors/999999/favorite", Body("""{"value":true}""")), HttpStatusCode.NotFound);
    }

    // ---- POST /actors/{id}/refresh ----

    [Fact]
    public async Task Refresh_NothingFoundInTheLibrary_Is422_UnknownActor_Is404()
    {
        var actor = await SeedAsync(new Actor { FirstName = "Refresh", LastName = "Actrefresh" });

        await ProblemAsync(await Client().PostAsync($"/api/v1/actors/{actor.Id}/refresh", null), HttpStatusCode.UnprocessableEntity);
        await ProblemAsync(await Client().PostAsync("/api/v1/actors/999999/refresh", null), HttpStatusCode.NotFound);
    }

    // ---- aliases ----

    [Fact]
    public async Task AddAlias_ThenRemoveIt_ByTheIdTheActorLists()
    {
        var actor = await SeedAsync(new Actor { FirstName = "Ali", LastName = "Actalias" });
        var client = Client();

        var added = await JsonAsync(await client.PostAsync($"/api/v1/actors/{actor.Id}/aliases", Body("""{"name":" Ali-chan "}""")));
        var alias = Assert.Single(added.GetProperty("aliases").EnumerateArray());
        Assert.Equal("Ali-chan", alias.GetProperty("name").GetString());

        var removed = await JsonAsync(await client.DeleteAsync($"/api/v1/actors/{actor.Id}/aliases/{alias.GetProperty("id").GetInt32()}"));
        Assert.Empty(removed.GetProperty("aliases").EnumerateArray());
        Assert.Empty((await ReadActorAsync(actor.Id)).Aliases);
    }

    [Fact]
    public async Task AddAlias_AnotherActorsAliasOrName_Is409NamingThem_ItsOwn_Is422_ABlankOne_Is400_UnknownActor_Is404()
    {
        var other = new Actor { FirstName = "Other", LastName = "Actaliasdup" };
        other.Aliases.Add(new ActorAlias { Name = "Actaliasdup Shared" });
        await SeedAsync(other);
        var actor = await SeedAsync(new Actor { FirstName = "Mine", LastName = "Actaliasdup" });
        var client = Client();

        foreach (var taken in new[] { "Actaliasdup Shared", "Actaliasdup Other" })
        {
            var conflict = await ProblemAsync(await client.PostAsync($"/api/v1/actors/{actor.Id}/aliases", Body($$"""{"name":"{{taken}}"}""")), HttpStatusCode.Conflict);
            Assert.Equal(other.Id, conflict.GetProperty("actorId").GetInt32());
        }
        await ProblemAsync(await client.PostAsync($"/api/v1/actors/{actor.Id}/aliases", Body("""{"name":"Actaliasdup Mine"}""")), HttpStatusCode.UnprocessableEntity);
        Assert.Empty((await ReadActorAsync(actor.Id)).Aliases);
        await ProblemAsync(await client.PostAsync($"/api/v1/actors/{actor.Id}/aliases", Body("""{"name":" "}""")), HttpStatusCode.BadRequest);
        await ProblemAsync(await client.PostAsync("/api/v1/actors/999999/aliases", Body("""{"name":"Anyone"}""")), HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task RemoveAlias_AnotherActorsAlias_OrAnUnknownOne_Is404()
    {
        var other = new Actor { FirstName = "Other", LastName = "Actaliasrm" };
        other.Aliases.Add(new ActorAlias { Name = "Actaliasrm Theirs" });
        await SeedAsync(other);
        var actor = await SeedAsync(new Actor { FirstName = "Mine", LastName = "Actaliasrm" });
        var theirs = Assert.Single((await ReadActorAsync(other.Id)).Aliases);

        await ProblemAsync(await Client().DeleteAsync($"/api/v1/actors/{actor.Id}/aliases/{theirs.Id}"), HttpStatusCode.NotFound);
        await ProblemAsync(await Client().DeleteAsync($"/api/v1/actors/{actor.Id}/aliases/999999"), HttpStatusCode.NotFound);
        await ProblemAsync(await Client().DeleteAsync($"/api/v1/actors/999999/aliases/{theirs.Id}"), HttpStatusCode.NotFound);
        Assert.Single((await ReadActorAsync(other.Id)).Aliases);
    }

    // ---- POST /actors/{id}/merge ----

    [Fact]
    public async Task Merge_Is200_WithTheTarget_AndTheSourceIsGone()
    {
        var source = await SeedAsync(new Actor { FirstName = "Source", LastName = "Actmerge", HeightCm = 161 });
        var target = await SeedAsync(new Actor { FirstName = "Target", LastName = "Actmerge" });

        var json = await JsonAsync(await Client().PostAsync($"/api/v1/actors/{source.Id}/merge", Body($$"""{"targetActorId":{{target.Id}}}""")));

        Assert.Equal(target.Id, json.GetProperty("id").GetInt32());
        Assert.Equal(161, json.GetProperty("heightCm").GetInt32());
        Assert.Contains("Actmerge Source", json.GetProperty("aliases").EnumerateArray().Select(a => a.GetProperty("name").GetString()));
        await ProblemAsync(await Client().GetAsync($"/api/v1/actors/{source.Id}"), HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Merge_IntoItself_OrAnUnidentifiedPerformer_Is422()
    {
        var movie = await SeedAsync(new Movie { Code = "ACTMERGE-1" });
        var placeholder = await SeedAsync(new Actor { FirstName = "Unidentified 1", LastName = "ACTMERGE-1", PlaceholderMovieId = movie.Id });
        var actor = await SeedAsync(new Actor { FirstName = "Self", LastName = "Actmerge" });
        var client = Client();

        await ProblemAsync(await client.PostAsync($"/api/v1/actors/{actor.Id}/merge", Body($$"""{"targetActorId":{{actor.Id}}}""")), HttpStatusCode.UnprocessableEntity);
        await ProblemAsync(await client.PostAsync($"/api/v1/actors/{actor.Id}/merge", Body($$"""{"targetActorId":{{placeholder.Id}}}""")), HttpStatusCode.UnprocessableEntity);
        Assert.Equal("Self", (await ReadActorAsync(actor.Id)).FirstName);
    }

    [Fact]
    public async Task Merge_NoTarget_Is400_AnUnknownSourceOrTarget_Is404()
    {
        var actor = await SeedAsync(new Actor { FirstName = "Known", LastName = "Actmerge404" });
        var client = Client();

        var noTarget = await ProblemAsync(await client.PostAsync($"/api/v1/actors/{actor.Id}/merge", Body("{}")), HttpStatusCode.BadRequest);
        var unknownTarget = await ProblemAsync(await client.PostAsync($"/api/v1/actors/{actor.Id}/merge", Body("""{"targetActorId":999999}""")), HttpStatusCode.NotFound);
        await ProblemAsync(await client.PostAsync("/api/v1/actors/999999/merge", Body($$"""{"targetActorId":{{actor.Id}}}""")), HttpStatusCode.NotFound);

        Assert.True(noTarget.GetProperty("errors").TryGetProperty("targetActorId", out _));
        Assert.Equal("No actor has the id 999999.", unknownTarget.GetProperty("detail").GetString());
        Assert.Equal("Known", (await ReadActorAsync(actor.Id)).FirstName);
    }

    // ---- DELETE /actors/{id} ----

    [Fact]
    public async Task Delete_Is204_ThenTheActorIs404()
    {
        var actor = await SeedAsync(new Actor { FirstName = "Gone", LastName = "Actdelete" });
        var client = Client();

        var response = await client.DeleteAsync($"/api/v1/actors/{actor.Id}");
        var again = await client.DeleteAsync($"/api/v1/actors/{actor.Id}");

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Empty(await response.Content.ReadAsByteArrayAsync());
        await ProblemAsync(again, HttpStatusCode.NotFound);
        await ProblemAsync(await client.GetAsync($"/api/v1/actors/{actor.Id}"), HttpStatusCode.NotFound);
    }
}
