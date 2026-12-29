using System.Net;
using System.Text.Json.Nodes;
using Javbuddy.Models;
using Javbuddy.Services.Common;
using Javbuddy.Services.Javinizer;
using Javbuddy.Tests.TestSupport;

namespace Javbuddy.Tests.Services.Javinizer;

public class JavinizerClientTests
{
    [Fact]
    public void JavinizerEnvConfig_GetDestinationAliases_ReadsIndexedArray()
    {
        var inMemory = new Dictionary<string, string?>
        {
            ["Javinizer:DestinationAliases:0:Name"] = "jav",
            ["Javinizer:DestinationAliases:0:Path"] = "/media/jav",
            ["Javinizer:DestinationAliases:1:Name"] = "vr",
            ["Javinizer:DestinationAliases:1:Path"] = "/media/vr"
        };
        var config = TestConfig.Of(inMemory);

        var aliases = JavinizerEnvConfig.GetDestinationAliases(config);

        Assert.Equal(2, aliases.Count);
        Assert.Equal(new DestinationAlias("jav", "/media/jav"), aliases[0]);
        Assert.Equal(new DestinationAlias("vr", "/media/vr"), aliases[1]);
    }

    [Fact]
    public void JavinizerEnvConfig_GetDestinationAliases_SkipsEntriesMissingNameOrPath()
    {
        var inMemory = new Dictionary<string, string?>
        {
            ["Javinizer:DestinationAliases:0:Name"] = "jav",
            ["Javinizer:DestinationAliases:0:Path"] = "/media/jav",
            ["Javinizer:DestinationAliases:1:Name"] = "",
            ["Javinizer:DestinationAliases:1:Path"] = "/media/incomplete",
            ["Javinizer:DestinationAliases:2:Name"] = "no-path",
            ["Javinizer:DestinationAliases:2:Path"] = ""
        };
        var config = TestConfig.Of(inMemory);

        var aliases = JavinizerEnvConfig.GetDestinationAliases(config);

        Assert.Single(aliases);
        Assert.Equal(new DestinationAlias("jav", "/media/jav"), aliases[0]);
    }

    [Fact]
    public void JavinizerEnvConfig_GetDestinationAliases_EmptyReturnsEmptyList()
    {
        var config = TestConfig.Empty;

        var aliases = JavinizerEnvConfig.GetDestinationAliases(config);

        Assert.Empty(aliases);
    }

