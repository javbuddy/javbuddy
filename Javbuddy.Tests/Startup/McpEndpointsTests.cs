using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Javbuddy.Data;
using Javbuddy.Models;
using Javbuddy.Services.Prowlarr;
using Javbuddy.Services.QBittorrent;
using Javbuddy.Services.R18Dev;
using Javbuddy.Startup;
using Javbuddy.Tests.TestSupport;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using NSubstitute;

namespace Javbuddy.Tests.Startup;

/// <summary>The MCP server at /mcp against the real app (in-memory TestServer, every integration blank): the SDK's own
/// client over Streamable HTTP for the tool list, its annotations and representative calls, and raw JSON-RPC posts for
/// the handshake and the auth and 404 cases the client can't express. Each test seeds its own codes, since the class
/// shares one app and database.</summary>
public sealed class McpEndpointsTests(ApiAppFactory factory) : IClassFixture<ApiAppFactory>
{
    private const string RawProtocolVersion = "2025-06-18";

    /// <summary>Every tool, with its (readOnly, destructive, idempotent, openWorld) hints.</summary>
    public static readonly IReadOnlyDictionary<string, (bool ReadOnly, bool Destructive, bool Idempotent, bool OpenWorld)> ExpectedTools =
        new Dictionary<string, (bool, bool, bool, bool)>
        {
            // Reads.
            ["search_library"] = (true, false, true, false),
            ["check_codes"] = (true, false, true, false),
            ["parse_release_title"] = (true, false, true, false),
            ["lookup_movie"] = (true, false, true, true),
            ["get_movie_nfo_status"] = (true, false, true, false),
            ["get_disk_space"] = (true, false, true, false),
            ["list_movies"] = (true, false, true, false),
            ["get_movie"] = (true, false, true, false),
            ["get_movie_clips"] = (true, false, true, false),
            ["find_clips"] = (true, false, true, false),
            ["list_missing_movies"] = (true, false, true, false),
            ["list_actors"] = (true, false, true, false),
            ["get_actor"] = (true, false, true, false),
            ["get_actor_missing_releases"] = (true, false, true, false),
            ["list_tags"] = (true, false, true, false),
            ["browse_catalog"] = (true, false, true, false),
            ["get_catalog_release"] = (true, false, true, false),
            ["list_discovery_candidates"] = (true, false, true, false),
            ["get_discovery_candidate"] = (true, false, true, false),
            ["get_system_status"] = (true, false, true, true),
            ["list_tasks"] = (true, false, true, false),
            ["fetch_movie_metadata"] = (true, false, true, true),
            ["search_releases"] = (true, false, true, true),
            ["get_download_queue"] = (true, false, true, true),
            ["get_queue_status"] = (true, false, true, false),
            ["get_download_history"] = (true, false, true, false),
            ["get_deleted_movies"] = (true, false, true, false),
            ["list_client_torrents"] = (true, false, true, true),
            // Reversible writes.
            ["add_movie"] = (false, false, true, true),
            ["set_movie_status"] = (false, false, true, false),
            ["set_favorite"] = (false, false, true, false),
            ["tag_movie"] = (false, false, true, false),
            ["untag_movie"] = (false, false, true, false),
            ["link_actor"] = (false, false, false, false),
            ["unlink_actor"] = (false, false, false, false),
            ["update_movie_metadata"] = (false, false, true, false),
            ["apply_movie_metadata"] = (false, false, true, false),
            ["rescan_movie"] = (false, true, true, true),
            ["bulk_update_movies"] = (false, false, true, false),
            ["set_movie_version"] = (false, false, true, false),
            ["review_movie"] = (false, false, false, false),
            ["set_broken_bframes"] = (false, false, true, false),
            ["bulk_triage_tags"] = (false, false, true, false),
            ["run_task"] = (false, false, false, true),
            ["add_discovery_candidate"] = (false, false, true, true),
            ["dismiss_discovery_candidate"] = (false, false, true, false),
            ["take_over_torrent"] = (false, false, true, true),
        };

    /// <summary>The tools <c>Mcp__AllowDestructive=true</c> adds, with the same hints.</summary>
    public static readonly IReadOnlyDictionary<string, (bool ReadOnly, bool Destructive, bool Idempotent, bool OpenWorld)> ExpectedDestructiveTools =
        new Dictionary<string, (bool, bool, bool, bool)>
        {
            ["grab_release"] = (false, true, false, true),
            ["remove_download"] = (false, true, true, true),
        };

    /// <summary>Asserts a tool list is exactly <paramref name="expected"/>, each tool with its hints and a
    /// description.</summary>
    internal static void AssertTools(IReadOnlyDictionary<string, (bool ReadOnly, bool Destructive, bool Idempotent, bool OpenWorld)> expected, IList<McpClientTool> tools)
    {
        Assert.Equal(expected.Keys.Order(), tools.Select(t => t.Name).Order());
        foreach (var tool in tools)
        {
            var annotations = tool.ProtocolTool.Annotations;
            Assert.NotNull(annotations);
            var hints = expected[tool.Name];
            Assert.True(hints.ReadOnly == annotations.ReadOnlyHint, $"{tool.Name} readOnlyHint");
            Assert.True(hints.Destructive == annotations.DestructiveHint, $"{tool.Name} destructiveHint");
            Assert.True(hints.Idempotent == annotations.IdempotentHint, $"{tool.Name} idempotentHint");
            Assert.True(hints.OpenWorld == annotations.OpenWorldHint, $"{tool.Name} openWorldHint");
            Assert.False(string.IsNullOrWhiteSpace(tool.Description), $"{tool.Name} has no description");
        }
    }

    /// <summary>Asserts no tool takes an argument that could delete a file or names one.</summary>
    internal static void AssertNoFileDeletionArgument(IEnumerable<McpClientTool> tools)
    {
        foreach (var tool in tools)
        {
            var properties = tool.JsonSchema.TryGetProperty("properties", out var props) ? props.EnumerateObject().Select(p => p.Name).ToList() : [];
            // browse_catalog's includeDeleted filters releases by the delete history; it deletes nothing.
            Assert.DoesNotContain(properties, p => p.Contains("delete", StringComparison.OrdinalIgnoreCase) && p != "includeDeleted");
            Assert.DoesNotContain(properties, p => p.Contains("file", StringComparison.OrdinalIgnoreCase) && p != "fileId");
        }
    }

