using System.Text.Json;
using Javbuddy.Models;
using Javbuddy.Services.Movies;
using Javbuddy.Services.R18Dev;
using Javbuddy.Startup;
using Javbuddy.Tests.TestSupport;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol.Client;
using NSubstitute;

namespace Javbuddy.Tests.Startup;

/// <summary>Every route and MCP tool that says where the library stands on a code gives the same status for it
/// (finding API-12), while <c>/movies</c> keeps to wanted and got. The catalog's rows are faked, but classified against
/// the app's own database as the browse service does.</summary>
public sealed class CatalogStatusApiTests(FakeCatalogApiAppFactory factory) : IClassFixture<FakeCatalogApiAppFactory>
{
    /// <summary>The release codes the catalog lists, with the status each must have everywhere. All but the untracked
    /// one are in the library (or its delete history) under the unpadded code.</summary>
    private static readonly (string Code, string Expected)[] Releases =
    [
        ("CSTA-001", "wanted"),
        ("CSTA-002", "downloading"),
        ("CSTA-003", "wanted"), // removed from the queue
        ("CSTA-004", "wanted"), // sorted, but not found in the library yet
        ("CSTA-005", "got"), // sorted, and in the library
        ("CSTA-006", "got"), // in the library, while another torrent of it downloads
        ("CSTA-007", "wanted"), // its torrent failed
        ("CSTA-008", "deleted"),
        ("CSTA-009", "untracked"),
    ];

    private static R18DevMovieDetail Detail(string code) => new(
        code, "Title", null, null, null, null, null, null, null, null, null, null, [], [], null, []);

    private async Task SeedAsync()
    {
        await CatalogApiTestHelpers.SeedAsync(factory, db =>
        {
            void Add(int number, MovieStatus status, TorrentDownload? torrent = null)
            {
                var movie = new Movie { Code = $"CSTA-{number}", Status = status };
                db.Movies.Add(movie);
                if (torrent is null) return;
                (torrent.Movie, torrent.MovieCode) = (movie, movie.Code);
                db.TorrentDownloads.Add(torrent);
            }

            if (db.Movies.Any(m => m.Code == "CSTA-1")) return;
            var now = DateTime.UtcNow;
            Add(1, MovieStatus.Missing);
            Add(2, MovieStatus.Missing, new TorrentDownload { Status = TorrentDownloadStatus.Downloading });
            Add(3, MovieStatus.Missing, new TorrentDownload { Status = TorrentDownloadStatus.Downloading, RemovedFromClientAt = now });
            Add(4, MovieStatus.Missing, new TorrentDownload { Status = TorrentDownloadStatus.Completed, SortedAt = now });
            Add(5, MovieStatus.Got, new TorrentDownload { Status = TorrentDownloadStatus.Completed, SortedAt = now });
            Add(6, MovieStatus.Got, new TorrentDownload { Status = TorrentDownloadStatus.Downloading });
            Add(7, MovieStatus.Missing, new TorrentDownload { Status = TorrentDownloadStatus.Error });
            db.DeletedMovies.Add(new DeletedMovie { Code = "CSTA-8", NormalizedCode = "CSTA8", CanonicalKey = CodeNormalization.GetCanonicalKey("CSTA-8") });
        });

        var library = await factory.Services.GetRequiredService<R18DevLibrarySnapshotCache>().GetAsync();
        var rows = library.Classify(Releases.Select(r => new R18DevFilmographyEntry(r.Code, "Title", null, null, null)));
        factory.Browse.GetStateAsync(default).ReturnsForAnyArgs(new R18DevCatalogState(true, R18DevCatalogAvailability.Ready));
        factory.Browse.CountAsync(default!, default).ReturnsForAnyArgs(new R18DevCatalogCounts(rows.Count, 1, 5, 2));
        factory.Browse.BrowseRangeAsync(default!, default, default, default).ReturnsForAnyArgs(new R18DevReleaseBrowseResult(true, R18DevCatalogAvailability.Ready, rows));
        factory.Browse.GetRelatedAsync(default!, default, default).ReturnsForAnyArgs(new R18DevRelatedReleases(new R18DevCatalogRef(1, "Series"), null, rows, rows.Count));
        factory.Browse.SuggestAsync(default!, default, default).ReturnsForAnyArgs(rows);
        factory.Browse.GetPreviewAsync(default!, default).ReturnsForAnyArgs(call => Detail(call.Arg<string>()));
    }

    private static List<(string?, string?)> Statuses(JsonElement items) =>
        [.. items.EnumerateArray().Select(i => (i.GetProperty("code").GetString(), i.GetProperty("status").GetString()))];

