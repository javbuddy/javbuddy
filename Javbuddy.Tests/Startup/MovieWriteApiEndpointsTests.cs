using System.Net;
using System.Text;
using System.Text.Json;
using Javbuddy.Data;
using Javbuddy.Models;
using Javbuddy.Services.Movies;
using Javbuddy.Services.Nfo;
using Javbuddy.Services.R18Dev;
using Javbuddy.Tests.TestSupport;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Javbuddy.Tests.Startup;

/// <summary>The /api/v1 movie write routes against the real app (in-memory TestServer, no library roots, every
/// integration blank): each route's success shape and its 400s, 404s, 409s and 422s. Each test seeds its own codes,
/// since the class shares one app and database.</summary>
public sealed class MovieWriteApiEndpointsTests(ApiAppFactory factory) : IClassFixture<ApiAppFactory>
{
    private async Task<T> SeedAsync<T>(T entity) where T : class
    {
        var dbFactory = factory.Services.GetRequiredService<IDbContextFactory<AppDbContext>>();
        await dbFactory.AddAsync(entity);
        factory.Services.GetRequiredService<R18DevLibrarySnapshotCache>().Invalidate();
        return entity;
    }

    private async Task<T> ReadAsync<T>(Func<AppDbContext, Task<T>> read)
    {
        var dbFactory = factory.Services.GetRequiredService<IDbContextFactory<AppDbContext>>();
        await using var db = await dbFactory.CreateDbContextAsync();
        return await read(db);
    }

    private Task<Movie> ReadMovieAsync(int id) =>
        ReadAsync(db => db.Movies.Include(m => m.MovieTags).Include(m => m.MovieFiles).AsNoTracking().SingleAsync(m => m.Id == id));

    private static HttpContent Body(string json) => new StringContent(json, Encoding.UTF8, "application/json");

    private static Task<HttpResponseMessage> PatchAsync(HttpClient client, string url, string json) =>
        client.PatchAsync(url, Body(json));

    // ---- POST /movies ----

    [Fact]
    public async Task Add_NewCode_Is201_WithLocationAndTheMovie()
    {
        var response = await factory.CreateApiClient().PostAsync("/api/v1/movies", Body("""{"code":" APIADD-100 "}"""));

        var movie = await response.JsonAsync(HttpStatusCode.Created);
        var id = movie.GetProperty("id").GetInt32();
        Assert.Equal($"/api/v1/movies/{id}", response.Headers.Location?.OriginalString);
        Assert.Equal("APIADD-100", movie.GetProperty("code").GetString());
        Assert.Equal("wanted", movie.GetProperty("status").GetString());
        Assert.Equal(MovieStatus.Missing, (await ReadMovieAsync(id)).Status);
        // No library folder and no javinizer-go here.
        Assert.False(movie.GetProperty("metadataFound").GetBoolean());
        Assert.False(movie.TryGetProperty("metadataSource", out _));
        Assert.False(string.IsNullOrWhiteSpace(movie.GetProperty("metadataError").GetString()));
        // Only in the answer to adding it.
        var read = await (await factory.CreateApiClient().GetAsync($"/api/v1/movies/{id}")).JsonAsync();
        Assert.DoesNotContain(read.EnumerateObject(), p => p.Name.StartsWith("metadata", StringComparison.Ordinal) && p.Name != "metadataSourceUrl");
    }

    [Fact]
    public async Task Add_CodeTheLibraryTracks_Is409_NamingTheMovie()
    {
        var existing = await SeedAsync(new Movie { Code = "APIDUP-7", Status = MovieStatus.Got });

        foreach (var code in new[] { "APIDUP-7", "apidup007", "118APIDUP-00007" })
        {
            var problem = await (await factory.CreateApiClient().PostAsync("/api/v1/movies", Body(JsonSerializer.Serialize(new { code })))).ProblemAsync(HttpStatusCode.Conflict);

            Assert.Equal(existing.Id, problem.GetProperty("movieId").GetInt32());
            Assert.Equal("APIDUP-7", problem.GetProperty("matchedCode").GetString());
        }
        Assert.Equal(1, await ReadAsync(db => db.Movies.CountAsync(m => m.Code.StartsWith("APIDUP"))));
    }