    private async Task<McpClient> ConnectAsync(ApiAppFactory app)
    {
        var transport = new HttpClientTransport(
            new HttpClientTransportOptions
            {
                Endpoint = new Uri(app.Server.BaseAddress, McpEndpoints.Route),
                TransportMode = HttpTransportMode.StreamableHttp,
                AdditionalHeaders = new Dictionary<string, string> { ["X-Api-Key"] = ApiAppFactory.Key },
            },
            app.CreateClient(),
            loggerFactory: null,
            ownsHttpClient: true);
        return await McpClient.CreateAsync(transport, cancellationToken: CancellationToken.None);
    }

    private async Task<T> SeedAsync<T>(T entity) where T : class
    {
        var dbFactory = factory.Services.GetRequiredService<IDbContextFactory<AppDbContext>>();
        await using (var db = await dbFactory.CreateDbContextAsync())
        {
            db.Add(entity);
            await db.SaveChangesAsync();
        }
        factory.Services.GetRequiredService<R18DevLibrarySnapshotCache>().Invalidate();
        return entity;
    }

    private async Task<T> ReadAsync<T>(Func<AppDbContext, Task<T>> read)
    {
        var dbFactory = factory.Services.GetRequiredService<IDbContextFactory<AppDbContext>>();
        await using var db = await dbFactory.CreateDbContextAsync();
        return await read(db);
    }

    private static async Task<CallToolResult> CallAsync(McpClient client, string tool, Dictionary<string, object?> args) =>
        await client.CallToolAsync(tool, args, cancellationToken: CancellationToken.None);

    private static string Text(CallToolResult result) => Assert.IsType<TextContentBlock>(Assert.Single(result.Content)).Text;

    private static JsonElement Structured(CallToolResult result)
    {
        Assert.True(result.IsError is not true, Text(result));
        return Assert.IsType<JsonElement>(result.StructuredContent);
    }

    // ---- tools/list ----

    [Fact]
    public async Task ToolsList_IsExactlyTheExpectedTools_WithEveryAnnotationSet()
    {
        await using var client = await ConnectAsync(factory);

        AssertTools(ExpectedTools, await client.ListToolsAsync(cancellationToken: CancellationToken.None));
    }

    [Fact]
    public async Task ToolsList_HasNoFileDeletionArgument_AndNoNfoWriteOrDestructiveTool()
    {
        await using var client = await ConnectAsync(factory);

        var tools = await client.ListToolsAsync(cancellationToken: CancellationToken.None);

        AssertNoFileDeletionArgument(tools);
        foreach (var tool in tools)
        {
            foreach (var word in new[] { "delete", "remove", "merge", "nfo_sync", "sync_nfo", "push", "grab", "write_nfo" })
            {
                // get_deleted_movies reads the delete history; it deletes nothing.
                if (tool.Name == "get_deleted_movies" && word == "delete")
                {
                    continue;
                }
                Assert.DoesNotContain(word, tool.Name, StringComparison.OrdinalIgnoreCase);
            }
            // rescan_movie may crop a landscape poster.jpg in place, as the web UI's Rescan does; it is the only one.
            Assert.True(tool.ProtocolTool.Annotations?.DestructiveHint == (tool.Name == "rescan_movie"), $"{tool.Name} destructive hint");
        }
        Assert.Equal(["get_movie_nfo_status"], tools.Select(t => t.Name).Where(n => n.Contains("nfo", StringComparison.OrdinalIgnoreCase)));
    }

    [Fact]
    public async Task ToolsList_StructuredToolsDeclareAnObjectOutputSchema()
    {
        await using var client = await ConnectAsync(factory);

        var tools = await client.ListToolsAsync(cancellationToken: CancellationToken.None);

        foreach (var tool in tools.Where(t => t.Name != "set_favorite"))
        {
            var schema = tool.ProtocolTool.OutputSchema;
            Assert.True(schema is { } s && s.GetProperty("type").GetString() == "object", $"{tool.Name} has no object output schema");
        }
    }

    [Theory]
    [InlineData("get_movie")]
    [InlineData("list_movies")]
    [InlineData("list_tasks")]
    [InlineData("tag_movie", "id")]
    [InlineData("set_favorite", "kind", "id", "isFavorite")]
    [InlineData("apply_movie_metadata", "fetchId", "fields")]
    [InlineData("bulk_update_movies", "movieIds")]
    [InlineData("search_releases")]
    [InlineData("get_download_history")]
    [InlineData("list_client_torrents")]
    [InlineData("take_over_torrent", "code", "hash")]
    public async Task ToolsList_OnlyTheNeededArgumentsAreRequired(string tool, params string[] required)
    {
        await using var client = await ConnectAsync(factory);

        var schema = (await client.ListToolsAsync(cancellationToken: CancellationToken.None)).Single(t => t.Name == tool).JsonSchema;

        var actual = schema.TryGetProperty("required", out var list) ? list.EnumerateArray().Select(r => r.GetString()!).Order().ToList() : [];
        Assert.Equal(required.Order(), actual);
    }

    // ---- tools/call ----

    [Fact]
    public async Task SearchLibrary_ReturnsTheContract_AsStructuredContentMatchingItsSchema()
    {
        await SeedAsync(new Movie { Code = "MCPSRCH-1", Status = MovieStatus.Got, MetaTitle = "Searchable" });
        await using var client = await ConnectAsync(factory);
        var schema = (await client.ListToolsAsync(cancellationToken: CancellationToken.None))
            .Single(t => t.Name == "search_library").ProtocolTool.OutputSchema!.Value;

        var result = await CallAsync(client, "search_library", new() { ["query"] = "MCPSRCH" });

        var content = Structured(result);
        var movie = Assert.Single(content.GetProperty("movies").EnumerateArray());
        Assert.Equal("MCPSRCH-1", movie.GetProperty("code").GetString());
        Assert.Equal("Got", movie.GetProperty("status").GetString());
        Assert.Equal("/movies/MCPSRCH-1", movie.GetProperty("webUrl").GetString());
        Assert.Contains("1 movies", Text(result));
        foreach (var property in content.EnumerateObject())
        {
            Assert.True(schema.GetProperty("properties").TryGetProperty(property.Name, out _), $"{property.Name} isn't in the output schema");
        }
        var movieSchema = schema.GetProperty("properties").GetProperty("movies").GetProperty("items");
        foreach (var property in movie.EnumerateObject())
        {
            Assert.True(movieSchema.GetProperty("properties").TryGetProperty(property.Name, out _), $"movies[].{property.Name} isn't in the output schema");
        }
    }

