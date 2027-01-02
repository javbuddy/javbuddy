using System.Text.Json;
using Javbuddy.Data;
using Javbuddy.Models;
using Javbuddy.Services.Movies;
using Javbuddy.Services.Prowlarr;
using Javbuddy.Services.R18Dev;
using Javbuddy.Tests.TestSupport;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using NSubstitute;

namespace Javbuddy.Tests.Startup;

/// <summary>What an MCP tool's answer says so that an assistant knows how to go on: which releases are the movie's, whose movies
/// it lists, which names are close to one that finds nothing. Each test has its own app.</summary>
public sealed class McpNextStepTests : IDisposable
{
    private readonly McpAllToolsAppFactory app = new();

    public void Dispose() => app.Dispose();

    private IDbContextFactory<AppDbContext> Db => app.Services.GetRequiredService<IDbContextFactory<AppDbContext>>();

    private static async Task<CallToolResult> CallAsync(McpClient client, string tool, Dictionary<string, object?> args) =>
        await client.CallCheckedAsync(tool, args);

    private static string Text(CallToolResult result) => Assert.IsType<TextContentBlock>(result.Content[0]).Text;

    private static JsonElement Structured(CallToolResult result)
    {
        Assert.True(result.IsError is not true, Text(result));
        return Assert.IsType<JsonElement>(result.StructuredContent);
    }

    [Theory]
    [InlineData("0 of 0 releases for ABC-123 (movie id 1).")]
    [InlineData("1 of 1 release for ABC-123 (movie id 1), naming it.", "ABC-123 1080p")]
    [InlineData("1 of 1 release for ABC-123 (movie id 1), not naming it.", "ABC-124 1080p")]
    [InlineData("2 of 2 releases for ABC-123 (movie id 1), all of these naming it.", "ABC-123 1080p", "abc00123 720p")]
    [InlineData("3 of 3 releases for ABC-123 (movie id 1), 1 of these naming it.", "ABC-123 1080p", "ABC-124", "No code")]
    [InlineData("2 of 2 releases for ABC-123 (movie id 1), none of these naming it.", "ABC-124", "No code")]
    public async Task SearchReleases_SaysHowManyNameTheMovie(string summary, params string[] titles)
    {
        await Db.AddAsync(new Movie { Id = 1, Code = "ABC-123" });
        app.Prowlarr.GetBaseUrlAsync(Arg.Any<CancellationToken>()).Returns("http://prowlarr.test");
        app.Prowlarr.SearchAsync("ABC-123", Arg.Any<CancellationToken>()).Returns(new ProwlarrSearchResult(true,
            [.. titles.Select((title, i) => new ReleaseResourceDto { Title = title, Indexer = "Nyaa", Seeders = 9 - i, MagnetUrl = $"magnet:?xt=urn:btih:next{i}" })], null));
        await using var client = await app.ConnectMcpAsync();

        Assert.Equal(summary, Text(await CallAsync(client, "search_releases", new() { ["code"] = "abc123" })));
    }

