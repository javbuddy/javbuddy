using System.Net;
using System.Text;
using System.Text.Json;
using Javbuddy.Data;
using Javbuddy.Models;
using Javbuddy.Services.R18Dev;
using Javbuddy.Tests.TestSupport;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Javbuddy.Tests.Startup;

/// <summary>The /api/v1 movie, code-status and parse routes against the real app (in-memory TestServer): each route's
/// JSON shape, its 404s and validation 400s, and that no server path comes back. Each test seeds its own codes, since
/// the class shares one app and database.</summary>
public sealed class MovieApiEndpointsTests(ApiAppFactory factory) : IClassFixture<ApiAppFactory>
{
    /// <summary>Seeds through the DB directly, which the library snapshot doesn't hear about, so it's dropped here.</summary>
    private async Task SeedAsync(Action<AppDbContext> seed)
    {
        var dbFactory = factory.Services.GetRequiredService<IDbContextFactory<AppDbContext>>();
        await using (var db = await dbFactory.CreateDbContextAsync())
        {
            seed(db);
            await db.SaveChangesAsync();
        }
        factory.Services.GetRequiredService<R18DevLibrarySnapshotCache>().Invalidate();
    }

    private async Task<Movie> SeedMovieAsync(Movie movie)
    {
        await SeedAsync(db => db.Movies.Add(movie));
        return movie;
    }

    private async Task<T> ReadAsync<T>(Func<AppDbContext, Task<T>> read)
    {
        var dbFactory = factory.Services.GetRequiredService<IDbContextFactory<AppDbContext>>();
        await using var db = await dbFactory.CreateDbContextAsync();
        return await read(db);
    }

    private Task<int> MovieCountAsync() => ReadAsync(db => db.Movies.CountAsync());

    private static Task<HttpResponseMessage> PostJsonAsync(HttpClient client, string url, string json) =>
        client.PostAsync(url, new StringContent(json, Encoding.UTF8, "application/json"));

    [Fact]
    public async Task Status_OneEntryPerCode_InOrder_WithLowercaseStatuses()
    {
        var got = new Movie { Code = "APIST-1", Status = MovieStatus.Got, MetaTitle = "Got One", JellyfinItemId = "item", JellyfinServerId = "srv" };
        got.MovieFiles.Add(new MovieFile { FileName = "APIST-1.mp4", IsPrimary = true, FileSizeBytes = 4831838208, Width = 1920, Height = 1080, VideoCodec = "HEVC", OverallBitRateKbps = 5200 });
        got.MovieFiles.Add(new MovieFile { FileName = "APIST-1-RIFE.mkv", FileSizeBytes = 10 });
        var wanted = new Movie { Code = "APIWT-100", Status = MovieStatus.Missing };
        var downloading = new Movie { Code = "APIDN-200", Status = MovieStatus.Missing };
        await SeedAsync(db =>
        {
            db.Movies.AddRange(got, wanted, downloading);
            db.TorrentDownloads.Add(new TorrentDownload { Movie = downloading, MovieCode = "APIDN-200", Status = TorrentDownloadStatus.Downloading });
            db.DeletedMovies.Add(new DeletedMovie { Code = "APIDL-001", NormalizedCode = "APIDL001", CanonicalKey = "APIDL-1" });
        });

        var response = await factory.CreateApiClient().PostAsJsonAsync("/api/v1/movies/status", new
        {
            codes = new[] { "118APIST-001", "garbage!!", "apiwt100", "APIDN-200", "APIDL-1", "APINO-999", "APIST-1" },
        });

        var items = (await response.JsonAsync()).GetProperty("items").EnumerateArray().ToList();
        Assert.Equal(["118APIST-001", "garbage!!", "apiwt100", "APIDN-200", "APIDL-1", "APINO-999", "APIST-1"], items.Select(i => i.GetProperty("code").GetString()));
        Assert.Equal(["got", "untracked", "wanted", "downloading", "deleted", "untracked", "got"], items.Select(i => i.GetProperty("status").GetString()));

        var first = items[0];
        Assert.Equal("APIST-1", first.GetProperty("matchedCode").GetString());
        Assert.Equal(got.Id, first.GetProperty("movieId").GetInt32());
        Assert.Equal("Got One", first.GetProperty("title").GetString());
        Assert.Equal("/movies/APIST-1", first.GetProperty("webUrl").GetString());
        Assert.Equal(JsonValueKind.Null, first.GetProperty("jellyfinUrl").ValueKind);
        Assert.Equal(2, first.GetProperty("versionCount").GetInt32());
        var primary = first.GetProperty("primary");
        Assert.Equal("APIST-1.mp4", primary.GetProperty("fileName").GetString());
        Assert.Equal("1920x1080", primary.GetProperty("resolution").GetString());
        Assert.Equal("HEVC", primary.GetProperty("videoCodec").GetString());
        Assert.Equal(5200, primary.GetProperty("bitrateKbps").GetInt32());
        Assert.Equal(4831838208, primary.GetProperty("sizeBytes").GetInt64());

        Assert.Equal(JsonValueKind.Null, items[1].GetProperty("matchedCode").ValueKind);
        Assert.Equal("/movies/APINO-999", items[5].GetProperty("webUrl").GetString());
        Assert.Equal(JsonValueKind.Null, items[5].GetProperty("primary").ValueKind);
        Assert.Equal("APIDL-001", items[4].GetProperty("matchedCode").GetString());
    }