    [Fact]
    public async Task GetMovie_ByFuzzyCode_SaysWhatItMatched()
    {
        var seeded = await SeedAsync(new Movie { Code = "MCPGET-7", Status = MovieStatus.Missing });
        await using var client = await ConnectAsync(factory);

        var content = Structured(await CallAsync(client, "get_movie", new() { ["code"] = "mcpget007" }));

        Assert.Equal(seeded.Id, content.GetProperty("id").GetInt32());
        Assert.Equal("MCPGET-7", content.GetProperty("matchedCode").GetString());
    }

    [Fact]
    public async Task GetMovie_UnknownId_IsAToolError_NotAnException()
    {
        await using var client = await ConnectAsync(factory);

        var result = await CallAsync(client, "get_movie", new() { ["id"] = 987654 });

        Assert.True(result.IsError);
        Assert.Equal("Not found: No movie has the id 987654.", Text(result));
        Assert.Null(result.StructuredContent);
    }

    [Fact]
    public async Task GetMovie_IdAndCodeTogether_IsAnArgumentError()
    {
        await using var client = await ConnectAsync(factory);

        var result = await CallAsync(client, "get_movie", new() { ["id"] = 1, ["code"] = "ABP-1" });

        Assert.True(result.IsError);
        Assert.StartsWith("Invalid arguments:", Text(result));
    }

    [Fact]
    public async Task AddMovie_IsIdempotent_ThenSetStatusWrites()
    {
        await using var client = await ConnectAsync(factory);

        var first = Structured(await CallAsync(client, "add_movie", new() { ["code"] = "MCPADD-100" }));
        var second = Structured(await CallAsync(client, "add_movie", new() { ["code"] = "mcpadd00100" }));

        Assert.True(first.GetProperty("added").GetBoolean());
        Assert.False(second.GetProperty("added").GetBoolean());
        Assert.Equal("MCPADD-100", second.GetProperty("matchedCode").GetString());
        var id = first.GetProperty("movie").GetProperty("id").GetInt32();
        Assert.Equal(id, second.GetProperty("movie").GetProperty("id").GetInt32());
        Assert.Equal(1, await ReadAsync(db => db.Movies.CountAsync(m => m.Code!.StartsWith("MCPADD"))));

        var updated = Structured(await CallAsync(client, "set_movie_status", new() { ["id"] = id, ["status"] = "got" }));

        Assert.Equal("Got", updated.GetProperty("status").GetString());
        Assert.Equal(MovieStatus.Got, await ReadAsync(db => db.Movies.Where(m => m.Id == id).Select(m => m.Status).SingleAsync()));
    }

    [Fact]
    public async Task TagMovie_ByName_TakesOnlyAnApprovedExistingTag_AndNeverCreatesOne()
    {
        var movie = await SeedAsync(new Movie { Code = "MCPTAG-1" });
        var approved = await SeedAsync(new Tag { Name = "McpApproved" });
        await SeedAsync(new Tag { Name = "McpPending", NeedsReview = true });
        var tagCount = await ReadAsync(db => db.Tags.CountAsync());
        await using var client = await ConnectAsync(factory);

        var tagged = Structured(await CallAsync(client, "tag_movie", new() { ["id"] = movie.Id, ["tagName"] = "mcpapproved" }));
        var again = Structured(await CallAsync(client, "tag_movie", new() { ["id"] = movie.Id, ["tagName"] = "McpApproved" }));
        var pending = await CallAsync(client, "tag_movie", new() { ["id"] = movie.Id, ["tagName"] = "McpPending" });
        var unknown = await CallAsync(client, "tag_movie", new() { ["id"] = movie.Id, ["tagName"] = "McpNoSuchTag" });

        Assert.Contains(tagged.GetProperty("tags").EnumerateArray(), t => t.GetProperty("id").GetInt32() == approved.Id);
        Assert.Single(again.GetProperty("tags").EnumerateArray());
        Assert.True(pending.IsError);
        Assert.Contains("awaiting review", Text(pending));
        Assert.True(unknown.IsError);
        Assert.StartsWith("Not found:", Text(unknown));
        Assert.Equal(tagCount, await ReadAsync(db => db.Tags.CountAsync()));
        Assert.Equal([approved.Id], await ReadAsync(db => db.MovieTags.Where(mt => mt.MovieId == movie.Id).Select(mt => mt.TagId).ToListAsync()));
    }

    [Fact]
    public async Task TagMovie_ATagHeldOnlyThroughAClip_BecomesTheMoviesOwn()
    {
        var movie = await SeedAsync(new Movie { Code = "MCPTAG-2" });
        var tag = await SeedAsync(new Tag { Name = "McpClipOnly" });
        await SeedAsync(new MovieTag { MovieId = movie.Id, TagId = tag.Id, IsExplicit = false, FromClips = true });
        await using var client = await ConnectAsync(factory);

        var result = await CallAsync(client, "tag_movie", new() { ["id"] = movie.Id, ["tagId"] = tag.Id });

        Assert.True(result.IsError is not true, Text(result));
        var link = await ReadAsync(db => db.MovieTags.SingleAsync(mt => mt.MovieId == movie.Id && mt.TagId == tag.Id));
        Assert.True(link.IsExplicit);
        Assert.True(link.FromClips);
    }

