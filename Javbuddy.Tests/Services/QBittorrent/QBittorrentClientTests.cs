using System.Net;
using Javbuddy.Models;
using Javbuddy.Services.Common;
using Javbuddy.Services.QBittorrent;
using Javbuddy.Tests.TestSupport;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Javbuddy.Tests.Services.QBittorrent;

public class QBittorrentClientTests
{
    private const string ApiKey = "qbt_0123456789abcdefghijklmnopqrstuv";

    private static async Task<TestDbContextFactory> SeededFactoryAsync(string? apiKey = ApiKey, string? category = null)
    {
        var factory = new TestDbContextFactory();
        await using var db = await factory.CreateDbContextAsync();
        db.QBittorrentSettings.Add(new QBittorrentSettings
        {
            BaseUrl = "http://localhost:8080",
            ApiKey = apiKey,
            Category = category
        });
        await db.SaveChangesAsync();
        return factory;
    }

    /// <summary>Fake qBittorrent 5.2+: every request must carry <c>Authorization: Bearer &lt;key&gt;</c>, or it gets
    /// <see cref="RejectStatus"/>. Records every request (path and auth header) so a test can check them.</summary>
    private sealed class FakeQBittorrent(string acceptedKey = ApiKey)
    {
        public HttpStatusCode RejectStatus = HttpStatusCode.Forbidden;
        public HttpStatusCode? CreateCategoryStatus;
        public HttpStatusCode? AddStatus;
        public string? AddBody;
        public string Version = "v5.3.1\n";
        public string TorrentsBody = "[]";
        public string? FilesBody;
        public HttpStatusCode? FilesStatus;
        public (HttpStatusCode Status, string Body) Folder = (HttpStatusCode.NotFound, "Not Found");
        public readonly List<(string Path, string? Authorization)> Requests = [];
        public readonly List<string> Queries = [];

