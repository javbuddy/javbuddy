using System.Net;
using Javbuddy.Models;
using Javbuddy.Services.Prowlarr;
using Javbuddy.Tests.TestSupport;
using NSubstitute;

namespace Javbuddy.Tests.Services.Prowlarr;

public class ProwlarrClientTests
{
    [Fact]
    public async Task TestConnectionAsync_ReturnsSuccess_WithVersion()
    {
        using var factory = new TestDbContextFactory();
        await factory.AddAsync(new ProwlarrSettings { BaseUrl = "http://localhost:9696", ApiKey = "testkey" });

        var handler = new FakeHttpMessageHandler((req, _) =>
        {
            Assert.Equal("http://localhost:9696/api/v1/system/status", req.RequestUri?.ToString());
            Assert.Equal("testkey", req.Headers.GetValues("X-Api-Key").FirstOrDefault());
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("{\"version\":\"1.24.3.4754\",\"appName\":\"Prowlarr\"}")
            });
        });

        var client = new ProwlarrClient(new FakeHttpClientFactory(handler), factory, TestConfig.Empty, TimeProvider.System);
        var result = await client.TestConnectionAsync();

        Assert.True(result.Success);
        Assert.Equal("Connected successfully.", result.Message);
        Assert.Equal("1.24.3.4754", result.Version);
    }

    [Theory]
    [InlineData("[1,2]")]
    [InlineData("{}")]
    public async Task TestConnectionAsync_ReturnsSuccess_WhenThePayloadHasNoVersion(string body)
    {
        using var factory = new TestDbContextFactory();
        await factory.AddAsync(new ProwlarrSettings { BaseUrl = "http://localhost:9696", ApiKey = "testkey" });

        var handler = FakeHttpMessageHandler.ReturningStatus(HttpStatusCode.OK, body);
        var client = new ProwlarrClient(new FakeHttpClientFactory(handler), factory, TestConfig.Empty, TimeProvider.System);
        var result = await client.TestConnectionAsync();

        Assert.True(result.Success);
        Assert.Equal("Connected successfully.", result.Message);
        Assert.Null(result.Version);
    }

    [Fact]
    public async Task TestConnectionAsync_ReturnsFailure_WhenBodyIsNotJson()
    {
        using var factory = new TestDbContextFactory();
        await factory.AddAsync(new ProwlarrSettings { BaseUrl = "http://localhost:9696", ApiKey = "testkey" });

        var handler = new FakeHttpMessageHandler((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("<html>login</html>", System.Text.Encoding.UTF8, "text/html")
        }));
        var client = new ProwlarrClient(new FakeHttpClientFactory(handler), factory, TestConfig.Empty, TimeProvider.System);
        var result = await client.TestConnectionAsync();

        Assert.False(result.Success);
        Assert.Contains("Unexpected response", result.Message);
    }

    [Fact]
    public async Task TestConnectionAsync_ReturnsFailure_WhenUnauthorized()
    {
        using var factory = new TestDbContextFactory();
        await factory.AddAsync(new ProwlarrSettings { BaseUrl = "http://localhost:9696", ApiKey = "badkey" });

        var handler = FakeHttpMessageHandler.ReturningStatus(HttpStatusCode.Unauthorized);
        var client = new ProwlarrClient(new FakeHttpClientFactory(handler), factory, TestConfig.Empty, TimeProvider.System);
        var result = await client.TestConnectionAsync();

        Assert.False(result.Success);
        Assert.Equal("Reached the server, but the API key was rejected.", result.Message);
        Assert.Null(result.Version);
    }

    [Fact]
    public async Task TestConnectionAsync_ReturnsFailure_WhenNotConfigured()
    {
        using var factory = new TestDbContextFactory();
        var client = new ProwlarrClient(new FakeHttpClientFactory(FakeHttpMessageHandler.ReturningStatus(HttpStatusCode.OK)), factory, TestConfig.Empty, TimeProvider.System);
        var result = await client.TestConnectionAsync();

        Assert.False(result.Success);
        Assert.Equal("Set a base URL and API key first.", result.Message);
        Assert.Null(result.Version);
    }

    [Fact]
    public async Task TestConnectionAsync_ReturnsFailure_WhenServerReturns500()
    {
        using var factory = new TestDbContextFactory();
        await factory.AddAsync(new ProwlarrSettings { BaseUrl = "http://localhost:9696", ApiKey = "testkey" });

        var handler = FakeHttpMessageHandler.ReturningStatus(HttpStatusCode.InternalServerError, "{\"message\":\"Crash\"}");
        var client = new ProwlarrClient(new FakeHttpClientFactory(handler), factory, TestConfig.Empty, TimeProvider.System);
        var result = await client.TestConnectionAsync();

        Assert.False(result.Success);
        Assert.Equal("Server returned 500: Crash", result.Message);
        Assert.Null(result.Version);
    }

    private static async Task<(ProwlarrClient Client, TestDbContextFactory Factory)> CreateClientAsync(Func<HttpRequestMessage, HttpResponseMessage> respond)
    {
        var factory = new TestDbContextFactory();
        await factory.AddAsync(new ProwlarrSettings { BaseUrl = "http://localhost:9696", ApiKey = "testkey" });

        var handler = new FakeHttpMessageHandler((req, _) => Task.FromResult(respond(req)));
        return (new ProwlarrClient(new FakeHttpClientFactory(handler), factory, TestConfig.Empty, TimeProvider.System), factory);
    }

    private static HttpResponseMessage Json(string body) => new(HttpStatusCode.OK) { Content = new StringContent(body) };

    [Fact]
    public async Task GetDisabledIndexersAsync_ReportsManuallyDisabledAndTemporarilyBlocked()
    {
        var future = DateTime.UtcNow.AddHours(2).ToString("o");
        var past = DateTime.UtcNow.AddHours(-2).ToString("o");
        var (client, factory) = await CreateClientAsync(req => req.RequestUri!.AbsolutePath switch
        {
            "/api/v1/indexer" => Json("""
                [{"id":1,"name":"Alpha","enable":true},{"id":2,"name":"Beta","enable":false},
                 {"id":3,"name":"Gamma","enable":true},{"id":4,"name":"Delta","enable":true}]
                """),
            "/api/v1/indexerstatus" => Json($$"""
                [{"indexerId":3,"disabledTill":"{{future}}"},{"indexerId":4,"disabledTill":"{{past}}"},{"indexerId":1}]
                """),
            _ => new HttpResponseMessage(HttpStatusCode.NotFound)
        });
        using var _ = factory;

        var result = await client.GetDisabledIndexersAsync();

        Assert.Collection(result,
            beta => { Assert.Equal("Beta", beta.Name); Assert.Null(beta.DisabledTill); Assert.Equal("disabled in Prowlarr", beta.Reason); },
            gamma => { Assert.Equal("Gamma", gamma.Name); Assert.NotNull(gamma.DisabledTill); Assert.Contains("repeated failures", gamma.Reason); });
    }

    [Fact]
    public async Task SearchAsync_LeavesOutUsenet_ButKeepsAReleaseWithoutAProtocol()
    {
        var (client, factory) = await CreateClientAsync(_ => Json("""[{"title":"A","protocol":"torrent"},{"title":"B","protocol":"Usenet"},{"title":"C"}]"""));
        using var _ = factory;

        Assert.Equal(["A", "C"], (await client.SearchAsync("ABCD-123")).Releases!.Select(r => r.Title));
    }

    [Fact]
    public async Task SearchAsync_SendsTheQueryAndKey_AndReadsTheReleases()
    {
        HttpRequestMessage? request = null;
        var (client, factory) = await CreateClientAsync(req =>
        {
            request = req;
            // The fields of Prowlarr's ReleaseResource; it leaves out a null one.
            return Json("""
                [{"guid":"https://indexer.test/1","age":3,"ageHours":72.5,"ageMinutes":4350.1,"size":5368709120,"grabs":7,"indexerId":2,"indexer":"Alpha","title":"ABCD-123 Demo",
                "sortTitle":"abcd 123 demo","imdbId":0,"tmdbId":0,"tvdbId":0,"tvMazeId":0,"publishDate":"2026-01-02T03:04:05Z","downloadUrl":"http://localhost:9696/2/download?apikey=k&link=d",
                "infoUrl":"https://indexer.test/1","indexerFlags":["freeleech"],"categories":[{"id":6000,"name":"XXX","subCategories":[]}],"magnetUrl":"http://localhost:9696/2/download?apikey=k&link=m",
                "infoHash":"ABC","seeders":5,"leechers":1,"protocol":"torrent","fileName":"ABCD-123 Demo.torrent"}]
                """);
        });
        using var _ = factory;

        var result = await client.SearchAsync("ABCD-123 & more");

        Assert.Equal((HttpMethod.Get, "http://localhost:9696/api/v1/search?query=ABCD-123%20%26%20more&type=search"), (request!.Method, request.RequestUri!.AbsoluteUri));
        Assert.Equal("testkey", Assert.Single(request.Headers.GetValues("X-Api-Key")));
        Assert.True(result.Success, result.ErrorMessage);
        var release = Assert.Single(result.Releases!);
        Assert.Equal(("ABCD-123 Demo", "Alpha", 2, 5368709120L, 5, 1, 7), (release.Title, release.Indexer, release.IndexerId, release.Size, release.Seeders, release.Leechers, release.Grabs));
        Assert.Equal(("http://localhost:9696/2/download?apikey=k&link=d", "http://localhost:9696/2/download?apikey=k&link=m"), (release.DownloadUrl, release.MagnetUrl));
        Assert.Equal(("https://indexer.test/1", "https://indexer.test/1", 3, new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc)), (release.Guid, release.InfoUrl, release.Age, release.PublishDate));
    }

    [Theory]
    [InlineData(HttpStatusCode.BadRequest, """{"message":"Search failed due to all selected indexers being unavailable","description":"at Demo"}""", "Prowlarr returned 400: Search failed due to all selected indexers being unavailable")]
    [InlineData(HttpStatusCode.Unauthorized, "", "Prowlarr returned 401: Unauthorized")]
    [InlineData(HttpStatusCode.OK, "<html>login</html>", "Unexpected response from Prowlarr.")]
    public async Task SearchAsync_Fails_SaysWhy(HttpStatusCode status, string body, string expected)
    {
        var (client, factory) = await CreateClientAsync(_ => new HttpResponseMessage(status) { Content = new StringContent(body) });
        using var _ = factory;

        Assert.Equal(new ProwlarrSearchResult(false, null, expected), await client.SearchAsync("ABCD-123"));
    }

    [Theory]
    [InlineData(true, "Could not reach Prowlarr: Connection refused")]
    [InlineData(false, "Prowlarr is not configured. Set a base URL and API key in Settings.")]
    public async Task SearchAsync_UnreachableOrNotConfigured_SaysSo(bool configured, string expected)
    {
        using var factory = new TestDbContextFactory();
        if (configured) await factory.AddAsync(new ProwlarrSettings { BaseUrl = "http://localhost:9696", ApiKey = "testkey" });
        var client = new ProwlarrClient(new FakeHttpClientFactory(FakeHttpMessageHandler.Throwing(new HttpRequestException("Connection refused"))), factory, TestConfig.Empty, TimeProvider.System);

        Assert.Equal(new ProwlarrSearchResult(false, null, expected), await client.SearchAsync("ABCD-123"));
    }

    [Fact]
    public async Task SearchAsync_WaitsLongerThanHttpClientsOwnLimit()
    {
        using var factory = new TestDbContextFactory();
        await factory.AddAsync(new ProwlarrSettings { BaseUrl = "http://localhost:9696", ApiKey = "testkey" });
        var handler = new FakeHttpMessageHandler(async (_, ct) =>
        {
            await Task.Delay(TimeSpan.FromMilliseconds(500), ct);
            return Json("""[{"title":"A","protocol":"torrent"}]""");
        });
        // Stands in for the default 100 seconds.
        using var http = new HttpClient(handler) { Timeout = TimeSpan.FromMilliseconds(50) };
        var clients = Substitute.For<IHttpClientFactory>();
        clients.CreateClient(Arg.Any<string>()).Returns(http);

        var result = await new ProwlarrClient(clients, factory, TestConfig.Empty, TimeProvider.System).SearchAsync("ABCD-123");

        Assert.True(result.Success, result.ErrorMessage);
        Assert.Equal(TimeSpan.FromMinutes(2), ProwlarrClient.SearchTimeout);
    }

    [Fact]
    public async Task GetTorrentIndexersAsync_NamesAllButTheUsenetOnes_AndNoneWhenProwlarrFails()
    {
        var up = true;
        var (client, factory) = await CreateClientAsync(req => up && req.RequestUri!.AbsolutePath == "/api/v1/indexer"
            ? Json("""[{"id":1,"name":"Beta","enable":true,"protocol":"torrent"},{"id":2,"name":"alpha","enable":false,"protocol":"torrent"},{"id":3,"name":"News","enable":true,"protocol":"usenet"}]""")
            : new HttpResponseMessage(HttpStatusCode.InternalServerError));
        using var _ = factory;

        Assert.Equal(["alpha", "Beta"], await client.GetTorrentIndexersAsync());

        up = false;
        Assert.Empty(await client.GetTorrentIndexersAsync());
    }

    [Fact]
    public async Task GetDisabledIndexersAsync_StatusEndpointFails_StillReportsManuallyDisabled()
    {
        var (client, factory) = await CreateClientAsync(req => req.RequestUri!.AbsolutePath == "/api/v1/indexer"
            ? Json("""[{"id":2,"name":"Beta","enable":false}]""")
            : new HttpResponseMessage(HttpStatusCode.InternalServerError));
        using var _ = factory;

        var result = await client.GetDisabledIndexersAsync();

        Assert.Equal("Beta", Assert.Single(result).Name);
    }

    [Fact]
    public async Task GetDisabledIndexersAsync_ServerError_ReturnsEmpty()
    {
        var (client, factory) = await CreateClientAsync(_ => new HttpResponseMessage(HttpStatusCode.InternalServerError));
        using var _ = factory;

        Assert.Empty(await client.GetDisabledIndexersAsync());
    }

    [Fact]
    public async Task GetDisabledIndexersAsync_NotConfigured_ReturnsEmpty()
    {
        using var factory = new TestDbContextFactory();
        var client = new ProwlarrClient(new FakeHttpClientFactory(FakeHttpMessageHandler.ReturningStatus(HttpStatusCode.OK)), factory, TestConfig.Empty, TimeProvider.System);

        Assert.Empty(await client.GetDisabledIndexersAsync());
    }

    [Theory]
    [InlineData("192.168.1.5:9696")]
    [InlineData("localhost:9696")]
    public async Task TestConnectionAsync_ReportsAnInvalidBaseUrl_InsteadOfThrowing(string baseUrl)
    {
        using var factory = new TestDbContextFactory();
        await factory.AddAsync(new ProwlarrSettings { BaseUrl = baseUrl, ApiKey = "testkey" });

        var handler = FakeHttpMessageHandler.ReturningStatus(HttpStatusCode.OK, "{}");
        var client = new ProwlarrClient(new FakeHttpClientFactory(handler), factory, TestConfig.Empty, TimeProvider.System);

        var result = await client.TestConnectionAsync();

        Assert.False(result.Success);
        Assert.Contains("Invalid base URL for Prowlarr", result.Message);
    }

    [Theory]
    [InlineData("""[{"id":1,"enable":true,"protocol":"torrent"}]""", true)]
    [InlineData("""[{"id":1,"enable":false,"protocol":"torrent"},{"id":2,"enable":true,"protocol":"usenet"},{"id":3,"enable":true,"protocol":"torrent"}]""", false)]
    [InlineData("[]", false)]
    public async Task HasSearchableIndexerAsync_NeedsATorrentIndexerThatIsNotSkipped(string indexers, bool expected)
    {
        var (client, factory) = await CreateClientAsync(req => Json(req.RequestUri!.AbsolutePath == "/api/v1/indexer"
            ? indexers
            : $$"""[{"indexerId":3,"disabledTill":"{{DateTime.UtcNow.AddHours(2):o}}"}]"""));
        using var _ = factory;

        Assert.Equal(expected, await client.HasSearchableIndexerAsync([]));
    }

    [Theory]
    [InlineData("alpha", true)]
    [InlineData("Blocked", false)]
    [InlineData("Gone", false)]
    public async Task HasSearchableIndexerAsync_OnlyCountsTheNamedOnes(string name, bool expected)
    {
        var (client, factory) = await CreateClientAsync(req => Json(req.RequestUri!.AbsolutePath == "/api/v1/indexer"
            ? """[{"id":1,"name":"Alpha","enable":true},{"id":3,"name":"Blocked","enable":true}]"""
            : $$"""[{"indexerId":3,"disabledTill":"{{DateTime.UtcNow.AddHours(2):o}}"}]"""));
        using var _ = factory;

        Assert.Equal(expected, await client.HasSearchableIndexerAsync([name]));
    }

    private const string ThreeIndexers = """
        [{"id":1,"name":"Alpha","enable":true,"protocol":"torrent"},{"id":2,"name":"Beta","enable":true,"protocol":"torrent"},
         {"id":3,"name":"Gamma","enable":true,"protocol":"torrent"},{"id":4,"name":"News","enable":true,"protocol":"usenet"}]
        """;

    [Fact]
    public async Task SearchAsync_WithChosenIndexers_SendsTheirIds()
    {
        string? query = null;
        var (client, factory) = await CreateClientAsync(req =>
        {
            if (req.RequestUri!.AbsolutePath == "/api/v1/indexer") return Json(ThreeIndexers);
            query = req.RequestUri.Query;
            return Json("[]");
        });
        using var _ = factory;

        Assert.True((await client.SearchAsync("ABCD-123", ["gamma", "Alpha", "News", "Gone"])).Success);

        Assert.Equal("?query=ABCD-123&type=search&indexerIds=1&indexerIds=3", query);
    }

    [Theory]
    [InlineData(true, "none of the indexers chosen")]
    [InlineData(false, "indexers could not be read")]
    public async Task SearchAsync_WithoutAChosenIndexerToAsk_Fails_InsteadOfSearchingAll(bool listed, string expected)
    {
        var (client, factory) = await CreateClientAsync(req =>
        {
            Assert.Equal("/api/v1/indexer", req.RequestUri!.AbsolutePath);
            return listed ? Json(ThreeIndexers) : new HttpResponseMessage(HttpStatusCode.InternalServerError);
        });
        using var _ = factory;

        var result = await client.SearchAsync("ABCD-123", ["Gone"]);

        Assert.False(result.Success);
        Assert.Contains(expected, result.ErrorMessage);
    }

    [Theory]
    [InlineData("Search failed due to all selected indexers being unavailable", true)]
    [InlineData("Something else", false)]
    public async Task SearchAsync_EveryChosenIndexerSkipped_IsNoFailure(string message, bool success)
    {
        var (client, factory) = await CreateClientAsync(req => req.RequestUri!.AbsolutePath == "/api/v1/indexer"
            ? Json(ThreeIndexers)
            : new HttpResponseMessage(HttpStatusCode.BadRequest) { Content = new StringContent($$"""{"message":"{{message}}"}""") });
        using var _ = factory;

        var result = await client.SearchAsync("ABCD-123", ["Alpha"]);

        Assert.Equal((success, !success), (result.Success, result.AnyIndexerSearched));
    }

    [Fact]
    public async Task HasSearchableIndexerAsync_WhenProwlarrFails_IsUnknown()
    {
        var (client, factory) = await CreateClientAsync(_ => new HttpResponseMessage(HttpStatusCode.InternalServerError));
        using var _ = factory;

        Assert.Null(await client.HasSearchableIndexerAsync([]));
    }
}
