using System.Net;
using System.Text.Json;
using Javbuddy.Data;
using Javbuddy.Models;
using Javbuddy.Services.Movies;
using Javbuddy.Services.R18Dev;
using Javbuddy.Tests.TestSupport;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol.Protocol;
using NSubstitute;

namespace Javbuddy.Tests.Startup;

internal static class CatalogApiTestHelpers
{
    public static async Task SeedAsync(ApiAppFactory factory, Action<AppDbContext> seed)
    {
        var dbFactory = factory.Services.GetRequiredService<IDbContextFactory<AppDbContext>>();
        await using (var db = await dbFactory.CreateDbContextAsync())
        {
            seed(db);
            await db.SaveChangesAsync();
        }
        factory.Services.GetRequiredService<R18DevLibrarySnapshotCache>().Invalidate();
    }
}

/// <summary>The /api/v1 catalog routes and an actor's missing releases over a faked r18.dev catalog and filmography
/// (<see cref="FakeCatalogApiAppFactory"/>; the test host has no dump): how the query translates to the browse
/// service, and the JSON shapes. Library matching is the real one.</summary>
public sealed class CatalogApiEndpointsTests : IClassFixture<FakeCatalogApiAppFactory>
{
    private readonly FakeCatalogApiAppFactory factory;

    public CatalogApiEndpointsTests(FakeCatalogApiAppFactory factory)
    {
        this.factory = factory;
        factory.Browse.ClearReceivedCalls();
        factory.Browse.GetStateAsync(default).ReturnsForAnyArgs(new R18DevCatalogState(true, R18DevCatalogAvailability.Ready));
    }

    private static R18DevReleaseRow Row(string code, string statusClass, string link, DateOnly? released = null, bool compilation = false) =>
        new(new R18DevFilmographyEntry(code, $"Title {code}", $"タイトル {code}", released, $"https://pics.example/{code}.jpg", "Prestige", 2, compilation, IsVr: true),
            statusClass, statusClass, link, code.Replace("-", "", StringComparison.Ordinal))
        {
            Tracked = statusClass switch
            {
                "got" => new TrackedMovieRef(1, code, MovieStatus.Got),
                "wanted" => new TrackedMovieRef(1, code, MovieStatus.Missing),
                _ => null,
            },
        };

    private static R18DevMovieDetail Detail(string code) => new(
        code, "English title", "日本語", "Description", null, 120, new DateOnly(2021, 5, 1), "https://pics.example/cover.jpg",
        "Prestige", "ABSOLUTELY", "Series A", "Director", ["Actress One"], ["Genre"], "https://pics.example/trailer.mp4",
        ["https://pics.example/1.jpg"], SeriesRef: new R18DevCatalogRef(7, "Series A"));

