using System.Net;
using System.Text.Json;
using Javbuddy.Data;
using Javbuddy.Models;
using Javbuddy.Services.Scenes;
using Javbuddy.Tests.TestSupport;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Javbuddy.Tests.Startup;

/// <summary>The /api/v1 clip routes against the real app (in-memory TestServer): a movie's clips, the library-wide
/// clip query and its options. Clips are made through the real clip services, so tags roll up and actors inherit as
/// in the editor. Each test seeds its own movie, since the class shares one app and database.</summary>
public sealed class ClipApiEndpointsTests(ApiAppFactory factory) : IClassFixture<ApiAppFactory>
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

    private sealed record Seeded(int MovieId, string Code, int SceneId, int HighlightId, int ApexId, int ActorId, int SceneTagId, int ApexTagId);

    /// <summary>A movie (cast: one actor) with a scene 0–100 that has the actor and a tag of its own, a highlight 10–20
    /// inside it and an apex at 15 with a tag. The stored effective actors the wall reads are refreshed afterwards.</summary>
    private async Task<Seeded> SeedAsync(string code)
    {
        var dbFactory = factory.Services.GetRequiredService<IDbContextFactory<AppDbContext>>();
        int movieId, actorId, sceneTagId, apexTagId;
        await using (var db = await dbFactory.CreateDbContextAsync())
        {
            var actor = new Actor { FirstName = $"Clip{code}" };
            var sceneTag = new Tag { Name = $"Beach {code}" };
            var apexTag = new Tag { Name = $"Finish {code}" };
            var movie = new Movie { Code = code, MetaTitle = $"Title {code}", MediaDurationSeconds = 600, LocalFileSizeBytes = 1000, Status = MovieStatus.Got };
            db.AddRange(actor, sceneTag, apexTag, movie);
            await db.SaveChangesAsync();
            db.MovieActors.Add(new MovieActor { MovieId = movie.Id, ActorId = actor.Id });
            await db.SaveChangesAsync();
            (movieId, actorId, sceneTagId, apexTagId) = (movie.Id, actor.Id, sceneTag.Id, apexTag.Id);
        }

        int sceneId, highlightId, apexId;
        using (var scope = factory.Services.CreateScope())
        {
            var scenes = scope.ServiceProvider.GetRequiredService<IMovieSceneService>();
            sceneId = (await scenes.AddSceneAsync(movieId, 0, 100, "Intro")).SceneId!.Value;
            await scenes.AddSceneTagAsync(sceneId, sceneTagId);
            await scenes.SetSceneActorsAsync(sceneId, [actorId]);
            await scenes.ToggleFavoriteAsync(sceneId);
            highlightId = (await scope.ServiceProvider.GetRequiredService<IMovieHighlightService>().AddHighlightAsync(movieId, 10, 20, "Kiss")).HighlightId!.Value;
            apexId = (await scope.ServiceProvider.GetRequiredService<IMovieApexService>().AddApexAsync(movieId, 15, [apexTagId])).ApexId!.Value;
        }
        await using (var db = await dbFactory.CreateDbContextAsync())
        {
            await ClipActorSync.RefreshStaleAsync(db);
        }
        return new Seeded(movieId, code, sceneId, highlightId, apexId, actorId, sceneTagId, apexTagId);
    }

    private static List<(int Id, string Source)> Tags(JsonElement clip) =>
        [.. clip.GetProperty("tags").EnumerateArray().Select(t => (t.GetProperty("id").GetInt32(), t.GetProperty("source").GetString()!))];

    [Fact]
    public async Task MovieClips_GiveEachKind_WithRangesTagsActorsAndLinks()
    {
        var seeded = await SeedAsync("CLPA-001");

        var json = await JsonAsync(await Client().GetAsync($"/api/v1/movies/{seeded.MovieId}/clips"));

        Assert.Equal(seeded.MovieId, json.GetProperty("movieId").GetInt32());
        Assert.Equal("CLPA-001", json.GetProperty("code").GetString());

        var scene = Assert.Single(json.GetProperty("scenes").EnumerateArray());
        Assert.Equal("scene", scene.GetProperty("kind").GetString());
        Assert.Equal(seeded.SceneId, scene.GetProperty("id").GetInt32());
        Assert.Equal("Intro", scene.GetProperty("title").GetString());
        Assert.Equal(0, scene.GetProperty("startSeconds").GetDouble());
        Assert.Equal(100, scene.GetProperty("endSeconds").GetDouble());
        Assert.Equal(JsonValueKind.Null, scene.GetProperty("apexSeconds").ValueKind);
        Assert.True(scene.GetProperty("isFavorite").GetBoolean());
        Assert.False(scene.GetProperty("isHidden").GetBoolean());
        Assert.Equal([(seeded.SceneTagId, "own"), (seeded.ApexTagId, "rolledUp")], Tags(scene));
        Assert.Equal(seeded.ActorId, Assert.Single(scene.GetProperty("actors").EnumerateArray()).GetProperty("id").GetInt32());
        Assert.Equal("own", scene.GetProperty("actorsFrom").GetString());
        Assert.Equal(JsonValueKind.Null, scene.GetProperty("thumbUrl").ValueKind);
        Assert.Equal($"/stream/movies/{seeded.MovieId}", scene.GetProperty("streamUrl").GetString());
        Assert.Equal($"/movies/CLPA-001?scene={seeded.SceneId}", scene.GetProperty("webUrl").GetString());

        var highlight = Assert.Single(json.GetProperty("highlights").EnumerateArray());
        Assert.Equal("highlight", highlight.GetProperty("kind").GetString());
        Assert.Equal("scene", highlight.GetProperty("actorsFrom").GetString());
        Assert.Equal([(seeded.ApexTagId, "rolledUp")], Tags(highlight));
        Assert.Equal($"/movies/CLPA-001?highlight={seeded.HighlightId}", highlight.GetProperty("webUrl").GetString());

        var apex = Assert.Single(json.GetProperty("apexes").EnumerateArray());
        Assert.Equal("apex", apex.GetProperty("kind").GetString());
        Assert.Equal(15, apex.GetProperty("apexSeconds").GetDouble());
        Assert.True(apex.GetProperty("startSeconds").GetDouble() < 15);
        Assert.True(apex.GetProperty("endSeconds").GetDouble() > 15);
        Assert.Equal("highlight", apex.GetProperty("actorsFrom").GetString());
        Assert.Equal([(seeded.ApexTagId, "own")], Tags(apex));
        Assert.StartsWith("/movies/CLPA-001?t=", apex.GetProperty("webUrl").GetString());
    }

    [Fact]
    public async Task MovieClips_UnknownMovie_Is404()
    {
        await AssertProblemAsync(await Client().GetAsync("/api/v1/movies/987654/clips"), HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task List_PagesOneKind_FilteredByMovieActorTagAndFavorite()
    {
        var seeded = await SeedAsync("CLPB-001");
        await SeedAsync("CLPB-002");
        var client = Client();

        var scenes = await JsonAsync(await client.GetAsync($"/api/v1/clips?kind=scene&movieId={seeded.MovieId}"));
        Assert.Equal(1, scenes.GetProperty("total").GetInt32());
        Assert.Equal(0, scenes.GetProperty("skip").GetInt32());
        Assert.Equal(50, scenes.GetProperty("take").GetInt32());
        var scene = Assert.Single(scenes.GetProperty("items").EnumerateArray());
        Assert.Equal(seeded.SceneId, scene.GetProperty("id").GetInt32());
        Assert.Equal("Title CLPB-001", scene.GetProperty("movieTitle").GetString());
        Assert.Equal([(seeded.SceneTagId, "own"), (seeded.ApexTagId, "rolledUp")], Tags(scene));
        Assert.Equal("own", scene.GetProperty("actorsFrom").GetString());

        var byActor = await JsonAsync(await client.GetAsync($"/api/v1/clips?kind=highlight&actorId={seeded.ActorId}"));
        var highlight = Assert.Single(byActor.GetProperty("items").EnumerateArray());
        Assert.Equal(seeded.HighlightId, highlight.GetProperty("id").GetInt32());
        Assert.Equal(seeded.ActorId, Assert.Single(highlight.GetProperty("actors").EnumerateArray()).GetProperty("id").GetInt32());

        var byApexTag = await JsonAsync(await client.GetAsync($"/api/v1/clips?kind=apex&tagId={seeded.ApexTagId}"));
        var apex = Assert.Single(byApexTag.GetProperty("items").EnumerateArray());
        Assert.Equal(seeded.ApexId, apex.GetProperty("id").GetInt32());
        Assert.Equal(15, apex.GetProperty("apexSeconds").GetDouble());

        var bySceneTag = await JsonAsync(await client.GetAsync($"/api/v1/clips?kind=scene&tagId={seeded.SceneTagId}"));
        Assert.Equal(seeded.SceneId, Assert.Single(bySceneTag.GetProperty("items").EnumerateArray()).GetProperty("id").GetInt32());

        var favorites = await JsonAsync(await client.GetAsync($"/api/v1/clips?kind=highlight&movieId={seeded.MovieId}&favorite=true"));
        Assert.Equal(0, favorites.GetProperty("total").GetInt32());
        // API-4 (#279): favorite=false is a filter, not a 400.
        var others = await JsonAsync(await client.GetAsync($"/api/v1/clips?kind=highlight&movieId={seeded.MovieId}&favorite=false"));
        Assert.Equal(seeded.HighlightId, Assert.Single(others.GetProperty("items").EnumerateArray()).GetProperty("id").GetInt32());
    }

    [Fact]
    public async Task Options_ListTheTagsAndActorsOfThatKind()
    {
        var seeded = await SeedAsync("CLPC-001");
        var client = Client();

        var scene = await JsonAsync(await client.GetAsync("/api/v1/clips/options?kind=scene"));
        var apex = await JsonAsync(await client.GetAsync("/api/v1/clips/options?kind=apex"));

        Assert.Contains(scene.GetProperty("tags").EnumerateArray(), t => t.GetProperty("id").GetInt32() == seeded.SceneTagId);
        Assert.Contains(scene.GetProperty("actors").EnumerateArray(), a => a.GetProperty("id").GetInt32() == seeded.ActorId);
        Assert.Contains(apex.GetProperty("tags").EnumerateArray(), t => t.GetProperty("id").GetInt32() == seeded.ApexTagId);
        Assert.DoesNotContain(apex.GetProperty("tags").EnumerateArray(), t => t.GetProperty("id").GetInt32() == seeded.SceneTagId);
        Assert.Equal(JsonValueKind.Array, apex.GetProperty("actorTags").ValueKind);
    }

    [Theory]
    [InlineData("/api/v1/clips")]
    [InlineData("/api/v1/clips?kind=clip")]
    [InlineData("/api/v1/clips?kind=scene&sort=random")]
    [InlineData("/api/v1/clips?kind=scene&tagId=987654")]
    [InlineData("/api/v1/clips?kind=scene&actorId=987654")]
    [InlineData("/api/v1/clips?kind=apex&movieId=987654")]
    [InlineData("/api/v1/clips?kind=scene&take=0")]
    [InlineData("/api/v1/clips?kind=scene&skip=-1")]
    [InlineData("/api/v1/clips/options")]
    [InlineData("/api/v1/clips/options?kind=movie")]
    public async Task BadParameters_Are400ValidationProblem(string url)
    {
        await AssertProblemAsync(await Client().GetAsync(url), HttpStatusCode.BadRequest);
    }

    [Theory]
    [InlineData("/api/v1/clips?kind=scene")]
    [InlineData("/api/v1/movies/1/clips")]
    public async Task ClipRoutes_NeedTheKey(string url)
    {
        Assert.Equal(HttpStatusCode.Unauthorized, (await factory.CreateClient().GetAsync(url)).StatusCode);
    }
}