    [Fact]
    public async Task TagMovie_ByIdRefusesATagAwaitingReview_AsByName()
    {
        var movie = await SeedAsync(new Movie { Code = "MCPTAG-3" });
        var pending = await SeedAsync(new Tag { Name = "McpPendingById", NeedsReview = true });
        await using var client = await ConnectAsync(factory);

        var result = await CallAsync(client, "tag_movie", new() { ["id"] = movie.Id, ["tagId"] = pending.Id });
        var bulk = await CallAsync(client, "bulk_update_movies", new() { ["movieIds"] = new[] { movie.Id }, ["addTagIds"] = new[] { pending.Id } });

        Assert.True(result.IsError);
        Assert.Contains("awaiting review", Text(result));
        Assert.True(bulk.IsError);
        Assert.Contains("awaiting review", Text(bulk));
        Assert.Empty(await ReadAsync(db => db.MovieTags.Where(mt => mt.MovieId == movie.Id).ToListAsync()));
    }

    [Fact]
    public async Task UntagMovie_WithoutTheTag_LeavesItAsItIs()
    {
        var movie = await SeedAsync(new Movie { Code = "MCPUNTAG-1" });
        var tag = await SeedAsync(new Tag { Name = "McpUntag" });
        await using var client = await ConnectAsync(factory);

        Structured(await CallAsync(client, "tag_movie", new() { ["id"] = movie.Id, ["tagId"] = tag.Id }));
        var removed = Structured(await CallAsync(client, "untag_movie", new() { ["id"] = movie.Id, ["tagId"] = tag.Id }));
        var again = Structured(await CallAsync(client, "untag_movie", new() { ["id"] = movie.Id, ["tagId"] = tag.Id }));

        Assert.Empty(removed.GetProperty("tags").EnumerateArray());
        Assert.Empty(again.GetProperty("tags").EnumerateArray());
    }

    [Fact]
    public async Task BulkUpdateMovies_MoreThan200Ids_IsAnArgumentError()
    {
        await using var client = await ConnectAsync(factory);

        var result = await CallAsync(client, "bulk_update_movies", new()
        {
            ["movieIds"] = Enumerable.Range(1, 201).ToArray(),
            ["isFavorite"] = true,
        });

        Assert.True(result.IsError);
        Assert.Contains("between 1 and 200", Text(result));
    }

    [Fact]
    public async Task ApplyMovieMetadata_UnknownFetchId_IsExpired()
    {
        await using var client = await ConnectAsync(factory);

        var result = await CallAsync(client, "apply_movie_metadata", new() { ["fetchId"] = "0123456789abcdef", ["fields"] = new[] { "title" } });

        Assert.True(result.IsError);
        Assert.StartsWith("Expired:", Text(result));
    }

    [Fact]
    public async Task FetchMovieMetadata_JavinizerNotConfigured_IsNotAvailable()
    {
        var movie = await SeedAsync(new Movie { Code = "MCPFETCH-1" });
        await using var client = await ConnectAsync(factory);

        var result = await CallAsync(client, "fetch_movie_metadata", new() { ["id"] = movie.Id });

        Assert.True(result.IsError);
        Assert.Equal("Not available: javinizer-go isn't configured.", Text(result));
    }

    [Fact]
    public async Task RunTask_UnknownSlug_IsNotFound()
    {
        await using var client = await ConnectAsync(factory);

        var result = await CallAsync(client, "run_task", new() { ["slug"] = "no-such-task" });

        Assert.True(result.IsError);
        Assert.Equal("Not found: No task has the slug \"no-such-task\".", Text(result));
    }

    // ---- compact results ----

    /// <summary>The properties of <paramref name="tool"/>'s output schema.</summary>
    private static async Task<HashSet<string>> OutputPropertiesAsync(McpClient client, string tool) =>
        (await client.ListToolsAsync(cancellationToken: CancellationToken.None)).Single(t => t.Name == tool).ProtocolTool.OutputSchema!.Value
            .GetProperty("properties").EnumerateObject().Select(p => p.Name).ToHashSet();

    /// <summary>A Got movie with a long description, 30 tags and a file: everything get_movie shows and a write tool
    /// shouldn't send back.</summary>
    private async Task<Movie> SeedBigMovieAsync(string code)
    {
        var movie = new Movie
        {
            Code = code,
            Status = MovieStatus.Got,
            MetaTitle = "Big Movie",
            MetaDescription = new string('x', 4000),
            MetaStudio = "Studio",
        };
        movie.MovieFiles.Add(new MovieFile { FileName = $"{code}.mp4", VersionTag = "Original", IsPrimary = true, FileSizeBytes = 100 });
        for (var i = 0; i < 30; i++)
        {
            movie.MovieTags.Add(new MovieTag { Tag = new Tag { Name = $"{code} Tag {i}" }, IsExplicit = true });
        }
        return await SeedAsync(movie);
    }

    [Fact]
    public async Task MovieWriteTools_AnswerTheCompactState_NotTheFullDetail()
    {
        var movie = await SeedBigMovieAsync("MCPSTATE-1");
        await using var client = await ConnectAsync(factory);
        var expected = new[] { "id", "code", "title", "status", "isFavorite", "hasBrokenBFrames", "tags", "cast", "review", "nfoDrift", "webUrl" };

        var result = await CallAsync(client, "set_broken_bframes", new() { ["id"] = movie.Id, ["value"] = true });
        var favorite = Structured(await CallAsync(client, "set_favorite", new() { ["kind"] = "movie", ["id"] = movie.Id, ["isFavorite"] = true }));
        var detail = Structured(await CallAsync(client, "get_movie", new() { ["id"] = movie.Id }));

        var state = Structured(result);
        Assert.Equal(expected.Order(), state.EnumerateObject().Select(p => p.Name).Order());
        Assert.Equal(expected.Order(), (await OutputPropertiesAsync(client, "set_broken_bframes")).Order());
        Assert.True(state.GetProperty("hasBrokenBFrames").GetBoolean());
        Assert.Equal("Got", state.GetProperty("status").GetString());
        Assert.Equal("None", state.GetProperty("nfoDrift").GetString());
        Assert.Equal(30, state.GetProperty("tags").GetArrayLength());
        Assert.Equal(["id", "label"], state.GetProperty("tags")[0].EnumerateObject().Select(p => p.Name));
        Assert.True(favorite.GetProperty("isFavorite").GetBoolean());
        Assert.Equal(expected.Order(), favorite.EnumerateObject().Select(p => p.Name).Order());
        // The full detail carries the 4000-character description; the state stays small whatever the movie holds.
        Assert.True(detail.GetRawText().Length > 5000, $"get_movie is {detail.GetRawText().Length} characters");
        Assert.True(state.GetRawText().Length < 2000, $"the state is {state.GetRawText().Length} characters");
    }

