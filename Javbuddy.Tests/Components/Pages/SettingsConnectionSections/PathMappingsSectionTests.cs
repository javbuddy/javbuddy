using Bunit;
using Javbuddy.Components.Pages.SettingsConnectionSections;
using Javbuddy.Models;
using Javbuddy.Services.Torrents;
using Javbuddy.Tests.TestSupport;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;
using NSubstitute.ExceptionExtensions;

namespace Javbuddy.Tests.Components.Pages.SettingsConnectionSections;

public class PathMappingsSectionTests : BunitContext
{
    private readonly IPathMappingService pathMappingService = Substitute.For<IPathMappingService>();

    private void Register(List<PathMapping> mappings, Dictionary<string, string?>? env = null)
    {
        pathMappingService.GetAllAsync(Arg.Any<CancellationToken>()).Returns(mappings);
        Services.AddSingleton(pathMappingService);
        Services.AddSingleton<IConfiguration>(TestConfig.Of(env ?? []));
    }

    [Fact]
    public void UntilTheMappingsLoad_ShowsASlot_NotNoMappingsConfigured()
    {
        var pending = new TaskCompletionSource<List<PathMapping>>();
        pathMappingService.GetAllAsync(Arg.Any<CancellationToken>()).Returns(pending.Task);
        Services.AddSingleton(pathMappingService);
        Services.AddSingleton<IConfiguration>(TestConfig.Empty);

        var cut = Render<PathMappingsSection>();

        Assert.NotNull(cut.Find(".path-mapping-card[aria-busy] .skeleton"));
        Assert.DoesNotContain("No mappings configured yet", cut.Markup);
        Assert.DoesNotContain("Loading…", cut.Markup);

        pending.SetResult([]);

        cut.WaitForAssertion(() => Assert.Contains("No mappings configured yet", cut.Markup));
        Assert.Empty(cut.FindAll("[aria-busy]"));
    }

    [Fact]
    public void RendersOneCardPerMappingWithThreeLabelledPrefixFields()
    {
        Register([new PathMapping { Id = 7, QBittorrentPrefix = "/downloads", JavinizerPrefix = "/scratch", AppPrefix = @"D:\scratch" }]);

        var cut = Render<PathMappingsSection>();

        var cards = cut.FindAll(".path-mapping-card");
        Assert.Equal(2, cards.Count); // the mapping plus the "New mapping" card
        Assert.Equal("/downloads", cut.Find("#pm-7-qbittorrent").GetAttribute("value"));
        Assert.Equal("/scratch", cut.Find("#pm-7-javinizer").GetAttribute("value"));
        Assert.Equal(@"D:\scratch", cut.Find("#pm-7-app").GetAttribute("value"));
        Assert.Contains("qBittorrent prefix", cards[0].TextContent);
        Assert.Contains("javinizer-go prefix", cards[0].TextContent);
        Assert.Contains("App prefix (optional)", cards[0].TextContent);
    }

    [Fact]
    public void EditingAMapping_EnablesSaveAndCallsUpdateAsync()
    {
        Register([new PathMapping { Id = 7, QBittorrentPrefix = "/downloads", JavinizerPrefix = "/scratch" }]);
        var cut = Render<PathMappingsSection>();
        var save = cut.FindAll(".path-mapping-card")[0].QuerySelector("button.btn-primary")!;
        Assert.True(save.HasAttribute("disabled"));

        cut.Find("#pm-7-app").Input(@"D:\scratch");
        cut.FindAll(".path-mapping-card")[0].QuerySelector("button.btn-primary")!.Click();

        pathMappingService.Received(1).UpdateAsync(7, "/downloads", "/scratch", @"D:\scratch", Arg.Any<CancellationToken>());
        cut.WaitForAssertion(() => Assert.Contains("Saved.", cut.Markup));
    }

    [Fact]
    public void SavingADuplicateQBittorrentPrefix_ShowsErrorOnThatCard()
    {
        Register([new PathMapping { Id = 7, QBittorrentPrefix = "/downloads", JavinizerPrefix = "/scratch" }]);
        pathMappingService.UpdateAsync(Arg.Any<int>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .ThrowsAsync(Duplicate());
        var cut = Render<PathMappingsSection>();

        cut.Find("#pm-7-qbittorrent").Input("/other");
        cut.FindAll(".path-mapping-card")[0].QuerySelector("button.btn-primary")!.Click();

        cut.WaitForAssertion(() => Assert.Contains("A mapping for \"/other\" already exists.", cut.FindAll(".path-mapping-card")[0].TextContent));
    }

    [Fact]
    public void AddingADuplicateQBittorrentPrefix_SaysThatItExists()
    {
        Register([]);
        pathMappingService.AddAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string?>(), Arg.Any<CancellationToken>()).ThrowsAsync(Duplicate());
        var cut = Render<PathMappingsSection>();

        AddMapping(cut);

        cut.WaitForAssertion(() => Assert.Contains("A mapping for \"/downloads\" already exists.", cut.Find(".path-mapping-card-new").TextContent));
    }

