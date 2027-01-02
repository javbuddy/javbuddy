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
    private static HttpContent Body(string json) => new StringContent(json, Encoding.UTF8, "application/json");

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
        await SeedAsync(new Movie { Code = "ACTCREATE-001", MetaActresses = "Yua Actcreate" });

        var response = await factory.CreateApiClient().PostAsync("/api/v1/actors", Body("""{"firstName":" Yua ","lastName":"Actcreate"}"""));

        var actor = await response.JsonAsync(HttpStatusCode.Created);
        var id = actor.GetProperty("id").GetInt32();
        Assert.Equal($"/api/v1/actors/{id}", response.Headers.Location?.OriginalString);
        Assert.Equal("Actcreate Yua", actor.GetProperty("name").GetString());
        Assert.Equal((1, 1), (actor.GetProperty("linkedMovies").GetInt32(), actor.GetProperty("movieCount").GetInt32()));
        Assert.Equal("Yua", (await ReadActorAsync(id)).FirstName);
    }

    [Fact]
    public async Task Create_OneName_Is201()
    {
        var actor = await (await factory.CreateApiClient().PostAsync("/api/v1/actors", Body("""{"firstName":"Actonename"}"""))).JsonAsync(HttpStatusCode.Created);

        Assert.Equal("Actonename", actor.GetProperty("name").GetString());
        Assert.Equal(JsonValueKind.Null, actor.GetProperty("lastName").ValueKind);
    }

    [Fact]
    public async Task Create_NameAnotherActorHas_Is409_NamingThatActor()
    {
        var existing = await SeedAsync(new Actor { FirstName = "Rin", LastName = "Actdup" });

        var problem = await (await factory.CreateApiClient().PostAsync("/api/v1/actors", Body("""{"firstName":"Rin","lastName":"Actdup"}"""))).ProblemAsync(HttpStatusCode.Conflict);

        Assert.Equal(existing.Id, problem.GetProperty("actorId").GetInt32());
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("""{"firstName":"  ","lastName":"Actbad"}""")]
    [InlineData("""{"firstName":"xxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxx"}""")]
    public async Task Create_BadBody_Is400(string json)
    {
        await (await factory.CreateApiClient().PostAsync("/api/v1/actors", Body(json))).ProblemAsync(HttpStatusCode.BadRequest);
    }

    [Theory]
    [InlineData("""{"firstName":"Rin, Mei","lastName":"Actchars"}""")]
    [InlineData("""{"firstName":"Rin","lastName":"Actchars；Mei"}""")]
    public async Task Create_ACommaOrASemicolon_Is422(string json)
    {
        var problem = await (await factory.CreateApiClient().PostAsync("/api/v1/actors", Body(json))).ProblemAsync(HttpStatusCode.UnprocessableEntity);

        Assert.Contains("can't contain a comma or a semicolon", problem.GetProperty("detail").GetString());
    }

    [Fact]
    public async Task Create_ASlashInTheName_Is201_AndTheActorsPageOpens()
    {
        var client = factory.CreateApiClient();

        var actor = await (await client.PostAsync("/api/v1/actors", Body("""{"firstName":"Rin/Mei","lastName":"Actslash"}"""))).JsonAsync(HttpStatusCode.Created);

        var webUrl = actor.GetProperty("webUrl").GetString()!;
        Assert.Equal("/actors/Actslash%20Rin%2FMei", webUrl);
        foreach (var page in new[] { webUrl, $"{webUrl}/edit" })
        {
            Assert.Contains("Actslash Rin/Mei · Javbuddy</title>", await client.GetStringAsync(page));
        }
    }

    // ---- PATCH /actors/{id} ----

    [Fact]
    public async Task Patch_ACommaInANewName_Is422_ButAnActorWhoHasOneCanStillBeChanged()
    {
        var actor = await SeedAsync(new Actor { FirstName = "Rin, Mei", LastName = "Actoldchars" });
        var client = factory.CreateApiClient();

        await (await client.PatchAsync($"/api/v1/actors/{actor.Id}", Body("""{"lastName":"Actoldchars, Two"}"""))).ProblemAsync(HttpStatusCode.UnprocessableEntity);
        var json = await (await client.PatchAsync($"/api/v1/actors/{actor.Id}", Body("""{"heightCm":160}"""))).JsonAsync();

        Assert.Equal("Actoldchars Rin, Mei", json.GetProperty("name").GetString());
        Assert.Equal(160, json.GetProperty("heightCm").GetInt32());
    }

    [Fact]
    public async Task Patch_ChangesOnlyTheFieldsSent_AndKeepsTheDatedCupSizes()
    {
        var seeded = new Actor { FirstName = "Mei", LastName = "Actpatch", JapaneseNameKanji = "芽衣", HeightCm = 150, Bust = 80, IsRetired = true, R18DevName = "Mei Actpatch" };
        seeded.CupSizePeriods.Add(new ActorCupSizePeriod { EffectiveFrom = new DateTime(2021, 1, 1), CupSize = "D" });
        var actor = await SeedAsync(seeded);

        var json = await (await factory.CreateApiClient().PatchAsync(
            $"/api/v1/actors/{actor.Id}",
            Body("""{"heightCm":160,"bustCm":null,"birthDate":"1995-02-03","isRetired":false,"cupSize":"E"}"""))).JsonAsync();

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

        var json = await (await factory.CreateApiClient().PatchAsync($"/api/v1/actors/{actor.Id}", Body("""{"firstName":"New"}"""))).JsonAsync();

        Assert.Equal("Actrename New", json.GetProperty("name").GetString());
        Assert.Contains("Actrename Old", json.GetProperty("aliases").EnumerateArray().Select(a => a.GetProperty("name").GetString()));
    }

    [Fact]
    public async Task Patch_RenameToAnotherActorsName_Is409_NamingThatActor()
    {
        var taken = await SeedAsync(new Actor { FirstName = "Taken", LastName = "Actpatchdup" });
        var actor = await SeedAsync(new Actor { FirstName = "Free", LastName = "Actpatchdup" });

        var problem = await (await factory.CreateApiClient().PatchAsync($"/api/v1/actors/{actor.Id}", Body("""{"firstName":"Taken"}"""))).ProblemAsync(HttpStatusCode.Conflict);

        Assert.Equal(taken.Id, problem.GetProperty("actorId").GetInt32());
        Assert.Equal("Free", (await ReadActorAsync(actor.Id)).FirstName);
    }

    [Fact]
    public async Task Patch_ACupSizeTheAppDoesntOffer_Is422()
    {
        var actor = await SeedAsync(new Actor { FirstName = "Cup", LastName = "Actcup" });

        await (await factory.CreateApiClient().PatchAsync($"/api/v1/actors/{actor.Id}", Body("""{"cupSize":"Z"}"""))).ProblemAsync(HttpStatusCode.UnprocessableEntity);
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

        await (await factory.CreateApiClient().PatchAsync($"/api/v1/actors/{actor.Id}", Body(json))).ProblemAsync(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Patch_UnknownActor_Is404()
    {
        await (await factory.CreateApiClient().PatchAsync("/api/v1/actors/999999", Body("""{"heightCm":150}"""))).ProblemAsync(HttpStatusCode.NotFound);
    }

    // ---- PUT /actors/{id}/favorite ----

    [Fact]
    public async Task SetFavorite_SetsIt_AndSettingItAgainIsTheSame()
    {
        var actor = await SeedAsync(new Actor { FirstName = "Fav", LastName = "Actfav" });
        var client = factory.CreateApiClient();

        var first = await (await client.PutAsync($"/api/v1/actors/{actor.Id}/favorite", Body("""{"value":true}"""))).JsonAsync();
        var favoritedAt = (await ReadActorAsync(actor.Id)).FavoritedAt;
        var again = await (await client.PutAsync($"/api/v1/actors/{actor.Id}/favorite", Body("""{"value":true}"""))).JsonAsync();

        Assert.True(first.GetProperty("isFavorite").GetBoolean());
        Assert.True(again.GetProperty("isFavorite").GetBoolean());
        Assert.NotNull(favoritedAt);
        Assert.Equal(favoritedAt, (await ReadActorAsync(actor.Id)).FavoritedAt);

        var cleared = await (await client.PutAsync($"/api/v1/actors/{actor.Id}/favorite", Body("""{"value":false}"""))).JsonAsync();
        Assert.False(cleared.GetProperty("isFavorite").GetBoolean());
    }

    [Fact]
    public async Task SetFavorite_AnUnidentifiedPerformer_Is422()
    {
        var movie = await SeedAsync(new Movie { Code = "ACTFAVPH-1" });
        var placeholder = await SeedAsync(new Actor { FirstName = "Unidentified 1", LastName = "ACTFAVPH-1", PlaceholderMovieId = movie.Id });

        await (await factory.CreateApiClient().PutAsync($"/api/v1/actors/{placeholder.Id}/favorite", Body("""{"value":true}"""))).ProblemAsync(HttpStatusCode.UnprocessableEntity);
    }

    [Fact]
    public async Task SetFavorite_NoValue_Is400_UnknownActor_Is404()
    {
        var actor = await SeedAsync(new Actor { FirstName = "Nofav", LastName = "Actfav" });

        await (await factory.CreateApiClient().PutAsync($"/api/v1/actors/{actor.Id}/favorite", Body("{}"))).ProblemAsync(HttpStatusCode.BadRequest);
        await (await factory.CreateApiClient().PutAsync("/api/v1/actors/999999/favorite", Body("""{"value":true}"""))).ProblemAsync(HttpStatusCode.NotFound);
    }

    // ---- POST /actors/{id}/refresh ----

    [Fact]
    public async Task Refresh_NothingFoundInTheLibrary_Is422_UnknownActor_Is404()
    {
        var actor = await SeedAsync(new Actor { FirstName = "Refresh", LastName = "Actrefresh" });

        await (await factory.CreateApiClient().PostAsync($"/api/v1/actors/{actor.Id}/refresh", null)).ProblemAsync(HttpStatusCode.UnprocessableEntity);
        await (await factory.CreateApiClient().PostAsync("/api/v1/actors/999999/refresh", null)).ProblemAsync(HttpStatusCode.NotFound);
    }

    // ---- aliases ----

    [Fact]
    public async Task AddAlias_ThenRemoveIt_ByTheIdTheActorLists()
    {
        var actor = await SeedAsync(new Actor { FirstName = "Ali", LastName = "Actalias" });
        await SeedAsync(new Movie { Code = "ACTALIAS-001", MetaActresses = "Ali-chan" });
        var client = factory.CreateApiClient();

        var added = await (await client.PostAsync($"/api/v1/actors/{actor.Id}/aliases", Body("""{"name":" Ali-chan "}"""))).JsonAsync();
        var alias = Assert.Single(added.GetProperty("aliases").EnumerateArray());
        Assert.Equal("Ali-chan", alias.GetProperty("name").GetString());
        Assert.Equal(1, added.GetProperty("linkedMovies").GetInt32());

        var removed = await (await client.DeleteAsync($"/api/v1/actors/{actor.Id}/aliases/{alias.GetProperty("id").GetInt32()}")).JsonAsync();
        Assert.Empty(removed.GetProperty("aliases").EnumerateArray());
        Assert.Equal(1, removed.GetProperty("movieCount").GetInt32());
        Assert.False(removed.TryGetProperty("linkedMovies", out _));
        Assert.Empty((await ReadActorAsync(actor.Id)).Aliases);
    }

    [Fact]
    public async Task AddAlias_AnotherActorsAliasOrName_Is409NamingThem_ItsOwn_Is422_ABlankOne_Is400_UnknownActor_Is404()
    {
        var other = new Actor { FirstName = "Other", LastName = "Actaliasdup" };
        other.Aliases.Add(new ActorAlias { Name = "Actaliasdup Shared" });
        await SeedAsync(other);
        var actor = await SeedAsync(new Actor { FirstName = "Mine", LastName = "Actaliasdup" });
        var client = factory.CreateApiClient();

        foreach (var taken in new[] { "Actaliasdup Shared", "Actaliasdup Other" })
        {
            var conflict = await (await client.PostAsync($"/api/v1/actors/{actor.Id}/aliases", Body($$"""{"name":"{{taken}}"}"""))).ProblemAsync(HttpStatusCode.Conflict);
            Assert.Equal(other.Id, conflict.GetProperty("actorId").GetInt32());
        }
        await (await client.PostAsync($"/api/v1/actors/{actor.Id}/aliases", Body("""{"name":"Actaliasdup Mine"}"""))).ProblemAsync(HttpStatusCode.UnprocessableEntity);
        Assert.Empty((await ReadActorAsync(actor.Id)).Aliases);
        await (await client.PostAsync($"/api/v1/actors/{actor.Id}/aliases", Body("""{"name":" "}"""))).ProblemAsync(HttpStatusCode.BadRequest);
        await (await client.PostAsync("/api/v1/actors/999999/aliases", Body("""{"name":"Anyone"}"""))).ProblemAsync(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task RemoveAlias_AnotherActorsAlias_OrAnUnknownOne_Is404()
    {
        var other = new Actor { FirstName = "Other", LastName = "Actaliasrm" };
        other.Aliases.Add(new ActorAlias { Name = "Actaliasrm Theirs" });
        await SeedAsync(other);
        var actor = await SeedAsync(new Actor { FirstName = "Mine", LastName = "Actaliasrm" });
        var theirs = Assert.Single((await ReadActorAsync(other.Id)).Aliases);

        await (await factory.CreateApiClient().DeleteAsync($"/api/v1/actors/{actor.Id}/aliases/{theirs.Id}")).ProblemAsync(HttpStatusCode.NotFound);
        await (await factory.CreateApiClient().DeleteAsync($"/api/v1/actors/{actor.Id}/aliases/999999")).ProblemAsync(HttpStatusCode.NotFound);
        await (await factory.CreateApiClient().DeleteAsync($"/api/v1/actors/999999/aliases/{theirs.Id}")).ProblemAsync(HttpStatusCode.NotFound);
        Assert.Single((await ReadActorAsync(other.Id)).Aliases);
    }

    // ---- POST /actors/{id}/merge ----

    [Fact]
    public async Task Merge_Is200_WithTheTarget_AndTheSourceIsGone()
    {
        var source = await SeedAsync(new Actor { FirstName = "Source", LastName = "Actmerge", HeightCm = 161 });
        var target = await SeedAsync(new Actor { FirstName = "Target", LastName = "Actmerge" });

        var json = await (await factory.CreateApiClient().PostAsync($"/api/v1/actors/{source.Id}/merge", Body($$"""{"targetActorId":{{target.Id}}}"""))).JsonAsync();

        Assert.Equal(target.Id, json.GetProperty("id").GetInt32());
        Assert.Equal(161, json.GetProperty("heightCm").GetInt32());
        Assert.Contains("Actmerge Source", json.GetProperty("aliases").EnumerateArray().Select(a => a.GetProperty("name").GetString()));
        await (await factory.CreateApiClient().GetAsync($"/api/v1/actors/{source.Id}")).ProblemAsync(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Merge_IntoItself_OrAnUnidentifiedPerformer_Is422()
    {
        var movie = await SeedAsync(new Movie { Code = "ACTMERGE-1" });
        var placeholder = await SeedAsync(new Actor { FirstName = "Unidentified 1", LastName = "ACTMERGE-1", PlaceholderMovieId = movie.Id });
        var actor = await SeedAsync(new Actor { FirstName = "Self", LastName = "Actmerge" });
        var client = factory.CreateApiClient();

        await (await client.PostAsync($"/api/v1/actors/{actor.Id}/merge", Body($$"""{"targetActorId":{{actor.Id}}}"""))).ProblemAsync(HttpStatusCode.UnprocessableEntity);
        await (await client.PostAsync($"/api/v1/actors/{actor.Id}/merge", Body($$"""{"targetActorId":{{placeholder.Id}}}"""))).ProblemAsync(HttpStatusCode.UnprocessableEntity);
        Assert.Equal("Self", (await ReadActorAsync(actor.Id)).FirstName);
    }

    [Fact]
    public async Task Merge_NoTarget_Is400_AnUnknownSourceOrTarget_Is404()
    {
        var actor = await SeedAsync(new Actor { FirstName = "Known", LastName = "Actmerge404" });
        var client = factory.CreateApiClient();

        var noTarget = await (await client.PostAsync($"/api/v1/actors/{actor.Id}/merge", Body("{}"))).ProblemAsync(HttpStatusCode.BadRequest);
        var unknownTarget = await (await client.PostAsync($"/api/v1/actors/{actor.Id}/merge", Body("""{"targetActorId":999999}"""))).ProblemAsync(HttpStatusCode.NotFound);
        await (await client.PostAsync("/api/v1/actors/999999/merge", Body($$"""{"targetActorId":{{actor.Id}}}"""))).ProblemAsync(HttpStatusCode.NotFound);

        Assert.True(noTarget.GetProperty("errors").TryGetProperty("targetActorId", out _));
        Assert.Equal("No actor has the id 999999.", unknownTarget.GetProperty("detail").GetString());
        Assert.Equal("Known", (await ReadActorAsync(actor.Id)).FirstName);
    }

    // ---- DELETE /actors/{id} ----

    [Fact]
    public async Task Delete_Is204_ThenTheActorIs404()
    {
        var actor = await SeedAsync(new Actor { FirstName = "Gone", LastName = "Actdelete" });
        var client = factory.CreateApiClient();

        var response = await client.DeleteAsync($"/api/v1/actors/{actor.Id}");
        var again = await client.DeleteAsync($"/api/v1/actors/{actor.Id}");

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Empty(await response.Content.ReadAsByteArrayAsync());
        await again.ProblemAsync(HttpStatusCode.NotFound);
        await (await client.GetAsync($"/api/v1/actors/{actor.Id}")).ProblemAsync(HttpStatusCode.NotFound);
    }
}
