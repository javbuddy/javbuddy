using System.Net;
using System.Text.Json;
using Javbuddy.Data;
using Javbuddy.Models;
using Javbuddy.Tests.TestSupport;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Javbuddy.Tests.Startup;

/// <summary>The /api/v1 actor routes against the real app (in-memory TestServer). The test host has no r18.dev dump, so
/// an actor's missing releases answer 503 here (their happy path is in CatalogApiEndpointsTests, over a faked
/// filmography). Each test seeds its own actors, since the class shares one app and database.</summary>
public sealed class ActorApiEndpointsTests(ApiAppFactory factory) : IClassFixture<ApiAppFactory>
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
        Assert.Equal("application/json", response.Content.Headers.ContentType?.MediaType);
        using var document = JsonDocument.Parse(body);
        return document.RootElement.Clone();
    }

    private static async Task AssertProblemAsync(HttpResponseMessage response, HttpStatusCode status)
    {
        Assert.Equal(status, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        using var problem = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal((int)status, problem.RootElement.GetProperty("status").GetInt32());
    }

    /// <summary>An actor named "{prefix} Yua" (favorite, with an alias and measurements) in a got and a wanted movie,
    /// and "{prefix} Rin" in none.</summary>
    private async Task<(int YuaId, int RinId, int GotId, int WantedId)> SeedAsync(string prefix)
    {
        var dbFactory = factory.Services.GetRequiredService<IDbContextFactory<AppDbContext>>();
        await using var db = await dbFactory.CreateDbContextAsync();
        var yua = new Actor
        {
            FirstName = "Yua",
            LastName = prefix,
            JapaneseNameKanji = "三上悠亜",
            IsFavorite = true,
            BirthDate = new DateTime(1993, 8, 16),
            HeightCm = 159,
            CupSize = "G",
            Bust = 83,
            Waist = 57,
            Hips = 88,
        };
        yua.Aliases.Add(new ActorAlias { Name = $"{prefix} Alias" });
        var rin = new Actor { FirstName = "Rin", LastName = prefix };
        var got = new Movie { Code = $"{prefix}-001", Status = MovieStatus.Got, MetaTitle = "Got one" };
        var wanted = new Movie { Code = $"{prefix}-002", Status = MovieStatus.Missing };
        db.AddRange(yua, rin, got, wanted);
        await db.SaveChangesAsync();
        db.MovieActors.AddRange(new MovieActor { MovieId = got.Id, ActorId = yua.Id }, new MovieActor { MovieId = wanted.Id, ActorId = yua.Id });
        await db.SaveChangesAsync();
        return (yua.Id, rin.Id, got.Id, wanted.Id);
    }

    [Fact]
    public async Task List_SearchesByName_PagedByName()
    {
        var (yuaId, rinId, _, _) = await SeedAsync("Actlist");
        var client = Client();

        var page = await JsonAsync(await client.GetAsync("/api/v1/actors?q=actlist"));

        Assert.Equal(2, page.GetProperty("total").GetInt32());
        var items = page.GetProperty("items").EnumerateArray().ToList();
        Assert.Equal([rinId, yuaId], items.Select(i => i.GetProperty("id").GetInt32()));
        var yua = items[1];
        Assert.Equal("Actlist Yua", yua.GetProperty("name").GetString());
        Assert.Equal("三上悠亜", yua.GetProperty("japaneseName").GetString());
        Assert.True(yua.GetProperty("isFavorite").GetBoolean());
        Assert.Equal(2, yua.GetProperty("movieCount").GetInt32());
        Assert.Equal(1, yua.GetProperty("ownedCount").GetInt32());
        Assert.Equal(JsonValueKind.Null, yua.GetProperty("imageUrl").ValueKind);
        Assert.Equal("/actors/Actlist%20Yua", yua.GetProperty("webUrl").GetString());

        var favorites = await JsonAsync(await client.GetAsync("/api/v1/actors?q=actlist&favorite=true"));
        Assert.Equal([yuaId], favorites.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("id").GetInt32()));
        // API-4 (#279): favorite=false is a filter, not a 400.
        var others = await JsonAsync(await client.GetAsync("/api/v1/actors?q=actlist&favorite=false"));
        Assert.Equal([rinId], others.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("id").GetInt32()));

        var byAlias = await JsonAsync(await client.GetAsync("/api/v1/actors?q=actlist%20alias&take=1"));
        Assert.Equal(1, byAlias.GetProperty("take").GetInt32());
        Assert.Equal([yuaId], byAlias.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("id").GetInt32()));
    }

    [Fact]
    public async Task List_PagesInSql_EveryActorOnceInNameOrder_WithTheSameTotalOnEveryPage()
    {
        var dbFactory = factory.Services.GetRequiredService<IDbContextFactory<AppDbContext>>();
        await using (var db = await dbFactory.CreateDbContextAsync())
        {
            // Two actors with the same display name ("Paged Bravo", one stored as a last and a first name, one as a single name): the id breaks the tie.
            db.Actors.AddRange(
                new Actor { FirstName = "Echo", LastName = "Paged" },
                new Actor { FirstName = "Alpha", LastName = "Paged", IsFavorite = true },
                new Actor { FirstName = "Delta", LastName = "Paged" },
                new Actor { FirstName = "Bravo", LastName = "Paged" },
                new Actor { FirstName = "Paged Bravo" },
                new Actor { FirstName = "Charlie", LastName = "Paged" });
            await db.SaveChangesAsync();
        }
        var client = Client();

        var names = new List<string>();
        var ids = new List<int>();
        for (var skip = 0; skip < 8; skip += 2)
        {
            var page = await JsonAsync(await client.GetAsync($"/api/v1/actors?q=PAGED&skip={skip}&take=2"));
            Assert.Equal(6, page.GetProperty("total").GetInt32());
            foreach (var item in page.GetProperty("items").EnumerateArray())
            {
                names.Add(item.GetProperty("name").GetString()!);
                ids.Add(item.GetProperty("id").GetInt32());
            }
        }

        Assert.Equal(["Paged Alpha", "Paged Bravo", "Paged Bravo", "Paged Charlie", "Paged Delta", "Paged Echo"], names);
        Assert.Equal(6, ids.Distinct().Count());
        Assert.True(ids[1] < ids[2]);

        var favorites = await JsonAsync(await client.GetAsync("/api/v1/actors?q=paged&favorite=true&skip=1"));
        Assert.Equal(1, favorites.GetProperty("total").GetInt32());
        Assert.Empty(favorites.GetProperty("items").EnumerateArray());
    }

    [Fact]
    public async Task ById_GivesTheProfile()
    {
        var (yuaId, _, _, _) = await SeedAsync("Actdetail");

        var json = await JsonAsync(await Client().GetAsync($"/api/v1/actors/{yuaId}"));

        Assert.Equal(yuaId, json.GetProperty("id").GetInt32());
        Assert.Equal("Actdetail Yua", json.GetProperty("name").GetString());
        Assert.Equal("Yua", json.GetProperty("firstName").GetString());
        Assert.Equal(["Actdetail Alias"], json.GetProperty("aliases").EnumerateArray().Select(a => a.GetProperty("name").GetString()));
        Assert.All(json.GetProperty("aliases").EnumerateArray(), a => Assert.True(a.GetProperty("id").GetInt32() > 0));
        Assert.Equal("1993-08-16", json.GetProperty("birthDate").GetString());
        Assert.True(json.GetProperty("age").GetInt32() >= 33);
        Assert.Equal(159, json.GetProperty("heightCm").GetInt32());
        Assert.Equal("G", json.GetProperty("cupSize").GetString());
        Assert.Equal(83, json.GetProperty("bustCm").GetInt32());
        Assert.Equal(2, json.GetProperty("movieCount").GetInt32());
        Assert.Equal(1, json.GetProperty("ownedCount").GetInt32());
        Assert.Equal(1, json.GetProperty("wantedCount").GetInt32());
        Assert.False(json.GetProperty("isPlaceholder").GetBoolean());
        Assert.EndsWith("Z", json.GetProperty("addedAt").GetString());
        Assert.Equal("/actors/Actdetail%20Yua", json.GetProperty("webUrl").GetString());
        Assert.Equal("/actors/Actdetail%20Yua/missing", json.GetProperty("missingReleasesUrl").GetString());
    }

    [Fact]
    public async Task Movies_PagesTheActorsLibraryMovies()
    {
        var (yuaId, rinId, gotId, wantedId) = await SeedAsync("Actmovies");
        var client = Client();

        var page = await JsonAsync(await client.GetAsync($"/api/v1/actors/{yuaId}/movies?sort=code&desc=false"));
        var none = await JsonAsync(await client.GetAsync($"/api/v1/actors/{rinId}/movies"));

        Assert.Equal(2, page.GetProperty("total").GetInt32());
        Assert.Equal([gotId, wantedId], page.GetProperty("items").EnumerateArray().Select(m => m.GetProperty("id").GetInt32()));
        Assert.Equal("Actmovies-001", page.GetProperty("items")[0].GetProperty("code").GetString());
        Assert.Equal(0, none.GetProperty("total").GetInt32());
    }

    [Fact]
    public async Task MissingReleases_WithoutTheR18DevDump_Is503()
    {
        var (yuaId, _, _, _) = await SeedAsync("Actmissing");

        await AssertProblemAsync(await Client().GetAsync($"/api/v1/actors/{yuaId}/missing-releases"), HttpStatusCode.ServiceUnavailable);
    }

    [Theory]
    [InlineData("/api/v1/actors/987654")]
    [InlineData("/api/v1/actors/987654/movies")]
    [InlineData("/api/v1/actors/987654/missing-releases")]
    public async Task UnknownActor_Is404(string url)
    {
        await AssertProblemAsync(await Client().GetAsync(url), HttpStatusCode.NotFound);
    }

    [Theory]
    [InlineData("/api/v1/actors?take=501")]
    [InlineData("/api/v1/actors/1/movies?sort=random")]
    [InlineData("/api/v1/actors/1/missing-releases?skip=-1")]
    public async Task BadParameters_Are400ValidationProblem(string url)
    {
        await AssertProblemAsync(await Client().GetAsync(url), HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task ActorRoutes_NeedTheKey()
    {
        Assert.Equal(HttpStatusCode.Unauthorized, (await factory.CreateClient().GetAsync("/api/v1/actors")).StatusCode);
    }
}