    private static List<(string?, string?)> Expected() => [.. Releases.Select(r => ((string?)r.Code, (string?)r.Expected))];

    [Fact]
    public async Task EveryRoute_GivesTheSameStatusForACode()
    {
        await SeedAsync();
        var client = CatalogApiTestHelpers.Client(factory);
        async Task<JsonElement> GetAsync(string url) => await CatalogApiTestHelpers.JsonAsync(await client.GetAsync(url));

        var statuses = await CatalogApiTestHelpers.JsonAsync(
            await client.PostAsJsonAsync("/api/v1/movies/status", new { codes = Releases.Select(r => r.Code) }));

        Assert.Equal(Expected(), Statuses(statuses.GetProperty("items")));
        Assert.Equal(Expected(), Statuses((await GetAsync("/api/v1/catalog/releases")).GetProperty("items")));
        Assert.Equal(Expected(), Statuses((await GetAsync("/api/v1/catalog/releases/CSTA-001/related")).GetProperty("items")));
        Assert.Equal(Expected(), Statuses(await GetAsync("/api/v1/catalog/suggest?q=CSTA")));
        foreach (var (code, expected) in Releases)
        {
            Assert.Equal((code, expected), (code, (await GetAsync($"/api/v1/catalog/releases/{code}")).GetProperty("status").GetString()));
            Assert.Equal((code, expected), (code, (await GetAsync($"/api/v1/parse?title={code}.mp4")).GetProperty("status").GetString()));
        }
    }

    [Fact]
    public async Task EveryMcpTool_GivesTheSameStatusForACode()
    {
        await SeedAsync();
        await using var client = await McpClient.CreateAsync(new HttpClientTransport(
            new HttpClientTransportOptions
            {
                Endpoint = new Uri(factory.Server.BaseAddress, McpEndpoints.Route),
                TransportMode = HttpTransportMode.StreamableHttp,
                AdditionalHeaders = new Dictionary<string, string> { ["X-Api-Key"] = ApiAppFactory.Key },
            },
            factory.CreateClient(),
            loggerFactory: null,
            ownsHttpClient: true));
        async Task<JsonElement> CallAsync(string tool, Dictionary<string, object?> args)
        {
            var result = await client.CallToolAsync(tool, args);
            Assert.True(result.IsError is not true, tool);
            return Assert.IsType<JsonElement>(result.StructuredContent);
        }

        Assert.Equal(Expected(), Statuses((await CallAsync("check_codes", new() { ["codes"] = Releases.Select(r => r.Code).ToArray() })).GetProperty("items")));
        Assert.Equal(Expected(), Statuses((await CallAsync("browse_catalog", [])).GetProperty("items")));
        foreach (var (code, expected) in Releases)
        {
            Assert.Equal((code, expected), (code, (await CallAsync("get_catalog_release", new() { ["code"] = code })).GetProperty("status").GetString()));
        }
    }

    [Fact]
    public async Task Movies_StayWantedWhileTheyDownload()
    {
        await SeedAsync();

        var movie = await CatalogApiTestHelpers.JsonAsync(await CatalogApiTestHelpers.Client(factory).GetAsync("/api/v1/movies/by-code/CSTA-002"));

        Assert.Equal("CSTA-2", movie.GetProperty("code").GetString());
        Assert.Equal("wanted", movie.GetProperty("status").GetString());
    }

    /// <summary>A client that filters on wanted and gets downloading finds out why in the reference, and the two
    /// meanings of a status are separate schemas.</summary>
    [Fact]
    public async Task OpenApiDocument_ExplainsTheFilter_AndKeepsTheTwoStatusesApart()
    {
        var document = await CatalogApiTestHelpers.JsonAsync(await factory.CreateClient().GetAsync("/api/v1/openapi.json"));

        var browse = document.GetProperty("paths").GetProperty("/api/v1/catalog/releases").GetProperty("get");
        Assert.Contains("say wanted or downloading", browse.GetProperty("description").GetString());
        var schemas = document.GetProperty("components").GetProperty("schemas");
        string? StatusSchema(string type) => schemas.GetProperty(type).GetProperty("properties").GetProperty("status").GetProperty("$ref").GetString();
        Assert.All(["CodeStatus", "ParseResult", "CatalogRelease", "CatalogReleaseDetail"], type => Assert.Equal("#/components/schemas/CodeLibraryStatus", StatusSchema(type)));
        Assert.All(["MovieSummary", "MovieDetail"], type => Assert.Equal("#/components/schemas/ApiMovieStatus", StatusSchema(type)));
    }
}
