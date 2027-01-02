using System.Text.Json;
using Javbuddy.Data;
using Javbuddy.Models;
using Javbuddy.Services.Api;
using Javbuddy.Services.Javinizer;
using Javbuddy.Services.R18Dev;
using Javbuddy.Services.Torrents.SortQueue;
using Javbuddy.Tests.TestSupport;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using NSubstitute;

namespace Javbuddy.Tests.Startup;

/// <summary>Whether a download can be sorted, over REST and MCP, and the MCP tool that sorts it, against the real app with a
/// substituted javinizer-go. The background workers are off, so nothing is checked or sorted but by the call itself.</summary>
public sealed class DownloadSortEndpointsTests(DownloadSortEndpointsTests.SortAppFactory factory, DownloadSortEndpointsTests.AllowDestructiveSortAppFactory allowing)
    : IClassFixture<DownloadSortEndpointsTests.SortAppFactory>, IClassFixture<DownloadSortEndpointsTests.AllowDestructiveSortAppFactory>
{
    public class SortAppFactory : FakeIntegrationsApiAppFactory
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            base.ConfigureWebHost(builder);
            builder.UseSetting("Javinizer:DestinationAliases:0:Name", "Movies");
            builder.UseSetting("Javinizer:DestinationAliases:0:Path", "/nowhere/library/jav");
            builder.ConfigureTestServices(services =>
            {
                Type[] workers = [typeof(SortQueueWorker), typeof(SortReadinessWorker), typeof(AutomaticSortWorker)];
                foreach (var worker in services.Where(d => d.ServiceType == typeof(IHostedService) && workers.Contains(d.ImplementationType)).ToList())
                {
                    services.Remove(worker);
                }
            });
        }
    }

    public sealed class AllowDestructiveSortAppFactory : SortAppFactory
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            base.ConfigureWebHost(builder);
            builder.UseSetting("Mcp:AllowDestructive", "true");
        }
    }

    private static async Task<TorrentDownload> SeedAsync(ApiAppFactory app, string code, bool lookedUp = true, Action<TorrentDownload>? configure = null)
    {
        var download = new TorrentDownload { Movie = new Movie { Code = code }, MovieCode = code, Status = TorrentDownloadStatus.Completed, JavinizerBatchJobId = lookedUp ? $"job-{code}" : null };
        configure?.Invoke(download);
        await app.Services.GetRequiredService<IDbContextFactory<AppDbContext>>().AddAsync(download);
        app.Services.GetRequiredService<R18DevLibrarySnapshotCache>().Invalidate();
        return download;
    }

    private static Task QueuedAsync(ApiAppFactory app, TorrentDownload download, SortStage stage, string? error = null) =>
        app.Services.GetRequiredService<IDbContextFactory<AppDbContext>>().AddAsync(
            new QueuedSort { TorrentDownloadId = download.Id, JavinizerJobId = download.JavinizerBatchJobId!, Destination = "/nowhere/library/jav", Stage = stage, Error = error });

    private static async Task<List<QueuedSort>> SortsAsync(ApiAppFactory app, int downloadId)
    {
        await using var db = await app.Services.GetRequiredService<IDbContextFactory<AppDbContext>>().CreateDbContextAsync();
        return await db.QueuedSorts.AsNoTracking().Where(s => s.TorrentDownloadId == downloadId).ToListAsync();
    }

    private static string Text(CallToolResult result) => Assert.IsType<TextContentBlock>(result.Content[0]).Text;

    private static JsonElement Structured(CallToolResult result)
    {
        Assert.True(result.IsError is not true, Text(result));
        return Assert.IsType<JsonElement>(result.StructuredContent);
    }

    private static async Task<CallToolResult> SortAsync(McpClient client, int downloadId) =>
        await client.CallToolAsync("sort_download", new Dictionary<string, object?> { ["downloadId"] = downloadId }, cancellationToken: CancellationToken.None);

    private static async Task<JsonElement> QueueItemAsync(McpClient client, int id) =>
        Structured(await client.CallToolAsync("get_download_queue", cancellationToken: CancellationToken.None)).GetProperty("items").EnumerateArray().Single(i => i.GetProperty("id").GetInt32() == id);

    private static string? StateOf(JsonElement item) => item.TryGetProperty("sortState", out var state) ? state.GetString() : null;

    /// <summary>Without <c>Mcp__AllowDestructive</c>, as by default.</summary>
    [Fact]
    public async Task TheQueue_SaysWhetherEachDownloadCanBeSorted_TheSameOverRestAndMcp_AndStartsNoCheck()
    {
        var tracker = factory.Services.GetRequiredService<SortReadinessTracker>();
        Dictionary<int, (string? State, string[] Questions)> expected = [];

        async Task<TorrentDownload> AddAsync(string code, string? state, string[] questions, bool lookedUp = true, SortReadinessState? check = null, string[]? found = null, Action<TorrentDownload>? configure = null)
        {
            var download = await SeedAsync(factory, code, lookedUp, configure);
            if (check is { } result) tracker.Set(download.Id, new SortReadiness(download.JavinizerBatchJobId, result, found ?? questions) { Destination = "/nowhere/library/jav" });
            expected[download.Id] = (state, questions);
            return download;
        }

        await AddAsync("SORTQ-001", null, [], configure: d => d.Status = TorrentDownloadStatus.Downloading);
        await AddAsync("SORTQ-002", "notLookedUp", [], lookedUp: false);
        await AddAsync("SORTQ-003", "lookingUp", [], check: SortReadinessState.LookingUp);
        await AddAsync("SORTQ-004", "ready", [], check: SortReadinessState.Ready, configure: d => d.Status = TorrentDownloadStatus.Seeding);
        await AddAsync("SORTQ-005", "needsYou", ["No actresses.", "Is Sample B the same person as Sample A?"], check: SortReadinessState.NeedsYou);
        // It couldn't be looked up, so it has no job.
        await AddAsync("SORTQ-006", "needsYou", ["It isn't clear which files belong to the movie."], lookedUp: false, check: SortReadinessState.NeedsYou);
        await AddAsync("SORTQ-007", "unavailable", ["No answer about … folder"], check: SortReadinessState.Unavailable, found: ["No answer about /nowhere/library/jav/sub folder"]);
        // Nor does this one, and nothing will check it.
        await AddAsync("SORTQ-012", "unavailable", ["refused", ApiMappers.SortLookupFailed], lookedUp: false, check: SortReadinessState.Unavailable, found: ["refused"]);
        await AddAsync("SORTQ-008", "unavailable", [ApiMappers.SortNotChecked]);
        var waiting = await AddAsync("SORTQ-009", "queued", [], check: SortReadinessState.Ready);
        var running = await AddAsync("SORTQ-010", "sorting", [], check: SortReadinessState.LookingUp);
        var failed = await AddAsync("SORTQ-011", "needsYou", ["disk full"], check: SortReadinessState.Ready);
        await QueuedAsync(factory, waiting, SortStage.Waiting);
        await QueuedAsync(factory, running, SortStage.Organizing);
        await QueuedAsync(factory, failed, SortStage.Failed, "disk full");
        factory.Javinizer.ClearReceivedCalls();

        var rest = await (await factory.CreateApiClient().GetAsync("/api/v1/queue")).JsonAsync();
        await using var client = await factory.ConnectMcpAsync();
        var mcp = Structured(await client.CallToolAsync("get_download_queue", cancellationToken: CancellationToken.None));

        Assert.True(JsonElement.DeepEquals(rest, mcp), $"REST: {rest}\nMCP: {mcp}");
        var items = rest.GetProperty("items").EnumerateArray().ToDictionary(i => i.GetProperty("id").GetInt32());
        Assert.All(expected, e =>
        {
            var item = items[e.Key];
            Assert.Equal(e.Value.State, StateOf(item));
            Assert.Equal(e.Value.State is not null, item.TryGetProperty("sortQuestions", out var questions));
            if (e.Value.State is not null) Assert.Equal(e.Value.Questions, questions.EnumerateArray().Select(q => q.GetString()));
        });
        Assert.DoesNotContain("nowhere", rest.ToString());
        Assert.Empty(factory.Javinizer.ReceivedCalls());
    }

    [Fact]
    public async Task ByDefault_TheToolIsNotOffered_NorMentioned()
    {
        await using var client = await factory.ConnectMcpAsync();

        var tools = await client.ListToolsAsync(cancellationToken: CancellationToken.None);

        Assert.DoesNotContain(tools, t => t.Name == "sort_download" || t.Description.Contains("sort_download", StringComparison.Ordinal));
        Assert.DoesNotContain("sort_download", client.ServerInstructions);
        Assert.Contains("No tool moves or deletes files in the media library, but rescan_movie may replace a landscape poster.jpg", client.ServerInstructions);
    }

    [Fact]
    public async Task WhenTheToolIsOffered_TheServerInstructionsSayWhatItDoesToFiles()
    {
        await using var client = await allowing.ConnectMcpAsync();

        Assert.Contains(await client.ListToolsAsync(cancellationToken: CancellationToken.None), t => t.Name == "sort_download");
        Assert.Contains("sort_download puts a finished download's files into the media library; the download is deleted afterwards if the user's settings say so.", client.ServerInstructions);
        Assert.Contains("The movie's .nfo is written with them and may replace one that is there.", client.ServerInstructions);
        Assert.DoesNotContain("No tool moves", client.ServerInstructions);
    }

    private static async Task AssertNothingWasLookedUpAsync(SortAppFactory app)
    {
        await app.Javinizer.DidNotReceiveWithAnyArgs().BatchScrapeAsync(default!, default);
        await app.Javinizer.DidNotReceiveWithAnyArgs().RescrapeAsync(default!, default!, default!, default);
        await app.Javinizer.DidNotReceiveWithAnyArgs().ScanAsync(default!, default, default);
    }

    [Fact]
    public async Task SortDownload_QueuesAReadyOne_Once_AndSaysWhatToFollowItWith()
    {
        var download = await SeedAsync(allowing, "SORTT-001");
        allowing.Javinizer.HasLookup("job-SORTT-001", JavinizerJobStatus.Completed, JavinizerJobFakes.CompleteMovie("SORTT-001"));
        await using var client = await allowing.ConnectMcpAsync();
        // Nobody has checked it since the start.
        Assert.Equal("unavailable", StateOf(await QueueItemAsync(client, download.Id)));

        var result = await SortAsync(client, download.Id);
        var again = await SortAsync(client, download.Id);

        Assert.Equal(
            $"Added download {download.Id} (SORTT-001) to the sort queue: Movies will get its files, and the download isn't deleted. Follow it with get_download_queue, then get_download_history.",
            Text(result));
        Assert.Equal(
            $$"""{"downloadId":{{download.Id}},"code":"SORTT-001","destination":"Movies","deletesDownload":false,"keepsSeeding":false}""",
            Structured(result).GetRawText());
        Assert.True(again.IsError);
        Assert.Equal($"Conflict: Download {download.Id} (SORTT-001) is already in the sort queue, waiting for its turn. It wasn't added again.", Text(again));
        Assert.Equal(SortStage.Waiting, Assert.Single(await SortsAsync(allowing, download.Id)).Stage);
        Assert.Equal("queued", StateOf(await QueueItemAsync(client, download.Id)));
        await allowing.Javinizer.DidNotReceiveWithAnyArgs().OrganizeAsync(default!, default!, default);
        await AssertNothingWasLookedUpAsync(allowing);
    }

    [Fact]
    public async Task SortDownload_OfAnOwnedMovie_WarnsInTheSummaryToo()
    {
        var download = await SeedAsync(allowing, "SORTT-002", configure: d => d.Movie!.Status = MovieStatus.Got);
        allowing.Javinizer.HasLookup("job-SORTT-002", JavinizerJobStatus.Completed, JavinizerJobFakes.CompleteMovie("SORTT-002"));
        await using var client = await allowing.ConnectMcpAsync();

        var result = await SortAsync(client, download.Id);

        var warning = Structured(result).GetProperty("warning").GetString();
        Assert.StartsWith("SORTT-002 is in the library already.", warning);
        Assert.EndsWith($" Warning: {warning}", Text(result));
        Assert.Single(await SortsAsync(allowing, download.Id));
    }

    [Fact]
    public async Task SortDownload_OfOneThatIsNotReady_QueuesNothing_AndSaysWhy()
    {
        var notLookedUp = await SeedAsync(allowing, "SORTT-003", lookedUp: false);
        var open = await SeedAsync(allowing, "SORTT-004");
        var movie = JavinizerJobFakes.CompleteMovie("SORTT-004");
        (movie.Actresses, movie.Maker) = (null, null);
        allowing.Javinizer.HasLookup("job-SORTT-004", JavinizerJobStatus.Completed, movie);
        var down = await SeedAsync(allowing, "SORTT-005");
        allowing.Javinizer.GetBatchJobAsync("job-SORTT-005", Arg.Any<bool>(), Arg.Any<CancellationToken>()).Returns(new JavinizerBatchJobResult(false, null, "refused at /nowhere/secret/socket", Unreachable: true));
        await using var client = await allowing.ConnectMcpAsync();

        var results = new[] { await SortAsync(client, notLookedUp.Id), await SortAsync(client, open.Id), await SortAsync(client, down.Id) };

        Assert.All(results, r => Assert.True(r.IsError));
        Assert.Contains("\"Get finished downloads ready\" in Settings > Automatic sorting", Text(results[0]));
        Assert.Contains("needs the user: No actresses. No maker / studio. The user can review it in the web UI, under Activity > Queue.", Text(results[1]));
        Assert.Contains("couldn't be checked, so it wasn't sorted. refused at …", Text(results[2]));
        Assert.DoesNotContain("secret", Text(results[2]));
        foreach (var download in new[] { notLookedUp, open, down })
        {
            Assert.Empty(await SortsAsync(allowing, download.Id));
        }
        Assert.Equal("needsYou", StateOf(await QueueItemAsync(client, open.Id)));
        await AssertNothingWasLookedUpAsync(allowing);
    }
}