    [Fact]
    public void AnotherDatabaseError_IsNotReportedAsADuplicate()
    {
        Register([new PathMapping { Id = 7, QBittorrentPrefix = "/downloads", JavinizerPrefix = "/scratch" }]);
        var full = new DbUpdateException("The save failed.", new SqliteException("database or disk is full", 13));
        pathMappingService.AddAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string?>(), Arg.Any<CancellationToken>()).ThrowsAsync(full);
        pathMappingService.UpdateAsync(Arg.Any<int>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string?>(), Arg.Any<CancellationToken>()).ThrowsAsync(full);
        var cut = Render<PathMappingsSection>();

        cut.Find("#pm-7-qbittorrent").Input("/other");
        cut.FindAll(".path-mapping-card")[0].QuerySelector("button.btn-primary")!.Click();
        AddMapping(cut);

        cut.WaitForAssertion(() =>
        {
            Assert.Contains("Could not save the mapping: The save failed.", cut.FindAll(".path-mapping-card")[0].TextContent);
            Assert.Contains("Could not add the mapping: The save failed.", cut.Find(".path-mapping-card-new").TextContent);
        });
        Assert.DoesNotContain("already exists", cut.Markup);
    }

    private static void AddMapping(IRenderedComponent<PathMappingsSection> cut)
    {
        cut.Find("#pm-new-qbittorrent").Input("/downloads");
        cut.Find("#pm-new-javinizer").Input("/scratch");
        cut.Find(".path-mapping-card-new button.btn-primary").Click();
    }

    private static DbUpdateException Duplicate() => new("The save failed.", new SqliteException("UNIQUE constraint failed", 19, 2067));

    [Fact]
    public void AddingAMapping_CallsAddAsyncWithAllThreePrefixes()
    {
        Register([]);
        var cut = Render<PathMappingsSection>();

        cut.Find("#pm-new-qbittorrent").Input("/downloads");
        cut.Find("#pm-new-javinizer").Input("/scratch");
        cut.Find("#pm-new-app").Input(@"D:\scratch");
        cut.Find(".path-mapping-card-new button.btn-primary").Click();

        pathMappingService.Received(1).AddAsync("/downloads", "/scratch", @"D:\scratch", Arg.Any<CancellationToken>());
    }

    [Fact]
    public void EnvConfigured_ShowsMappingReadOnlyWithoutEditOrAddControls()
    {
        Register(
            [new PathMapping { QBittorrentPrefix = "/downloads", JavinizerPrefix = "/scratch" }],
            new Dictionary<string, string?>
            {
                ["PathMapping:QBittorrentPrefix"] = "/downloads",
                ["PathMapping:JavinizerPrefix"] = "/scratch"
            });

        var cut = Render<PathMappingsSection>();

        Assert.Single(cut.FindAll(".path-mapping-card"));
        Assert.Empty(cut.FindAll(".path-mapping-card-new"));
        Assert.Empty(cut.FindAll(".path-mapping-card button"));
        Assert.True(cut.Find("#pm-0-qbittorrent").HasAttribute("disabled"));
    }

    [Fact]
    public async Task AResumedCircuit_BringsBackTheUnsavedPrefixes_OverWhatIsSavedNow()
    {
        var pause = new CircuitSnapshot().Start(this);
        Register([
            new PathMapping { Id = 7, QBittorrentPrefix = "/downloads", JavinizerPrefix = "/scratch" },
            new PathMapping { Id = 8, QBittorrentPrefix = "/gone", JavinizerPrefix = "/gone" },
        ]);
        var before = Render<PathMappingsSection>();
        before.Find("#pm-7-qbittorrent").Input("/typed");
        before.Find("#pm-8-qbittorrent").Input("/typed-too");
        before.Find("#pm-new-javinizer").Input("/new");
        var snapshot = await pause();

        await using var resumed = new BunitContext();
        snapshot.Start(resumed);
        var service = Substitute.For<IPathMappingService>();
        service.GetAllAsync(Arg.Any<CancellationToken>()).Returns([new PathMapping { Id = 7, QBittorrentPrefix = "/downloads", JavinizerPrefix = "/changed" }]);
        resumed.Services.AddSingleton(service);
        resumed.Services.AddSingleton<IConfiguration>(TestConfig.Empty);
        var cut = resumed.Render<PathMappingsSection>();

        Assert.Equal("/typed", cut.Find("#pm-7-qbittorrent").GetAttribute("value"));
        Assert.Equal("/changed", cut.Find("#pm-7-javinizer").GetAttribute("value"));
        Assert.Equal("/new", cut.Find("#pm-new-javinizer").GetAttribute("value"));
        Assert.Empty(cut.FindAll("#pm-8-qbittorrent"));
        // Still unsaved: Save is offered for it.
        await cut.FindAll(".path-mapping-card")[0].QuerySelectorAll("button").Single(b => b.TextContent.Trim() == "Save").ClickAsync(new());
        await service.Received(1).UpdateAsync(7, "/typed", "/changed", "", Arg.Any<CancellationToken>());
    }
}