    [Fact]
    public async Task Releases_TranslateTheQuery_AndPageWithTheStatusCount()
    {
        factory.Browse.CountAsync(default!, default).ReturnsForAnyArgs(new R18DevCatalogCounts(120, 100, 10, 10));
        factory.Browse.BrowseRangeAsync(default!, default, default, default).ReturnsForAnyArgs(new R18DevReleaseBrowseResult(
            true, R18DevCatalogAvailability.Ready,
            [Row("CATB-001", "got", "/movies/CATB-1", new DateOnly(2021, 1, 2)), Row("CATB-002", "missing", "/movies/CATB-002")]));

        var page = await (await factory.CreateApiClient().GetAsync(
            "/api/v1/catalog/releases?q=catb&codePrefix=CATB&studio=Prestige&genre=Genre&yearFrom=2020&yearTo=2021&status=untracked&vr=exclude&compilation=only&includeDeleted=true&skip=10&take=2")).JsonAsync();

        Assert.Equal(100, page.GetProperty("total").GetInt32());
        Assert.Equal(10, page.GetProperty("skip").GetInt32());
        Assert.Equal(2, page.GetProperty("take").GetInt32());
        var items = page.GetProperty("items").EnumerateArray().ToList();
        Assert.Equal(["got", "untracked"], items.Select(i => i.GetProperty("status").GetString()));
        var first = items[0];
        Assert.Equal("CATB-001", first.GetProperty("code").GetString());
        Assert.Equal("Title CATB-001", first.GetProperty("title").GetString());
        Assert.Equal("タイトル CATB-001", first.GetProperty("originalTitle").GetString());
        Assert.Equal("2021-01-02", first.GetProperty("releaseDate").GetString());
        Assert.Equal("Prestige", first.GetProperty("studio").GetString());
        Assert.True(first.GetProperty("isVr").GetBoolean());
        Assert.Equal(2, first.GetProperty("actressCount").GetInt32());
        Assert.Equal("https://pics.example/CATB-001.jpg", first.GetProperty("posterUrl").GetString());
        Assert.Equal("/movies/CATB-1", first.GetProperty("webUrl").GetString());
        await factory.Browse.Received(1).BrowseRangeAsync(
            Arg.Is<R18DevCatalogFilter>(f => f.SearchText == "catb" && f.CodePrefix == "CATB" && f.Studios.Single() == "Prestige"
                && f.Genres.Single() == "Genre" && f.YearFrom == 2020 && f.YearTo == 2021 && f.Status == R18DevCatalogStatus.Untracked
                && f.Vr == R18DevCatalogFlag.Exclude && f.Compilation == R18DevCatalogFlag.Only && !f.HidePreviouslyDeleted),
            10, 2, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Releases_Defaults_HideDeletedAndListEveryStatus()
    {
        factory.Browse.CountAsync(default!, default).ReturnsForAnyArgs(new R18DevCatalogCounts(5, 3, 1, 1));
        factory.Browse.BrowseRangeAsync(default!, default, default, default).ReturnsForAnyArgs(new R18DevReleaseBrowseResult(true, R18DevCatalogAvailability.Ready, []));

        var page = await (await factory.CreateApiClient().GetAsync("/api/v1/catalog/releases")).JsonAsync();

        Assert.Equal(5, page.GetProperty("total").GetInt32());
        await factory.Browse.Received(1).BrowseRangeAsync(
            Arg.Is<R18DevCatalogFilter>(f => f.Status == R18DevCatalogStatus.All && f.HidePreviouslyDeleted && f.Vr == R18DevCatalogFlag.Any),
            0, 50, Arg.Any<CancellationToken>());
    }

    [Theory]
    [InlineData("/api/v1/catalog/releases?status=missing")]
    [InlineData("/api/v1/catalog/releases?vr=yes")]
    [InlineData("/api/v1/catalog/releases?compilation=no")]
    [InlineData("/api/v1/catalog/releases?yearFrom=2022&yearTo=2021")]
    [InlineData("/api/v1/catalog/releases?skip=5001")]
    [InlineData("/api/v1/catalog/releases?take=0")]
    [InlineData("/api/v1/catalog/releases/ABC-1/related?take=0")]
    [InlineData("/api/v1/catalog/suggest")]
    [InlineData("/api/v1/catalog/suggest?q=abc&take=51")]
    public async Task BadParameters_Are400ValidationProblem(string url)
    {
        await (await factory.CreateApiClient().GetAsync(url)).ProblemAsync(HttpStatusCode.BadRequest);
    }

    [Theory]
    [InlineData("yearFrom", 10000)]
    [InlineData("yearTo", 10000)]
    public async Task Releases_YearAbove9999_Is400_NamingTheParameter(string parameter, int year)
    {
        var response = await factory.CreateApiClient().GetAsync($"/api/v1/catalog/releases?{parameter}={year}");

        await response.ProblemAsync(HttpStatusCode.BadRequest);
        using var problem = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal($"{parameter} must not be above 9999.", problem.RootElement.GetProperty("errors").GetProperty(parameter)[0].GetString());
    }

    [Fact]
    public async Task Release_GivesTheDumpsEntry_WithTheLibrarysMatch()
    {
        await CatalogApiTestHelpers.SeedAsync(factory, db => db.Movies.Add(new Movie { Code = "CATR-1", Status = MovieStatus.Got }));
        factory.Browse.GetPreviewAsync("CATR-001", Arg.Any<CancellationToken>()).Returns(Detail("CATR-001"));

        var json = await (await factory.CreateApiClient().GetAsync("/api/v1/catalog/releases/CATR-001")).JsonAsync();

        Assert.Equal("CATR-001", json.GetProperty("code").GetString());
        Assert.Equal("English title", json.GetProperty("title").GetString());
        Assert.Equal("2021-05-01", json.GetProperty("releaseDate").GetString());
        Assert.Equal(120, json.GetProperty("runtimeMinutes").GetInt32());
        Assert.Equal(["Actress One"], json.GetProperty("actresses").EnumerateArray().Select(a => a.GetString()));
        Assert.Equal("got", json.GetProperty("status").GetString());
        Assert.Equal("CATR-1", json.GetProperty("matchedCode").GetString());
        Assert.True(json.GetProperty("movieId").GetInt32() > 0);
        Assert.Equal("/movies/CATR-1", json.GetProperty("webUrl").GetString());
    }

    [Fact]
    public async Task Release_Untracked_LinksToItsPreview()
    {
        factory.Browse.GetPreviewAsync("CATU-001", Arg.Any<CancellationToken>()).Returns(Detail("CATU-001"));

        var json = await (await factory.CreateApiClient().GetAsync("/api/v1/catalog/releases/CATU-001")).JsonAsync();

        Assert.Equal("untracked", json.GetProperty("status").GetString());
        Assert.Equal(JsonValueKind.Null, json.GetProperty("movieId").ValueKind);
        Assert.Equal("/movies/CATU-001", json.GetProperty("webUrl").GetString());
    }

    [Theory]
    [InlineData("/api/v1/catalog/releases/CATX-404")]
    [InlineData("/api/v1/catalog/releases/CATX-404/related")]
    public async Task UnknownRelease_Is404(string url)
    {
        factory.Browse.GetPreviewAsync("CATX-404", Arg.Any<CancellationToken>()).Returns((R18DevMovieDetail?)null);

        await (await factory.CreateApiClient().GetAsync(url)).ProblemAsync(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Related_GivesTheSeriesAndItsReleases()
    {
        factory.Browse.GetPreviewAsync("CATS-001", Arg.Any<CancellationToken>()).Returns(Detail("CATS-001"));
        factory.Browse.GetRelatedAsync("CATS-001", 5, Arg.Any<CancellationToken>()).Returns(new R18DevRelatedReleases(
            new R18DevCatalogRef(7, "Series A"), null, [Row("CATS-002", "wanted", "/movies/CATS-002")], 12));

        var json = await (await factory.CreateApiClient().GetAsync("/api/v1/catalog/releases/CATS-001/related?take=5")).JsonAsync();

        Assert.Equal("Series A", json.GetProperty("series").GetProperty("name").GetString());
        Assert.Equal(7, json.GetProperty("series").GetProperty("id").GetInt64());
        Assert.Equal(JsonValueKind.Null, json.GetProperty("label").ValueKind);
        Assert.Equal(12, json.GetProperty("total").GetInt32());
        Assert.Equal("wanted", Assert.Single(json.GetProperty("items").EnumerateArray()).GetProperty("status").GetString());
    }

    private static JsonElement Structured(CallToolResult result)
    {
        Assert.True(result.IsError is not true, Text(result));
        return Assert.IsType<JsonElement>(result.StructuredContent);
    }

    private static string Text(CallToolResult result) => Assert.IsType<TextContentBlock>(result.Content[0]).Text;

    /// <summary>The tool's answer is the one of GET /catalog/releases/{code}, which stays as it was, with what
    /// …/related?take=10 lists.</summary>
    [Fact]
    public async Task GetCatalogRelease_AddsTheRelatedReleasesOfTheRestRoute()
    {
        factory.Browse.GetPreviewAsync("CATT-001", Arg.Any<CancellationToken>()).Returns(Detail("CATT-001"));
        factory.Browse.GetRelatedAsync("CATT-001", 10, Arg.Any<CancellationToken>()).Returns(new R18DevRelatedReleases(
            new R18DevCatalogRef(7, "Series A"), null,
            [Row("CATT-009", "got", "/movies/CATT-009", new DateOnly(2024, 1, 1)), Row("CATT-008", "missing", "/movies/CATT-008", new DateOnly(2023, 1, 1)), Row("CATT-007", "wanted", "/movies/CATT-007")], 14));
        var http = factory.CreateApiClient();
        await using var client = await factory.ConnectMcpAsync();

        var release = Structured(await client.CallToolAsync("get_catalog_release", new Dictionary<string, object?> { ["code"] = "CATT-001" }));

        var rest = await (await http.GetAsync("/api/v1/catalog/releases/CATT-001")).JsonAsync();
        var related = await (await http.GetAsync("/api/v1/catalog/releases/CATT-001/related?take=10")).JsonAsync();
        string[] added = ["related", "relatedTotal"];
        Assert.Equal([.. rest.EnumerateObject().Select(p => p.Name), .. added], release.EnumerateObject().Select(p => p.Name));
        Assert.All(rest.EnumerateObject(), p => Assert.True(JsonElement.DeepEquals(p.Value, release.GetProperty(p.Name)), p.Name));
        Assert.Equal(14, release.GetProperty("relatedTotal").GetInt32());
        Assert.Equal(14, related.GetProperty("total").GetInt32());
        string[] fields = ["code", "title", "releaseDate", "status"];
        Assert.Equal(
            related.GetProperty("items").EnumerateArray().Select(r => string.Join(" ", fields.Select(f => r.GetProperty(f).GetRawText()))),
            release.GetProperty("related").EnumerateArray().Select(r => string.Join(" ", r.EnumerateObject().Select(p => p.Value.GetRawText()))));
        Assert.Equal(["CATT-009 got", "CATT-008 untracked", "CATT-007 wanted"], release.GetProperty("related").EnumerateArray().Select(r => $"{r.GetProperty("code").GetString()} {r.GetProperty("status").GetString()}"));
    }

    [Fact]
    public async Task GetCatalogRelease_WithoutASeries_HasNoRelated_AndAnUnknownCodeIsNotFound()
    {
        factory.Browse.GetPreviewAsync("CATN-001", Arg.Any<CancellationToken>()).Returns(Detail("CATN-001") with { SeriesRef = null });
        factory.Browse.GetRelatedAsync("CATN-001", 10, Arg.Any<CancellationToken>()).Returns(new R18DevRelatedReleases(null, null, [], 0));
        factory.Browse.GetPreviewAsync("CATX-404", Arg.Any<CancellationToken>()).Returns((R18DevMovieDetail?)null);
        await using var client = await factory.ConnectMcpAsync();

        var release = Structured(await client.CallToolAsync("get_catalog_release", new Dictionary<string, object?> { ["code"] = "CATN-001" }));
        var unknown = await client.CallToolAsync("get_catalog_release", new Dictionary<string, object?> { ["code"] = "CATX-404" });

        Assert.Empty(release.GetProperty("related").EnumerateArray());
        Assert.Equal(0, release.GetProperty("relatedTotal").GetInt32());
        Assert.True(unknown.IsError);
        Assert.Equal("Not found: The r18.dev catalog has no release CATX-404.", Text(unknown));
    }

    [Fact]
    public async Task Suggest_ListsMatchingReleases()
    {
        factory.Browse.SuggestAsync("CATG", 3, Arg.Any<CancellationToken>()).Returns([Row("CATG-001", "deleted", "/movies/CATG-001")]);

        var json = await (await factory.CreateApiClient().GetAsync("/api/v1/catalog/suggest?q=CATG&take=3")).JsonAsync();

        var item = Assert.Single(json.GetProperty("items").EnumerateArray());
        Assert.Equal("CATG-001", item.GetProperty("code").GetString());
        Assert.Equal("deleted", item.GetProperty("status").GetString());
    }

    [Fact]
    public async Task ActorMissingReleases_AreTheUntrackedOnes_NewestFirst_Paged()
    {
        int actorId = 0;
        await CatalogApiTestHelpers.SeedAsync(factory, db =>
        {
            var actor = new Actor { FirstName = "Missing", LastName = "Catalog" };
            db.Actors.Add(actor);
            db.SaveChanges();
            actorId = actor.Id;
        });
        factory.Filmography.GetFilmographyAsync(actorId, "Catalog Missing", null, Arg.Any<CancellationToken>()).Returns(new ActorFilmographyResult(true, 1,
        [
            Row("CATM-001", "got", "/movies/CATM-001", new DateOnly(2024, 1, 1)),
            Row("CATM-002", "missing", "/movies/CATM-002", new DateOnly(2022, 1, 1)),
            Row("CATM-003", "missing", "/movies/CATM-003", new DateOnly(2023, 1, 1)),
            Row("CATM-004", "missing", "/movies/CATM-004", new DateOnly(2025, 1, 1), compilation: true),
            Row("CATM-005", "deleted", "/movies/CATM-005", new DateOnly(2025, 1, 1)),
        ]));

        var all = await (await factory.CreateApiClient().GetAsync($"/api/v1/actors/{actorId}/missing-releases")).JsonAsync();
        var second = await (await factory.CreateApiClient().GetAsync($"/api/v1/actors/{actorId}/missing-releases?skip=1&take=1")).JsonAsync();

        Assert.Equal(2, all.GetProperty("total").GetInt32());
        Assert.Equal(["CATM-003", "CATM-002"], all.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("code").GetString()));
        Assert.All(all.GetProperty("items").EnumerateArray(), i => Assert.Equal("untracked", i.GetProperty("status").GetString()));
        Assert.Equal(["CATM-002"], second.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("code").GetString()));
    }

    [Fact]
    public async Task GetActorMissingReleases_ByIdOrName_AnswersAsTheRestRoute_AndRefusesNamesAsListMoviesDoes()
    {
        int actorId = 0;
        await CatalogApiTestHelpers.SeedAsync(factory, db =>
        {
            var actor = new Actor { FirstName = "Vantell", LastName = "Catalog", Aliases = { new ActorAlias { Name = "Catvan" } } };
            db.Actors.AddRange(actor, new Actor { FirstName = "Twin One", LastName = "Cattwin" }, new Actor { FirstName = "Twin Two", LastName = "Cattwin" }, new Actor { FirstName = "Nothing", LastName = "Catempty" });
            db.SaveChanges();
            actorId = actor.Id;
        });
        factory.Filmography.GetFilmographyAsync(default, default!, default, default).ReturnsForAnyArgs(new ActorFilmographyResult(true, 0, []));
        factory.Filmography.GetFilmographyAsync(actorId, "Catalog Vantell", null, Arg.Any<CancellationToken>()).Returns(new ActorFilmographyResult(true, 1,
            [Row("CATV-001", "missing", "/movies/CATV-001", new DateOnly(2022, 1, 1)), Row("CATV-002", "missing", "/movies/CATV-002", new DateOnly(2023, 1, 1))]));
        await using var client = await factory.ConnectMcpAsync();
        async Task<CallToolResult> CallAsync(string tool, params (string Name, object? Value)[] args) => await client.CallToolAsync(tool, args.ToDictionary(a => a.Name, a => a.Value));
        Task<CallToolResult> MissingAsync(params (string Name, object? Value)[] args) => CallAsync("get_actor_missing_releases", args);

        var rest = await (await factory.CreateApiClient().GetAsync($"/api/v1/actors/{actorId}/missing-releases?take=25")).JsonAsync();

        Assert.Equal(["CATV-002", "CATV-001"], rest.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("code").GetString()));
        Assert.True(JsonElement.DeepEquals(rest, Structured(await MissingAsync(("actorId", actorId)))));
        Assert.True(JsonElement.DeepEquals(rest, Structured(await MissingAsync(("actorId", actorId), ("actorName", " ")))));
        foreach (var name in new[] { " catalog vantell ", "Catvan", "Vantell" })
        {
            Assert.True(JsonElement.DeepEquals(rest, Structured(await MissingAsync(("actorName", name)))), name);
        }
        var second = Structured(await MissingAsync(("actorName", "Catvan"), ("skip", 1), ("take", 1)));
        Assert.Equal("CATV-001", Assert.Single(second.GetProperty("items").EnumerateArray()).GetProperty("code").GetString());
        Assert.StartsWith("0 of 0 missing releases (from 0). The actor is Catempty Nothing (id ", Text(await MissingAsync(("actorName", "Catempty Nothing"))));
        Assert.Equal($"2 of 2 missing releases (from 0). The actor is Catalog Vantell (id {actorId}).", Text(await MissingAsync(("actorName", "Catvan"))));
        Assert.Equal("2 of 2 missing releases (from 0).", Text(await MissingAsync(("actorId", actorId))));

        foreach (var name in new[] { "Cattwin", "Catnobody" })
        {
            var refused = await MissingAsync(("actorName", name));
            Assert.True(refused.IsError);
            Assert.Equal(Text(await CallAsync("list_movies", ("actorName", name))), Text(refused));
        }
        Assert.Contains("matches several actors", Text(await MissingAsync(("actorName", "Cattwin"))), StringComparison.Ordinal);
        Assert.Equal(Text(await CallAsync("list_movies", ("actorId", actorId), ("actorName", "Catvan"))), Text(await MissingAsync(("actorId", actorId), ("actorName", "Catvan"))));
        Assert.Equal("Invalid arguments: Send either actorId or actorName, not both.", Text(await MissingAsync(("actorId", actorId), ("actorName", "Catvan"))));
        Assert.Equal("Invalid arguments: Send actorId or actorName.", Text(await MissingAsync()));
        Assert.Equal("Invalid arguments: Send actorId or actorName.", Text(await MissingAsync(("actorName", ""))));
        Assert.Equal("Not found: No actor has the id 987654.", Text(await MissingAsync(("actorId", 987654))));
    }
}

/// <summary>The catalog routes on the real app, which has no r18.dev dump: each answers 503. And /discover, which needs
/// no dump.</summary>
public sealed class CatalogUnavailableApiTests(ApiAppFactory factory) : IClassFixture<ApiAppFactory>
{
    [Theory]
    [InlineData("/api/v1/catalog/releases")]
    [InlineData("/api/v1/catalog/releases/ABP-001")]
    [InlineData("/api/v1/catalog/releases/ABP-001/related")]
    [InlineData("/api/v1/catalog/suggest?q=ABP")]
    public async Task CatalogRoutes_WithoutTheDump_Are503(string url)
    {
        await (await factory.CreateApiClient().GetAsync(url)).ProblemAsync(HttpStatusCode.ServiceUnavailable);
    }

