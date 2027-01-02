using System.Net;
using System.Text.Json;
using Javbuddy.Data;
using Javbuddy.Models;
using Javbuddy.Services.Javinizer;
using Javbuddy.Services.Movies;
using Javbuddy.Services.QBittorrent;
using Javbuddy.Services.R18Dev;
using Javbuddy.Tests.TestSupport;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using NSubstitute;

namespace Javbuddy.Tests.Startup;

/// <summary>Every way the API and MCP add a movie says when it had been deleted before, and the lookup and the status check
/// agree with it, before and after.</summary>
public sealed class AddingADeletedMovieTests(McpAllToolsAppFactory factory) : IClassFixture<McpAllToolsAppFactory>
{
    public static TheoryData<string> Ways => new("add_movie", "add_discovery_candidate", "take_over_torrent", "POST /movies", "POST /discover/add", "POST /torrents/takeover");

    // Late in the day, so that the day of another time zone in the summary would show.
    private static readonly DateTime LastDeleted = new(2026, 1, 2, 23, 30, 0, DateTimeKind.Utc);

    private static int sequence;

    /// <summary>A number no other test uses; the class shares one app and database.</summary>
    private static int NextNumber() => Interlocked.Increment(ref sequence) + 200;

    /// <summary>What an add answered: null for <paramref name="Json"/> when the API refused it, and for
    /// <paramref name="Summary"/> when it isn't a tool.</summary>
    private sealed record Answer(JsonElement? Json, string? Summary);

    [Theory]
    [MemberData(nameof(Ways))]
    public async Task ADeletedCode_InAnotherSpelling_IsAdded_WithTheTimeItWasLastDeleted(string way)
    {
        var number = NextNumber();
        var (code, asked) = ($"DELA-{number}", $"dela00{number}");
        await SeedDeletedAsync($"DELA-0{number}", LastDeleted.AddDays(-40));
        await SeedDeletedAsync(code, LastDeleted);
        await SeedDeletedAsync($"DELA-000{number}", LastDeleted.AddDays(-10));
        await using var client = await factory.ConnectMcpAsync();
        Arrange(asked);
        await AssertStatusAsync(client, asked, "deleted", ", deleted from the library.");

        var answer = await AddAsync(client, way, asked);

        Assert.Equal(LastDeleted, answer.Json!.Value.GetProperty("deletedAt").GetDateTime());
        Assert.EndsWith("Z", answer.Json.Value.GetProperty("deletedAt").GetString());
        if (answer.Summary is not null) Assert.Contains(" as wanted. It had been deleted on 2026-01-02.", answer.Summary);
        // A torrent taken over is an active download of the movie.
        await AssertStatusAsync(client, asked, way.Contains("take", StringComparison.Ordinal) ? "downloading" : "wanted", ", already in the library.");
        Assert.Equal(0, await CountDeletedAsync(code));
    }

    [Theory]
    [MemberData(nameof(Ways))]
    public async Task ACodeThatWasNeverDeleted_IsAddedWithoutATime(string way)
    {
        var code = $"DELB-{NextNumber()}";
        await using var client = await factory.ConnectMcpAsync();
        Arrange(code);
        await AssertStatusAsync(client, code, "untracked", ", not in the library.");

        var answer = await AddAsync(client, way, code);

        AssertNoTime(way, answer);
        Assert.True(way is "POST /movies" or "POST /discover/add" || answer.Json!.Value.GetProperty("added").GetBoolean());
    }

    /// <summary>An old record of it can still be there, left by a movie that was added in another way.</summary>
    [Theory]
    [MemberData(nameof(Ways))]
    public async Task ATrackedMovie_HasNoTime_AlsoWithAnOldRecord_WhichStays(string way)
    {
        var number = NextNumber();
        var (code, asked) = ($"DELC-{number}", $"delc00{number}");
        await SeedDeletedAsync(code, LastDeleted);
        await SaveAsync(new Movie { Code = code, Status = MovieStatus.Got });
        await using var client = await factory.ConnectMcpAsync();
        Arrange(asked);
        await AssertStatusAsync(client, asked, "got", ", already in the library.");

        var answer = await AddAsync(client, way, asked, tracked: true);

        AssertNoTime(way, answer);
        Assert.False(answer.Json?.GetProperty("added").GetBoolean() ?? false);
        Assert.Equal(1, await CountDeletedAsync(code));
    }

    private static void AssertNoTime(string way, Answer answer)
    {
        if (answer.Summary is not null) Assert.DoesNotContain("deleted", answer.Summary);
        if (answer.Json is not { } json) return;
        // The movie routes leave it out, as they do the other fields that only an add has.
        Assert.Equal(way is not ("POST /movies" or "POST /discover/add"), json.TryGetProperty("deletedAt", out var deletedAt));
        Assert.Equal(json.TryGetProperty("deletedAt", out _) ? JsonValueKind.Null : JsonValueKind.Undefined, deletedAt.ValueKind);
    }