    [Fact]
    public async Task ReviewMovie_AnswersTheStateWithItsReview()
    {
        var movie = await SeedAsync(new Movie { Code = "MCPREVIEW-1", Status = MovieStatus.Got });
        await using var client = await ConnectAsync(factory);

        var blacklisted = Structured(await CallAsync(client, "review_movie", new() { ["id"] = movie.Id, ["action"] = "blacklist" })).GetProperty("review");
        var snoozed = Structured(await CallAsync(client, "review_movie", new() { ["id"] = movie.Id, ["action"] = "snooze" })).GetProperty("review");
        var reviewed = Structured(await CallAsync(client, "review_movie", new() { ["id"] = movie.Id, ["action"] = "reviewed" })).GetProperty("review");
        var unblacklisted = Structured(await CallAsync(client, "review_movie", new() { ["id"] = movie.Id, ["action"] = "unblacklist" })).GetProperty("review");
        var detail = Structured(await CallAsync(client, "get_movie", new() { ["id"] = movie.Id })).GetProperty("review");

        Assert.True(blacklisted.GetProperty("blacklisted").GetBoolean());
        Assert.Equal(JsonValueKind.Null, blacklisted.GetProperty("snoozedUntil").ValueKind);
        Assert.True(snoozed.GetProperty("snoozedUntil").GetDateTime() > DateTime.UtcNow.AddDays(89));
        Assert.Equal(JsonValueKind.Null, snoozed.GetProperty("lastReviewedAt").ValueKind);
        Assert.Equal(JsonValueKind.String, reviewed.GetProperty("lastReviewedAt").ValueKind);
        Assert.False(unblacklisted.GetProperty("blacklisted").GetBoolean());
        Assert.Equal(unblacklisted.GetRawText(), detail.GetRawText());
    }

    [Fact]
    public async Task UpdateMovieMetadata_AnswersTheStateAndTheEditedFields()
    {
        var movie = await SeedAsync(new Movie { Code = "MCPMETA-1", MetaTitle = "Old", MetaSeries = "Series", MetaStudio = "Kept", MetaDescription = new string('d', 3000) });
        await using var client = await ConnectAsync(factory);

        var result = Structured(await CallAsync(client, "update_movie_metadata", new() { ["id"] = movie.Id, ["title"] = "New", ["series"] = "", ["releaseDate"] = "2024-05-01" }));

        Assert.Equal("New", result.GetProperty("movie").GetProperty("title").GetString());
        var fields = result.GetProperty("fields");
        Assert.Equal(["releaseDate", "series", "title"], fields.EnumerateObject().Select(p => p.Name).Order());
        Assert.Equal("New", fields.GetProperty("title").GetString());
        Assert.Equal(JsonValueKind.Null, fields.GetProperty("series").ValueKind);
        Assert.Equal("2024-05-01", fields.GetProperty("releaseDate").GetString());
        Assert.False(result.GetProperty("movie").TryGetProperty("description", out _));
        Assert.Equal("Kept", await ReadAsync(db => db.Movies.Where(m => m.Id == movie.Id).Select(m => m.MetaStudio).SingleAsync()));
    }

    // ---- tags and discovery ----

    [Fact]
    public async Task ListTags_PagesWithSkipAndTake()
    {
        await SeedAsync(new Tag { Name = "Mcppage A" });
        await SeedAsync(new Tag { Name = "Mcppage B" });
        await SeedAsync(new Tag { Name = "Mcppage C" });
        await using var client = await ConnectAsync(factory);

        var result = await CallAsync(client, "list_tags", new() { ["query"] = "mcppage", ["skip"] = 1, ["take"] = 1 });
        var tooMany = await CallAsync(client, "list_tags", new() { ["take"] = 501 });

        var page = Structured(result);
        Assert.Equal(["Mcppage B"], page.GetProperty("items").EnumerateArray().Select(t => t.GetProperty("name").GetString()));
        Assert.Equal(3, page.GetProperty("total").GetInt32());
        Assert.Equal("1 of 3 tags (from 1).", Text(result));
        Assert.StartsWith("Invalid arguments:", Text(tooMany));
    }

    [Fact]
    public async Task BulkTriageTags_CountsOnlyTheTagsItApproved()
    {
        var pending = await SeedAsync(new Tag { Name = "Mcpbulk Pending", NeedsReview = true });
        var approved = await SeedAsync(new Tag { Name = "Mcpbulk Approved" });
        await using var client = await ConnectAsync(factory);

        var first = Structured(await CallAsync(client, "bulk_triage_tags", new() { ["tagIds"] = new[] { pending.Id, approved.Id }, ["action"] = "approve" }));
        var again = Structured(await CallAsync(client, "bulk_triage_tags", new() { ["tagIds"] = new[] { pending.Id }, ["action"] = "approve" }));

        Assert.Equal(1, first.GetProperty("updated").GetInt32());
        Assert.Equal(0, again.GetProperty("updated").GetInt32());
    }