    [Fact]
    public async Task Status_BadBatch_Is400ValidationProblem()
    {
        var client = factory.CreateApiClient();

        await (await client.PostAsJsonAsync("/api/v1/movies/status", new { codes = Array.Empty<string>() })).ProblemAsync(HttpStatusCode.BadRequest);
        await (await client.PostAsJsonAsync("/api/v1/movies/status", new { codes = Enumerable.Range(1, 501).Select(i => $"ABP-{i}") })).ProblemAsync(HttpStatusCode.BadRequest);
        await (await PostJsonAsync(client, "/api/v1/movies/status", "{}")).ProblemAsync(HttpStatusCode.BadRequest);
        await (await PostJsonAsync(client, "/api/v1/movies/status", """{"codes":["ABP-1",null]}""")).ProblemAsync(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Status_500Codes_IsAccepted()
    {
        var response = await factory.CreateApiClient().PostAsJsonAsync("/api/v1/movies/status", new { codes = Enumerable.Range(1, 500).Select(i => $"NOPE-{i}") });

        Assert.Equal(500, (await response.JsonAsync()).GetProperty("items").GetArrayLength());
    }

    [Fact]
    public async Task Parse_FindsTheCodeAndItsStatus()
    {
        await SeedMovieAsync(new Movie { Code = "APIPR-5", Status = MovieStatus.Missing });

        var found = await (await factory.CreateApiClient().GetAsync("/api/v1/parse?title=" + Uri.EscapeDataString("[Grp] APIPR-005 1080p.mp4"))).JsonAsync();
        var none = await (await factory.CreateApiClient().GetAsync("/api/v1/parse?title=holiday%20video")).JsonAsync();

        Assert.Equal("APIPR-005", found.GetProperty("code").GetString());
        Assert.Equal("APIPR005", found.GetProperty("normalizedCode").GetString());
        Assert.Equal("APIPR-5", found.GetProperty("matchedCode").GetString());
        Assert.Equal("wanted", found.GetProperty("status").GetString());
        Assert.True(found.GetProperty("movieId").GetInt32() > 0);
        Assert.Equal(JsonValueKind.Null, none.GetProperty("code").ValueKind);
        Assert.Equal("untracked", none.GetProperty("status").GetString());
    }

    [Fact]
    public async Task Parse_NoTitle_Is400()
    {
        await (await factory.CreateApiClient().GetAsync("/api/v1/parse?title=%20")).ProblemAsync(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task List_FiltersSortsAndPages()
    {
        await SeedAsync(db =>
        {
            var tag = new Tag { Name = "ApiListTag" };
            var a = new Movie { Code = "APILS-001", Status = MovieStatus.Got, MetaStudio = "ApiStudio", IsFavorite = true, MetaReleaseDate = new DateTime(2024, 5, 1), ContentType = MovieContentType.Uncensored, MetaSourceName = "nfo" };
            a.MovieTags.Add(new MovieTag { Tag = tag });
            db.Movies.AddRange(
                a,
                new Movie { Code = "APILS-002", Status = MovieStatus.Got, MetaStudio = "ApiStudio" },
                new Movie { Code = "APILS-003", Status = MovieStatus.Missing, MetaStudio = "Other" });
        });
        var client = factory.CreateApiClient();

        var page = await (await client.GetAsync("/api/v1/movies?q=APILS&sort=code&desc=false&take=2")).JsonAsync();
        var studio = await (await client.GetAsync("/api/v1/movies?q=APILS&studio=ApiStudio&status=got")).JsonAsync();
        var wanted = await (await client.GetAsync("/api/v1/movies?q=APILS&status=wanted")).JsonAsync();
        var favorites = await (await client.GetAsync("/api/v1/movies?q=APILS&favorite=true")).JsonAsync();
        var tagId = await ReadAsync(db => db.Tags.Where(t => t.Name == "ApiListTag").Select(t => t.Id).SingleAsync());
        var tagged = await (await client.GetAsync($"/api/v1/movies?tagId={tagId}")).JsonAsync();
        var descending = await (await client.GetAsync("/api/v1/movies?q=APILS&sort=code&desc=true&skip=1&take=1")).JsonAsync();

        Assert.Equal(3, page.GetProperty("total").GetInt32());
        Assert.Equal(0, page.GetProperty("skip").GetInt32());
        Assert.Equal(2, page.GetProperty("take").GetInt32());
        Assert.Equal(["APILS-001", "APILS-002"], page.GetProperty("items").EnumerateArray().Select(m => m.GetProperty("code").GetString()));
        var first = page.GetProperty("items")[0];
        Assert.Equal("ApiStudio", first.GetProperty("studio").GetString());
        Assert.Equal("2024-05-01", first.GetProperty("releaseDate").GetString());
        Assert.Equal("uncensored", first.GetProperty("contentType").GetString());
        Assert.Equal("got", first.GetProperty("status").GetString());
        Assert.True(first.GetProperty("isFavorite").GetBoolean());
        Assert.Equal("/movies/APILS-001", first.GetProperty("webUrl").GetString());
        Assert.StartsWith("/image-cache/APILS-001/poster/thumb", first.GetProperty("posterUrl").GetString());
        Assert.Equal(2, studio.GetProperty("total").GetInt32());
        Assert.Equal("APILS-003", Assert.Single(wanted.GetProperty("items").EnumerateArray()).GetProperty("code").GetString());
        Assert.Equal("APILS-001", Assert.Single(favorites.GetProperty("items").EnumerateArray()).GetProperty("code").GetString());
        Assert.Equal("APILS-001", Assert.Single(tagged.GetProperty("items").EnumerateArray()).GetProperty("code").GetString());
        Assert.Equal("APILS-002", Assert.Single(descending.GetProperty("items").EnumerateArray()).GetProperty("code").GetString());
    }

    // API-4 (#279): favorite=false is a filter (the movies that aren't favorites), not a 400; and desc defaults to
    // true whether or not sort is sent, so an explicit sort=added sorts the same as the default.
    [Fact]
    public async Task List_FavoriteFalseFilters()
    {
        await SeedAsync(db => db.Movies.AddRange(
            new Movie { Code = "APIFF-001", IsFavorite = true },
            new Movie { Code = "APIFF-002" },
            new Movie { Code = "APIFF-003" }));

        var others = await (await factory.CreateApiClient().GetAsync("/api/v1/movies?q=APIFF&favorite=false&sort=code")).JsonAsync();

        Assert.Equal(["APIFF-002", "APIFF-003"], Codes(others));
    }

    [Fact]
    public async Task List_DescDefaultsToTheSortsNaturalDirection_WhetherOrNotSortIsSent()
    {
        var now = DateTime.UtcNow;
        await SeedAsync(db => db.Movies.AddRange(
            new Movie { Code = "APIDD-002", FileAddedAt = now.AddDays(-3), LocalFileSizeBytes = 300 },
            new Movie { Code = "APIDD-001", FileAddedAt = now.AddDays(-1), LocalFileSizeBytes = 100 },
            new Movie { Code = "APIDD-003", FileAddedAt = now.AddDays(-2), LocalFileSizeBytes = 200 }));
        var client = factory.CreateApiClient();
        async Task<IEnumerable<string?>> CodesAsync(string query) => Codes(await (await client.GetAsync($"/api/v1/movies?q=APIDD{query}")).JsonAsync());

        // The default sort (added) and an explicit sort=added both go newest first.
        Assert.Equal(["APIDD-001", "APIDD-003", "APIDD-002"], await CodesAsync(""));
        Assert.Equal(await CodesAsync(""), await CodesAsync("&sort=added"));
        // A text sort goes A–Z, a size sort largest first, and an explicit desc wins either way.
        Assert.Equal(["APIDD-001", "APIDD-002", "APIDD-003"], await CodesAsync("&sort=code"));
        Assert.Equal(["APIDD-003", "APIDD-002", "APIDD-001"], await CodesAsync("&sort=code&desc=true"));
        Assert.Equal(["APIDD-002", "APIDD-003", "APIDD-001"], await CodesAsync("&sort=size"));
        Assert.Equal(["APIDD-002", "APIDD-003", "APIDD-001"], await CodesAsync("&sort=added&desc=false"));
    }

    [Fact]
    public async Task List_ReleaseDatesAndStudio_FilterAsTheQueryRouteDoes()
    {
        await SeedAsync(db => db.Movies.AddRange(
            new Movie { Code = "APIRD-001", MetaReleaseDate = new DateTime(2024, 5, 1), MetaStudio = "Date Studio" },
            new Movie { Code = "APIRD-002", MetaReleaseDate = new DateTime(2024, 5, 2, 23, 59, 0), MetaStudio = "DATE STUDIO" },
            new Movie { Code = "APIRD-003", MetaReleaseDate = new DateTime(2024, 5, 3), MetaStudio = "Date Studio" },
            new Movie { Code = "APIRD-004", MetaStudio = "Date Studio" }));
        var client = factory.CreateApiClient();

        var list = await (await client.GetAsync("/api/v1/movies?studio=date%20studio&releasedFrom=2024-05-01&releasedTo=2024-05-02&sort=release&take=1")).JsonAsync();
        var query = await (await PostJsonAsync(client, "/api/v1/movies/query",
            """{"filter":{"studios":["date studio"],"releasedFrom":"2024-05-01","releasedTo":"2024-05-02"},"sort":"release","take":1}""")).JsonAsync();
        var unknown = await (await client.GetAsync("/api/v1/movies?studio=Nobody%20Has%20This&genre=Nor%20this")).JsonAsync();

        Assert.Equal(2, list.GetProperty("total").GetInt32());
        Assert.Equal(["APIRD-002"], Codes(list));
        Assert.Equal(list.GetRawText(), query.GetRawText());
        // Over MCP this is an error; here it stays an empty list.
        Assert.Equal(0, unknown.GetProperty("total").GetInt32());
    }

    [Theory]
    [InlineData("releasedFrom", "05/01/2024")]
    [InlineData("releasedFrom", "2024-02-30")]
    [InlineData("releasedTo", "today")]
    public async Task ReleaseDate_NotIso_Is400_NamingTheField(string field, string value)
    {
        var client = factory.CreateApiClient();
        var body = $$$"""{"filter":{"{{{field}}}":"{{{value}}}"}}""";
        const string rule = "must be a date in the form yyyy-mm-dd, such as 2024-05-01.";

        await AssertFieldErrorAsync(await client.GetAsync($"/api/v1/movies?{field}={Uri.EscapeDataString(value)}"), field, $"{field} {rule}");
        await AssertFieldErrorAsync(await PostJsonAsync(client, "/api/v1/movies/query", body), $"filter.{field}", $"filter.{field} {rule}");
        await AssertFieldErrorAsync(await PostJsonAsync(client, "/api/v1/nfo/push", body), $"filter.{field}", $"filter.{field} {rule}");
    }

    [Theory]
    [InlineData("releasedFrom", "")]
    [InlineData("releasedTo", " ")]
    [InlineData("releasedTo", " 2024-05-01 ")]
    public async Task ReleaseDate_BlankOrPadded_Is400InABody_ThoughAQueryParameterTakesIt(string field, string value)
    {
        var client = factory.CreateApiClient();
        var body = $$$"""{"filter":{"{{{field}}}":"{{{value}}}"}}""";
        var message = $"filter.{field} must be a date in the form yyyy-mm-dd, such as 2024-05-01.";

        await AssertFieldErrorAsync(await PostJsonAsync(client, "/api/v1/movies/query", body), $"filter.{field}", message);
        await AssertFieldErrorAsync(await PostJsonAsync(client, "/api/v1/nfo/push", body), $"filter.{field}", message);
        await (await client.GetAsync($"/api/v1/movies?{field}={Uri.EscapeDataString(value)}")).JsonAsync();
    }

    [Fact]
    public async Task ReleaseDates_FromAfterTo_Is400()
    {
        var client = factory.CreateApiClient();

        await AssertFieldErrorAsync(
            await client.GetAsync("/api/v1/movies?releasedFrom=2024-05-02&releasedTo=2024-05-01"), "releasedTo", "releasedTo must not be before releasedFrom.");
        await AssertFieldErrorAsync(
            await PostJsonAsync(client, "/api/v1/movies/query", """{"filter":{"releasedFrom":"2024-05-02","releasedTo":"2024-05-01"}}"""),
            "filter.releasedTo", "filter.releasedTo must not be before filter.releasedFrom.");
    }

    [Fact]
    public async Task EveryRouteListingMovies_GivesTheSizeRuntimeDriftAndDownloadState()
    {
        var actor = new Actor { FirstName = "SummaryFields" };
        var got = new Movie { Code = "APISF-001", Status = MovieStatus.Got, LocalFileSizeBytes = 4831838208, MetaRuntimeMinutes = 118, NfoDriftKind = NfoDriftKind.ExternalEdit };
        var downloading = new Movie { Code = "APISF-002" };
        await SeedAsync(db =>
        {
            db.AddRange(new MovieActor { Movie = got, Actor = actor }, new MovieActor { Movie = downloading, Actor = actor });
            db.Add(new TorrentDownload { Movie = downloading, MovieCode = "APISF-002", Status = TorrentDownloadStatus.Downloading });
        });
        var client = factory.CreateApiClient();

        foreach (var response in new[]
        {
            await client.GetAsync("/api/v1/movies?q=APISF&sort=code"),
            await PostJsonAsync(client, "/api/v1/movies/query", """{"filter":{"q":"APISF"},"sort":"code"}"""),
            await client.GetAsync($"/api/v1/actors/{actor.Id}/movies?sort=code"),
        })
        {
            var items = (await response.JsonAsync()).GetProperty("items");
            Assert.Equal(2, items.GetArrayLength());
            Assert.Equal((4831838208, 118), (items[0].GetProperty("sizeBytes").GetInt64(), items[0].GetProperty("runtimeMinutes").GetInt32()));
            Assert.Equal(("externalEdit", false), (items[0].GetProperty("nfoDrift").GetString(), items[0].GetProperty("isDownloading").GetBoolean()));
            // Always there, null without a value.
            Assert.Equal((JsonValueKind.Null, JsonValueKind.Null), (items[1].GetProperty("sizeBytes").ValueKind, items[1].GetProperty("runtimeMinutes").ValueKind));
            Assert.Equal(("none", true), (items[1].GetProperty("nfoDrift").GetString(), items[1].GetProperty("isDownloading").GetBoolean()));
            Assert.Equal("wanted", items[1].GetProperty("status").GetString());
        }
    }

    private static IEnumerable<string?> Codes(JsonElement page) =>
        page.GetProperty("items").EnumerateArray().Select(m => m.GetProperty("code").GetString()).ToList();

    [Theory]
    [InlineData("/api/v1/movies?sort=random")]
    [InlineData("/api/v1/movies?sort=title")]
    [InlineData("/api/v1/movies?sort=nope")]
    [InlineData("/api/v1/movies?status=owned")]
    [InlineData("/api/v1/movies?status=missing")]
    [InlineData("/api/v1/movies?status=1")]
    [InlineData("/api/v1/movies?tagId=987654")]
    [InlineData("/api/v1/movies?actorId=987654")]
    [InlineData("/api/v1/movies?take=0")]
    [InlineData("/api/v1/movies?take=501")]
    [InlineData("/api/v1/movies?skip=-1")]
    [InlineData("/api/v1/movies/missing?take=0")]
    [InlineData("/api/v1/movies/lookup")]
    public async Task BadQueryParameters_Are400ValidationProblem(string url)
    {
        await (await factory.CreateApiClient().GetAsync(url)).ProblemAsync(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Query_AppliesTheFullFilterFromTheBody()
    {
        await SeedAsync(db => db.Movies.AddRange(
            new Movie { Code = "APIQY-001", Status = MovieStatus.Got, IsFavorite = true, ContentType = MovieContentType.Decensored },
            new Movie { Code = "APIQY-002", Status = MovieStatus.Got, IsFavorite = true },
            new Movie { Code = "APIQY-003", Status = MovieStatus.Got }));

        var response = await PostJsonAsync(factory.CreateApiClient(), "/api/v1/movies/query",
            """{"filter":{"codePrefix":"APIQY","features":["favorites"],"excludedContentTypes":["decensored"]},"sort":"code"}""");

        var page = await response.JsonAsync();
        Assert.Equal(1, page.GetProperty("total").GetInt32());
        Assert.Equal("APIQY-002", page.GetProperty("items")[0].GetProperty("code").GetString());
    }

    [Fact]
    public async Task Query_EmptyBody_ListsEverything()
    {
        var page = await (await PostJsonAsync(factory.CreateApiClient(), "/api/v1/movies/query", "{}")).JsonAsync();

        Assert.Equal(50, page.GetProperty("take").GetInt32());
        Assert.True(page.GetProperty("total").GetInt32() >= 0);
    }

    [Theory]
    [InlineData("""{"sort":"random"}""")]
    [InlineData("""{"sort":"Code"}""")]
    [InlineData("""{"sort":" code"}""")]
    [InlineData("""{"sort":"title"}""")]
    [InlineData("""{"take":501}""")]
    [InlineData("""{"filter":{"features":[99]}}""")]
    [InlineData("""{"filter":{"status":7}}""")]
    [InlineData("""{"filter":{"status":1}}""")]
    [InlineData("""{"filter":{"status":"Missing"}}""")]
    [InlineData("""{"filter":{"actorAttributes":{"transgender":"only, exclude"}}}""")]
    [InlineData("""{"filter":{"resolutions":["sd, hd"]}}""")]
    [InlineData("""{"filter":{"features":["LegacyNfoConflict"]}}""")]
    [InlineData("""{"filter":""")]
    public async Task Query_BadBody_Is400(string json)
    {
        await (await PostJsonAsync(factory.CreateApiClient(), "/api/v1/movies/query", json)).ProblemAsync(HttpStatusCode.BadRequest);
    }

    [Theory]
    [InlineData("ranges", "releaseYear", "min", "0", "must be between 1 and 9999.")]
    [InlineData("ranges", "releaseYear", "min", "10000", "must be between 1 and 9999.")]
    [InlineData("ranges", "releaseYear", "max", "-1", "must be between 1 and 9999.")]
    [InlineData("ranges", "releaseYear", "max", "2147483647", "must be between 1 and 9999.")]
    [InlineData("ranges", "runtimeMinutes", "min", "-1", "must be 0 or more.")]
    [InlineData("ranges", "bitrateMbps", "max", "-1", "must be 0 or more.")]
    [InlineData("ranges", "fileSizeGib", "min", "-1", "must be 0 or more.")]
    [InlineData("ranges", "castSize", "max", "-1", "must be 0 or more.")]
    [InlineData("counts", "scenes", "min", "-1", "must be 0 or more.")]
    [InlineData("counts", "highlights", "min", "-1", "must be 0 or more.")]
    [InlineData("counts", "apexes", "max", "-1", "must be 0 or more.")]
    [InlineData("actorAttributes", "heightCm", "min", "-1", "must be 0 or more.")]
    [InlineData("actorAttributes", "bustCm", "min", "-1", "must be 0 or more.")]
    [InlineData("actorAttributes", "waistCm", "min", "-1", "must be 0 or more.")]
    [InlineData("actorAttributes", "hipsCm", "min", "-1", "must be 0 or more.")]
    [InlineData("actorAttributes", "age", "max", "-1", "must be 0 or more.")]
    public async Task FilterRange_OutOfBounds_Is400_NamingTheField(string group, string range, string end, string value, string rule)
    {
        var body = RangeFilterBody(group, range, $"\"{end}\":{value}");
        var field = $"filter.{group}.{range}.{end}";

        await AssertFieldErrorAsync(await PostJsonAsync(factory.CreateApiClient(), "/api/v1/movies/query", body), field, $"{field} {rule}");
        await AssertFieldErrorAsync(await PostJsonAsync(factory.CreateApiClient(), "/api/v1/nfo/push", body), field, $"{field} {rule}");
    }

    private static string RangeFilterBody(string group, string range, string ends) => $"{{\"filter\":{{\"{group}\":{{\"{range}\":{{{ends}}}}}}}}}";

    [Theory]
    [InlineData("ranges", "releaseYear")]
    [InlineData("ranges", "bitrateMbps")]
    [InlineData("counts", "scenes")]
    [InlineData("actorAttributes", "age")]
    public async Task FilterRange_MinAboveMax_Is400(string group, string range)
    {
        var body = RangeFilterBody(group, range, "\"min\":3,\"max\":2");
        var field = $"filter.{group}.{range}";

        await AssertFieldErrorAsync(await PostJsonAsync(factory.CreateApiClient(), "/api/v1/movies/query", body), $"{field}.max", $"{field}.max must not be below {field}.min.");
        await AssertFieldErrorAsync(await PostJsonAsync(factory.CreateApiClient(), "/api/v1/nfo/push", body), $"{field}.max", $"{field}.max must not be below {field}.min.");
    }

    [Theory]
    [InlineData("""{"releaseYear":{"max":9999}}""")]
    [InlineData("""{"releaseYear":{"min":1,"max":9999}}""")]
    [InlineData("""{"releaseYear":{"min":2024,"max":2024}}""")]
    [InlineData("""{"bitrateMbps":{"min":0,"max":2147483647}}""")]
    [InlineData("""{"fileSizeGib":{"min":0,"max":2147483647}}""")]
    public async Task Query_RangeAtItsLimits_FindsTheMovie(string ranges)
    {
        var code = $"APIRL-{Guid.NewGuid():N}";
        await SeedMovieAsync(new Movie { Code = code, Status = MovieStatus.Got, MetaReleaseDate = new DateTime(2024, 5, 1), MediaVideoBitRateKbps = 5500, LocalFileSizeBytes = 100 });

        var page = await (await PostJsonAsync(factory.CreateApiClient(), "/api/v1/movies/query",
            $$$"""{"filter":{"ranges":{{{ranges}}},"q":"{{{code}}}"}}""")).JsonAsync();

        Assert.Equal(1, page.GetProperty("total").GetInt32());
    }

    [Fact]
    public async Task Options_GivesTotalsAndFilterValues_WithoutLibraryPaths()
    {
        await SeedMovieAsync(new Movie { Code = "APIOP-1", Status = MovieStatus.Got, MetaStudio = "OptionStudio", LocalRootPath = "/media/secret-root" });

        var response = await factory.CreateApiClient().GetAsync("/api/v1/movies/options");
        var options = await response.JsonAsync();

        Assert.Contains("OptionStudio", options.GetProperty("studios").EnumerateArray().Select(s => s.GetString()));
        Assert.True(options.TryGetProperty("ranges", out _));
        Assert.True(options.TryGetProperty("actorAttributes", out _));
        Assert.DoesNotContain("secret-root", options.GetRawText());
    }

    [Fact]
    public async Task Missing_PagesWantedMoviesByReleaseDate()
    {
        await SeedAsync(db => db.Movies.AddRange(
            new Movie { Code = "APIMS-1", Status = MovieStatus.Missing, MetaReleaseDate = new DateTime(2030, 1, 2), MetaTitle = "Future One" },
            new Movie { Code = "APIMS-2", Status = MovieStatus.Missing, MetaReleaseDate = new DateTime(2030, 1, 1) }));

        var page = await (await factory.CreateApiClient().GetAsync("/api/v1/movies/missing?desc=true&take=2")).JsonAsync();

        var items = page.GetProperty("items").EnumerateArray().ToList();
        Assert.Equal(["APIMS-1", "APIMS-2"], items.Select(m => m.GetProperty("code").GetString()));
        Assert.Equal("2030-01-02", items[0].GetProperty("releaseDate").GetString());
        Assert.Equal("Future One", items[0].GetProperty("title").GetString());
        Assert.Equal("/movies/APIMS-1", items[0].GetProperty("webUrl").GetString());
        Assert.True(page.GetProperty("total").GetInt32() >= 2);
    }

    [Fact]
    public async Task Lookup_UnknownToR18Dev_WithoutJavinizer_Is503_AndWritesNothing()
    {
        var before = await MovieCountAsync();

        await (await factory.CreateApiClient().GetAsync("/api/v1/movies/lookup?code=APILK-123")).ProblemAsync(HttpStatusCode.ServiceUnavailable);

        Assert.Equal(before, await MovieCountAsync());
    }

    [Fact]
    public async Task ById_GivesTheDetail_WithFileNamesOnly()
    {
        var parent = new Tag { Name = "ApiHair" };
        var movie = new Movie
        {
            Code = "APIDT-1",
            Status = MovieStatus.Got,
            MetaTitle = "Detail",
            MetaStudio = "Studio",
            MetaReleaseDate = new DateTime(2024, 5, 1),
            MetaActresses = "Some Actress",
            LocalFileSizeBytes = 100,
            NfoBaselineJson = "{\"secret\":true}",
        };
        movie.MovieFiles.Add(new MovieFile { FileName = "APIDT-1.mp4", IsPrimary = true, FileSizeBytes = 100, Width = 3840, Height = 2160, DurationSeconds = 7200 });
        movie.MovieTags.Add(new MovieTag { Tag = new Tag { Name = "ApiShort", ParentTag = parent } });
        await SeedMovieAsync(movie);

        var detail = await (await factory.CreateApiClient().GetAsync($"/api/v1/movies/{movie.Id}")).JsonAsync();

        Assert.Equal("APIDT-1", detail.GetProperty("code").GetString());
        Assert.Equal("Detail", detail.GetProperty("title").GetString());
        Assert.Equal("2024-05-01", detail.GetProperty("releaseDate").GetString());
        Assert.Equal("none", detail.GetProperty("nfoDrift").GetString());
        Assert.Equal($"/stream/movies/{movie.Id}", detail.GetProperty("streamUrl").GetString());
        Assert.Equal("/movies/APIDT-1", detail.GetProperty("webUrl").GetString());
        Assert.Equal(JsonValueKind.Null, detail.GetProperty("matchedCode").ValueKind);
        Assert.EndsWith("Z", detail.GetProperty("addedAt").GetString());
        Assert.Equal("ApiHair › ApiShort", Assert.Single(detail.GetProperty("tags").EnumerateArray()).GetProperty("label").GetString());
        Assert.Equal(["ApiHair##ApiShort"], detail.GetProperty("genres").EnumerateArray().Select(g => g.GetString()));
        var cast = Assert.Single(detail.GetProperty("cast").EnumerateArray());
        Assert.Equal("Some Actress", cast.GetProperty("name").GetString());
        Assert.Equal(JsonValueKind.Null, cast.GetProperty("actorId").ValueKind);
        var version = Assert.Single(detail.GetProperty("versions").EnumerateArray());
        Assert.Equal("APIDT-1.mp4", version.GetProperty("fileName").GetString());
        Assert.Equal("3840x2160", version.GetProperty("resolution").GetString());
        Assert.DoesNotContain("secret", detail.GetRawText());
        Assert.DoesNotContain("nfoBaseline", detail.GetRawText());
    }

    [Fact]
    public async Task ByCode_MatchesVariants_AndSaysWhatItMatched()
    {
        var movie = await SeedMovieAsync(new Movie { Code = "APIBC-7", Status = MovieStatus.Got });

        var detail = await (await factory.CreateApiClient().GetAsync("/api/v1/movies/by-code/118apibc-007")).JsonAsync();

        Assert.Equal(movie.Id, detail.GetProperty("id").GetInt32());
        Assert.Equal("APIBC-7", detail.GetProperty("matchedCode").GetString());
    }

    [Fact]
    public async Task Files_ListsVersions_PrimaryFirst()
    {
        var movie = new Movie { Code = "APIFL-1", Status = MovieStatus.Got };
        movie.MovieFiles.Add(new MovieFile { FileName = "APIFL-1-4K.mkv", VersionTag = "4K", FileSizeBytes = 2, VrType = "SBS", ContentType = MovieContentType.Decensored });
        movie.MovieFiles.Add(new MovieFile { FileName = "APIFL-1.mp4", VersionTag = "Original", IsPrimary = true, FileSizeBytes = 1, OverallBitRateKbps = 4000 });
        await SeedMovieAsync(movie);

        var files = (await (await factory.CreateApiClient().GetAsync($"/api/v1/movies/{movie.Id}/files")).JsonAsync()).GetProperty("items").EnumerateArray().ToList();

        Assert.Equal(["APIFL-1.mp4", "APIFL-1-4K.mkv"], files.Select(f => f.GetProperty("fileName").GetString()));
        Assert.True(files[0].GetProperty("isPrimary").GetBoolean());
        Assert.Equal(4000, files[0].GetProperty("bitrateKbps").GetInt32());
        Assert.Equal("SBS", files[1].GetProperty("vrType").GetString());
        Assert.Equal("decensored", files[1].GetProperty("contentType").GetString());
        Assert.Equal("4K", files[1].GetProperty("versionTag").GetString());
        Assert.All(files, f => Assert.True(f.GetProperty("fileId").GetInt32() > 0));
    }

    [Fact]
    public async Task Cast_ListsTheCastNames()
    {
        var movie = await SeedMovieAsync(new Movie { Code = "APICS-1", MetaActresses = "First Actress, Second Actress" });

        var cast = await (await factory.CreateApiClient().GetAsync($"/api/v1/movies/{movie.Id}/cast")).JsonAsync();

        Assert.Equal(["First Actress", "Second Actress"], cast.GetProperty("items").EnumerateArray().Select(c => c.GetProperty("name").GetString()));
    }

    [Fact]
    public async Task Nfo_WithNoNfoOnDisk_ReportsNoDrift()
    {
        var movie = await SeedMovieAsync(new Movie { Code = "APINF-1", Status = MovieStatus.Got });

        var nfo = await (await factory.CreateApiClient().GetAsync($"/api/v1/movies/{movie.Id}/nfo")).JsonAsync();

        Assert.Equal(movie.Id, nfo.GetProperty("movieId").GetInt32());
        Assert.False(nfo.GetProperty("hasConflict").GetBoolean());
        Assert.Equal("none", nfo.GetProperty("nfoDrift").GetString());
        Assert.Equal(JsonValueKind.Null, nfo.GetProperty("proposedNfo").ValueKind);
    }

    [Fact]
    public async Task NfoCheck_AnswersTheStatus_AndAnUnknownMovieIs404()
    {
        var movie = await SeedMovieAsync(new Movie { Code = "APINF-2", Status = MovieStatus.Got });

        var nfo = await (await factory.CreateApiClient().PostAsync($"/api/v1/movies/{movie.Id}/nfo/check", content: null)).JsonAsync();

        Assert.Equal("APINF-2", nfo.GetProperty("code").GetString());
        Assert.Equal("none", nfo.GetProperty("nfoDrift").GetString());
        await (await factory.CreateApiClient().PostAsync("/api/v1/movies/987654/nfo/check", content: null)).ProblemAsync(HttpStatusCode.NotFound);
    }

    // API-10 (#293): the GET reports a stale recorded drift as it is now, without correcting it; the POST records it.
    [Fact]
    public async Task Nfo_TheGetLeavesTheRecordedDriftAlone_AndTheCheckRecordsIt()
    {
        var movie = await SeedMovieAsync(new Movie { Code = "APINF-3", Status = MovieStatus.Got, NfoDriftKind = NfoDriftKind.ExternalEdit, NfoConflictDetails = "stale" });
        Task<NfoDriftKind> RecordedAsync() => ReadAsync(db => db.Movies.Where(m => m.Id == movie.Id).Select(m => m.NfoDriftKind).SingleAsync());

        var read = await (await factory.CreateApiClient().GetAsync($"/api/v1/movies/{movie.Id}/nfo")).JsonAsync();
        Assert.Equal("none", read.GetProperty("nfoDrift").GetString());
        Assert.Equal(NfoDriftKind.ExternalEdit, await RecordedAsync());

        var check = await (await factory.CreateApiClient().PostAsync($"/api/v1/movies/{movie.Id}/nfo/check", content: null)).JsonAsync();
        Assert.Equal("none", check.GetProperty("nfoDrift").GetString());
        Assert.Equal(NfoDriftKind.None, await RecordedAsync());
    }

    [Fact]
    public async Task DeletePreview_WithNoFolderOnDisk_IsEmpty_AndDeletesNothing()
    {
        var movie = await SeedMovieAsync(new Movie { Code = "APIDP-1", Status = MovieStatus.Got });

        var preview = await (await factory.CreateApiClient().GetAsync($"/api/v1/movies/{movie.Id}/delete-preview")).JsonAsync();

        Assert.Equal(0, preview.GetProperty("files").GetArrayLength());
        Assert.Equal(0, preview.GetProperty("totalBytes").GetInt64());
        Assert.Equal(JsonValueKind.Null, preview.GetProperty("folderName").ValueKind);
        Assert.True(await ReadAsync(db => db.Movies.AnyAsync(m => m.Id == movie.Id)));
    }

    [Theory]
    [InlineData("/api/v1/movies/987654")]
    [InlineData("/api/v1/movies/987654/files")]
    [InlineData("/api/v1/movies/987654/cast")]
    [InlineData("/api/v1/movies/987654/nfo")]
    [InlineData("/api/v1/movies/987654/delete-preview")]
    [InlineData("/api/v1/movies/by-code/APINONE-404")]
    [InlineData("/api/v1/movies/not-a-number")]
    public async Task UnknownMovie_Is404ProblemDetails(string url)
    {
        await (await factory.CreateApiClient().GetAsync(url)).ProblemAsync(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task MovieRoutes_NeedTheKey()
    {
        var client = factory.CreateClient();

        await (await client.GetAsync("/api/v1/movies")).ProblemAsync(HttpStatusCode.Unauthorized);
        await (await client.PostAsJsonAsync("/api/v1/movies/status", new { codes = new[] { "ABP-1" } })).ProblemAsync(HttpStatusCode.Unauthorized);
    }

    [Theory]
    [InlineData("actorIds", "actor")]
    [InlineData("excludedActorIds", "actor")]
    [InlineData("actorTagIds", "actor tag")]
    [InlineData("excludedActorTagIds", "actor tag")]
    public async Task Query_UnknownFilterIds_Are400_NamingEveryOne(string list, string kind)
    {
        // A plain tag is no actor tag, so it's as unknown in an actor tag list as an id nothing has.
        var actor = new Actor { FirstName = $"Known{list}" };
        var tag = new Tag { Name = $"Known {list}", IsActorTag = kind == "actor tag" };
        var plain = new Tag { Name = $"Plain {list}" };
        await SeedAsync(db => db.AddRange(actor, tag, plain));
        var known = kind == "actor" ? actor.Id : tag.Id;
        var other = kind == "actor" ? 987655 : plain.Id;

        var response = await PostJsonAsync(factory.CreateApiClient(), "/api/v1/movies/query", $$$"""{"filter":{"{{{list}}}":[987654,{{{known}}},{{{other}}},987654]}}""");

        await AssertFieldErrorAsync(response, $"filter.{list}", $"No {kind} has the ids 987654, {other}." + (kind == "actor tag" ? " A tag that isn't an actor tag can't be used here." : ""));
    }

    [Fact]
    public async Task NfoPush_UnknownFilterIds_Are400()
    {
        var response = await PostJsonAsync(factory.CreateApiClient(), "/api/v1/nfo/push", """{"filter":{"actorIds":[987654],"actorTagIds":[987653]}}""");

        using var problem = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        await AssertFieldErrorAsync(response, "filter.actorIds", "No actor has the id 987654.");
        Assert.Equal("No actor tag has the id 987653. A tag that isn't an actor tag can't be used here.", problem.RootElement.GetProperty("errors").GetProperty("filter.actorTagIds")[0].GetString());
    }

    [Fact]
    public async Task Query_KnownFilterIds_AreAccepted()
    {
        var actor = new Actor { FirstName = "KnownFilter" };
        var tag = new Tag { Name = "Known filter tag", IsActorTag = true };
        await SeedAsync(db => db.AddRange(actor, tag));

        var page = await (await PostJsonAsync(factory.CreateApiClient(), "/api/v1/movies/query",
            $$$"""{"filter":{"actorIds":[{{{actor.Id}}}],"excludedActorIds":[{{{actor.Id}}}],"actorTagIds":[{{{tag.Id}}}],"excludedActorTagIds":[]}}""")).JsonAsync();

        Assert.Equal(0, page.GetProperty("total").GetInt32());
    }

    private static async Task AssertFieldErrorAsync(HttpResponseMessage response, string field, string message)
    {
        await response.ProblemAsync(HttpStatusCode.BadRequest);
        using var problem = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal(message, problem.RootElement.GetProperty("errors").GetProperty(field)[0].GetString());
    }
}