    private async Task<Answer> AddAsync(McpClient client, string way, string code, bool tracked = false)
    {
        var http = factory.CreateApiClient();
        var hash = $"{code}hash";
        switch (way)
        {
            case "add_movie": return Tool(await client.CallCheckedAsync(way, new Dictionary<string, object?> { ["code"] = code }));
            case "add_discovery_candidate": return Tool(await client.CallCheckedAsync(way, new Dictionary<string, object?> { ["candidateId"] = await SeedCandidateAsync(code) }));
            case "take_over_torrent": return Tool(await client.CallCheckedAsync(way, new Dictionary<string, object?> { ["hash"] = hash, ["code"] = code }));
            case "POST /torrents/takeover": return new(await (await http.PostAsJsonAsync($"/api/v1/torrents/{hash}/takeover", new { code })).JsonAsync(), null);
        }
        var response = way == "POST /movies"
            ? await http.PostAsJsonAsync("/api/v1/movies", new { code })
            : await http.PostAsync($"/api/v1/discover/{await SeedCandidateAsync(code)}/add", null);
        if (!tracked) return new(await response.JsonAsync(HttpStatusCode.Created), null);
        Assert.False((await response.ProblemAsync(HttpStatusCode.Conflict)).TryGetProperty("deletedAt", out _));
        return new(null, null);
    }

    /// <summary>lookup_movie, check_codes and their routes say the same of the code.</summary>
    private async Task AssertStatusAsync(McpClient client, string code, string status, string summaryEnd)
    {
        var http = factory.CreateApiClient();

        var lookup = Tool(await client.CallCheckedAsync("lookup_movie", new Dictionary<string, object?> { ["code"] = code }));
        var check = Tool(await client.CallCheckedAsync("check_codes", new Dictionary<string, object?> { ["codes"] = new[] { code } }));
        var lookupRoute = await (await http.GetAsync($"/api/v1/movies/lookup?code={code}")).JsonAsync();

        Assert.Equal(status, lookup.Json!.Value.GetProperty("status").GetString());
        Assert.Equal(status is not ("deleted" or "untracked"), lookup.Json.Value.GetProperty("tracked").GetBoolean());
        Assert.EndsWith(summaryEnd, lookup.Summary);
        Assert.Equal(status, check.Json!.Value.GetProperty("items")[0].GetProperty("status").GetString());
        Assert.True(JsonElement.DeepEquals(lookupRoute, lookup.Json.Value), $"{lookupRoute} and {lookup.Json}");
    }

    private static Answer Tool(CallToolResult result)
    {
        var summary = Assert.IsType<TextContentBlock>(result.Content[0]).Text;
        Assert.True(result.IsError is not true, summary);
        return new(Assert.IsType<JsonElement>(result.StructuredContent), summary);
    }

    private void Arrange(string code)
    {
        factory.Javinizer.GetBaseUrlAsync(Arg.Any<CancellationToken>()).Returns("http://javinizer.test");
        factory.Javinizer.ScrapeAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(call => new JavinizerScrapeResult(true, new MovieViewDto { Id = call.Arg<string>(), Title = "Scraped" }, null));
        factory.QBittorrent.GetBaseUrlAsync(Arg.Any<CancellationToken>()).Returns("http://qbittorrent.test");
        factory.QBittorrent.GetTorrentsByHashAsync(Arg.Any<IReadOnlyCollection<string>>(), Arg.Any<CancellationToken>()).Returns(new QBittorrentTorrentsResult(true,
            [new QBittorrentTorrentDto { Hash = $"{code}hash", Name = "A video", Progress = 1, State = "stalledUP", Size = 100, AddedOn = 1 }]));
    }

    private async Task<int> SeedCandidateAsync(string code) =>
        (await SaveAsync(new DiscoveredMovieCandidate { Code = code, Title = "Found", Studio = "Studio", SourceName = "Source" })).Id;

    private async Task SeedDeletedAsync(string code, DateTime at) => await SaveAsync(new DeletedMovie
    {
        Code = code,
        NormalizedCode = CodeNormalization.Normalize(code),
        CanonicalKey = CodeNormalization.GetCanonicalKey(code),
        DeletedAt = at,
        PreviousStatus = MovieStatus.Got,
    });

    private async Task<T> SaveAsync<T>(T entity) where T : class
    {
        await factory.Services.GetRequiredService<IDbContextFactory<AppDbContext>>().AddAsync(entity);
        factory.Services.GetRequiredService<R18DevLibrarySnapshotCache>().Invalidate();
        return entity;
    }

    private async Task<int> CountDeletedAsync(string code)
    {
        await using var db = await factory.Services.GetRequiredService<IDbContextFactory<AppDbContext>>().CreateDbContextAsync();
        var key = CodeNormalization.GetCanonicalKey(code);
        return await db.DeletedMovies.CountAsync(m => m.CanonicalKey == key);
    }
}