    [Fact]
    public async Task TestConnectionAsync_ReturnsSuccess_WithCurrentVersion()
    {
        using var factory = new TestDbContextFactory();
        await factory.AddAsync(new JavinizerSettings { BaseUrl = "http://localhost:8765", ApiToken = "testtoken" });

        var handler = new FakeHttpMessageHandler((req, _) =>
        {
            Assert.Equal("http://localhost:8765/api/v1/version", req.RequestUri?.ToString());
            Assert.Equal("Bearer", req.Headers.Authorization?.Scheme);
            Assert.Equal("testtoken", req.Headers.Authorization?.Parameter);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("{\"current\":\"1.5.1\",\"commit\":\"abcdef\",\"build_date\":\"2026-03-24\"}")
            });
        });

        var client = new JavinizerClient(new FakeHttpClientFactory(handler), factory, TestConfig.Empty);
        var result = await client.TestConnectionAsync();

        Assert.True(result.Success);
        Assert.Equal("Connected successfully.", result.Message);
        Assert.Equal("1.5.1", result.Version);
    }

    [Fact]
    public async Task TestConnectionAsync_ReturnsSuccess_WithFallbackVersionField()
    {
        using var factory = new TestDbContextFactory();
        await factory.AddAsync(new JavinizerSettings { BaseUrl = "http://localhost:8765", ApiToken = "testtoken" });

        var handler = FakeHttpMessageHandler.ReturningStatus(HttpStatusCode.OK, "{\"version\":\"1.5.0\"}");
        var client = new JavinizerClient(new FakeHttpClientFactory(handler), factory, TestConfig.Empty);
        var result = await client.TestConnectionAsync();

        Assert.True(result.Success);
        Assert.Equal("Connected successfully.", result.Message);
        Assert.Equal("1.5.0", result.Version);
    }

    [Theory]
    [InlineData("[1,2]")]
    [InlineData("{}")]
    public async Task TestConnectionAsync_ReturnsSuccess_WhenThePayloadHasNoVersion(string body)
    {
        using var factory = new TestDbContextFactory();
        await factory.AddAsync(new JavinizerSettings { BaseUrl = "http://localhost:8765", ApiToken = "testtoken" });

        var handler = FakeHttpMessageHandler.ReturningStatus(HttpStatusCode.OK, body);
        var client = new JavinizerClient(new FakeHttpClientFactory(handler), factory, TestConfig.Empty);
        var result = await client.TestConnectionAsync();

        Assert.True(result.Success);
        Assert.Equal("Connected successfully.", result.Message);
        Assert.Null(result.Version);
    }

    [Fact]
    public async Task TestConnectionAsync_ReturnsFailure_WhenBodyIsNotJson()
    {
        using var factory = new TestDbContextFactory();
        await factory.AddAsync(new JavinizerSettings { BaseUrl = "http://localhost:8765", ApiToken = "testtoken" });

        var handler = new FakeHttpMessageHandler((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("<html>login</html>", System.Text.Encoding.UTF8, "text/html")
        }));
        var client = new JavinizerClient(new FakeHttpClientFactory(handler), factory, TestConfig.Empty);
        var result = await client.TestConnectionAsync();

        Assert.False(result.Success);
        Assert.Contains("Unexpected response", result.Message);
    }

    [Fact]
    public async Task TestConnectionAsync_ReturnsFailure_WhenUnauthorized()
    {
        using var factory = new TestDbContextFactory();
        await factory.AddAsync(new JavinizerSettings { BaseUrl = "http://localhost:8765", ApiToken = "badtoken" });

        var handler = FakeHttpMessageHandler.ReturningStatus(HttpStatusCode.Unauthorized);
        var client = new JavinizerClient(new FakeHttpClientFactory(handler), factory, TestConfig.Empty);
        var result = await client.TestConnectionAsync();

        Assert.False(result.Success);
        Assert.Equal("Reached the server, but the API token was rejected.", result.Message);
        Assert.Null(result.Version);
    }

    [Fact]
    public async Task TestConnectionAsync_ReturnsFailure_WhenNotConfigured()
    {
        using var factory = new TestDbContextFactory();
        var client = new JavinizerClient(new FakeHttpClientFactory(FakeHttpMessageHandler.ReturningStatus(HttpStatusCode.OK)), factory, TestConfig.Empty);
        var result = await client.TestConnectionAsync();

        Assert.False(result.Success);
        Assert.Equal("Set a base URL and API token first.", result.Message);
        Assert.Null(result.Version);
    }

    [Fact]
    public async Task ScanAsync_ErrorBody_IncludesErrorsDetail()
    {
        using var factory = new TestDbContextFactory();
        await factory.AddAsync(new JavinizerSettings { BaseUrl = "http://localhost:8765", ApiToken = "testtoken" });

        var handler = FakeHttpMessageHandler.ReturningStatus(HttpStatusCode.BadRequest,
            """{"error":"Invalid request","code":"INVALID_REQUEST","errors":["path is required","bad flag"]}""");
        var client = new JavinizerClient(new FakeHttpClientFactory(handler), factory, TestConfig.Empty);
        var result = await client.ScanAsync("", recursive: false);

        Assert.False(result.Success);
        Assert.Equal("javinizer-go returned 400: Invalid request: path is required; bad flag", result.ErrorMessage);
    }

    [Fact]
    public async Task BrowseAsync_PostsThePath_AndReadsTheFolder()
    {
        using var factory = new TestDbContextFactory();
        await factory.AddAsync(new JavinizerSettings { BaseUrl = "http://localhost:8765", ApiToken = "testtoken" });
        string? sent = null;
        var handler = new FakeHttpMessageHandler(async (request, ct) =>
        {
            sent = await request.Content!.ReadAsStringAsync(ct);
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""{"current_path":"/dl/x","parent_path":"/dl","items":[{"name":"CD1","path":"/dl/x/CD1","is_dir":true,"size":0,"mod_time":"2026-01-01T00:00:00Z","matched":false}]}""")
            };
        });
        var client = new JavinizerClient(new FakeHttpClientFactory(handler), factory, TestConfig.Empty);

        var result = await client.BrowseAsync("/dl/x");

        Assert.Equal(("/api/v1/browse", """{"path":"/dl/x"}"""), (handler.LastRequest!.RequestUri!.AbsolutePath, sent));
        Assert.Equal(("/dl/x", "/dl"), (result.Data!.CurrentPath, result.Data.ParentPath));
        var item = Assert.Single(result.Data.Items);
        Assert.Equal(("CD1", true), (item.Name, item.IsDir));
    }

    [Theory]
    [InlineData("""{"error":"Movie not found"}""", "Movie not found")]
    [InlineData("""{"error":"Bad","errors":["a","b"]}""", "Bad: a; b")]
    [InlineData("""{"errors":["only detail"]}""", "only detail")]
    [InlineData("""{"code":"X"}""", null)]
    public void ErrorResponseDto_Describe_CombinesErrorAndErrors(string json, string? expected)
    {
        var dto = System.Text.Json.JsonSerializer.Deserialize<ErrorResponseDto>(json)!;

        Assert.Equal(expected, dto.Describe());
    }

    [Fact]
    public async Task TestConnectionAsync_ReturnsFailure_WhenServerReturns500()
    {
        using var factory = new TestDbContextFactory();
        await factory.AddAsync(new JavinizerSettings { BaseUrl = "http://localhost:8765", ApiToken = "testtoken" });

        var handler = FakeHttpMessageHandler.ReturningStatus(HttpStatusCode.InternalServerError, "{\"error\":\"Internal error\"}");
        var client = new JavinizerClient(new FakeHttpClientFactory(handler), factory, TestConfig.Empty);
        var result = await client.TestConnectionAsync();

        Assert.False(result.Success);
        Assert.Equal("Server returned 500: Internal error", result.Message);
        Assert.Null(result.Version);
    }

    [Fact]
    public async Task TestConnectionAsync_FallsBackToConfig_WhenVersionEndpointNotFound()
    {
        using var factory = new TestDbContextFactory();
        await factory.AddAsync(new JavinizerSettings { BaseUrl = "http://localhost:8765", ApiToken = "testtoken" });

        var requestCount = 0;
        var handler = new FakeHttpMessageHandler((req, _) =>
        {
            requestCount++;
            if (req.RequestUri?.AbsolutePath == "/api/v1/version")
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
            }
            if (req.RequestUri?.AbsolutePath == "/api/v1/config")
            {
                Assert.Equal("Bearer", req.Headers.Authorization?.Scheme);
                Assert.Equal("testtoken", req.Headers.Authorization?.Parameter);
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK));
            }
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
        });

        var client = new JavinizerClient(new FakeHttpClientFactory(handler), factory, TestConfig.Empty);
        var result = await client.TestConnectionAsync();

        Assert.True(result.Success);
        Assert.Equal("Connected successfully.", result.Message);
        Assert.Null(result.Version);
        Assert.Equal(2, requestCount);
    }

    private static async Task<TestDbContextFactory> SeededFactoryAsync()
    {
        var factory = new TestDbContextFactory();
        await using var db = await factory.CreateDbContextAsync();
        db.JavinizerSettings.Add(new JavinizerSettings { BaseUrl = "http://localhost:8765", ApiToken = "t" });
        await db.SaveChangesAsync();
        return factory;
    }

    private static HttpResponseMessage Json(string body) =>
        new(HttpStatusCode.OK) { Content = new StringContent(body, System.Text.Encoding.UTF8, "application/json") };

    [Fact]
    public async Task GetResultSourcesAsync_GetsSourcesRoute_AndParsesResults()
    {
        using var factory = await SeededFactoryAsync();
        var handler = new FakeHttpMessageHandler((req, _) =>
        {
            Assert.Equal(HttpMethod.Get, req.Method);
            Assert.Equal("http://localhost:8765/api/v1/batch/job%201/results/r1/sources", req.RequestUri!.AbsoluteUri);
            return Task.FromResult(Json("""{"results":[{"source":"dmm","maker":"S1","release_date":"2020-01-02T00:00:00Z","runtime":120,"genres":["VR"],"actresses":[{"dmm_id":3,"first_name":"Yua"}]}]}"""));
        });
        var client = new JavinizerClient(new FakeHttpClientFactory(handler), factory, TestConfig.Empty);

        var result = await client.GetResultSourcesAsync("job 1", "r1");

        Assert.True(result.Success);
        var src = Assert.Single(result.Results!);
        Assert.Equal(("dmm", "S1", "VR", (int?)3, (int?)120), (src.Source, src.Maker, src.Genres![0], src.Actresses![0].DmmId, src.Runtime));
    }

    [Fact]
    public async Task OverrideFieldAsync_PostsFieldAndSource()
    {
        using var factory = await SeededFactoryAsync();
        string? body = null;
        var handler = new FakeHttpMessageHandler(async (req, ct) =>
        {
            Assert.Equal(HttpMethod.Post, req.Method);
            Assert.Equal("http://localhost:8765/api/v1/batch/j/results/r/field-override", req.RequestUri!.AbsoluteUri);
            body = await req.Content!.ReadAsStringAsync(ct);
            return Json("""{"movie":{"maker":"S1"},"field_sources":{"maker":"dmm"}}""");
        });
        var client = new JavinizerClient(new FakeHttpClientFactory(handler), factory, TestConfig.Empty);

        var result = await client.OverrideFieldAsync("j", "r", "maker", "dmm");

        Assert.True(result.Success);
        Assert.Equal("S1", result.Data!.Movie!.Maker);
        Assert.Equal("dmm", result.Data.FieldSources!["maker"]);
        Assert.Contains("\"field\":\"maker\"", body);
        Assert.Contains("\"source\":\"dmm\"", body);
    }

    [Fact]
    public async Task OverrideFieldAsync_Conflict_ReturnsError()
    {
        using var factory = await SeededFactoryAsync();
        var handler = FakeHttpMessageHandler.ReturningStatus(HttpStatusCode.Conflict, """{"error":"job busy"}""");
        var client = new JavinizerClient(new FakeHttpClientFactory(handler), factory, TestConfig.Empty);

        var result = await client.OverrideFieldAsync("j", "r", "maker", "dmm");

        Assert.False(result.Success);
        Assert.Contains("409", result.ErrorMessage);
    }

    [Fact]
    public async Task ActressConflicts_AreReadAndResolved()
    {
        using var factory = await SeededFactoryAsync();
        var requests = new List<string>();
        var handler = new FakeHttpMessageHandler(async (req, ct) =>
        {
            requests.Add($"{req.Method} {req.RequestUri!.PathAndQuery} {(req.Content is null ? "" : await req.Content.ReadAsStringAsync(ct))}".Trim());
            return req.Method == HttpMethod.Get
                ? Json("""{"collisions":[{"id":7,"credit_id":3,"movie_content_id":"abc00123","field":"credited_name","reported_value":"Alias","canonical_value":"Main Name","status":"open","allowed_resolutions":["keep_identity","adopt_alias"],"current_actress_id":4,"current_actress":{"id":4,"dmm_id":99,"first_name":"Name","last_name":"Main","japanese_name":"","verified":true}}]}""")
                : Json("""{"resolved":true,"remaining_open":0}""");
        });
        var client = new JavinizerClient(new FakeHttpClientFactory(handler), factory, TestConfig.Empty);

        var conflict = Assert.Single((await client.GetActressConflictsAsync("abc00123")).Conflicts!);
        Assert.True((await client.ResolveActressConflictAsync(7, JavinizerConflictResolution.AddAlias)).Success);
        Assert.True((await client.ResolveActressConflictAsync(7, JavinizerConflictResolution.Reassign, 12)).Success);

        Assert.Equal((7L, "Alias", "Main Name", 99), (conflict.Id, conflict.ReportedValue, conflict.CanonicalValue, conflict.CurrentActress!.DmmId));
        Assert.Equal(["keep_identity", "adopt_alias"], conflict.AllowedResolutions!);
        Assert.Equal(
        [
            "GET /api/v1/actresses/collisions?movie_id=abc00123",
            """POST /api/v1/actresses/collisions/7/resolve {"resolution":"adopt_alias"}""",
            """POST /api/v1/actresses/collisions/7/resolve {"resolution":"reassign","target_actress_id":12}"""
        ], requests);
    }

    [Fact]
    public async Task GetScrapersAsync_ReturnsList()
    {
        using var factory = await SeededFactoryAsync();
        var handler = new FakeHttpMessageHandler((req, _) =>
        {
            Assert.Equal("http://localhost:8765/api/v1/scrapers", req.RequestUri!.AbsoluteUri);
            return Task.FromResult(Json("""{"scrapers":[{"name":"dmm","display_title":"DMM","enabled":true},{"name":"javdb","display_title":"JavDB","enabled":false}]}"""));
        });
        var client = new JavinizerClient(new FakeHttpClientFactory(handler), factory, TestConfig.Empty);

        var result = await client.GetScrapersAsync();

        Assert.True(result.Success);
        Assert.Equal(["dmm", "javdb"], result.Scrapers!.Select(s => s.Name));
        Assert.Equal("DMM", result.Scrapers![0].DisplayTitle);
        Assert.False(result.Scrapers![1].Enabled);
    }

    [Fact]
    public async Task GetTempPosterAsync_ReturnsBytesFromAuthenticatedTempRoute()
    {
        using var factory = await SeededFactoryAsync();
        var handler = new FakeHttpMessageHandler((req, _) =>
        {
            Assert.Equal("http://localhost:8765/api/v1/temp/posters/j/ABC-123-full.jpg", req.RequestUri!.AbsoluteUri);
            Assert.Equal("Bearer", req.Headers.Authorization!.Scheme);
            var content = new ByteArrayContent([1, 2, 3]);
            content.Headers.ContentType = new("image/jpeg");
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = content });
        });
        var client = new JavinizerClient(new FakeHttpClientFactory(handler), factory, TestConfig.Empty);

        var result = await client.GetTempPosterAsync("j", "ABC-123", fullSize: true);

        Assert.True(result.Success);
        Assert.Equal(new byte[] { 1, 2, 3 }, result.Bytes);
        Assert.Equal("image/jpeg", result.ContentType);
    }

    [Fact]
    public async Task GetTempPosterAsync_NotFound_ReturnsError()
    {
        using var factory = await SeededFactoryAsync();
        var client = new JavinizerClient(new FakeHttpClientFactory(FakeHttpMessageHandler.ReturningStatus(HttpStatusCode.NotFound)), factory, TestConfig.Empty);

        var result = await client.GetTempPosterAsync("j", "ABC-123", fullSize: true);

        Assert.False(result.Success);
        Assert.True(result.NotFound);
        Assert.Contains("404", result.ErrorMessage);
    }

    [Fact]
    public async Task GetTempPosterAsync_NotFullSize_ReadsTheCroppedPoster()
    {
        using var factory = await SeededFactoryAsync();
        var handler = new FakeHttpMessageHandler((req, _) =>
        {
            Assert.Equal("http://localhost:8765/api/v1/temp/posters/j/ABC-123.jpg", req.RequestUri!.AbsoluteUri);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent([4]) });
        });
        var client = new JavinizerClient(new FakeHttpClientFactory(handler), factory, TestConfig.Empty);

        var result = await client.GetTempPosterAsync("j", "ABC-123", fullSize: false);

        Assert.True(result.Success);
        Assert.False(result.NotFound);
    }

    [Fact]
    public async Task CropPosterAsync_PostsIntegerBounds()
    {
        using var factory = await SeededFactoryAsync();
        string? body = null;
        var handler = new FakeHttpMessageHandler(async (req, ct) =>
        {
            Assert.Equal("http://localhost:8765/api/v1/batch/j/results/r/poster-crop", req.RequestUri!.AbsoluteUri);
            body = await req.Content!.ReadAsStringAsync(ct);
            return Json("""{"cropped_poster_url":"/api/v1/temp/posters/j/ABC-123.jpg?v=1","should_crop_poster":false}""");
        });
        var client = new JavinizerClient(new FakeHttpClientFactory(handler), factory, TestConfig.Empty);

        var result = await client.CropPosterAsync("j", "r", new PosterCropRequestDto { X = 1, Y = 2, Width = 3, Height = 4 });

        Assert.True(result.Success);
        Assert.Equal("""{"x":1,"y":2,"width":3,"height":4}""", body);
        Assert.False(result.Data!.ShouldCropPoster);
    }

    [Fact]
    public async Task UpdateResultAsync_WithRevisions_SendsThemByResultId()
    {
        using var factory = await SeededFactoryAsync();
        string? body = null;
        var handler = new FakeHttpMessageHandler(async (req, ct) =>
        {
            body = await req.Content!.ReadAsStringAsync(ct);
            return Json("{}");
        });
        var client = new JavinizerClient(new FakeHttpClientFactory(handler), factory, TestConfig.Empty);

        await client.UpdateResultAsync("j", "r", new MovieViewDto { CastVersion = "cv1" }, expectedResultRevisions: new Dictionary<string, ulong> { ["r"] = 7, ["r2"] = 8 });

        // javinizer-go's UpdateMovieRequest: a result_id-to-revision object, never beside the
        // one-part expected_result_revision, which it checks too.
        using var doc = System.Text.Json.JsonDocument.Parse(body!);
        Assert.Equal(["movie", "expected_result_revisions"], doc.RootElement.EnumerateObject().Select(p => p.Name));
        Assert.Equal("""{"r":7,"r2":8}""", doc.RootElement.GetProperty("expected_result_revisions").GetRawText());
        Assert.Equal("cv1", doc.RootElement.GetProperty("movie").GetProperty("cast_version").GetString());
    }

    [Fact]
    public async Task UpdateResultAsync_WithoutRevisions_OmitsThem()
    {
        using var factory = await SeededFactoryAsync();
        string? body = null;
        var handler = new FakeHttpMessageHandler(async (req, ct) =>
        {
            body = await req.Content!.ReadAsStringAsync(ct);
            return Json("{}");
        });
        var client = new JavinizerClient(new FakeHttpClientFactory(handler), factory, TestConfig.Empty);

        await client.UpdateResultAsync("j", "r", new MovieViewDto());

        Assert.DoesNotContain("expected_result_revision", body);
    }

    [Fact]
    public async Task UpdateResultAsync_RoundTripsUnknownFieldsFromGetToPatch()
    {
        using var factory = await SeededFactoryAsync();
        const string getJson = """
            {"movie":{"id":"ABC-1","original_filename":"abc1.mp4","translations":[{"language":"en","title":"T"}],
            "poster_crop_bounds":{"x":1,"y":2,"width":3,"height":4,"source_fingerprint":"ff"},
            "actresses":[{"first_name":"A","translations":[{"language":"en"}]}],
            "genres":[{"id":5,"name":"G"}]}}
            """;
        string? patchBody = null;
        var handler = new FakeHttpMessageHandler(async (req, ct) =>
        {
            if (req.Method == HttpMethod.Patch)
            {
                patchBody = await req.Content!.ReadAsStringAsync(ct);
                return Json("{}");
            }
            return Json(getJson);
        });
        var client = new JavinizerClient(new FakeHttpClientFactory(handler), factory, TestConfig.Empty);

        var movie = System.Text.Json.JsonSerializer.Deserialize<ScrapeResponseDto>(getJson)!.Movie!;
        await client.UpdateResultAsync("j", "r", movie);

        using var doc = System.Text.Json.JsonDocument.Parse(patchBody!);
        var sent = doc.RootElement.GetProperty("movie");
        Assert.Equal("abc1.mp4", sent.GetProperty("original_filename").GetString());
        Assert.Equal("T", sent.GetProperty("translations")[0].GetProperty("title").GetString());
        Assert.Equal("ff", sent.GetProperty("poster_crop_bounds").GetProperty("source_fingerprint").GetString());
        Assert.Equal("en", sent.GetProperty("actresses")[0].GetProperty("translations")[0].GetProperty("language").GetString());
        Assert.Equal(5, sent.GetProperty("genres")[0].GetProperty("id").GetInt32());
    }

    [Fact]
    public async Task GetJobOperationsAsync_ReadsTheJobStatusAndEachRevertStatus()
    {
        using var factory = new TestDbContextFactory();
        await factory.AddAsync(new JavinizerSettings { BaseUrl = "http://localhost:8765", ApiToken = "testtoken" });
        string? path = null;
        var handler = new FakeHttpMessageHandler((req, _) =>
        {
            path = req.RequestUri!.AbsolutePath;
            return Task.FromResult(Json("""
                {"job_id":"job-1","job_status":"organized","operations":[{"id":7,"movie_id":"ABC-123","original_path":"/dl/ABC-123.mp4",
                "new_path":"/media/ABC-123/ABC-123.mp4","operation_type":"move","revert_status":"reverted","in_place_renamed":false,"created_at":"2026-04-12T10:05:00Z"}],"total":1}
                """));
        });
        var client = new JavinizerClient(new FakeHttpClientFactory(handler), factory, TestConfig.Empty);

        var result = await client.GetJobOperationsAsync("job-1");

        Assert.Equal("/api/v1/jobs/job-1/operations", path);
        Assert.True(result.Success, result.ErrorMessage);
        Assert.Equal(JavinizerJobStatus.Organized, result.Data!.JobStatus);
        var operation = Assert.Single(result.Data.Operations!);
        Assert.Equal((7, "/dl/ABC-123.mp4", JavinizerRevertStatus.Reverted), (operation.Id, operation.OriginalPath, operation.RevertStatus));
    }

    [Theory]
    [InlineData(HttpStatusCode.NotFound, true, false)]
    [InlineData(HttpStatusCode.InternalServerError, false, false)]
    [InlineData(HttpStatusCode.Unauthorized, false, true)]
    [InlineData(HttpStatusCode.BadGateway, false, true)]
    public async Task GetBatchJobAsync_TellsADeletedJobFromOtherErrors(HttpStatusCode status, bool notFound, bool unreachable)
    {
        using var factory = new TestDbContextFactory();
        await factory.AddAsync(new JavinizerSettings { BaseUrl = "http://localhost:8765", ApiToken = "testtoken" });
        var handler = FakeHttpMessageHandler.ReturningStatus(status, """{"error":"Job not found","code":"JOB_NOT_FOUND"}""");
        var client = new JavinizerClient(new FakeHttpClientFactory(handler), factory, TestConfig.Empty);

        var result = await client.GetBatchJobAsync("job-1", includeData: false);

        Assert.False(result.Success);
        Assert.Equal(notFound, result.NotFound);
        Assert.Equal(unreachable, result.Unreachable);
    }

    [Fact]
    public async Task GetBatchJobAsync_NoConnection_IsUnreachable()
    {
        using var factory = new TestDbContextFactory();
        await factory.AddAsync(new JavinizerSettings { BaseUrl = "http://localhost:8765", ApiToken = "testtoken" });
        var handler = FakeHttpMessageHandler.Throwing(new HttpRequestException("Connection refused"));
        var client = new JavinizerClient(new FakeHttpClientFactory(handler), factory, TestConfig.Empty);

        Assert.True((await client.GetBatchJobAsync("job-1", includeData: false)).Unreachable);
    }

    [Theory]
    [InlineData(HttpStatusCode.NotFound, """{"error":"Movie not found"}""", JavinizerScrapeFailure.NotFound)]
    [InlineData(HttpStatusCode.NotFound, """{"error":"Not Found","message":"The requested resource does not exist","path":"/api/v1/api/v1/scrape","method":"POST"}""", JavinizerScrapeFailure.Failed)]
    [InlineData(HttpStatusCode.NotFound, "404 page not found", JavinizerScrapeFailure.Failed)]
    [InlineData(HttpStatusCode.NotFound, """{"detail":"Not Found"}""", JavinizerScrapeFailure.Failed)]
    [InlineData(HttpStatusCode.Unauthorized, """{"error":"unauthorized"}""", JavinizerScrapeFailure.Failed)]
    [InlineData(HttpStatusCode.InternalServerError, """{"error":"workflow not available"}""", JavinizerScrapeFailure.Failed)]
    [InlineData(HttpStatusCode.GatewayTimeout, """{"error":"scrape timed out"}""", JavinizerScrapeFailure.Failed)]
    [InlineData(HttpStatusCode.OK, "<html>login</html>", JavinizerScrapeFailure.Failed)]
    [InlineData(HttpStatusCode.OK, "{}", JavinizerScrapeFailure.Failed)]
    public async Task ScrapeAsync_OnlyJavinizersOwn404_MeansNoSuchRelease(HttpStatusCode status, string body, JavinizerScrapeFailure expected)
    {
        var result = await ScrapeAsync(FakeHttpMessageHandler.ReturningStatus(status, body));

        Assert.False(result.Success);
        Assert.Equal(expected, result.Failure);
    }

    [Fact]
    public async Task ScrapeAsync_TimeoutOrUnreachable_IsAFailure()
    {
        var timedOut = await ScrapeAsync(FakeHttpMessageHandler.Throwing(new TaskCanceledException()));
        var unreachable = await ScrapeAsync(FakeHttpMessageHandler.Throwing(new HttpRequestException("Connection refused")));

        Assert.Equal((false, JavinizerScrapeFailure.Failed), (timedOut.Success, timedOut.Failure));
        Assert.Equal((false, JavinizerScrapeFailure.Failed), (unreachable.Success, unreachable.Failure));
    }

    [Fact]
    public async Task ScrapeAsync_NoSettings_IsNotConfigured()
    {
        using var factory = new TestDbContextFactory();
        var client = new JavinizerClient(new FakeHttpClientFactory(FakeHttpMessageHandler.ReturningStatus(HttpStatusCode.OK)), factory, TestConfig.Empty);

        Assert.Equal(JavinizerScrapeFailure.NotConfigured, (await client.ScrapeAsync("ABC-123")).Failure);
    }

    // The answers below have the fields of javinizer-go 1.8.7's internal/api/contracts.
    private const string MovieJson = """
        {"code":"abc00123","id":"ABC-123","display_title":"[ABC-123] Demo","title":"Demo","original_title":"","description":"","release_date":"2020-01-02T00:00:00Z",
        "release_year":2020,"runtime":120,"director":"","maker":"Demo Studio","label":"","series":"","rating_score":0,"rating_votes":0,"poster_url":"","cover_url":"https://img.test/cover.jpg",
        "cropped_poster_url":"","should_crop_poster":true,"original_poster_url":"","original_cropped_poster_url":"","original_should_crop_poster":null,"original_cover_url":"",
        "trailer_url":"","original_filename":"","screenshot_urls":null,"actresses":[{"id":4,"dmm_id":99,"first_name":"Jane","last_name":"Demo","japanese_name":"","thumb_url":"",
        "aliases":"","verified":true,"origin":"scrape","name_key":"","created_at":"2026-01-01T00:00:00Z","updated_at":"2026-01-01T00:00:00Z"}],"cast_version":"cv1",
        "genres":[{"id":5,"name":"Drama"}],"translations":null,"source_name":"dmm","source_url":"","created_at":"2026-01-01T00:00:00Z","updated_at":"2026-01-01T00:00:00Z"}
        """;

    /// <summary>The call's result for one answer of javinizer-go, and the request as "METHOD path body". Without the body's
    /// nulls: javinizer-go takes a null for a field that isn't there.</summary>
    private static async Task<(T Result, string Request)> CallAsync<T>(Func<JavinizerClient, Task<T>> call, string answer)
    {
        using var factory = await SeededFactoryAsync();
        var requests = new List<string>();
        var handler = new FakeHttpMessageHandler(async (req, ct) =>
        {
            Assert.Equal("Bearer t", req.Headers.Authorization?.ToString());
            Assert.Equal("http://localhost:8765", req.RequestUri!.GetLeftPart(UriPartial.Authority));
            var body = req.Content is null ? null : JsonNode.Parse(await req.Content.ReadAsStringAsync(ct));
            RemoveNulls(body);
            requests.Add($"{req.Method} {req.RequestUri.PathAndQuery} {body?.ToJsonString()}".TrimEnd());
            return Json(answer);
        });
        var result = await call(new JavinizerClient(new FakeHttpClientFactory(handler), factory, TestConfig.Empty));
        return (result, Assert.Single(requests));
    }

    private static void RemoveNulls(JsonNode? node)
    {
        if (node is JsonArray items)
        {
            foreach (var item in items) RemoveNulls(item);
        }

        if (node is not JsonObject members) return;
        foreach (var (name, value) in members.ToList())
        {
            if (value is null) members.Remove(name);
            else RemoveNulls(value);
        }
    }

    [Fact]
    public async Task ScrapeAsync_SendsTheCode_AndReadsTheMovie()
    {
        var (result, request) = await CallAsync(c => c.ScrapeAsync("ABC-123"), $$"""{"cached":false,"movie":{{MovieJson}},"sources_used":2}""");

        Assert.Equal("""POST /api/v1/scrape {"id":"ABC-123"}""", request);
        Assert.True(result.Success, result.ErrorMessage);
        var movie = result.Movie!;
        Assert.Equal(("ABC-123", "Demo", "Demo Studio", 120, new DateTime(2020, 1, 2)), (movie.Id, movie.Title, movie.Maker, movie.Runtime, movie.ReleaseDate));
        Assert.Equal(("https://img.test/cover.jpg", "Jane", "Drama"), (movie.CoverUrl, Assert.Single(movie.Actresses!).FirstName, Assert.Single(movie.Genres!).Name));
    }

    [Fact]
    public async Task BatchScrapeAsync_SendsTheFiles_AndReadsTheJobId()
    {
        var (result, request) = await CallAsync(
            c => c.BatchScrapeAsync(new BatchScrapeRequestDto
            {
                Files = ["/dl/a.mp4"],
                Destination = "/media",
                Update = true,
                ManualInputs = new() { ["/dl/a.mp4"] = "ABC-123" },
                ProfileId = "javbuddy"
            }),
            """{"job_id":"job-1"}""");

        Assert.Equal("""POST /api/v1/batch/scrape {"files":["/dl/a.mp4"],"strict":false,"force":false,"destination":"/media","update":true,"manual_inputs":{"/dl/a.mp4":"ABC-123"},"profile_id":"javbuddy"}""", request);
        Assert.Equal((true, "job-1"), (result.Success, result.Data?.JobId));
    }

    [Fact]
    public async Task PreviewOrganizeAsync_SendsTheUnsavedMovie_AndReadsThePaths()
    {
        var (result, request) = await CallAsync(
            c => c.PreviewOrganizeAsync("job 1", "r/1", new OrganizePreviewRequestDto { Destination = "/media", OperationMode = "organize", LinkMode = "none", Movie = new MovieViewDto { Id = "ABC-123", Title = "Edited" } }),
            """
            {"folder_name":"ABC-123","file_name":"ABC-123","subfolder_path":"Demo Studio","full_path":"/media/Demo Studio/ABC-123/ABC-123.mp4","video_files":["/media/Demo Studio/ABC-123/ABC-123.mp4"],
            "nfo_path":"/media/Demo Studio/ABC-123/ABC-123.nfo","poster_path":"/media/Demo Studio/ABC-123/poster.jpg","fanart_path":"","extrafanart_path":"","trailer_path":"","operation_mode":"organize"}
            """);

        Assert.Equal("""POST /api/v1/batch/job%201/results/r%2F1/preview {"destination":"/media","copy_only":false,"link_mode":"none","operation_mode":"organize","skip_nfo":false,"skip_download":false,"movie":{"id":"ABC-123","title":"Edited"}}""", request);
        Assert.True(result.Success, result.ErrorMessage);
        var preview = result.Data!;
        Assert.Equal(("ABC-123", "Demo Studio", "/media/Demo Studio/ABC-123/ABC-123.mp4"), (preview.FolderName, preview.SubfolderPath, preview.FullPath));
        Assert.Equal(("/media/Demo Studio/ABC-123/ABC-123.nfo", "/media/Demo Studio/ABC-123/poster.jpg", preview.FullPath), (preview.NfoPath, preview.PosterPath, Assert.Single(preview.VideoFiles!)));
    }

    /// <summary>Moving, copying and linking differ only in this body.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task OrganizeAsync_SaysWhetherToMoveOrCopy_AndWhichFiles(bool copy)
    {
        var (result, request) = await CallAsync(
            c => c.OrganizeAsync("job-1", new OrganizePreviewRequestDto { Destination = "/media", OperationMode = "organize", LinkMode = "none", CopyOnly = copy, RetryFilePaths = ["/dl/a.mp4"] }),
            """{"message":"Organization started","apply_generation":1}""");

        Assert.Equal($$"""POST /api/v1/batch/job-1/organize {"destination":"/media","copy_only":{{(copy ? "true" : "false")}},"link_mode":"none","operation_mode":"organize","skip_nfo":false,"skip_download":false,"retry_file_paths":["/dl/a.mp4"]}""", request);
        Assert.Equal(OperationResult.Ok(), result);
    }

    [Theory]
    [InlineData("rescrape", """{"movie":null,"revision":2}""", """POST /api/v1/batch/job%201/results/r%2F1/rescrape {"force":true,"selected_scrapers":["dmm"],"manual_search_input":"ABC-123"}""")]
    [InlineData("exclude", """{"message":"Movie excluded from organization"}""", "POST /api/v1/batch/job%201/results/r%2F1/exclude")]
    [InlineData("poster", """{"cropped_poster_url":"/api/v1/temp/posters/job 1/ABC-123.jpg","poster_url":"https://img.test/p.jpg","revision":2}""", """POST /api/v1/batch/job%201/results/r%2F1/poster-from-url {"url":"https://img.test/p.jpg"}""")]
    [InlineData("profile", """{"job_id":"job 1","profile_id":"id-1","profile_name":"Javbuddy","destination_dir":""}""", """PATCH /api/v1/batch/job%201/profile {"profile_id":"javbuddy"}""")]
    public async Task ChangingAJob_SendsWhatJavinizerExpects(string change, string answer, string expectedRequest)
    {
        var (result, request) = await CallAsync(c => change switch
        {
            "rescrape" => c.RescrapeAsync("job 1", "r/1", new BatchRescrapeRequestDto { Force = true, SelectedScrapers = ["dmm"], ManualSearchInput = "ABC-123" }),
            "exclude" => c.ExcludeResultAsync("job 1", "r/1"),
            "poster" => c.SetPosterFromUrlAsync("job 1", "r/1", "https://img.test/p.jpg"),
            _ => c.SetJobProfileAsync("job 1", "javbuddy"),
        }, answer);

        Assert.Equal(expectedRequest, request);
        Assert.Equal(OperationResult.Ok(), result);
    }

    [Fact]
    public async Task SearchActressesAsync_EscapesTheName_AndReadsTheList()
    {
        var (result, request) = await CallAsync(c => c.SearchActressesAsync("Demo & Jane"),
            """[{"id":12,"dmm_id":99,"first_name":"Jane","last_name":"Demo","japanese_name":"","thumb_url":"","aliases":"","verified":true,"origin":"user","name_key":"","created_at":"2026-01-01T00:00:00Z","updated_at":"2026-01-01T00:00:00Z"}]""");

        Assert.Equal("GET /api/v1/actresses/search?q=Demo%20%26%20Jane", request);
        var actress = Assert.Single(result.Actresses!);
        Assert.Equal((12, 99, "Jane", "Demo"), (actress.Id, actress.DmmId, actress.FirstName, actress.LastName));
    }

    [Fact]
    public async Task JobCalls_WithoutSettings_SayThatJavinizerIsNotConfigured()
    {
        using var factory = new TestDbContextFactory();
        var handler = FakeHttpMessageHandler.ReturningStatus(HttpStatusCode.OK, "{}");

        var result = await new JavinizerClient(new FakeHttpClientFactory(handler), factory, TestConfig.Empty).ExcludeResultAsync("job-1", "r1");

        Assert.Equal(OperationResult.Fail("javinizer-go is not configured. Set a base URL and API token in Settings."), result);
        Assert.Null(handler.LastRequest);
    }

    private static async Task<JavinizerScrapeResult> ScrapeAsync(FakeHttpMessageHandler handler)
    {
        using var factory = new TestDbContextFactory();
        await factory.AddAsync(new JavinizerSettings { BaseUrl = "http://localhost:8765", ApiToken = "testtoken" });
        return await new JavinizerClient(new FakeHttpClientFactory(handler), factory, TestConfig.Empty).ScrapeAsync("ABC-123");
    }
}