    [Fact]
    public async Task Add_AnUnusualCodeTheLibraryTracks_Is409_NamingTheMovie()
    {
        var existing = await SeedAsync(new Movie { Code = "API UNUSUAL NAME" });

        var problem = await (await factory.CreateApiClient().PostAsync("/api/v1/movies", Body("""{"code":"api unusual name"}"""))).ProblemAsync(HttpStatusCode.Conflict);

        Assert.Equal(existing.Id, problem.GetProperty("movieId").GetInt32());
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("""{"code":"  "}""")]
    [InlineData("""{"code":"!!!"}""")]
    [InlineData("""{"code":"hello world"}""")]
    [InlineData("""{"code":"ABCDEFGHIJABCDEFGHIJABCDEFGHIJABCDEFGHIJABCDEFGHIJ-1"}""")]
    public async Task Add_BadCode_Is400(string json)
    {
        await (await factory.CreateApiClient().PostAsync("/api/v1/movies", Body(json))).ProblemAsync(HttpStatusCode.BadRequest);
    }

    // ---- PUT status / favorite ----

    [Fact]
    public async Task SetStatus_SetsIt_AndSettingItAgainIsTheSame()
    {
        var movie = await SeedAsync(new Movie { Code = "APISET-1" });
        var client = factory.CreateApiClient();

        var first = await (await client.PutAsync($"/api/v1/movies/{movie.Id}/status", Body("""{"status":"got"}"""))).JsonAsync();
        var again = await (await client.PutAsync($"/api/v1/movies/{movie.Id}/status", Body("""{"status":"got"}"""))).JsonAsync();

        Assert.Equal("got", first.GetProperty("status").GetString());
        Assert.Equal("got", again.GetProperty("status").GetString());
        Assert.Equal(MovieStatus.Got, (await ReadMovieAsync(movie.Id)).Status);
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("""{"status":"Owned"}""")]
    [InlineData("""{"status":7}""")]
    [InlineData("""{"status":null}""")]
    public async Task SetStatus_BadBody_Is400(string json)
    {
        var movie = await SeedAsync(new Movie { Code = $"APISET-{Guid.NewGuid():N}"[..20] });

        await (await factory.CreateApiClient().PutAsync($"/api/v1/movies/{movie.Id}/status", Body(json))).ProblemAsync(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task SetFavorite_SetsIt_KeepingTheFirstFavoritedAt()
    {
        var movie = await SeedAsync(new Movie { Code = "APIFAV-1" });
        var client = factory.CreateApiClient();

        var favorite = await (await client.PutAsync($"/api/v1/movies/{movie.Id}/favorite", Body("""{"value":true}"""))).JsonAsync();
        var stamped = (await ReadMovieAsync(movie.Id)).FavoritedAt;
        await (await client.PutAsync($"/api/v1/movies/{movie.Id}/favorite", Body("""{"value":true}"""))).JsonAsync();

        Assert.True(favorite.GetProperty("isFavorite").GetBoolean());
        Assert.NotNull(stamped);
        Assert.Equal(stamped, (await ReadMovieAsync(movie.Id)).FavoritedAt);
        Assert.False((await (await client.PutAsync($"/api/v1/movies/{movie.Id}/favorite", Body("""{"value":false}"""))).JsonAsync()).GetProperty("isFavorite").GetBoolean());
        await (await client.PutAsync($"/api/v1/movies/{movie.Id}/favorite", Body("{}"))).ProblemAsync(HttpStatusCode.BadRequest);
    }

    // API-4 (#279): every on/off setter takes the same body, {"value": bool}; the old {"isFavorite": …} field is a 400.
    [Theory]
    [InlineData("movies", "/favorite", "isFavorite")]
    [InlineData("actors", "/favorite", "isFavorite")]
    public async Task FlagSetters_TakeValue_AndRefuseTheOldFieldName(string area, string path, string property)
    {
        var id = area == "movies"
            ? (await SeedAsync(new Movie { Code = $"APIFLAG-{Guid.NewGuid():N}"[..20] })).Id
            : (await SeedAsync(new Actor { FirstName = "Flag", LastName = "Apiflag" + Guid.NewGuid().ToString("N")[..6] })).Id;
        var client = factory.CreateApiClient();

        var set = await (await client.PutAsync($"/api/v1/{area}/{id}{path}", Body("""{"value":true}"""))).JsonAsync();
        var problem = await (await client.PutAsync($"/api/v1/{area}/{id}{path}", Body("""{"isFavorite":false}"""))).ProblemAsync(HttpStatusCode.BadRequest);

        Assert.True(set.GetProperty(property).GetBoolean());
        Assert.True(problem.GetProperty("errors").TryGetProperty("isFavorite", out _));
    }

    [Theory]
    [InlineData("PUT", "/status", """{"status":"got"}""")]
    [InlineData("PUT", "/favorite", """{"value":true}""")]
    [InlineData("PATCH", "/metadata", """{"title":"x"}""")]
    [InlineData("PATCH", "/files/1", """{"isPrimary":true}""")]
    [InlineData("POST", "/review/snooze", "")]
    [InlineData("POST", "/review/unsnooze", "")]
    [InlineData("PUT", "/review/blacklisted", """{"value":true}""")]
    [InlineData("POST", "/review/reviewed", "")]
    [InlineData("POST", "/actors", """{"actorId":1}""")]
    [InlineData("DELETE", "/actors/1", "")]
    [InlineData("DELETE", "/cast?name=Someone", "")]
    [InlineData("POST", "/tags", """{"tagId":1}""")]
    [InlineData("DELETE", "/tags/1", "")]
    [InlineData("POST", "/rescan", "")]
    [InlineData("POST", "/metadata/javinizer/fetch", "")]
    [InlineData("POST", "/metadata/javinizer/apply", """{"fetchId":"abc","fields":["title"]}""")]
    [InlineData("POST", "/nfo/sync", "")]
    public async Task UnknownMovie_Is404(string method, string path, string json)
    {
        var request = new HttpRequestMessage(new HttpMethod(method), $"/api/v1/movies/999999{path}");
        if (json.Length > 0) request.Content = Body(json);

        await (await factory.CreateApiClient().SendAsync(request)).ProblemAsync(HttpStatusCode.NotFound);
    }

    // ---- POST /movies/bulk ----

    [Fact]
    public async Task Bulk_AppliesTheEditToEachMovie_WithAResultPerMovie()
    {
        var first = await SeedAsync(new Movie { Code = "APIBLK-1" });
        var second = await SeedAsync(new Movie { Code = "APIBLK-2" });
        var tag = await SeedAsync(new Tag { Name = "ApiBulkTag" });

        var response = await (await factory.CreateApiClient().PostAsync("/api/v1/movies/bulk", Body(JsonSerializer.Serialize(new
        {
            movieIds = new[] { first.Id, second.Id, 999999 },
            status = "got",
            isFavorite = true,
            addTagIds = new[] { tag.Id },
        })))).JsonAsync();

        var items = response.GetProperty("items").EnumerateArray().ToList();
        Assert.Equal([first.Id, second.Id, 999999], items.Select(i => i.GetProperty("movieId").GetInt32()));
        // Neither has a file.
        Assert.Equal([MovieFlags.GotWithoutFiles, MovieFlags.GotWithoutFiles], items.Take(2).Select(i => i.GetProperty("warning").GetString()));
        Assert.False(items[2].TryGetProperty("warning", out _));
        Assert.Equal([true, true, false], items.Select(i => i.GetProperty("success").GetBoolean()));
        Assert.Equal("Movie not found.", items[2].GetProperty("error").GetString());
        Assert.Equal([true, true, false], items.Select(i => i.GetProperty("changed").GetBoolean()));
        Assert.Equal([1, 1, 0], items.Select(i => i.GetProperty("addedTagIds").GetArrayLength()));
        Assert.All(items, i => Assert.Empty(i.GetProperty("removedTagIds").EnumerateArray()));
        foreach (var id in new[] { first.Id, second.Id })
        {
            var stored = await ReadMovieAsync(id);
            Assert.Equal(MovieStatus.Got, stored.Status);
            Assert.True(stored.IsFavorite);
            Assert.Contains(stored.MovieTags, t => t.TagId == tag.Id);
        }
    }

    [Theory]
    [InlineData("""{"status":"got"}""")]
    [InlineData("""{"movieIds":[],"status":"got"}""")]
    [InlineData("""{"movieIds":[1]}""")]
    [InlineData("""{"movieIds":[1],"status":"Owned"}""")]
    [InlineData("""{"movieIds":[1],"status":3}""")]
    [InlineData("""{"movieIds":[1],"status":"wanted,got"}""")]
    [InlineData("""{"movieIds":[1],"addTagIds":[5],"removeTagIds":[5]}""")]
    public async Task Bulk_BadBody_Is400(string json)
    {
        await (await factory.CreateApiClient().PostAsync("/api/v1/movies/bulk", Body(json))).ProblemAsync(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Bulk_TooManyMovies_Is400()
    {
        var json = JsonSerializer.Serialize(new { movieIds = Enumerable.Range(1, 501), status = "got" });

        await (await factory.CreateApiClient().PostAsync("/api/v1/movies/bulk", Body(json))).ProblemAsync(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Bulk_UnknownTag_Is404_AndChangesNothing()
    {
        var movie = await SeedAsync(new Movie { Code = "APIBLK-3" });

        foreach (var field in new[] { "addTagIds", "removeTagIds" })
        {
            var json = $$"""{"movieIds":[{{movie.Id}}],"status":"got","{{field}}":[987654]}""";
            var problem = await (await factory.CreateApiClient().PostAsync("/api/v1/movies/bulk", Body(json))).ProblemAsync(HttpStatusCode.NotFound);

            Assert.Equal("No tag has the id 987654.", problem.GetProperty("detail").GetString());
            Assert.Equal(MovieStatus.Missing, (await ReadMovieAsync(movie.Id)).Status);
        }
    }

    // ---- PATCH /movies/{id}/metadata ----

    [Fact]
    public async Task PatchMetadata_ChangesOnlyTheFieldsSent_AndNullClears()
    {
        var movie = await SeedAsync(new Movie { Code = "APIMETA-1", MetaTitle = "Old Title", MetaStudio = "Old Studio", MetaLabel = "Kept Label" });

        var result = await (await PatchAsync(factory.CreateApiClient(), $"/api/v1/movies/{movie.Id}/metadata",
            """{"title":"New Title","studio":null,"releaseDate":"2024-05-01","contentType":"uncensored"}""")).JsonAsync();

        var detail = result.GetProperty("movie");
        Assert.Equal("New Title", detail.GetProperty("title").GetString());
        Assert.Equal(JsonValueKind.Null, detail.GetProperty("studio").ValueKind);
        Assert.Equal("Kept Label", detail.GetProperty("label").GetString());
        Assert.Equal("2024-05-01", detail.GetProperty("releaseDate").GetString());
        Assert.Equal("uncensored", detail.GetProperty("contentType").GetString());
        Assert.Equal(JsonValueKind.Null, result.GetProperty("warning").ValueKind);
        var stored = await ReadMovieAsync(movie.Id);
        Assert.Null(stored.MetaStudio);
        Assert.Equal("Kept Label", stored.MetaLabel);
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("[]")]
    [InlineData("""{"studioName":"x"}""")]
    [InlineData("""{"contentType":null}""")]
    [InlineData("""{"releaseDate":"yesterday"}""")]
    [InlineData("""{"title":""")]
    public async Task PatchMetadata_BadBody_Is400(string json)
    {
        var movie = await SeedAsync(new Movie { Code = $"APIMETA-{Guid.NewGuid():N}"[..20] });

        await (await PatchAsync(factory.CreateApiClient(), $"/api/v1/movies/{movie.Id}/metadata", json)).ProblemAsync(HttpStatusCode.BadRequest);
    }

    // ---- PATCH /movies/{id}/files/{fileId} ----

    [Fact]
    public async Task PatchFile_SetsPrimaryVrFormatAndContentType_AndReturnsTheVersions()
    {
        var movie = new Movie { Code = "APIFILE-1", Status = MovieStatus.Got };
        movie.MovieFiles.Add(new MovieFile { FileName = "/library/APIFILE-1/APIFILE-1.mp4", IsPrimary = true, FileSizeBytes = 10 });
        movie.MovieFiles.Add(new MovieFile { FileName = "/library/APIFILE-1/APIFILE-1-VR.mp4", FileSizeBytes = 20 });
        await SeedAsync(movie);
        var other = movie.MovieFiles.Single(f => !f.IsPrimary);

        var versions = (await (await PatchAsync(factory.CreateApiClient(), $"/api/v1/movies/{movie.Id}/files/{other.Id}",
            """{"isPrimary":true,"vrType":"VR180 SBS","contentType":"decensored"}""")).JsonAsync()).GetProperty("items");

        var first = versions[0];
        Assert.Equal(other.Id, first.GetProperty("fileId").GetInt32());
        Assert.True(first.GetProperty("isPrimary").GetBoolean());
        Assert.Equal("VR180 SBS", first.GetProperty("vrType").GetString());
        Assert.Equal("decensored", first.GetProperty("contentType").GetString());
        Assert.Equal("APIFILE-1-VR.mp4", first.GetProperty("fileName").GetString());
        Assert.False(versions[1].GetProperty("isPrimary").GetBoolean());

        var flat = await (await PatchAsync(factory.CreateApiClient(), $"/api/v1/movies/{movie.Id}/files/{other.Id}", """{"vrType":null}""")).JsonAsync();
        Assert.Equal(JsonValueKind.Null, flat.GetProperty("items")[0].GetProperty("vrType").ValueKind);
    }

    [Fact]
    public async Task PatchFile_UnknownVersion_Is404_AndBadBody_Is400()
    {
        var movie = new Movie { Code = "APIFILE-2" };
        movie.MovieFiles.Add(new MovieFile { FileName = "APIFILE-2.mp4", IsPrimary = true });
        await SeedAsync(movie);
        var fileId = movie.MovieFiles.Single().Id;
        var client = factory.CreateApiClient();

        await (await PatchAsync(client, $"/api/v1/movies/{movie.Id}/files/{fileId + 1000}", """{"isPrimary":true}""")).ProblemAsync(HttpStatusCode.NotFound);
        await (await PatchAsync(client, $"/api/v1/movies/{movie.Id}/files/{fileId}", """{"isPrimary":false}""")).ProblemAsync(HttpStatusCode.BadRequest);
        await (await PatchAsync(client, $"/api/v1/movies/{movie.Id}/files/{fileId}", """{"vrType":"VR999"}""")).ProblemAsync(HttpStatusCode.BadRequest);
        await (await PatchAsync(client, $"/api/v1/movies/{movie.Id}/files/{fileId}", """{"detectVr":true,"vrType":"VR180"}""")).ProblemAsync(HttpStatusCode.BadRequest);
        await (await PatchAsync(client, $"/api/v1/movies/{movie.Id}/files/{fileId}", "{}")).ProblemAsync(HttpStatusCode.BadRequest);
    }

    // ---- POST /movies/{id}/review/* ----

    [Fact]
    public async Task Review_SetsTheCleanupFlags_AndAnswersTheMovie()
    {
        var movie = await SeedAsync(new Movie { Code = "APIREV-1", Status = MovieStatus.Got });
        var client = factory.CreateApiClient();

        var snoozed = await (await client.PostAsync($"/api/v1/movies/{movie.Id}/review/snooze", null)).JsonAsync();
        var blacklisted = await (await client.PutAsync($"/api/v1/movies/{movie.Id}/review/blacklisted", Body("""{"value":true}"""))).JsonAsync();
        var reviewed = await (await client.PostAsync($"/api/v1/movies/{movie.Id}/review/reviewed", null)).JsonAsync();
        var flagged = await ReadMovieAsync(movie.Id);
        Assert.True(flagged.CleanupSnoozedUntil > DateTime.UtcNow.AddDays(89));
        Assert.True(flagged.CleanupBlacklisted);
        Assert.True(blacklisted.GetProperty("review").GetProperty("blacklisted").GetBoolean());
        Assert.NotNull(flagged.LastReviewedAt);
        // API-4 (#625): these two answered an empty 204.
        Assert.Equal(movie.Id, snoozed.GetProperty("id").GetInt32());
        Assert.Equal(JsonValueKind.String, snoozed.GetProperty("review").GetProperty("snoozedUntil").ValueKind);
        Assert.Equal(JsonValueKind.String, reviewed.GetProperty("review").GetProperty("lastReviewedAt").ValueKind);

        var unsnoozed = await (await client.PostAsync($"/api/v1/movies/{movie.Id}/review/unsnooze", null)).JsonAsync();
        Assert.Equal(JsonValueKind.Null, unsnoozed.GetProperty("review").GetProperty("snoozedUntil").ValueKind);
        Assert.Null((await ReadMovieAsync(movie.Id)).CleanupSnoozedUntil);

        var cleared = await (await client.PutAsync($"/api/v1/movies/{movie.Id}/review/blacklisted", Body("""{"value":false}"""))).JsonAsync();
        Assert.False(cleared.GetProperty("review").GetProperty("blacklisted").GetBoolean());
        Assert.False((await ReadMovieAsync(movie.Id)).CleanupBlacklisted);
        await (await client.PutAsync($"/api/v1/movies/{movie.Id}/review/blacklisted", Body("{}"))).ProblemAsync(HttpStatusCode.BadRequest);
        // API-4 (#279): the old verb pair is gone.
        Assert.Equal(HttpStatusCode.NotFound, (await client.PostAsync($"/api/v1/movies/{movie.Id}/review/blacklist", null)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.PostAsync($"/api/v1/movies/{movie.Id}/review/unblacklist", null)).StatusCode);
    }

    [Fact]
    public async Task Review_ShowsInTheMoviesDetail()
    {
        var movie = await SeedAsync(new Movie { Code = "APIREV-2", Status = MovieStatus.Got });
        var client = factory.CreateApiClient();

        var before = (await (await client.GetAsync($"/api/v1/movies/{movie.Id}")).JsonAsync()).GetProperty("review");
        await client.PutAsync($"/api/v1/movies/{movie.Id}/review/blacklisted", Body("""{"value":true}"""));
        await client.PostAsync($"/api/v1/movies/{movie.Id}/review/snooze", null);
        await client.PostAsync($"/api/v1/movies/{movie.Id}/review/reviewed", null);
        var after = (await (await client.GetAsync($"/api/v1/movies/{movie.Id}")).JsonAsync()).GetProperty("review");

        Assert.False(before.GetProperty("blacklisted").GetBoolean());
        Assert.Equal(JsonValueKind.Null, before.GetProperty("snoozedUntil").ValueKind);
        Assert.Equal(JsonValueKind.Null, before.GetProperty("lastReviewedAt").ValueKind);
        Assert.True(after.GetProperty("blacklisted").GetBoolean());
        Assert.True(after.GetProperty("snoozedUntil").GetDateTime() > DateTime.UtcNow.AddDays(89));
        Assert.EndsWith("Z", after.GetProperty("snoozedUntil").GetString());
        Assert.EndsWith("Z", after.GetProperty("lastReviewedAt").GetString());
    }

    // ---- cast ----

    [Fact]
    public async Task Actors_AddThenRemove_AndRemoveAnUnmatchedName()
    {
        var actor = await SeedAsync(new Actor { FirstName = "Apicast", LastName = "Actor" });
        var movie = await SeedAsync(new Movie { Code = "APICAST-1", MetaActresses = "Unmatched Person" });
        var client = factory.CreateApiClient();

        var added = await (await client.PostAsync($"/api/v1/movies/{movie.Id}/actors", Body(JsonSerializer.Serialize(new { actorId = actor.Id })))).JsonAsync();
        Assert.Contains(added.GetProperty("cast").EnumerateArray(), c => c.GetProperty("actorId").ValueKind == JsonValueKind.Number && c.GetProperty("actorId").GetInt32() == actor.Id);

        var again = await (await client.PostAsync($"/api/v1/movies/{movie.Id}/actors", Body(JsonSerializer.Serialize(new { actorId = actor.Id })))).ProblemAsync(HttpStatusCode.UnprocessableEntity);
        Assert.Contains("already", again.GetProperty("detail").GetString());

        var removed = await (await client.DeleteAsync($"/api/v1/movies/{movie.Id}/actors/{actor.Id}")).JsonAsync();
        Assert.DoesNotContain(removed.GetProperty("cast").EnumerateArray(), c => c.GetProperty("actorId").ValueKind == JsonValueKind.Number && c.GetProperty("actorId").GetInt32() == actor.Id);
        await (await client.DeleteAsync($"/api/v1/movies/{movie.Id}/actors/{actor.Id}")).ProblemAsync(HttpStatusCode.UnprocessableEntity);

        var cleared = await (await client.DeleteAsync($"/api/v1/movies/{movie.Id}/cast?name=Unmatched%20Person")).JsonAsync();
        Assert.Empty(cleared.GetProperty("cast").EnumerateArray());
        await (await client.DeleteAsync($"/api/v1/movies/{movie.Id}/cast")).ProblemAsync(HttpStatusCode.BadRequest);
        await (await client.PostAsync($"/api/v1/movies/{movie.Id}/actors", Body("{}"))).ProblemAsync(HttpStatusCode.BadRequest);
        await (await client.PostAsync($"/api/v1/movies/{movie.Id}/actors", Body("""{"actorId":999999}"""))).ProblemAsync(HttpStatusCode.NotFound);
    }

    // ---- tags ----

    [Fact]
    public async Task Tags_AddThenRemove()
    {
        var tag = await SeedAsync(new Tag { Name = "ApiWriteTag" });
        var movie = await SeedAsync(new Movie { Code = "APITAG-1" });
        var client = factory.CreateApiClient();

        var added = await (await client.PostAsync($"/api/v1/movies/{movie.Id}/tags", Body(JsonSerializer.Serialize(new { tagId = tag.Id })))).JsonAsync();
        Assert.Contains(added.GetProperty("tags").EnumerateArray(), t => t.GetProperty("id").GetInt32() == tag.Id);
        await (await client.PostAsync($"/api/v1/movies/{movie.Id}/tags", Body(JsonSerializer.Serialize(new { tagId = tag.Id })))).ProblemAsync(HttpStatusCode.UnprocessableEntity);

        var removed = await (await client.DeleteAsync($"/api/v1/movies/{movie.Id}/tags/{tag.Id}")).JsonAsync();
        Assert.DoesNotContain(removed.GetProperty("tags").EnumerateArray(), t => t.GetProperty("id").GetInt32() == tag.Id);
        await (await client.DeleteAsync($"/api/v1/movies/{movie.Id}/tags/{tag.Id}")).ProblemAsync(HttpStatusCode.UnprocessableEntity);

        await (await client.PostAsync($"/api/v1/movies/{movie.Id}/tags", Body(JsonSerializer.Serialize(new { tagId = tag.Id })))).JsonAsync();
        var removedWithClips = await (await client.DeleteAsync($"/api/v1/movies/{movie.Id}/tags/{tag.Id}?includeClips=true")).JsonAsync();
        Assert.DoesNotContain(removedWithClips.GetProperty("tags").EnumerateArray(), t => t.GetProperty("id").GetInt32() == tag.Id);
        await (await client.PostAsync($"/api/v1/movies/{movie.Id}/tags", Body("{}"))).ProblemAsync(HttpStatusCode.BadRequest);
        await (await client.PostAsync($"/api/v1/movies/{movie.Id}/tags", Body("""{"tagId":999999}"""))).ProblemAsync(HttpStatusCode.NotFound);
    }

    // API-3 (#279): an unknown actor or tag id, in the path or the body, is a 404 naming it, checked before the
    // write, not the service's 422 or a 200 no-op.
    [Theory]
    [InlineData("POST", "/actors", """{"actorId":999999}""", "actor")]
    [InlineData("DELETE", "/actors/999999", "", "actor")]
    [InlineData("POST", "/tags", """{"tagId":999999}""", "tag")]
    [InlineData("DELETE", "/tags/999999", "", "tag")]
    [InlineData("DELETE", "/tags/999999?includeClips=true", "", "tag")]
    public async Task UnknownActorOrTag_OnAKnownMovie_Is404(string method, string path, string json, string kind)
    {
        var movie = await SeedAsync(new Movie { Code = $"API3-{Guid.NewGuid():N}"[..16] });
        var request = new HttpRequestMessage(new HttpMethod(method), $"/api/v1/movies/{movie.Id}{path}");
        if (json.Length > 0) request.Content = Body(json);

        var problem = await (await factory.CreateApiClient().SendAsync(request)).ProblemAsync(HttpStatusCode.NotFound);

        Assert.Equal($"No {kind} has the id 999999.", problem.GetProperty("detail").GetString());
    }

    // ---- rescan, Javinizer, .nfo ----

    [Fact]
    public async Task Rescan_ReportsWhatItDid()
    {
        var movie = await SeedAsync(new Movie { Code = "APIRESCAN-1" });

        var rescan = await (await factory.CreateApiClient().PostAsync($"/api/v1/movies/{movie.Id}/rescan", null)).JsonAsync();

        Assert.Equal(movie.Id, rescan.GetProperty("movieId").GetInt32());
        Assert.False(rescan.GetProperty("localFound").GetBoolean());
        Assert.False(rescan.GetProperty("externalMetadataApplied").GetBoolean());
        Assert.Equal("javinizer-go isn't configured.", rescan.GetProperty("metadataSkipped").GetString());
    }

    [Fact]
    public async Task JavinizerFetch_NotConfigured_Is503()
    {
        var movie = await SeedAsync(new Movie { Code = "APIJAV-1" });

        await (await factory.CreateApiClient().PostAsync($"/api/v1/movies/{movie.Id}/metadata/javinizer/fetch", null)).ProblemAsync(HttpStatusCode.ServiceUnavailable);
    }

    [Fact]
    public async Task JavinizerApply_UnknownFetch_Is410_AndBadBody_Is400()
    {
        var movie = await SeedAsync(new Movie { Code = "APIJAV-2" });
        var client = factory.CreateApiClient();
        var url = $"/api/v1/movies/{movie.Id}/metadata/javinizer/apply";

        await (await client.PostAsync(url, Body("""{"fetchId":"0123456789abcdef0123456789abcdef","fields":["title"]}"""))).ProblemAsync(HttpStatusCode.Gone);
        await (await client.PostAsync(url, Body("""{"fields":["title"]}"""))).ProblemAsync(HttpStatusCode.BadRequest);
        await (await client.PostAsync(url, Body("""{"fetchId":"abc","fields":[]}"""))).ProblemAsync(HttpStatusCode.BadRequest);
        await (await client.PostAsync(url, Body("""{"fetchId":"abc","fields":["poster"]}"""))).ProblemAsync(HttpStatusCode.BadRequest);
        await (await client.PostAsync(url, Body("""{"fetchId":"abc","fields":[42]}"""))).ProblemAsync(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task NfoSync_MovieWithoutAnNfo_WritesNothing()
    {
        var movie = await SeedAsync(new Movie { Code = "APINFO-1" });

        var result = await (await factory.CreateApiClient().PostAsync($"/api/v1/movies/{movie.Id}/nfo/sync", null)).JsonAsync();

        Assert.Equal(movie.Id, result.GetProperty("movieId").GetInt32());
        Assert.False(result.GetProperty("written").GetBoolean());
        Assert.Equal("none", result.GetProperty("nfoDrift").GetString());
    }

    [Fact]
    public async Task NfoPush_ByIds_Is202_WithALocationToPollUntilItSucceeded()
    {
        var movie = await SeedAsync(new Movie { Code = "APIPUSH-1" });
        var launcher = factory.Services.GetRequiredService<NfoDriftPushLauncher>();
        var client = factory.CreateApiClient();

        var response = await client.PostAsync("/api/v1/nfo/push", Body(JsonSerializer.Serialize(new { movieIds = new[] { movie.Id, movie.Id } })));
        var accepted = await response.JsonAsync(HttpStatusCode.Accepted);

        Assert.Equal(1, accepted.GetProperty("movieCount").GetInt32());
        Assert.False(accepted.GetProperty("includeExternal").GetBoolean());
        Assert.Equal("running", accepted.GetProperty("status").GetString());
        Assert.Equal($"/api/v1/nfo/push/{accepted.GetProperty("id").GetString()}", response.Headers.Location?.OriginalString);

        // Until it has ended, so another test's push isn't refused as already running.
        var job = await (await client.GetAsync(response.Headers.Location)).JsonAsync();
        for (var i = 0; i < 200 && (launcher.IsRunning || job.GetProperty("status").GetString() == "running"); i++)
        {
            await Task.Delay(50);
            job = await (await client.GetAsync(response.Headers.Location)).JsonAsync();
        }
        Assert.Equal("succeeded", job.GetProperty("status").GetString());
        Assert.Equal(1, job.GetProperty("processed").GetInt32());
        Assert.Equal(0, job.GetProperty("written").GetInt32());
        Assert.NotEqual(JsonValueKind.Null, job.GetProperty("endedAt").ValueKind);
        Assert.False(launcher.IsRunning);
    }

    [Fact]
    public async Task NfoPush_AnUnknownJob_Is404()
    {
        await (await factory.CreateApiClient().GetAsync("/api/v1/nfo/push/no-such-push")).ProblemAsync(HttpStatusCode.NotFound);
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("""{"movieIds":[1],"filter":{}}""")]
    [InlineData("""{"movieIds":[]}""")]
    [InlineData("""{"filter":{"features":["Nope"]}}""")]
    public async Task NfoPush_BadBody_Is400(string json)
    {
        await (await factory.CreateApiClient().PostAsync("/api/v1/nfo/push", Body(json))).ProblemAsync(HttpStatusCode.BadRequest);
    }

    // ---- DELETE /movies/{id} ----

    [Fact]
    public async Task Delete_Is204_RemovesTheMovie_AndKeepsItsDeletedHistory()
    {
        var movie = await SeedAsync(new Movie { Code = "APIDEL-1", MetaTitle = "Api Delete" });
        var client = factory.CreateApiClient();

        var response = await client.DeleteAsync($"/api/v1/movies/{movie.Id}");
        var again = await client.DeleteAsync($"/api/v1/movies/{movie.Id}");

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Empty(await response.Content.ReadAsByteArrayAsync());
        Assert.False(await ReadAsync(db => db.Movies.AnyAsync(m => m.Id == movie.Id)));
        Assert.True(await ReadAsync(db => db.DeletedMovies.AnyAsync(d => d.Code == "APIDEL-1")));
        var problem = await again.ProblemAsync(HttpStatusCode.NotFound);
        Assert.Equal($"No movie has the id {movie.Id}.", problem.GetProperty("detail").GetString());
    }

    [Fact]
    public async Task Delete_WithDeleteFiles_AndNoFolderInTheLibrary_Is204()
    {
        // No library root is configured here, so no folder resolves: there's nothing on disk to delete, which isn't an
        // error (as in the app). The 422 for a folder that can't be deleted is in ApiOperationsTests.
        var movie = await SeedAsync(new Movie { Code = "APIDEL-2" });

        var response = await factory.CreateApiClient().DeleteAsync($"/api/v1/movies/{movie.Id}?deleteFiles=true");

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.False(await ReadAsync(db => db.Movies.AnyAsync(m => m.Id == movie.Id)));
    }

    [Fact]
    public async Task Delete_ABadDeleteFiles_Is400_AndKeepsTheMovie()
    {
        var movie = await SeedAsync(new Movie { Code = "APIDEL-3" });

        var response = await factory.CreateApiClient().DeleteAsync($"/api/v1/movies/{movie.Id}?deleteFiles=maybe");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.True(await ReadAsync(db => db.Movies.AnyAsync(m => m.Id == movie.Id)));
    }
}