    [Fact]
    public async Task DiscoveryCandidates_ListSlimByStudio_AndGetOneInFull()
    {
        var gallery = Enumerable.Range(1, 40).Select(i => $"https://cdn.studio.example/image/2/content/86354/gallery-{i:D2}.jpg").ToList();
        var first = await SeedAsync(new DiscoveredMovieCandidate
        {
            Code = "MCPDISC-1",
            Title = "First",
            Studio = "McpStudio ONE",
            SourceName = "McpOne",
            CoverImageUrl = "https://cdn.studio.example/cover.jpg",
            GalleryImageUrls = gallery,
            ActressNames = ["Somebody"],
            ReleaseDate = new DateTime(2026, 12, 1),
        });
        await SeedAsync(new DiscoveredMovieCandidate { Code = "MCPDISC-2", Title = "Second", Studio = "McpStudio ONE", SourceName = "McpOne", ReleaseDate = new DateTime(2026, 11, 1) });
        await SeedAsync(new DiscoveredMovieCandidate { Code = "MCPDISC-3", Title = "Other", Studio = "McpStudio TWO", SourceName = "McpTwo" });
        await using var client = await ConnectAsync(factory);

        var list = Structured(await CallAsync(client, "list_discovery_candidates", new() { ["studio"] = "mcpone", ["take"] = 1 }));
        var full = Structured(await CallAsync(client, "get_discovery_candidate", new() { ["id"] = first.Id }));
        var unknown = await CallAsync(client, "get_discovery_candidate", new() { ["id"] = 987654 });

        Assert.Equal(2, list.GetProperty("total").GetInt32());
        var item = Assert.Single(list.GetProperty("items").EnumerateArray());
        Assert.Equal(first.Id, item.GetProperty("id").GetInt32());
        Assert.Equal("McpStudio ONE", item.GetProperty("studio").GetString());
        Assert.False(item.TryGetProperty("galleryUrls", out _));
        Assert.Equal("Somebody", item.GetProperty("actresses")[0].GetProperty("name").GetString());
        Assert.Equal(40, full.GetProperty("galleryUrls").GetArrayLength());
        Assert.Equal("New", full.GetProperty("status").GetString());
        Assert.True(item.GetRawText().Length * 5 < full.GetRawText().Length, $"item {item.GetRawText().Length}, full {full.GetRawText().Length}");
        Assert.StartsWith("Not found:", Text(unknown));
    }

    // ---- raw JSON-RPC and auth ----

    private static HttpRequestMessage Post(string json, string? key = ApiAppFactory.Key, string? protocolVersion = null)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, McpEndpoints.Route)
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json"),
        };
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));
        if (key is not null) request.Headers.Add("X-Api-Key", key);
        if (protocolVersion is not null) request.Headers.Add("MCP-Protocol-Version", protocolVersion);
        return request;
    }

    private static string Initialize => JsonSerializer.Serialize(new
    {
        jsonrpc = "2.0",
        id = 1,
        method = "initialize",
        @params = new { protocolVersion = RawProtocolVersion, capabilities = new { }, clientInfo = new { name = "raw-test", version = "1" } },
    });

    /// <summary>The JSON-RPC message in a Streamable HTTP response, sent as JSON or as one SSE event.</summary>
    private static async Task<JsonElement> RpcAsync(HttpResponseMessage response)
    {
        var body = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"{(int)response.StatusCode}: {body}");
        var json = response.Content.Headers.ContentType?.MediaType == "text/event-stream"
            ? string.Join("", body.Split('\n').Where(l => l.StartsWith("data:", StringComparison.Ordinal)).Select(l => l["data:".Length..].Trim()))
            : body;
        using var document = JsonDocument.Parse(json);
        return document.RootElement.Clone();
    }

    // ---- downloads (every integration blank) ----

    [Fact]
    public async Task DownloadTools_NeedingProwlarrOrQBittorrent_AreNotAvailable_WhileTheyArentConfigured()
    {
        await SeedAsync(new Movie { Code = "MCPDL-1" });
        await using var client = await ConnectAsync(factory);

        var search = await CallAsync(client, "search_releases", new() { ["code"] = "mcpdl001" });
        var torrents = await CallAsync(client, "list_client_torrents", new() { ["status"] = "finished" });
        var takeover = await CallAsync(client, "take_over_torrent", new() { ["hash"] = "abc", ["code"] = "MCPDL-1" });

        Assert.Equal("Not available: Prowlarr isn't configured.", Text(search));
        Assert.Equal("Not available: qBittorrent isn't configured.", Text(torrents));
        Assert.Equal("Not available: qBittorrent isn't configured.", Text(takeover));
    }

    [Fact]
    public async Task GetDownloadQueue_AndStatus_ReadTheQueue_WithoutLiveProgress()
    {
        var movie = await SeedAsync(new Movie { Code = "MCPDL-2" });
        await SeedAsync(new TorrentDownload { MovieId = movie.Id, MovieCode = "MCPDL-2", ReleaseTitle = "MCPDL-2 1080p", Status = TorrentDownloadStatus.Error });
        await using var client = await ConnectAsync(factory);

        var queue = Structured(await CallAsync(client, "get_download_queue", new()));
        var status = Structured(await CallAsync(client, "get_queue_status", new()));

        Assert.False(queue.GetProperty("liveProgress").GetBoolean());
        var item = queue.GetProperty("items").EnumerateArray().Single(i => i.GetProperty("movieCode").GetString() == "MCPDL-2");
        Assert.Equal("error", item.GetProperty("status").GetString());
        Assert.True(status.GetProperty("errors").GetInt32() >= 1);
        Assert.Equal(queue.GetProperty("items").GetArrayLength(), status.GetProperty("count").GetInt32());
    }

    [Fact]
    public async Task GetDownloadHistory_Since_AndGetDeletedMovies()
    {
        var movie = await SeedAsync(new Movie { Code = "MCPDL-3" });
        var since = new DateTime(2097, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        await SeedAsync(new TorrentDownload { MovieId = movie.Id, MovieCode = "MCPDL-3", ReleaseTitle = "before", RemovedFromClientAt = since.AddSeconds(-1) });
        await SeedAsync(new TorrentDownload { MovieId = movie.Id, MovieCode = "MCPDL-3", ReleaseTitle = "after", SortedAt = since.AddSeconds(1) });
        await SeedAsync(new DeletedMovie { Code = "MCPDEL-1", NormalizedCode = "MCPDEL-1", CanonicalKey = "MCPDEL1", DeletedAt = since, PreviousStatus = MovieStatus.Missing });
        await using var client = await ConnectAsync(factory);

        var history = Structured(await CallAsync(client, "get_download_history", new() { ["since"] = "2097-01-01T00:00:00Z" }));
        var badSince = await CallAsync(client, "get_download_history", new() { ["since"] = "next week" });
        var deleted = Structured(await CallAsync(client, "get_deleted_movies", new() { ["take"] = 1 }));

        Assert.Equal(["after"], history.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("releaseTitle").GetString()));
        Assert.StartsWith("Invalid arguments:", Text(badSince));
        Assert.Equal("MCPDEL-1", Assert.Single(deleted.GetProperty("items").EnumerateArray()).GetProperty("code").GetString());
    }

    [Fact]
    public async Task RawJsonRpc_InitializeThenToolsListThenCall_WorkStatelessly()
    {
        var client = factory.CreateClient();

        var initialize = await client.SendAsync(Post(Initialize));
        var init = await RpcAsync(initialize);
        Assert.Equal("Javbuddy", init.GetProperty("result").GetProperty("serverInfo").GetProperty("name").GetString());
        Assert.False(initialize.Headers.Contains("Mcp-Session-Id"));

        var list = await RpcAsync(await client.SendAsync(
            Post("""{"jsonrpc":"2.0","id":2,"method":"tools/list"}""", protocolVersion: RawProtocolVersion)));
        Assert.Equal(ExpectedTools.Count, list.GetProperty("result").GetProperty("tools").GetArrayLength());

        var call = await RpcAsync(await client.SendAsync(
            Post("""{"jsonrpc":"2.0","id":3,"method":"tools/call","params":{"name":"parse_release_title","arguments":{"title":"[Grp] MCPRAW-001 1080p.mp4"}}}""", protocolVersion: RawProtocolVersion)));
        var result = call.GetProperty("result");
        Assert.False(result.TryGetProperty("isError", out var isError) && isError.GetBoolean());
        Assert.Equal("MCPRAW-001", result.GetProperty("structuredContent").GetProperty("code").GetString());
        Assert.Equal("untracked", result.GetProperty("structuredContent").GetProperty("status").GetString());
    }

    [Fact]
    public async Task NoKey_Is401()
    {
        var response = await factory.CreateClient().SendAsync(Post(Initialize, key: null));

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
    }

    [Fact]
    public async Task WrongKey_Is401()
    {
        var response = await factory.CreateClient().SendAsync(Post(Initialize, key: "wrong-key"));

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
    }

    [Fact]
    public async Task BearerKey_IsAccepted()
    {
        var request = Post(Initialize, key: null);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", ApiAppFactory.Key);

        var response = await factory.CreateClient().SendAsync(request);

        await RpcAsync(response);
    }
}

