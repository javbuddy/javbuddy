using Bunit;
using Javbuddy.Components.Pages;
using Javbuddy.Data;
using Javbuddy.Models;
using Javbuddy.Services.ActorEnrichment;
using Javbuddy.Services.Infrastructure;
using Javbuddy.Services.MediaInfo;
using Javbuddy.Services.MinnanoAv;
using Javbuddy.Services.Monitoring;
using Javbuddy.Services.MovieDiscovery;
using Javbuddy.Services.Movies;
using Javbuddy.Services.R18Dev;
using Javbuddy.Services.Settings;
using Javbuddy.Services.Tasks;
using Javbuddy.Services.Trickplay;
using Javbuddy.Tests.TestSupport;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;

namespace Javbuddy.Tests.Components.Pages;

public class SettingsMetadataTests : InteractiveBunitContext
{
    private readonly IConnectionStatusService connectionStatusService = Substitute.For<IConnectionStatusService>();

    public SettingsMetadataTests()
    {
        JSInterop.AllowEscapeKeys();
        connectionStatusService.GetLocalLibraryStatusAsync(Arg.Any<CancellationToken>())
            .Returns(new ConnectionStatus("locallibrary", false, false, "Not configured"));
        Services.AddSingleton(connectionStatusService);

        var saveService = Substitute.For<IConnectionSettingsSaveService>();
        saveService.GetLocalLibraryAsync(Arg.Any<CancellationToken>()).Returns(new LocalLibrarySettings());
        Services.AddSingleton(saveService);

        Services.AddSingleton<ILogger<BackgroundJobRunner>>(NullLogger<BackgroundJobRunner>.Instance);
        Services.AddSingleton<DatabaseMaintenanceGate>();
        Services.AddSingleton<BackgroundJobRunner>();
        Services.AddSingleton<ScheduledTaskRunTracker>();
        Services.AddSingleton<ScheduledTaskLauncher>();
        Services.AddSingleton<ActorBatchEnrichmentLauncher>();

        var trickplaySettings = Substitute.For<ITrickplaySettingsService>();
        trickplaySettings.GetEffectiveAsync(Arg.Any<CancellationToken>()).Returns(new TrickplaySettings());
        trickplaySettings.GetStoredAsync(Arg.Any<CancellationToken>()).Returns(new TrickplaySettings());
        Services.AddSingleton(trickplaySettings);

        var newMovieArtworkSettings = Substitute.For<INewMovieArtworkSettingsService>();
        newMovieArtworkSettings.GetEffectiveAsync(Arg.Any<CancellationToken>()).Returns(new NewMovieArtworkSettings());
        newMovieArtworkSettings.GetStoredAsync(Arg.Any<CancellationToken>()).Returns(new NewMovieArtworkSettings());
        Services.AddSingleton(newMovieArtworkSettings);
    }

    private static TaskActivityTracker NewTaskActivityTracker() =>
        new(TestServices.ScheduledTaskChangeNotifier(), TimeProvider.System);

