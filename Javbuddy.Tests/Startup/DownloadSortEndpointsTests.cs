using System.Text.Json;
using Javbuddy.Data;
using Javbuddy.Models;
using Javbuddy.Services.Actors;
using Javbuddy.Services.Api;
using Javbuddy.Services.Javinizer;
using Javbuddy.Services.MinnanoAv;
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
        Assert.Contains("look_up_download looks it up.", Text(results[0]));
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

    // ---- looking up ----

    private const string UserLooksUp = "the user presses Look up in Activity > Queue in the web UI";

    /// <summary>A description may only name a tool that is offered.</summary>
    [Theory]
    [InlineData("take_over_torrent", "It can only be sorted once its movie is looked up: for that, ")]
    [InlineData("get_download_queue", "To have the movie of one that is notLookedUp looked up, ")]
    public async Task HowAMovieIsLookedUp_DependsOnWhatIsOffered(string tool, string before)
    {
        await using var byDefault = await factory.ConnectMcpAsync();
        await using var allowed = await allowing.ConnectMcpAsync();
        var without = await byDefault.ListToolsAsync(cancellationToken: CancellationToken.None);
        var with = await allowed.ListToolsAsync(cancellationToken: CancellationToken.None);

        Assert.Contains($"{before}{UserLooksUp}.", without.Single(t => t.Name == tool).Description);
        Assert.Contains($"{before}use look_up_download.", with.Single(t => t.Name == tool).Description);
        Assert.DoesNotContain(without, t => t.Name == "look_up_download" || t.Description.Contains("look_up_download", StringComparison.Ordinal));
        Assert.DoesNotContain("look_up_download", byDefault.ServerInstructions);
        Assert.Contains(with, t => t.Name == "look_up_download");
        Assert.DoesNotContain(with, t => t.Description.Contains(UserLooksUp, StringComparison.Ordinal));
    }

    [Fact]
    public async Task LookUpDownload_StartsTheLookup_Once_AndMovesNothing()
    {
        var download = await SeedAsync(allowing, "SORTL-001", lookedUp: false, d => d.ContentPath = "/nowhere/downloads/SORTL-001");
        allowing.Javinizer.StartsLookup("/nowhere/downloads/SORTL-001", "job-SORTL-001", "SORTL-001");
        await using var client = await allowing.ConnectMcpAsync();
        Assert.Equal("notLookedUp", StateOf(await QueueItemAsync(client, download.Id)));
        Dictionary<string, object?> arguments = new() { ["downloadId"] = download.Id };

        var result = await client.CallCheckedAsync("look_up_download", arguments);
        var again = await client.CallCheckedAsync("look_up_download", arguments);

        Assert.Equal($"Started looking up the movie of download {download.Id} (SORTL-001). Follow it with get_download_queue.", Text(result));
        Assert.Equal($$"""{"downloadId":{{download.Id}},"code":"SORTL-001"}""", Structured(result).GetRawText());
        Assert.True(again.IsError);
        Assert.StartsWith($"Conflict: Download {download.Id} (SORTL-001) is being looked up already (sortState lookingUp).", Text(again));
        Assert.Equal("lookingUp", StateOf(await QueueItemAsync(client, download.Id)));
        await allowing.Javinizer.Received(1).BatchScrapeAsync(Arg.Is<BatchScrapeRequestDto>(r => r != null && r.Files.Contains("/nowhere/downloads/SORTL-001/SORTL-001.mp4")), Arg.Any<CancellationToken>());
        await allowing.Javinizer.DidNotReceiveWithAnyArgs().OrganizeAsync(default!, default!, default);
        Assert.Empty(await SortsAsync(allowing, download.Id));
        // The tests after this one expect that nothing was looked up.
        allowing.Javinizer.ClearReceivedCalls();
    }

    // ---- a question about a name ----

    /// <summary>What the background worker does after an alias changed, until nothing is left. Its checks run as they do in the
    /// app, only in this test's time.</summary>
    private static async Task RunChecksAsync(ApiAppFactory app)
    {
        const int End = -1;
        var time = new SignalingFakeTimeProvider();
        var requested = ActivatorUtilities.CreateInstance<SortReadinessWorker>(app.Services, time).RequestNameChecksAsync(CancellationToken.None);
        await time.AdvanceWhenWaitingAsync(TimeSpan.FromSeconds(5));
        await requested.WaitAsync(TimeSpan.FromSeconds(30));
        var tracker = app.Services.GetRequiredService<SortReadinessTracker>();
        tracker.Request(End);
        using var scope = app.Services.CreateScope();
        var readiness = scope.ServiceProvider.GetRequiredService<ISortReadinessService>();
        while (await tracker.NextAsync(CancellationToken.None) is var next && next.Id != End)
        {
            await (next.ForNames ? readiness.CheckNamesAsync(next.Id) : readiness.CheckAsync(next.Id));
        }
    }

    private static string[] QuestionsOf(JsonElement item) => [.. item.GetProperty("sortQuestions").EnumerateArray().Select(q => q.GetString()!)];

    private static Task SeedActorsAsync(ApiAppFactory app, params object[] actors) =>
        app.Services.GetRequiredService<IDbContextFactory<AppDbContext>>().AddRangeAsync(actors);

    /// <summary>A download whose last check asks whether <paramref name="scraped"/> is <paramref name="known"/>.</summary>
    private static async Task<(TorrentDownload Download, IReadOnlyList<string> Settled)> AskingAsync(SortAppFactory app, string code, string scraped, string known)
    {
        var download = await SeedAsync(app, code);
        app.Javinizer.HasLookup($"job-{code}", JavinizerJobStatus.Completed, JavinizerJobFakes.CompleteMovie(code));
        var settled = app.Javinizer.HasNameConflict(code, download.Id, scraped, known);
        using var scope = app.Services.CreateScope();
        var check = await scope.ServiceProvider.GetRequiredService<ISortReadinessService>().CheckAsync(download.Id);
        Assert.Equal([$"Is {scraped} the same person as {known}?"], check.Questions);
        return (download, settled);
    }

    public enum AliasPath
    {
        Mcp,
        Api,
        WebUi,
        Rename,
        Merge,
        Import,
    }

    /// <summary>Every way an actor can get the name. None of them waits for the check or contacts javinizer-go itself.</summary>
    [Theory]
    [InlineData(AliasPath.Mcp)]
    [InlineData(AliasPath.Api)]
    [InlineData(AliasPath.WebUi)]
    [InlineData(AliasPath.Rename)]
    [InlineData(AliasPath.Merge)]
    [InlineData(AliasPath.Import)]
    public async Task AnAliasThatAnswersTheQuestion_TakesItOffTheQueue(AliasPath path)
    {
        var (scraped, known, code) = ($"Scraped {path}", $"Known {path}", $"SORTN-{100 + (int)path}");
        var actor = new Actor { FirstName = known };
        var twin = new Actor { FirstName = scraped };
        await SeedActorsAsync(factory, path == AliasPath.Merge ? [actor, twin] : [actor]);
        var (download, settled) = await AskingAsync(factory, code, scraped, known);
        await using var client = await factory.ConnectMcpAsync();
        Assert.Equal("needsYou", StateOf(await QueueItemAsync(client, download.Id)));
        factory.Javinizer.ClearReceivedCalls();

        using (var scope = factory.Services.CreateScope())
        {
            var actors = scope.ServiceProvider.GetRequiredService<IActorService>();
            switch (path)
            {
                case AliasPath.Mcp:
                    Structured(await client.CallCheckedAsync("add_actor_alias", new Dictionary<string, object?> { ["actorId"] = actor.Id, ["name"] = scraped }));
                    break;
                case AliasPath.Api:
                    (await factory.CreateApiClient().PostAsJsonAsync($"/api/v1/actors/{actor.Id}/aliases", new { name = scraped })).EnsureSuccessStatusCode();
                    break;
                case AliasPath.WebUi:
                    Assert.True((await actors.AddAliasAsync(actor.Id, scraped)).Success);
                    break;
                case AliasPath.Rename:
                    // The name before stays as an alias.
                    Assert.True((await actors.UpdateAsync(actor.Id, _ => new ActorUpdateModel { FirstName = scraped })).Success);
                    break;
                case AliasPath.Merge:
                    Assert.True((await scope.ServiceProvider.GetRequiredService<IActorMergeService>().MergeAsync(twin.Id, actor.Id)).Success);
                    break;
                case AliasPath.Import:
                    Assert.True((await scope.ServiceProvider.GetRequiredService<IActorImportService>().ImportOrEnrichFromMinnanoAvAsync(
                        new MinnanoAvPerformerDetail { Name = known, Aliases = [scraped] }, actor.Id)).Success);
                    break;
            }
        }
        Assert.Empty(factory.Javinizer.ReceivedCalls());

        await RunChecksAsync(factory);

        Assert.Equal([JavinizerConflictResolution.AddAlias], settled);
        var item = await QueueItemAsync(client, download.Id);
        Assert.Equal("ready", StateOf(item));
        Assert.Empty(QuestionsOf(item));
        await AssertNothingWasLookedUpAsync(factory);
        Assert.Empty(await SortsAsync(factory, download.Id));
    }

    [Fact]
    public async Task AnAliasThatDoesNotAnswerTheQuestion_LeavesIt()
    {
        var actor = new Actor { FirstName = "Known Other" };
        await SeedActorsAsync(factory, actor);
        var (download, settled) = await AskingAsync(factory, "SORTN-201", "Scraped Other", "Known Other");
        await using var client = await factory.ConnectMcpAsync();

        Structured(await client.CallCheckedAsync("add_actor_alias", new Dictionary<string, object?> { ["actorId"] = actor.Id, ["name"] = "Somebody Else" }));
        await RunChecksAsync(factory);

        Assert.Empty(settled);
        var item = await QueueItemAsync(client, download.Id);
        Assert.Equal("needsYou", StateOf(item));
        Assert.Equal(["Is Scraped Other the same person as Known Other?"], QuestionsOf(item));
    }

    /// <summary>An alias that gives two actors the same name keeps the question open, so taking it off one of them can answer
    /// it. An answered one doesn't come back: javinizer-go has stored the answer, and no longer asks.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RemovingAnAlias_AnswersWhatItKeptOpen_AndAsksNothingAgain(bool overMcp)
    {
        var (scraped, known, code) = ($"Scraped Twice {overMcp}", $"Known Twice {overMcp}", overMcp ? "SORTN-301" : "SORTN-302");
        var right = new Actor { FirstName = known, Aliases = { new ActorAlias { Name = scraped } } };
        var wrong = new Actor { FirstName = $"Wrong {overMcp}", Aliases = { new ActorAlias { Name = known } } };
        await SeedActorsAsync(factory, right, wrong);
        var (download, settled) = await AskingAsync(factory, code, scraped, known);
        await using var client = await factory.ConnectMcpAsync();

        async Task RemoveAsync(Actor actor)
        {
            var aliasId = actor.Aliases.Single().Id;
            if (overMcp)
            {
                Structured(await client.CallCheckedAsync("remove_actor_alias", new Dictionary<string, object?> { ["actorId"] = actor.Id, ["aliasId"] = aliasId }));
                return;
            }
            using var scope = factory.Services.CreateScope();
            Assert.True((await scope.ServiceProvider.GetRequiredService<IActorService>().RemoveAliasAsync(actor.Id, aliasId)).Success);
        }

        await RemoveAsync(wrong);
        await RunChecksAsync(factory);

        Assert.Equal([JavinizerConflictResolution.AddAlias], settled);
        Assert.Equal("ready", StateOf(await QueueItemAsync(client, download.Id)));

        await RemoveAsync(right);
        await RunChecksAsync(factory);
        using (var scope = factory.Services.CreateScope())
        {
            await scope.ServiceProvider.GetRequiredService<ISortReadinessService>().CheckAsync(download.Id);
        }
        Assert.Equal("ready", StateOf(await QueueItemAsync(client, download.Id)));
    }

    /// <summary>Deleting an actor takes their aliases too. A save that fails changes none.</summary>
    [Fact]
    public async Task OnlyASaveThatChangesAnAlias_HasNamesCheckedAgain()
    {
        var tracker = factory.Services.GetRequiredService<SortReadinessTracker>();
        var dbFactory = factory.Services.GetRequiredService<IDbContextFactory<AppDbContext>>();
        var actor = new Actor { FirstName = "Alias Save", Aliases = { new ActorAlias { Name = "Alias Saved" } } };
        var version = tracker.AliasVersion;
        await dbFactory.AddAsync(actor);
        Assert.Equal(++version, tracker.AliasVersion);

        await using var db = await dbFactory.CreateDbContextAsync();
        var stored = await db.Actors.SingleAsync(a => a.Id == actor.Id);
        stored.IsFavorite = true;
        await db.SaveChangesAsync();
        Assert.Equal(version, tracker.AliasVersion);

        var orphan = db.ActorAliases.Add(new ActorAlias { ActorId = 987654, Name = "Nobody's" });
        await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
        orphan.State = EntityState.Detached;
        Assert.Equal(version, tracker.AliasVersion);

        db.Actors.Remove(stored);
        await db.SaveChangesAsync();
        Assert.Equal(++version, tracker.AliasVersion);
    }
}