/// <summary>/mcp while the server is off: <c>Mcp__Enabled=false</c>, or no API key at all.</summary>
public sealed class McpDisabledEndpointsTests
{
    private sealed class McpDisabledAppFactory : ApiAppFactory
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            base.ConfigureWebHost(builder);
            builder.UseSetting("Mcp:Enabled", "false");
        }
    }

    private static async Task AssertNotFoundAsync(ApiAppFactory app)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, McpEndpoints.Route)
        {
            Content = new StringContent("""{"jsonrpc":"2.0","id":1,"method":"tools/list"}""", Encoding.UTF8, "application/json"),
        };
        request.Headers.Add("X-Api-Key", ApiAppFactory.Key);
        request.Headers.Accept.ParseAdd("application/json, text/event-stream");

        var response = await app.CreateClient().SendAsync(request);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.NotEqual("text/html", response.Content.Headers.ContentType?.MediaType);
    }

    [Fact]
    public async Task McpEnabledFalse_Is404_WhileTheRestApiStaysOn()
    {
        using var app = new McpDisabledAppFactory();

        await AssertNotFoundAsync(app);
        var client = app.CreateClient();
        client.DefaultRequestHeaders.Add("X-Api-Key", ApiAppFactory.Key);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/v1/system/tasks")).StatusCode);
    }

    [Fact]
    public async Task NoApiKey_Is404()
    {
        using var app = new NoApiKeyAppFactory();

        await AssertNotFoundAsync(app);
    }
}