    [Fact]
    public void R18DevEnabledEnvironmentVariable_ShowsTheTileEnabledAndLocksTheCheckbox()
    {
        var factory = TestDbContextFactory.ForComponents();
        Services.AddSingleton<IDbContextFactory<AppDbContext>>(factory);
        Services.AddSingleton(Substitute.For<IR18DevDumpStore>());
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["R18Dev:Enabled"] = "true" }).Build();
        Services.AddSingleton<IConfiguration>(configuration);
        Services.AddSingleton<IMinnanoAvSettingsService>(new MinnanoAvSettingsService(factory));
        Services.AddSingleton<IR18DevSettingsService>(new R18DevSettingsService(factory, configuration));
        Services.AddSingleton<IR18DevDumpService, R18DevDumpService>();
        Services.AddSingleton<IDiscoverySettingsService>(TestServices.DiscoverySettingsService(TwoSources(), factory));
        Services.AddSingleton<IMediaInfoSettingsService>(new MediaInfoSettingsService(factory));
        Services.AddSingleton(NewTaskActivityTracker());

        var cut = Render<SettingsMetadata>();

        var tile = cut.FindAll(".status-tile").First(t => t.TextContent.Contains("r18.dev"));
        Assert.Contains("Enabled", tile.TextContent);
        tile.Click();

        var checkbox = cut.Find("#r18dev-enabled");
        Assert.True(checkbox.HasAttribute("disabled"));
        Assert.True(checkbox.HasAttribute("checked"));
        Assert.Contains("R18Dev__Enabled", cut.Markup);
    }

    [Fact]
    public void UntilTheSettingsLoad_EachTileStandsWithSlots_NotDisabled()
    {
        var factory = TestDbContextFactory.ForComponents();
        Services.AddSingleton<IDbContextFactory<AppDbContext>>(factory);
        Services.AddSingleton(Substitute.For<IR18DevDumpStore>());
        var configuration = new ConfigurationBuilder().Build();
        Services.AddSingleton<IConfiguration>(configuration);
        var pending = new TaskCompletionSource<R18DevSettings>();
        var r18Dev = Substitute.For<IR18DevSettingsService>();
        r18Dev.GetStoredAsync(Arg.Any<CancellationToken>()).Returns(pending.Task);
        r18Dev.GetEffectiveAsync(Arg.Any<CancellationToken>()).Returns(new R18DevSettings());
        Services.AddSingleton(r18Dev);
        Services.AddSingleton<IMinnanoAvSettingsService>(new MinnanoAvSettingsService(factory));
        Services.AddSingleton<IR18DevDumpService, R18DevDumpService>();
        Services.AddSingleton<IDiscoverySettingsService>(TestServices.DiscoverySettingsService(TwoSources(), factory));
        Services.AddSingleton<IMediaInfoSettingsService>(new MediaInfoSettingsService(factory));
        Services.AddSingleton(NewTaskActivityTracker());

        var cut = Render<SettingsMetadata>();

        Assert.Equal(["Movies", "Actors", "Discovery", "Sources"], cut.FindAll("h2.metadata-section-title").Select(h => h.TextContent));
        Assert.Equal(4, cut.FindAll(".status-tile[aria-busy]").Count);
        Assert.Empty(cut.FindAll(".status-tile-badge"));
        Assert.DoesNotContain("Disabled", cut.Markup);
        Assert.DoesNotContain("Loading…", cut.Markup);

        pending.SetResult(new R18DevSettings());

        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll(".status-tile[aria-busy]")));
        Assert.Contains("0 of 2 enabled", cut.Markup);
    }

    [Fact]
    public void RendersMoviesAndActorsSectionsWithStatusTiles()
    {
        var factory = TestDbContextFactory.ForComponents();
        Services.AddSingleton<IDbContextFactory<AppDbContext>>(factory);

        var dumpStore = Substitute.For<IR18DevDumpStore>();
        dumpStore.IsAvailable().Returns(false);
        Services.AddSingleton(dumpStore);

        var configuration = new ConfigurationBuilder().Build();
        Services.AddSingleton<IConfiguration>(configuration);

        Services.AddSingleton<IMinnanoAvSettingsService>(new MinnanoAvSettingsService(factory));
        Services.AddSingleton<IR18DevSettingsService>(new R18DevSettingsService(factory, new ConfigurationBuilder().Build()));
        Services.AddSingleton<IR18DevDumpService, R18DevDumpService>();
        Services.AddSingleton<IDiscoverySettingsService>(TestServices.DiscoverySettingsService(TwoSources(), factory));
        Services.AddSingleton<IMediaInfoSettingsService>(new MediaInfoSettingsService(factory));
        Services.AddSingleton(NewTaskActivityTracker());

        var cut = Render<SettingsMetadata>();

        // Verify section titles
        var h2s = cut.FindAll("h2.metadata-section-title");
        Assert.Equal(["Movies", "Actors", "Discovery", "Sources"], h2s.Select(h => h.TextContent));

        // r18.dev is a shared source, not a Movies tile; Discovery lists the studio sources.
        var sectionOf = (string tile) => cut.FindAll("section.metadata-section").Single(sec => sec.TextContent.Contains(tile)).QuerySelector("h2")!.TextContent;
        Assert.Equal("Sources", sectionOf("r18.dev"));
        Assert.Equal("Discovery", sectionOf("Studio sources"));
        Assert.Contains("0 of 2 enabled", cut.Markup);

        // Verify StatusTiles
        Assert.Contains("Local Library", cut.Markup);
        Assert.Contains("r18.dev", cut.Markup);
        // MediaInfo, Trickplay and New movie artwork are folded into the Local Library tile.
        var titles = cut.FindAll(".status-tile-title").Select(t => t.TextContent.Trim());
        Assert.DoesNotContain("MediaInfo", titles);
        Assert.DoesNotContain("Trickplay", titles);
        Assert.DoesNotContain("New movie artwork", titles);
        Assert.Contains("MediaInfo", cut.Find(".status-tile-meta").TextContent);
        Assert.DoesNotContain("WAPdB", cut.Markup);
        Assert.Contains("minnano-av.com", cut.Markup);
    }

    [Fact]
    public void LocalLibraryTile_ShowsStatusFromService()
    {
        connectionStatusService.GetLocalLibraryStatusAsync(Arg.Any<CancellationToken>())
            .Returns(new ConnectionStatus("locallibrary", true, true, "2 root paths configured"));
        var factory = TestDbContextFactory.ForComponents();
        Services.AddSingleton<IDbContextFactory<AppDbContext>>(factory);
        var dumpStore = Substitute.For<IR18DevDumpStore>();
        Services.AddSingleton(dumpStore);
        Services.AddSingleton<IConfiguration>(new ConfigurationBuilder().Build());
        Services.AddSingleton<IMinnanoAvSettingsService>(new MinnanoAvSettingsService(factory));
        Services.AddSingleton<IR18DevSettingsService>(new R18DevSettingsService(factory, new ConfigurationBuilder().Build()));
        Services.AddSingleton<IR18DevDumpService, R18DevDumpService>();
        Services.AddSingleton<IDiscoverySettingsService>(TestServices.DiscoverySettingsService(TwoSources(), factory));
        Services.AddSingleton<IMediaInfoSettingsService>(new MediaInfoSettingsService(factory));
        Services.AddSingleton(NewTaskActivityTracker());

        var cut = Render<SettingsMetadata>();

        var moviesSection = cut.FindAll("section.metadata-section")[0];
        var tile = moviesSection.QuerySelectorAll(".status-tile").Single(t => t.TextContent.Contains("Local Library"));
        Assert.Contains("2 root paths configured", tile.TextContent);
        Assert.Contains("ENV configured", tile.TextContent);
    }

    [Fact]
    public void OpenLocalLibraryDrawer_ShowsMediaInfoTrickplayAndArtworkSections()
    {
        var factory = TestDbContextFactory.ForComponents();
        using (var db = factory.CreateDbContext())
        {
            db.MediaInfoSettings.Add(new MediaInfoSettings { Enabled = true });
            db.SaveChanges();
        }

        Services.AddSingleton<IDbContextFactory<AppDbContext>>(factory);

        var dumpStore = Substitute.For<IR18DevDumpStore>();
        Services.AddSingleton(dumpStore);

        var configuration = new ConfigurationBuilder().Build();
        Services.AddSingleton<IConfiguration>(configuration);

        Services.AddSingleton<IMinnanoAvSettingsService>(new MinnanoAvSettingsService(factory));
        Services.AddSingleton<IR18DevSettingsService>(new R18DevSettingsService(factory, new ConfigurationBuilder().Build()));
        Services.AddSingleton<IR18DevDumpService, R18DevDumpService>();
        Services.AddSingleton<IDiscoverySettingsService>(TestServices.DiscoverySettingsService(TwoSources(), factory));
        Services.AddSingleton<IMediaInfoSettingsService>(new MediaInfoSettingsService(factory));
        Services.AddSingleton(NewTaskActivityTracker());

        var cut = Render<SettingsMetadata>();

        cut.FindAll(".status-tile").First(t => t.TextContent.Contains("Local Library")).Click();

        // Verify drawer contents
        Assert.Contains("Enable MediaInfo probing", cut.Markup);
        Assert.Contains("Generate trickplay for new movie files", cut.Markup);
        Assert.Contains("Generate extrafanart for new movies", cut.Markup);
        Assert.Contains("Save", cut.Markup);
        Assert.DoesNotContain("Rescan library now", cut.Markup);
        Assert.DoesNotContain("The button below runs a full library rescan", cut.Markup);
    }

    [Fact]
    public void OpenMinnanoAvDrawer_ShowsSettings()
    {
        var factory = TestDbContextFactory.ForComponents();
        using (var db = factory.CreateDbContext())
        {
            db.MinnanoAvSettings.Add(new MinnanoAvSettings { Enabled = true, RequestDelayMs = 750 });
            db.SaveChanges();
        }

        Services.AddSingleton<IDbContextFactory<AppDbContext>>(factory);

        var dumpStore = Substitute.For<IR18DevDumpStore>();
        Services.AddSingleton(dumpStore);

        var configuration = new ConfigurationBuilder().Build();
        Services.AddSingleton<IConfiguration>(configuration);

        Services.AddSingleton<IMinnanoAvSettingsService>(new MinnanoAvSettingsService(factory));
        Services.AddSingleton<IR18DevSettingsService>(new R18DevSettingsService(factory, new ConfigurationBuilder().Build()));
        Services.AddSingleton<IR18DevDumpService, R18DevDumpService>();
        Services.AddSingleton<IDiscoverySettingsService>(TestServices.DiscoverySettingsService(TwoSources(), factory));
        Services.AddSingleton<IMediaInfoSettingsService>(new MediaInfoSettingsService(factory));
        Services.AddSingleton(NewTaskActivityTracker());

        var cut = Render<SettingsMetadata>();

        // Click the minnano-av.com tile to open its drawer
        var minnanoAvTile = cut.FindAll(".status-tile").First(t => t.TextContent.Contains("minnano-av.com"));
        minnanoAvTile.Click();

        // Verify drawer contents
        Assert.Contains("Enable the minnano-av.com metadata provider", cut.Markup);
    }

    [Theory]
    [InlineData(null, true, false)]
    [InlineData("false", false, true)]
    [InlineData("true", true, true)]
    public void MinnanoAvDrawer_ChallengeSolverCheckbox_DefaultsOnAndIsLockedByEnv(string? env, bool expectedChecked, bool expectedLocked)
    {
        var factory = TestDbContextFactory.ForComponents();
        Services.AddSingleton<IDbContextFactory<AppDbContext>>(factory);
        Services.AddSingleton(Substitute.For<IR18DevDumpStore>());
        Services.AddSingleton<IConfiguration>(new ConfigurationBuilder()
            .AddInMemoryCollection(env is null ? [] : new Dictionary<string, string?> { ["MinnanoAv:UseChallengeSolver"] = env }).Build());
        Services.AddSingleton<IMinnanoAvSettingsService>(new MinnanoAvSettingsService(factory));
        Services.AddSingleton<IR18DevSettingsService>(new R18DevSettingsService(factory, new ConfigurationBuilder().Build()));
        Services.AddSingleton<IR18DevDumpService, R18DevDumpService>();
        Services.AddSingleton<IDiscoverySettingsService>(TestServices.DiscoverySettingsService(TwoSources(), factory));
        Services.AddSingleton<IMediaInfoSettingsService>(new MediaInfoSettingsService(factory));
        Services.AddSingleton(NewTaskActivityTracker());

        var cut = Render<SettingsMetadata>();
        cut.FindAll(".status-tile").First(t => t.TextContent.Contains("minnano-av.com")).Click();

        var checkbox = cut.Find("#minnano-av-challenge-solver");
        Assert.Equal(expectedChecked, checkbox.HasAttribute("checked"));
        Assert.Equal(expectedLocked, checkbox.HasAttribute("disabled"));
    }

    [Fact]
    public async Task MinnanoAvDrawer_Save_DoesNotPersistTheEnvChallengeSolverOverride()
    {
        var factory = TestDbContextFactory.ForComponents();
        using (var db = factory.CreateDbContext())
        {
            db.MinnanoAvSettings.Add(new MinnanoAvSettings { Enabled = true, UseChallengeSolver = true });
            db.SaveChanges();
        }
        Services.AddSingleton<IDbContextFactory<AppDbContext>>(factory);
        Services.AddSingleton(Substitute.For<IR18DevDumpStore>());
        Services.AddSingleton<IConfiguration>(new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["MinnanoAv:UseChallengeSolver"] = "false" }).Build());
        Services.AddSingleton<IMinnanoAvSettingsService>(new MinnanoAvSettingsService(factory));
        Services.AddSingleton<IR18DevSettingsService>(new R18DevSettingsService(factory, new ConfigurationBuilder().Build()));
        Services.AddSingleton<IR18DevDumpService, R18DevDumpService>();
        Services.AddSingleton<IDiscoverySettingsService>(TestServices.DiscoverySettingsService(TwoSources(), factory));
        Services.AddSingleton<IMediaInfoSettingsService>(new MediaInfoSettingsService(factory));
        Services.AddSingleton(NewTaskActivityTracker());

        var cut = Render<SettingsMetadata>();
        cut.FindAll(".status-tile").First(t => t.TextContent.Contains("minnano-av.com")).Click();

        // The checkbox shows the effective (env) value, yet the saved choice stays as it was.
        Assert.False(cut.Find("#minnano-av-challenge-solver").HasAttribute("checked"));
        cut.Find("#minnano-av-challenge-solver").Closest("form")!.Submit();

        cut.WaitForAssertion(() => Assert.Contains("Saved.", cut.Markup));
        await using var check = await factory.CreateDbContextAsync();
        Assert.True((await check.MinnanoAvSettings.SingleAsync()).UseChallengeSolver);
    }

    [Fact]
    public async Task MinnanoAvBatchEnrichNow_RunsDetachedAndReportsProgressViaTaskActivityTracker_EvenAfterPageIsDisposed()
    {
        var factory = TestDbContextFactory.ForComponents();
        using (var db = factory.CreateDbContext())
        {
            db.MinnanoAvSettings.Add(new MinnanoAvSettings { Enabled = true, RequestDelayMs = 750 });
            db.SaveChanges();
        }

        Services.AddSingleton<IDbContextFactory<AppDbContext>>(factory);
        Services.AddSingleton(Substitute.For<IR18DevDumpStore>());
        Services.AddSingleton<IConfiguration>(new ConfigurationBuilder().Build());
        Services.AddSingleton<IR18DevSettingsService>(new R18DevSettingsService(factory, new ConfigurationBuilder().Build()));
        Services.AddSingleton<IR18DevDumpService, R18DevDumpService>();
        Services.AddSingleton<IDiscoverySettingsService>(TestServices.DiscoverySettingsService(TwoSources(), factory));
        Services.AddSingleton<IMediaInfoSettingsService>(new MediaInfoSettingsService(factory));

        var minnanoAvSettingsService = Substitute.For<IMinnanoAvSettingsService>();
        minnanoAvSettingsService.GetAsync(Arg.Any<CancellationToken>())
            .Returns(new MinnanoAvSettings { Enabled = true, RequestDelayMs = 750 });
        minnanoAvSettingsService.SaveAsync(Arg.Any<MinnanoAvSettings>(), Arg.Any<CancellationToken>()).Returns(Task.CompletedTask);
        minnanoAvSettingsService.SaveEnrichmentOutcomeAsync(Arg.Any<DateTime>(), Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(Task.CompletedTask);
        Services.AddSingleton(minnanoAvSettingsService);

        var tcs = new TaskCompletionSource<ActorBatchEnrichmentResult>();
        var actorEnrichment = Substitute.For<IActorEnrichmentService>();
        actorEnrichment
            .EnrichAllAsync(Arg.Any<ActorEnrichmentOptions>(), Arg.Any<IProgress<TaskProgress>>(), Arg.Any<CancellationToken>())
            .Returns(callInfo =>
            {
                callInfo.Arg<IProgress<TaskProgress>>().Report(new TaskProgress(14, 150, "Mikami Yua"));
                return tcs.Task;
            });
        Services.AddSingleton(actorEnrichment);

        // The detached batch task (see below) isn't driven by this component's own render loop,
        // so wait on the tracker's change notifications directly instead of bUnit's render-tied
        // WaitForAssertion — same pattern TaskActivityTrackerTests uses.
        var notifier = TestServices.ScheduledTaskChangeNotifier();
        var tracker = new TaskActivityTracker(notifier, TimeProvider.System);
        Services.AddSingleton(tracker);

        var runningWithProgress = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var completed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        notifier.ActivityChanged += () =>
        {
            var current = tracker.Current;
            if (current is { IsRunning: true, Message: var m } && m.StartsWith("Enriching actor", StringComparison.Ordinal))
            {
                runningWithProgress.TrySetResult();
            }
            if (current is { IsRunning: false })
            {
                completed.TrySetResult();
            }
        };

        var cut = Render<SettingsMetadata>();
        var minnanoAvTile = cut.FindAll(".status-tile").First(t => t.TextContent.Contains("minnano-av.com"));
        await cut.InvokeAsync(() => minnanoAvTile.Click());

        var enrichButton = cut.FindAll("button").First(b => b.TextContent.Contains("Enrich all actors now"));
        await cut.InvokeAsync(() => enrichButton.Click());

        // The batch runs detached (fire-and-forget, like ImportNow) rather than blocking
        // the drawer for the whole run, so the click resolves quickly with a "queued" message.
        cut.WaitForAssertion(
            () => Assert.Contains("Enrichment queued — see the sidebar for progress.", cut.Markup));
        Assert.DoesNotContain("progress-bar", cut.Markup);
        Assert.DoesNotContain("Cancel", cut.Markup);

        // Live progress surfaces through TaskActivityTracker (the sidebar's "active task"
        // mechanism) instead of inline in the drawer, and deliberately isn't an IScheduledTask
        // run — nothing here touches ScheduledTaskRun/System > Tasks.
        await runningWithProgress.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal("minnano-av.com enrichment", tracker.Current!.Name);
        Assert.Equal("Enriching actor 14 of 150 (Mikami Yua)… (9%)", tracker.Current!.Message);

        // Navigating away disposes the page; the batch is application-owned, so it must still
        // finish, report completion and record its outcome.
        await DisposeComponentsAsync();

        tcs.SetResult(new ActorBatchEnrichmentResult(150, 140, 10, 50));

        await completed.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal("Enriched 140 of 150 actors (50 fields updated).", tracker.Current!.Message);
        await minnanoAvSettingsService.Received(1).SaveEnrichmentOutcomeAsync(
            Arg.Any<DateTime>(), "Enriched 140 of 150 actors (50 fields updated).", Arg.Any<CancellationToken>());
        // Only the drawer's own "save before enriching" writes the full settings object — the
        // batch's completion never rewrites it.
        await minnanoAvSettingsService.Received(1).SaveAsync(Arg.Any<MinnanoAvSettings>(), Arg.Any<CancellationToken>());
    }

    private static IEnumerable<IStudioDiscoverySource> TwoSources()
    {
        static IStudioDiscoverySource Source(string name)
        {
            var source = Substitute.For<IStudioDiscoverySource>();
            source.SourceName.Returns(name);
            return source;
        }
        return [Source("S1"), Source("Moodyz")];
    }

    [Fact]
    public async Task DiscoveryDrawer_SavesTheCheckedSources_AndTheTileSummaryFollows()
    {
        var factory = TestDbContextFactory.ForComponents();
        Services.AddSingleton<IDbContextFactory<AppDbContext>>(factory);
        Services.AddSingleton(Substitute.For<IR18DevDumpStore>());
        Services.AddSingleton<IConfiguration>(new ConfigurationBuilder().Build());
        Services.AddSingleton<IMinnanoAvSettingsService>(new MinnanoAvSettingsService(factory));
        Services.AddSingleton<IR18DevSettingsService>(new R18DevSettingsService(factory, new ConfigurationBuilder().Build()));
        Services.AddSingleton<IR18DevDumpService, R18DevDumpService>();
        Services.AddSingleton<IMediaInfoSettingsService>(new MediaInfoSettingsService(factory));
        Services.AddSingleton<IDiscoverySettingsService>(TestServices.DiscoverySettingsService(TwoSources(), factory));
        Services.AddSingleton(NewTaskActivityTracker());
        var cut = Render<SettingsMetadata>();

        cut.FindAll(".status-tile").Single(t => t.TextContent.Contains("Studio sources")).Click();
        Assert.False(cut.Find("#discovery-S1").HasAttribute("checked"));
        cut.Find("#discovery-S1").Change(true);
        cut.Find("#discovery-S1").Closest("form")!.Submit();

        cut.WaitForAssertion(() => Assert.Contains("1 of 2 enabled", cut.Markup));
        await using var db = await factory.CreateDbContextAsync();
        var rows = await db.DiscoverySourceSettings.ToDictionaryAsync(r => r.SourceName, r => r.Enabled);
        Assert.Equal(new Dictionary<string, bool> { ["S1"] = true, ["Moodyz"] = false }, rows);
    }

    // The r18.dev drawer open on an enabled source with an imported dump.
    private async Task<(IRenderedComponent<SettingsMetadata> Cut, IR18DevDumpStore Store, TestDbContextFactory Factory)> OpenR18DevDrawerAsync()
    {
        var factory = TestDbContextFactory.ForComponents();
        await using (var db = await factory.CreateDbContextAsync())
        {
            db.R18DevSettings.Add(new R18DevSettings { Enabled = true, DumpSourceOverride = "/dumps/saved.sql", LastImportedAt = DateTime.UtcNow, LastImportSummary = "10 rows", LastImportError = "dump host unreachable" });
            await db.SaveChangesAsync();
        }
        Services.AddSingleton<IDbContextFactory<AppDbContext>>(factory);
        var store = Substitute.For<IR18DevDumpStore>();
        store.IsAvailable().Returns(true);
        store.When(s => s.DeleteDump()).Do(_ => store.IsAvailable().Returns(false));
        Services.AddSingleton(store);
        var configuration = new ConfigurationBuilder().Build();
        Services.AddSingleton<IConfiguration>(configuration);
        Services.AddSingleton<IMinnanoAvSettingsService>(new MinnanoAvSettingsService(factory));
        Services.AddSingleton<IR18DevSettingsService>(new R18DevSettingsService(factory, configuration));
        Services.AddSingleton<IR18DevDumpService, R18DevDumpService>();
        Services.AddSingleton<IDiscoverySettingsService>(TestServices.DiscoverySettingsService(TwoSources(), factory));
        Services.AddSingleton<IMediaInfoSettingsService>(new MediaInfoSettingsService(factory));
        Services.AddSingleton(NewTaskActivityTracker());
        JSInterop.AllowModalShell();
        var cut = Render<SettingsMetadata>();
        cut.FindAll(".status-tile").First(t => t.TextContent.Contains("r18.dev")).Click();
        return (cut, store, factory);
    }

    private static async Task<R18DevSettings> StoredR18DevAsync(TestDbContextFactory factory)
    {
        await using var db = await factory.CreateDbContextAsync();
        return await db.R18DevSettings.AsNoTracking().SingleAsync();
    }

    [Fact]
    public async Task R18DevDrawer_ShowsAFailedImportBesideTheLastSuccessfulOne()
    {
        var (cut, _, _) = await OpenR18DevDrawerAsync();

        var status = cut.Find(".metadata-modal-status").TextContent;
        Assert.Contains("10 rows", status);
        Assert.Contains("Last import failed: dump host unreachable", status);
    }

    [Fact]
    public async Task DeleteDump_AsksFirst_AndLeavesTheFormsUnsavedEditsUnsaved()
    {
        var (cut, store, factory) = await OpenR18DevDrawerAsync();
        cut.Find("input[placeholder^='Default: https://r18.dev']").Change("/dumps/typed.sql");

        cut.FindAll("button").First(b => b.TextContent.Trim() == "Delete dump").Click();
        cut.WaitForElement(".delete-confirm-cancel-btn").Click();
        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll(".delete-confirm-confirm-btn")));
        store.DidNotReceive().DeleteDump();

        cut.FindAll("button").First(b => b.TextContent.Trim() == "Delete dump").Click();
        cut.WaitForElement(".delete-confirm-confirm-btn").Click();

        cut.WaitForAssertion(() => Assert.Contains("Dump deleted.", cut.Markup));
        store.Received(1).DeleteDump();
        Assert.Contains("Never imported.", cut.Markup);
        Assert.Equal("/dumps/typed.sql", cut.Find("input[placeholder^='Default: https://r18.dev']").GetAttribute("value"));
        var stored = await StoredR18DevAsync(factory);
        Assert.True(stored.Enabled);
        Assert.Equal("/dumps/saved.sql", stored.DumpSourceOverride);
        Assert.Null(stored.LastImportedAt);
        Assert.Null(stored.LastImportSummary);
    }

    [Theory]
    [InlineData("Save")]
    [InlineData("Import now")]
    public async Task SwitchingTheSourceOff_SaysTheDumpIsDeleted_BeforeItSaves(string button)
    {
        var (cut, store, factory) = await OpenR18DevDrawerAsync();
        cut.Find("#r18dev-enabled").Change(false);
        // Closing the drawer doesn't save, so it's still the saved state the next save is compared with.
        cut.Find(".slide-over-drawer-close-btn").Click();
        cut.FindAll(".status-tile").First(t => t.TextContent.Contains("r18.dev")).Click();

        if (button == "Save") cut.Find("#r18dev-enabled").Closest("form")!.Submit();
        else cut.FindAll("button").First(b => b.TextContent.Trim() == button).Click();

        Assert.Contains("Disabling deletes the imported dump", cut.WaitForElement(".delete-confirm-message").TextContent);
        store.DidNotReceive().DeleteDump();
        Assert.True((await StoredR18DevAsync(factory)).Enabled);
        if (button != "Save") return;

        cut.Find(".delete-confirm-confirm-btn").Click();

        cut.WaitForAssertion(() => Assert.Contains("Saved.", cut.Markup));
        Assert.Empty(cut.FindAll(".delete-confirm-message"));
        store.Received(1).DeleteDump();
        Assert.False((await StoredR18DevAsync(factory)).Enabled);
    }

    [Theory]
    [InlineData("Save")]
    [InlineData("Import now")]
    public async Task SwitchingTheSourceOff_WhenTheDumpCannotBeDeleted_SaysSo_AndDeleteDumpTriesAgain(string button)
    {
        var (cut, store, factory) = await OpenR18DevDrawerAsync();
        var stuck = true;
        store.When(s => s.DeleteDump()).Do(_ =>
        {
            if (!stuck) return;
            store.IsAvailable().Returns(true);
            throw new IOException("The file is in use.");
        });
        cut.Find("#r18dev-enabled").Change(false);

        if (button == "Save") cut.Find("#r18dev-enabled").Closest("form")!.Submit();
        else cut.FindAll("button").First(b => b.TextContent.Trim() == button).Click();
        cut.WaitForElement(".delete-confirm-confirm-btn").Click();

        cut.WaitForAssertion(() => Assert.Contains("switched off, but its dump could not be deleted: The file is in use.", cut.Find(".alert-danger").TextContent));
        Assert.DoesNotContain("Import queued", cut.Markup);
        Assert.False((await StoredR18DevAsync(factory)).Enabled);

        stuck = false;
        cut.FindAll("button").First(b => b.TextContent.Trim() == "Delete dump").Click();
        cut.WaitForElement(".delete-confirm-confirm-btn").Click();

        cut.WaitForAssertion(() => Assert.Contains("Dump deleted.", cut.Markup));
        Assert.Empty(cut.FindAll(".alert-danger"));
        Assert.Null((await StoredR18DevAsync(factory)).LastImportSummary);
    }

    [Fact]
    public void TheHandedOverFirstScreen_RoundTripsThroughJson()
    {
        var screen = new SettingsMetadata.MetadataFirstScreen(
            new R18DevSettings { Enabled = true, LastImportSummary = "1,000 releases" }, new R18DevSettings { Enabled = true },
            new MinnanoAvSettings { Enabled = true, RequestDelayMs = 900 }, [new DiscoverySourceStatus("javdb", null, true)],
            new ConnectionStatus("library", true, false, "2 folders"), new MediaInfoSettings { Enabled = false },
            new TrickplaySettings { KeyframeOnly = true }, new NewMovieArtworkSettings { GenerateExtraFanart = false });

        var back = HandoverJson.RoundTrip(screen);

        Assert.Equal("1,000 releases", back.R18Dev.LastImportSummary);
        Assert.Equal(900, back.MinnanoAv.RequestDelayMs);
        Assert.Equal(screen.DiscoverySources, back.DiscoverySources);
        Assert.Equal(screen.LocalLibraryStatus, back.LocalLibraryStatus);
        Assert.True(back.Trickplay.KeyframeOnly);
        Assert.False(back.NewMovieArtwork.GenerateExtraFanart);
    }
}