        public FakeHttpMessageHandler Handler => new((req, _) =>
        {
            var path = req.RequestUri!.AbsolutePath;
            var authorization = req.Headers.Authorization?.ToString();
            Requests.Add((path, authorization));
            Queries.Add(req.RequestUri.Query);

            if (authorization != $"Bearer {acceptedKey}") return Respond(RejectStatus);

            return path switch
            {
                "/api/v2/app/version" => Respond(HttpStatusCode.OK, Version),
                "/api/v2/torrents/info" => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(TorrentsBody, System.Text.Encoding.UTF8, "application/json")
                }),
                "/api/v2/app/getDirectoryContent" => Task.FromResult(new HttpResponseMessage(Folder.Status)
                {
                    Content = new StringContent(Folder.Body, System.Text.Encoding.UTF8, "application/json")
                }),
                "/api/v2/torrents/files" when FilesStatus is not null => Respond(FilesStatus.Value),
                "/api/v2/torrents/files" when FilesBody is not null => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(FilesBody, System.Text.Encoding.UTF8, "application/json")
                }),
                "/api/v2/torrents/createCategory" => Respond(CreateCategoryStatus ?? HttpStatusCode.OK),
                "/api/v2/torrents/createTags" or "/api/v2/torrents/delete" => Respond(HttpStatusCode.OK),
                "/api/v2/torrents/add" when AddStatus is not null => Respond(AddStatus.Value),
                "/api/v2/torrents/add" when AddBody is not null => Respond(HttpStatusCode.OK, AddBody),
                "/api/v2/torrents/add" => Respond(HttpStatusCode.OK, """{"added_torrent_ids":["abc"],"failure_count":0,"pending_count":0,"success_count":1}"""),
                _ => Respond(HttpStatusCode.NotFound)
            };
        });

        private static Task<HttpResponseMessage> Respond(HttpStatusCode status, string? body = null) =>
            Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(body ?? "") });
    }

    private static QBittorrentClient CreateClient(FakeQBittorrent server, TestDbContextFactory factory, IConfiguration? configuration = null) =>
        CreateClient(server.Handler, factory, configuration);

    private static QBittorrentClient CreateClient(HttpMessageHandler handler, TestDbContextFactory factory, IConfiguration? configuration = null, ILogger<QBittorrentClient>? logger = null) =>
        new(new FakeHttpClientFactory(handler), factory, configuration ?? TestConfig.Empty, logger ?? NullLogger<QBittorrentClient>.Instance);

    [Fact]
    public async Task EveryCall_SendsTheBearerKey_AndNeverCallsAuthEndpoints()
    {
        using var factory = await SeededFactoryAsync(category: "javbuddy");
        var server = new FakeQBittorrent();
        var client = CreateClient(server, factory);

        Assert.True((await client.TestConnectionAsync()).Success);
        Assert.True((await client.GetTorrentsAsync()).Success);
        Assert.True((await client.AddMagnetAsync("ABC-123", "magnet:?xt=urn:btih:abc")).Success);
        Assert.True((await client.AddTorrentFileAsync("ABC-124", "abc.torrent", [1, 2, 3])).Success);
        Assert.True((await client.DeleteTorrentAsync("abc")).Success);

        Assert.Equal(
            [
                "/api/v2/app/version", "/api/v2/torrents/info",
                "/api/v2/torrents/createTags", "/api/v2/torrents/createCategory", "/api/v2/torrents/add",
                "/api/v2/torrents/createTags", "/api/v2/torrents/createCategory", "/api/v2/torrents/add",
                "/api/v2/torrents/delete"
            ],
            server.Requests.Select(r => r.Path));
        Assert.All(server.Requests, r => Assert.Equal($"Bearer {ApiKey}", r.Authorization));
        Assert.DoesNotContain(server.Requests, r => r.Path.StartsWith("/api/v2/auth/", StringComparison.Ordinal));
    }

    [Fact]
    public async Task AddMagnetAsync_ExistingCategory409_StillAddsTheTorrent()
    {
        using var factory = await SeededFactoryAsync(category: "javbuddy");
        var server = new FakeQBittorrent { CreateCategoryStatus = HttpStatusCode.Conflict };

        Assert.True((await CreateClient(server, factory).AddMagnetAsync("ABC-123", "magnet:?xt=urn:btih:abc")).Success);
        Assert.Contains(server.Requests, r => r.Path == "/api/v2/torrents/add");
    }

    [Fact]
    public async Task Add_OfATorrentQBittorrentAlreadyHas_SaysSoInsteadOfTheBare409()
    {
        using var factory = await SeededFactoryAsync(category: "javbuddy");
        var client = CreateClient(new FakeQBittorrent { AddStatus = HttpStatusCode.Conflict }, factory);

        Assert.Equal(new OperationResult(false, QBittorrentClient.NotAddedMessage), await client.AddMagnetAsync("ABC-123", "magnet:?xt=urn:btih:abc"));
        Assert.Equal(new OperationResult(false, QBittorrentClient.NotAddedMessage), await client.AddTorrentFileAsync("ABC-123", "abc.torrent", [1, 2, 3]));
    }

    // API-3 (#625): qBittorrent 5.2.0 and later answer 415 for a file that isn't a torrent; any other error is its own.
    [Theory]
    [InlineData(HttpStatusCode.UnsupportedMediaType, false)]
    [InlineData(HttpStatusCode.InternalServerError, true)]
    public async Task Add_AnsweredWithAnError_SaysWhetherItMayWorkLater(HttpStatusCode status, bool integrationFailure)
    {
        using var factory = await SeededFactoryAsync(category: "javbuddy");
        var client = CreateClient(new FakeQBittorrent { AddStatus = status }, factory);

        var add = await client.AddTorrentFileAsync("ABC-123", "abc.torrent", [1, 2, 3]);

        Assert.False(add.Success);
        Assert.Equal(integrationFailure, add.IsIntegrationFailure);
    }

    // Each of these file names made building the upload throw.
    [Theory]
    [InlineData("A \"quoted\" title.torrent", "A _quoted_ title.torrent")]
    [InlineData("Two\r\nlines.torrent", "Two__lines.torrent")]
    [InlineData("back\\slash\\.torrent", "back_slash_.torrent")]
    [InlineData("", "release.torrent")]
    [InlineData(" .torrent", "release.torrent")]
    [InlineData("plain.torrent", "plain.torrent")]
    public async Task AddTorrentFileAsync_SendsAFileNameTheUploadCanHold(string fileName, string sent)
    {
        using var factory = await SeededFactoryAsync();
        string? body = null;
        var handler = new FakeHttpMessageHandler(async (request, ct) =>
        {
            if (request.RequestUri!.AbsolutePath.EndsWith("/add", StringComparison.Ordinal)) body = await request.Content!.ReadAsStringAsync(ct);
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("Ok.") };
        });

        var add = await CreateClient(handler, factory).AddTorrentFileAsync("ABC-123", fileName, [1, 2, 3]);

        Assert.True(add.Success, add.ErrorMessage);
        Assert.Contains($"filename=\"{sent}\"", body!.Replace($"filename={sent}", $"filename=\"{sent}\"", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Add_WhenUnreachable_IsAnIntegrationFailure_WithTheAddressOnlyInTheLog()
    {
        using var factory = await SeededFactoryAsync(category: "javbuddy");
        var logger = new ListLogger<QBittorrentClient>();
        var client = CreateClient(FakeHttpMessageHandler.Throwing(new HttpRequestException("Connection refused (localhost:8080)")), factory, logger: logger);

        var add = await client.AddMagnetAsync("ABC-123", "magnet:?xt=urn:btih:abc");

        Assert.Equal(OperationResult.IntegrationFailure("Could not reach qBittorrent."), add);
        Assert.Single(logger.Entries);
    }

    // Before 5.2.0, reachable without an API key when its authentication is bypassed for Javbuddy's address.
    [Theory]
    [InlineData("Ok.", true)]
    [InlineData("Fails.", false)]
    public async Task Add_ToAnOlderQBittorrent_ReadsTheOutcomeFromTheBody(string body, bool added)
    {
        using var factory = await SeededFactoryAsync(category: "javbuddy");
        var client = CreateClient(new FakeQBittorrent { AddBody = body }, factory);

        Assert.Equal(new OperationResult(added, added ? null : QBittorrentClient.NotAddedMessage), await client.AddMagnetAsync("ABC-123", "magnet:?xt=urn:btih:abc"));
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized)]
    [InlineData(HttpStatusCode.Forbidden)]
    public async Task RejectedKey_IsReportedAsARejectedApiKey_OnEveryCall(HttpStatusCode status)
    {
        using var factory = await SeededFactoryAsync(category: "javbuddy");
        var server = new FakeQBittorrent("qbt_some-other-key") { RejectStatus = status };
        var client = CreateClient(server, factory);

        var test = await client.TestConnectionAsync();
        Assert.False(test.Success);
        Assert.Equal(QBittorrentClient.ApiKeyRejectedMessage, test.Message);
        Assert.Contains("5.2.0", test.Message);
        Assert.Null(test.Version);

        var torrents = await client.GetTorrentsAsync();
        Assert.False(torrents.Success);
        Assert.Equal(QBittorrentClient.ApiKeyRejectedMessage, torrents.ErrorMessage);

        var add = await client.AddMagnetAsync("ABC-123", "magnet:?xt=urn:btih:abc");
        Assert.False(add.Success);
        Assert.Equal(QBittorrentClient.ApiKeyRejectedMessage, add.ErrorMessage);
        Assert.True(add.IsIntegrationFailure);

        Assert.Equal(new QBittorrentDeleteResult(false, QBittorrentClient.ApiKeyRejectedMessage), await client.DeleteTorrentAsync("abc"));

        // A rejected createTags stops the add flow; nothing is retried or logged in.
        Assert.Equal(
            ["/api/v2/app/version", "/api/v2/torrents/info", "/api/v2/torrents/createTags", "/api/v2/torrents/delete"],
            server.Requests.Select(r => r.Path));
    }

    [Fact]
    public async Task DeleteTorrentAsync_WhenUnreachable_SaysSoWithoutTheAddress()
    {
        using var factory = await SeededFactoryAsync();
        var handler = new FakeHttpMessageHandler((_, _) => throw new HttpRequestException("Connection refused (localhost:8080)"));
        var client = CreateClient(handler, factory);

        Assert.Equal(new QBittorrentDeleteResult(false, "Could not reach qBittorrent.", Unreachable: true), await client.DeleteTorrentAsync("abc"));
    }

    [Fact]
    public async Task ApiKeyWithSurroundingWhitespace_IsTrimmed()
    {
        // A key read from a secrets file often ends with a newline, which a header value can't contain.
        using var factory = await SeededFactoryAsync(apiKey: $" {ApiKey}\r\n");
        var server = new FakeQBittorrent();

        Assert.True((await CreateClient(server, factory).TestConnectionAsync()).Success);
    }

    [Fact]
    public async Task EnvConfigured_UsesTheEnvApiKey()
    {
        using var factory = new TestDbContextFactory();
        var server = new FakeQBittorrent();
        var configuration = TestConfig.Of(
            ("QBittorrent:BaseUrl", "http://qbittorrent:8080"),
            ("QBittorrent:ApiKey", ApiKey));

        Assert.True(QBittorrentEnvConfig.IsSet(configuration));
        Assert.True((await CreateClient(server, factory, configuration).TestConnectionAsync()).Success);
        Assert.Equal($"Bearer {ApiKey}", Assert.Single(server.Requests).Authorization);
    }

    [Fact]
    public void EnvConfig_BaseUrlWithoutApiKey_LocksOnlyTheBaseUrl()
    {
        var configuration = TestConfig.Of(("QBittorrent:BaseUrl", "http://qbittorrent:8080"));

        Assert.True(QBittorrentEnvConfig.IsSet(configuration));
        Assert.True(QBittorrentEnvConfig.Fields.IsSet(configuration, nameof(QBittorrentSettings.BaseUrl)));
        Assert.False(QBittorrentEnvConfig.Fields.IsSet(configuration, nameof(QBittorrentSettings.ApiKey)));
    }

    [Fact]
    public async Task GetTorrentsAsync_NonJsonBody_ReturnsUnexpectedResponseFailure()
    {
        using var factory = await SeededFactoryAsync();
        var server = new FakeQBittorrent { TorrentsBody = "<html>proxy login</html>" };

        var result = await CreateClient(server, factory).GetTorrentsAsync();

        Assert.False(result.Success);
        Assert.Equal("Unexpected response from qBittorrent.", result.ErrorMessage);
    }

    [Fact]
    public async Task TestConnectionAsync_ReturnsSuccess_WithVersion()
    {
        using var factory = await SeededFactoryAsync();

        var result = await CreateClient(new FakeQBittorrent(), factory).TestConnectionAsync();

        Assert.True(result.Success);
        Assert.Equal("Connected successfully.", result.Message);
        Assert.Equal("v5.3.1", result.Version);
    }

    [Fact]
    public async Task TestConnectionAsync_ReturnsSuccess_WhenVersionIsEmpty()
    {
        using var factory = await SeededFactoryAsync();

        var result = await CreateClient(new FakeQBittorrent { Version = "   " }, factory).TestConnectionAsync();

        Assert.True(result.Success);
        Assert.Equal("Connected successfully.", result.Message);
        Assert.Null(result.Version);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TestConnectionAsync_ReturnsFailure_WhenNotConfigured(bool baseUrlWithoutKey)
    {
        using var factory = baseUrlWithoutKey ? await SeededFactoryAsync(apiKey: null) : new TestDbContextFactory();
        var server = new FakeQBittorrent();

        var result = await CreateClient(server, factory).TestConnectionAsync();

        Assert.False(result.Success);
        Assert.Equal("Set a base URL and API key first.", result.Message);
        Assert.Null(result.Version);
        Assert.Empty(server.Requests);
    }

    [Fact]
    public async Task TestConnectionAsync_ReturnsFailure_WhenVersionEndpointReturnsError()
    {
        using var factory = await SeededFactoryAsync();
        var handler = new FakeHttpMessageHandler((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.InternalServerError)));
        var client = CreateClient(handler, factory);

        var result = await client.TestConnectionAsync();

        Assert.False(result.Success);
        Assert.Equal("Server returned 500.", result.Message);
        Assert.Null(result.Version);
    }

    [Fact]
    public async Task GetTorrentsAsync_WithACategory_FiltersByIt()
    {
        using var factory = await SeededFactoryAsync(category: "javbuddy");
        var server = new FakeQBittorrent();

        await CreateClient(server, factory).GetTorrentsAsync();

        Assert.Equal("?category=javbuddy", Assert.Single(server.Queries));
    }

    [Fact]
    public async Task GetTorrentsAsync_DbConnectionWithEnvCategory_UsesTheEnvCategory()
    {
        using var factory = await SeededFactoryAsync(category: "saved");
        var server = new FakeQBittorrent();
        var configuration = TestConfig.Of(("QBittorrent:Category", "jav"));

        await CreateClient(server, factory, configuration).GetTorrentsAsync();

        Assert.Equal("?category=jav", Assert.Single(server.Queries));
    }

    [Fact]
    public async Task EnvConnectionWithASavedCategory_UsesTheSavedCategory()
    {
        using var factory = await SeededFactoryAsync(apiKey: null, category: "saved");
        var server = new FakeQBittorrent();
        var configuration = TestConfig.Of(
            ("QBittorrent:BaseUrl", "http://qbittorrent:8080"),
            ("QBittorrent:ApiKey", ApiKey));

        await CreateClient(server, factory, configuration).GetTorrentsAsync();

        Assert.Equal("?category=saved", Assert.Single(server.Queries));
    }

    [Fact]
    public async Task ALoneEnvApiKey_CompletesTheSavedUrl()
    {
        using var factory = await SeededFactoryAsync(apiKey: null);
        var server = new FakeQBittorrent();
        var configuration = TestConfig.Of(("QBittorrent:ApiKey", ApiKey));

        Assert.True((await CreateClient(server, factory, configuration).TestConnectionAsync()).Success);
        Assert.Equal($"Bearer {ApiKey}", Assert.Single(server.Requests).Authorization);
    }

    [Fact]
    public async Task GetTorrentsAsync_WithoutACategory_SendsNoCategoryParameter()
    {
        // An empty "category=" would mean "uncategorized" to qBittorrent, not "every category".
        using var factory = await SeededFactoryAsync();
        var server = new FakeQBittorrent();

        await CreateClient(server, factory).GetTorrentsAsync();

        Assert.Equal("", Assert.Single(server.Queries));
    }

    [Fact]
    public async Task GetAllTorrentsAsync_IgnoresTheCategory_AndReadsEachTorrentsCategory()
    {
        using var factory = await SeededFactoryAsync(category: "javbuddy");
        var server = new FakeQBittorrent { TorrentsBody = """[{"hash":"a","name":"x","category":"movies"},{"hash":"b","name":"y","category":""}]""" };

        var result = await CreateClient(server, factory).GetAllTorrentsAsync();

        Assert.Equal("", Assert.Single(server.Queries));
        Assert.Equal(["movies", ""], result.Torrents.Select(t => t.Category));
    }

    [Fact]
    public async Task GetTorrentsByHashAsync_SendsAPipeSeparatedHashList()
    {
        using var factory = await SeededFactoryAsync(category: "javbuddy");
        var server = new FakeQBittorrent();

        Assert.True((await CreateClient(server, factory).GetTorrentsByHashAsync(["aaa", "bbb"])).Success);

        Assert.Equal("?hashes=aaa%7Cbbb", Assert.Single(server.Queries));
    }

    [Fact]
    public async Task GetTorrentsByHashAsync_NoHashes_MakesNoRequest()
    {
        using var factory = await SeededFactoryAsync();
        var server = new FakeQBittorrent();

        var result = await CreateClient(server, factory).GetTorrentsByHashAsync([]);

        Assert.True(result.Success);
        Assert.Empty(server.Requests);
    }

    [Fact]
    public async Task GetTorrentFilesAsync_ReadsNamesAndSizes_ForTheGivenHash()
    {
        using var factory = await SeededFactoryAsync();
        // Shape of qBittorrent's /api/v2/torrents/files (is_seed only on the first entry).
        var server = new FakeQBittorrent
        {
            FilesBody = """[{"index":0,"name":"SNOS-509/SNOS-509.mp4","size":1234,"progress":1,"priority":1,"is_seed":true,"piece_range":[0,9],"availability":-1},{"index":1,"name":"SNOS-509/ad.txt","size":5,"progress":1,"priority":1,"piece_range":[9,9],"availability":-1}]"""
        };

        var result = await CreateClient(server, factory).GetTorrentFilesAsync("abc");

        Assert.True(result.Success);
        Assert.Equal(["SNOS-509/SNOS-509.mp4", "SNOS-509/ad.txt"], result.Files.Select(f => f.Name));
        Assert.Equal(1234, result.Files[0].Size);
        Assert.Equal("?hash=abc", Assert.Single(server.Queries));
    }

    [Fact]
    public async Task GetTorrentFilesAsync_UnknownHash_Fails()
    {
        using var factory = await SeededFactoryAsync();

        var result = await CreateClient(new FakeQBittorrent(), factory).GetTorrentFilesAsync("gone");

        Assert.False(result.Success);
        Assert.Equal("qBittorrent no longer has this torrent.", result.ErrorMessage);
    }

    [Fact]
    public async Task GetTorrentFilesAsync_ServerError_FailsWithTheStatus()
    {
        using var factory = await SeededFactoryAsync();
        var server = new FakeQBittorrent { FilesStatus = HttpStatusCode.InternalServerError };

        var result = await CreateClient(server, factory).GetTorrentFilesAsync("abc");

        Assert.False(result.Success);
        Assert.Equal("qBittorrent returned 500.", result.ErrorMessage);
    }

    /// <summary>The answers of a real qBittorrent 5.2.0, except "Not Found": how one before 5.0 answers a call it doesn't have.</summary>
    [Theory]
    [InlineData(HttpStatusCode.OK, """["/dl/A B/x.mp4","/dl/A B/カバー.jpg"]""", true, "x.mp4|カバー.jpg")]
    [InlineData(HttpStatusCode.OK, "[]", true, "")]
    [InlineData(HttpStatusCode.NotFound, "Directory does not exist", true, "")]
    [InlineData(HttpStatusCode.NotFound, "Not Found", false, "")]
    [InlineData(HttpStatusCode.BadRequest, "Invalid directory path", false, "")]
    [InlineData(HttpStatusCode.Forbidden, "Directory is not readable", false, "")]
    public async Task GetFolderFilesAsync_ReadsTheNames_AndTellsAMissingFolderFromAFailure(HttpStatusCode status, string body, bool success, string names)
    {
        using var factory = await SeededFactoryAsync();
        var server = new FakeQBittorrent { Folder = (status, body) };

        var result = await CreateClient(server, factory).GetFolderFilesAsync("/dl/A B");

        Assert.Equal(success, result.Success);
        Assert.Equal(names, string.Join('|', result.FileNames));
        Assert.Equal("?mode=files&dirPath=%2Fdl%2FA%20B", Assert.Single(server.Queries));
    }
}