/// <summary>/mcp with <c>Mcp__AllowDestructive=true</c>, Prowlarr and qBittorrent substituted: exactly the two
/// destructive download tools are added, marked destructive, and they grab and remove through the same operations as
/// the REST routes, never deleting downloaded files.</summary>
public sealed class McpAllowDestructiveEndpointsTests : IClassFixture<McpAllowDestructiveEndpointsTests.AllowDestructiveAppFactory>
{
    public sealed class AllowDestructiveAppFactory : FakeIntegrationsApiAppFactory
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            base.ConfigureWebHost(builder);
            builder.UseSetting("Mcp:AllowDestructive", "true");
        }
    }

    private readonly AllowDestructiveAppFactory factory;

    public McpAllowDestructiveEndpointsTests(AllowDestructiveAppFactory factory)
    {
        this.factory = factory;
        factory.ResetDownloadClients();
    }

    private async Task<McpClient> ConnectAsync()
    {
        var transport = new HttpClientTransport(
            new HttpClientTransportOptions
            {
                Endpoint = new Uri(factory.Server.BaseAddress, McpEndpoints.Route),
                TransportMode = HttpTransportMode.StreamableHttp,
                AdditionalHeaders = new Dictionary<string, string> { ["X-Api-Key"] = ApiAppFactory.Key },
            },
            factory.CreateClient(),
            loggerFactory: null,
            ownsHttpClient: true);
        return await McpClient.CreateAsync(transport, cancellationToken: CancellationToken.None);
    }

    private async Task<T> SeedAsync<T>(T entity) where T : class
    {
        var dbFactory = factory.Services.GetRequiredService<IDbContextFactory<AppDbContext>>();
        await using (var db = await dbFactory.CreateDbContextAsync())
        {
            db.Add(entity);
            await db.SaveChangesAsync();
        }
        factory.Services.GetRequiredService<R18DevLibrarySnapshotCache>().Invalidate();
        return entity;
    }

    private async Task<T> ReadAsync<T>(Func<AppDbContext, Task<T>> read)
    {
        var dbFactory = factory.Services.GetRequiredService<IDbContextFactory<AppDbContext>>();
        await using var db = await dbFactory.CreateDbContextAsync();
        return await read(db);
    }

    private static string Text(CallToolResult result) => Assert.IsType<TextContentBlock>(Assert.Single(result.Content)).Text;

    private static JsonElement Structured(CallToolResult result)
    {
        Assert.True(result.IsError is not true, Text(result));
        return Assert.IsType<JsonElement>(result.StructuredContent);
    }

    private static async Task<CallToolResult> CallAsync(McpClient client, string tool, Dictionary<string, object?> args) =>
        await client.CallToolAsync(tool, args, cancellationToken: CancellationToken.None);

    [Fact]
    public async Task ToolsList_AddsExactlyTheDestructiveTools_MarkedDestructive_WithNoFileDeletionArgument()
    {
        await using var client = await ConnectAsync();

        var tools = await client.ListToolsAsync(cancellationToken: CancellationToken.None);

        var expected = McpEndpointsTests.ExpectedTools.Concat(McpEndpointsTests.ExpectedDestructiveTools).ToDictionary();
        McpEndpointsTests.AssertTools(expected, tools);
        // rescan_movie is destructive-hinted (it may crop a poster.jpg) but is always on, so it isn't one of the added tools.
        Assert.Equal(McpEndpointsTests.ExpectedDestructiveTools.Keys.Append("rescan_movie").Order(), tools.Where(t => t.ProtocolTool.Annotations?.DestructiveHint == true).Select(t => t.Name).Order());
        McpEndpointsTests.AssertNoFileDeletionArgument(tools);
    }

    [Fact]
    public async Task SearchReleases_ThenGrabRelease_QueuesTheDownload_AndUsesTheReleaseIdUp()
    {
        var movie = await SeedAsync(new Movie { Code = "MCPGRAB-1" });
        factory.Prowlarr.GetBaseUrlAsync(Arg.Any<CancellationToken>()).Returns("http://prowlarr.test");
        factory.QBittorrent.GetBaseUrlAsync(Arg.Any<CancellationToken>()).Returns("http://qbittorrent.test");
        factory.Prowlarr.SearchAsync("MCPGRAB-1", Arg.Any<CancellationToken>()).Returns(new ProwlarrSearchResult(true,
            [new ReleaseResourceDto { Title = "MCPGRAB-1 1080p", Indexer = "Nyaa", Seeders = 9, MagnetUrl = "magnet:?xt=urn:btih:mcpgrab1" }], null));
        factory.QBittorrent.AddMagnetAsync("MCPGRAB-1", "magnet:?xt=urn:btih:mcpgrab1", Arg.Any<CancellationToken>()).Returns(new QBittorrentAddResult(true, null));
        await using var client = await ConnectAsync();

        var search = Structured(await CallAsync(client, "search_releases", new() { ["code"] = "mcpgrab001" }));
        var releaseId = search.GetProperty("releases")[0].GetProperty("releaseId").GetString();
        var grab = Structured(await CallAsync(client, "grab_release", new() { ["movieId"] = movie.Id, ["releaseId"] = releaseId }));
        var again = await CallAsync(client, "grab_release", new() { ["movieId"] = movie.Id, ["releaseId"] = releaseId });

        Assert.Equal(movie.Id, search.GetProperty("movieId").GetInt32());
        Assert.Equal("MCPGRAB-1 1080p", grab.GetProperty("title").GetString());
        Assert.StartsWith("Expired:", Text(again));
        await factory.QBittorrent.Received(1).AddMagnetAsync("MCPGRAB-1", Arg.Any<string>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task RemoveDownload_RemovesTheTorrentButNeverItsFiles_AndRefusesIdsNotInTheQueue()
    {
        var movie = await SeedAsync(new Movie { Code = "MCPRM-1" });
        var row = await SeedAsync(new TorrentDownload { MovieId = movie.Id, MovieCode = "MCPRM-1", Hash = "mcprm1hash", Status = TorrentDownloadStatus.Seeding });
        factory.QBittorrent.GetBaseUrlAsync(Arg.Any<CancellationToken>()).Returns("http://qbittorrent.test");
        factory.QBittorrent.DeleteTorrentAsync(Arg.Any<string>(), Arg.Any<bool>(), Arg.Any<CancellationToken>()).Returns(true);
        await using var client = await ConnectAsync();

        var unknown = await CallAsync(client, "remove_download", new() { ["ids"] = new[] { row.Id, 987654 } });
        var removed = Structured(await CallAsync(client, "remove_download", new() { ["ids"] = new[] { row.Id } }));

        Assert.StartsWith("Not found:", Text(unknown));
        Assert.Equal([row.Id], removed.GetProperty("removed").EnumerateArray().Select(i => i.GetInt32()));
        await factory.QBittorrent.Received(1).DeleteTorrentAsync("mcprm1hash", false, Arg.Any<CancellationToken>());
        await factory.QBittorrent.DidNotReceive().DeleteTorrentAsync(Arg.Any<string>(), true, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task RemoveDownload_WhenQBittorrentDoesNotDeleteTheTorrent_IsAToolError_AndKeepsTheDownload()
    {
        var movie = await SeedAsync(new Movie { Code = "MCPRM-2" });
        var row = await SeedAsync(new TorrentDownload { MovieId = movie.Id, MovieCode = "MCPRM-2", Hash = "mcprm2hash", Status = TorrentDownloadStatus.Seeding });
        factory.QBittorrent.GetBaseUrlAsync(Arg.Any<CancellationToken>()).Returns("http://qbittorrent.test");
        factory.QBittorrent.DeleteTorrentAsync(Arg.Any<string>(), Arg.Any<bool>(), Arg.Any<CancellationToken>()).Returns(false);
        await using var client = await ConnectAsync();

        var result = await CallAsync(client, "remove_download", new() { ["ids"] = new[] { row.Id } });

        Assert.True(result.IsError);
        Assert.Null((await ReadAsync(db => db.TorrentDownloads.SingleAsync(d => d.Id == row.Id))).RemovedFromClientAt);
    }
}