    [Fact]
    public async Task Discover_ListsNewCandidates_AsOnePagedList_FilteredByStudio()
    {
        int yuaId = 0, newId = 0, dismissedId = 0;
        await CatalogApiTestHelpers.SeedAsync(factory, db =>
        {
            var yua = new Actor { FirstName = "Yua", LastName = "Discover" };
            db.Actors.Add(yua);
            var fresh = new DiscoveredMovieCandidate
            {
                Code = "DISC-001",
                Title = "Discovered",
                Studio = "DiscStudio ONE",
                SourceName = "DiscOne",
                CoverImageUrl = "https://studio.example/cover.jpg",
                GalleryImageUrls = ["https://studio.example/1.jpg", "https://studio.example/2.jpg"],
                ActressNames = ["Discover Yua", "Nobody Known"],
                ReleaseDate = new DateTime(2026, 12, 1),
                FirstSeenAt = new DateTime(2026, 12, 2, 10, 0, 0),
            };
            db.DiscoveredMovieCandidates.Add(fresh);
            db.DiscoveredMovieCandidates.Add(new DiscoveredMovieCandidate
            {
                Code = "DISC-003",
                Title = "Older",
                Studio = "DiscStudio ONE",
                SourceName = "DiscOne",
                ReleaseDate = new DateTime(2026, 11, 1),
            });
            var dismissed = new DiscoveredMovieCandidate
            {
                Code = "DISC-002",
                Title = "Dismissed",
                Studio = "DiscStudio ONE",
                SourceName = "DiscOne",
                Status = DiscoveredMovieStatus.Dismissed,
            };
            db.DiscoveredMovieCandidates.Add(dismissed);
            db.SaveChanges();
            yuaId = yua.Id;
            newId = fresh.Id;
            dismissedId = dismissed.Id;
        });
        var client = factory.CreateApiClient();

        var byStudio = await (await client.GetAsync("/api/v1/discover?studio=discstudio%20one")).JsonAsync();
        var bySource = await (await client.GetAsync("/api/v1/discover?studio=DISCONE&skip=1&take=1")).JsonAsync();
        var all = await (await client.GetAsync("/api/v1/discover")).JsonAsync();

        Assert.Equal(2, byStudio.GetProperty("total").GetInt32());
        Assert.Equal(["DISC-001", "DISC-003"], byStudio.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("code").GetString()));
        var candidate = byStudio.GetProperty("items")[0];
        Assert.Equal(newId, candidate.GetProperty("id").GetInt32());
        Assert.Equal("DiscStudio ONE", candidate.GetProperty("studio").GetString());
        Assert.Equal("2026-12-01", candidate.GetProperty("releaseDate").GetString());
        Assert.Equal("https://studio.example/cover.jpg", candidate.GetProperty("coverUrl").GetString());
        Assert.Equal("/movies/DISC-001", candidate.GetProperty("webUrl").GetString());
        Assert.False(candidate.TryGetProperty("galleryUrls", out _));
        var actresses = candidate.GetProperty("actresses").EnumerateArray().ToList();
        Assert.Equal("Discover Yua", actresses[0].GetProperty("name").GetString());
        Assert.Equal(yuaId, actresses[0].GetProperty("actorId").GetInt32());
        Assert.Equal(JsonValueKind.Null, actresses[1].GetProperty("actorId").ValueKind);
        Assert.Equal(["DISC-003"], bySource.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("code").GetString()));
        Assert.Equal(2, bySource.GetProperty("total").GetInt32());
        Assert.DoesNotContain(all.GetProperty("items").EnumerateArray(), i => i.GetProperty("code").GetString() == "DISC-002");
    }

    [Fact]
    public async Task Discover_BadPaging_Is400()
    {
        await (await factory.CreateApiClient().GetAsync("/api/v1/discover?take=501")).ProblemAsync(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task DiscoverCandidate_HasTheGalleryAndStatus_WhateverTheStatus_And404ForAnUnknownId()
    {
        int actorId = 0, candidateId = 0;
        await CatalogApiTestHelpers.SeedAsync(factory, db =>
        {
            var actor = new Actor { FirstName = "Mei", LastName = "Discread" };
            db.Actors.Add(actor);
            var candidate = new DiscoveredMovieCandidate
            {
                Code = "DISCREAD-1",
                Title = "Read",
                Studio = "DiscStudio READ",
                SourceName = "DiscRead",
                GalleryImageUrls = ["https://studio.example/a.jpg"],
                ActressNames = ["Discread Mei"],
                FirstSeenAt = new DateTime(2026, 12, 2, 10, 0, 0),
                Status = DiscoveredMovieStatus.Dismissed,
            };
            db.DiscoveredMovieCandidates.Add(candidate);
            db.SaveChanges();
            actorId = actor.Id;
            candidateId = candidate.Id;
        });
        var client = factory.CreateApiClient();

        var json = await (await client.GetAsync($"/api/v1/discover/{candidateId}")).JsonAsync();

        Assert.Equal("DISCREAD-1", json.GetProperty("code").GetString());
        Assert.Equal("dismissed", json.GetProperty("status").GetString());
        Assert.Equal(["https://studio.example/a.jpg"], json.GetProperty("galleryUrls").EnumerateArray().Select(u => u.GetString()));
        Assert.EndsWith("Z", json.GetProperty("firstSeenAt").GetString());
        var actress = Assert.Single(json.GetProperty("actresses").EnumerateArray());
        Assert.Equal(actorId, actress.GetProperty("actorId").GetInt32());
        Assert.Equal("/actors/Discread%20Mei", actress.GetProperty("actorWebUrl").GetString());
        await (await client.GetAsync("/api/v1/discover/987654")).ProblemAsync(HttpStatusCode.NotFound);
    }
}