    [Fact]
    public async Task BulkUpdateMovies_WarnsAsSetMovieStatusDoes_AndCountsTheWarnings()
    {
        var bare = new Movie { Code = "ABC-123" };
        var owned = new Movie { Code = "ABC-124", Status = MovieStatus.Got, LocalFileSizeBytes = 1, MediaVideoFileName = "ABC-124.mp4" };
        await Db.AddRangeAsync(bare, owned);
        await using var client = await app.ConnectMcpAsync();
        Task<CallToolResult> EditAsync(string argument, object value) => CallAsync(client, "bulk_update_movies", new() { ["movieIds"] = new[] { bare.Id, owned.Id }, [argument] = value });
        static IEnumerable<string?> Warnings(CallToolResult result) =>
            Structured(result).GetProperty("items").EnumerateArray().Select(i => i.TryGetProperty("warning", out var warning) ? warning.GetString() : null);

        var got = await EditAsync("status", "got");
        var again = await EditAsync("status", "got");
        var singleAgain = await CallAsync(client, "set_movie_status", new() { ["movieId"] = bare.Id, ["status"] = "got" });
        var wanted = await EditAsync("status", "wanted");
        var favorite = await EditAsync("isFavorite", true);
        var single = await CallAsync(client, "set_movie_status", new() { ["movieId"] = bare.Id, ["status"] = "got" });

        Assert.Equal([MovieFlags.GotWithoutFiles, null], Warnings(got));
        Assert.Equal("1 of 2 movies changed, 1 already as asked, 1 with a warning.", Text(got));
        // Also for a status the movie already had.
        Assert.Equal([MovieFlags.GotWithoutFiles, null], Warnings(again));
        Assert.Equal("0 of 2 movies changed, 2 already as asked, 1 with a warning.", Text(again));
        Assert.Equal(MovieFlags.GotWithoutFiles, Structured(singleAgain).GetProperty("warning").GetString());
        Assert.Equal([null, MovieFlags.WantedWithFiles], Warnings(wanted));
        Assert.Equal("2 of 2 movies changed, 1 with a warning.", Text(wanted));
        Assert.Equal([null, null], Warnings(favorite));
        Assert.Equal("2 of 2 movies changed.", Text(favorite));
        Assert.Equal(Warnings(got).First(), Structured(single).GetProperty("warning").GetString());
    }

    [Theory]
    [InlineData("velvet", null, " The studio filter finds nothing for \"velvet\". Close names: \"Velvet Orbit\".")]
    [InlineData("Sunfield", null, " The studio filter finds nothing for \"Sunfield\".")]
    [InlineData(null, "drama", " The genre filter finds nothing for \"drama\". Close names: \"Drama\".")]
    [InlineData("velvet", "Dramma", " The studio filter finds nothing for \"velvet\". Close names: \"Velvet Orbit\". The genre filter finds nothing for \"Dramma\". Close names: \"Drama\".")]
    // The catalog has both, only not together.
    [InlineData("velvet orbit", "Drama", "")]
    [InlineData(" ", "", "")]
    public async Task BrowseCatalog_AStudioOrGenreTheFilterDoesNotFind_GetsCloseNames(string? studio, string? genre, string note)
    {
        app.Browse.GetStateAsync(default).ReturnsForAnyArgs(new R18DevCatalogState(true, R18DevCatalogAvailability.Ready));
        app.Browse.CountAsync(default!, default).ReturnsForAnyArgs(new R18DevCatalogCounts(0, 0, 0, 0));
        app.Browse.BrowseRangeAsync(default!, default, default, default).ReturnsForAnyArgs(new R18DevReleaseBrowseResult(true, R18DevCatalogAvailability.Ready, []));
        app.Browse.GetStudiosAsync(default).ReturnsForAnyArgs(["Northlight", "Velvet Orbit"]);
        app.Browse.GetFilterOptionsAsync(default).ReturnsForAnyArgs(new R18DevCatalogOptions([new("Comedy", 1), new("Drama", 2)], null, null));
        await using var client = await app.ConnectMcpAsync();

        var result = await CallAsync(client, "browse_catalog", new() { ["studio"] = studio, ["genre"] = genre });

        Assert.Equal($"0 of 0 releases (from 0).{note}", Text(result));
        Assert.Equal(0, Structured(result).GetProperty("total").GetInt32());
        Assert.Empty(Structured(result).GetProperty("items").EnumerateArray());
    }

    [Fact]
    public async Task BrowseCatalog_WithReleases_LooksUpNoNames()
    {
        app.Browse.GetStateAsync(default).ReturnsForAnyArgs(new R18DevCatalogState(true, R18DevCatalogAvailability.Ready));
        app.Browse.CountAsync(default!, default).ReturnsForAnyArgs(new R18DevCatalogCounts(1, 1, 0, 0));
        app.Browse.BrowseRangeAsync(default!, default, default, default).ReturnsForAnyArgs(new R18DevReleaseBrowseResult(true, R18DevCatalogAvailability.Ready, []));
        await using var client = await app.ConnectMcpAsync();

        // A page after the last release.
        Assert.Equal("0 of 1 release (from 50).", Text(await CallAsync(client, "browse_catalog", new() { ["studio"] = "velvet", ["skip"] = 50 })));
        await app.Browse.DidNotReceiveWithAnyArgs().GetStudiosAsync(default);
    }

    [Fact]
    public async Task ListDiscoveryCandidates_AStudioWithoutReleases_GetsCloseNames()
    {
        await Db.AddRangeAsync(
            new DiscoveredMovieCandidate { Code = "ABC-123", Title = "T", Studio = "Velvet Orbit", SourceName = "Orbit" },
            new DiscoveredMovieCandidate { Code = "ABC-124", Title = "T", Studio = "Northlight", SourceName = "Northlight", Status = DiscoveredMovieStatus.Dismissed });
        await using var client = await app.ConnectMcpAsync();
        async Task<(string Text, int Total)> ListAsync(Dictionary<string, object?> args)
        {
            var result = await CallAsync(client, "list_discovery_candidates", args);
            return (Text(result), Structured(result).GetProperty("total").GetInt32());
        }

        Assert.Equal(("0 of 0 releases (from 0). The studio filter finds nothing for \"Velvet Orbti\". Close names: \"Velvet Orbit\".", 0), await ListAsync(new() { ["studio"] = "Velvet Orbti" }));
        // Its releases were all decided on.
        Assert.Equal(("0 of 0 releases (from 0). The studio filter finds nothing for \"Northlight\".", 0), await ListAsync(new() { ["studio"] = "Northlight" }));
        Assert.Equal(("1 of 1 release (from 0).", 1), await ListAsync(new() { ["studio"] = "orbit" }));
        Assert.Equal(("0 of 1 release (from 5).", 1), await ListAsync(new() { ["studio"] = "orbit", ["skip"] = 5 }));
    }

    [Fact]
    public async Task ListsTakingAnActorsName_SayWhoItFound()
    {
        var actor = new Actor { FirstName = "Actor", LastName = "Sample", Aliases = { new ActorAlias { Name = "Stage Name" } } };
        await Db.AddAsync(actor);
        await using var client = await app.ConnectMcpAsync();
        async Task<string> ListAsync(string tool, string argument, object value)
        {
            var args = new Dictionary<string, object?> { [argument] = value };
            if (tool == "find_clips") args["kind"] = "scene";
            return Text(await CallAsync(client, tool, args));
        }

        foreach (var tool in new[] { "list_movies", "find_clips", "list_cleanup_queue" })
        {
            var byId = await ListAsync(tool, "actorId", actor.Id);
            Assert.DoesNotContain("The actor is", byId);
            Assert.Equal($"{byId} The actor is Sample Actor (id {actor.Id}).", await ListAsync(tool, "actorName", "stage name"));
        }
    }

    [Fact]
    public async Task GetDownloadHistory_DoesNotCallARemovedDownloadFinished()
    {
        await Db.AddAsync(new TorrentDownload { Movie = new Movie { Code = "ABC-123" }, MovieCode = "ABC-123", Status = TorrentDownloadStatus.Downloading, RemovedFromClientAt = new DateTime(2024, 5, 1, 0, 0, 0, DateTimeKind.Utc) });
        await using var client = await app.ConnectMcpAsync();

        Assert.Equal("1 of 1 past download (from 0).", Text(await CallAsync(client, "get_download_history", [])));
    }

    [Fact]
    public async Task Descriptions_ListEveryVrFormat_AndSayWhatCannotBeUndone()
    {
        await using var client = await app.ConnectMcpAsync();
        var tools = (await client.ListToolsAsync(cancellationToken: CancellationToken.None)).ToDictionary(t => t.Name);

        var vrType = tools["set_movie_version"].JsonSchema.GetProperty("properties").GetProperty("vrType").GetProperty("description").GetString();

        Assert.Contains($": {string.Join(", ", VrFormat.All[..^1])} or {VrFormat.All[^1]}, or flat for flat video.", vrType);
        Assert.Contains("reviewed stamps it reviewed now, which can't be undone.", tools["review_movie"].Description);
    }
}
