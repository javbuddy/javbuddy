using Bunit;
using Javbuddy.Components.Pages;
using Javbuddy.Data;
using Javbuddy.Models;
using Javbuddy.Services.Infrastructure;
using Javbuddy.Services.Javinizer;
using Javbuddy.Services.Jellyfin;
using Javbuddy.Services.MediaServer;
using Javbuddy.Services.Prowlarr;
using Javbuddy.Services.QBittorrent;
using Javbuddy.Services.Settings;
using Javbuddy.Tests.TestSupport;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;

namespace Javbuddy.Tests.Components.Pages;

public class SettingsConnectionsTests : InteractiveBunitContext
{
    private readonly IConnectionStatusService statuses = Substitute.For<IConnectionStatusService>();

    public SettingsConnectionsTests() => Services.AddSingleton(statuses);

    [Fact]
    public void UntilTheStatusesLoad_EachTileStandsWithSlots_NotNotConfigured()
    {
        var pending = new TaskCompletionSource<List<ConnectionStatus>>();
        statuses.GetStatusesAsync(Arg.Any<CancellationToken>()).Returns(pending.Task);

        var cut = Render<SettingsConnections>();

        Assert.Equal(6, cut.FindAll(".status-tile[aria-busy]").Count);
        Assert.Contains("Prowlarr", cut.Markup);
        Assert.DoesNotContain("Not configured", cut.Markup);
        Assert.DoesNotContain("Loading…", cut.Markup);

        pending.SetResult([new ConnectionStatus("prowlarr", true, false, "http://prowlarr:9696")]);

        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll(".status-tile[aria-busy]")));
        Assert.Contains("http://prowlarr:9696", cut.Markup);
        Assert.Contains("Not configured", cut.Markup);
    }

    // The page with the drawer of the given tile open.
    private async Task<IRenderedComponent<SettingsConnections>> OpenDrawerAsync(TestDbContextFactory factory, string tile, IConnectionSettingsSaveService? saves = null)
    {
        statuses.GetStatusesAsync(Arg.Any<CancellationToken>()).Returns([]);
        Services.AddSingleton<IDbContextFactory<AppDbContext>>(factory);
        Services.AddSingleton(saves ?? TestServices.ConnectionSettingsSaveService(factory));
        Services.AddSingleton<IConfiguration>(TestConfig.Empty);
        Services.AddSingleton<IJellyfinLinkService>(TestServices.JellyfinLinkService(factory));
        var failure = new ConnectionTestResult(false, "Could not connect.");
        var javinizer = Substitute.For<IJavinizerClient>();
        javinizer.TestConnectionAsync(Arg.Any<CancellationToken>()).Returns(failure);
        Services.AddSingleton(javinizer);
        var prowlarr = Substitute.For<IProwlarrClient>();
        prowlarr.GetTorrentIndexersAsync(Arg.Any<CancellationToken>()).Returns([]);
        prowlarr.TestConnectionAsync(Arg.Any<CancellationToken>()).Returns(failure);
        Services.AddSingleton(prowlarr);
        var jellyfin = Substitute.For<IJellyfinClient>();
        jellyfin.TestConnectionAsync(Arg.Any<CancellationToken>()).Returns(new MediaServerTestResult(false, "Could not connect."));
        Services.AddSingleton(jellyfin);
        var qBittorrent = Substitute.For<IQBittorrentClient>();
        qBittorrent.TestConnectionAsync(Arg.Any<CancellationToken>()).Returns(failure);
        Services.AddSingleton(qBittorrent);
        var solver = Substitute.For<IChallengeSolverClient>();
        solver.TestConnectionAsync(Arg.Any<CancellationToken>()).Returns(failure);
        Services.AddSingleton(solver);
        JSInterop.AllowModalShell();

        var cut = Render<SettingsConnections>();
        await ClickTileAsync(cut, tile);
        return cut;
    }

    private static async Task ClickTileAsync(IRenderedComponent<SettingsConnections> cut, string tile)
    {
        await cut.InvokeAsync(() => cut.FindAll(".status-tile").Single(t => t.QuerySelector(".status-tile-title")!.TextContent.Trim() == tile).Click());
        cut.WaitForElement(".slide-over-drawer-panel form");
    }

    [Theory]
    [InlineData("javinizer-go")]
    [InlineData("Prowlarr")]
    [InlineData("Jellyfin")]
    [InlineData("qBittorrent")]
    [InlineData("Challenge solver")]
    public async Task Save_ClosesTheDrawer_ButTestConnectionKeepsItOpenForItsResult(string tile)
    {
        using var factory = TestDbContextFactory.ForComponents();
        var cut = await OpenDrawerAsync(factory, tile);

        await cut.InvokeAsync(() => cut.FindAll("button").Single(b => b.TextContent.Trim() == "Test connection").Click());
        cut.WaitForAssertion(() => Assert.Contains("Could not connect.", cut.Find(".slide-over-drawer-panel .alert-danger").TextContent));

        await cut.InvokeAsync(() => cut.Find(".slide-over-drawer-panel form").Submit());
        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll(".slide-over-drawer-panel")));
        // Read again for the tiles, which show what was saved.
        await statuses.Received(2).GetStatusesAsync(Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ASaveThatFinishesAfterItsDrawerWasClosed_LeavesTheOneOpenedSince()
    {
        using var factory = TestDbContextFactory.ForComponents();
        var save = new TaskCompletionSource();
        var saves = Substitute.For<IConnectionSettingsSaveService>();
        saves.GetProwlarrAsync(Arg.Any<CancellationToken>()).Returns(_ => new ProwlarrSettings { BaseUrl = "http://prowlarr:9696" });
        saves.GetJellyfinAsync(Arg.Any<CancellationToken>()).Returns(_ => new JellyfinSettings());
        saves.SaveProwlarrAsync(Arg.Any<ProwlarrSettings>(), Arg.Any<CancellationToken>()).Returns(save.Task);
        var cut = await OpenDrawerAsync(factory, "Prowlarr", saves);

        var submit = cut.InvokeAsync(() => cut.Find(".slide-over-drawer-panel form").SubmitAsync());
        await cut.InvokeAsync(() => cut.Find(".slide-over-drawer-close-btn").Click());
        await ClickTileAsync(cut, "Jellyfin");
        await cut.InvokeAsync(save.SetResult);
        await submit;

        // Read at the start, on closing the drawer, and after the save.
        await statuses.Received(3).GetStatusesAsync(Arg.Any<CancellationToken>());
        Assert.Equal("Jellyfin", cut.Find(".slide-over-drawer-head h2").TextContent);
    }

    [Fact]
    public async Task Save_WithAMalformedUrl_KeepsTheDrawerOpen()
    {
        using var factory = TestDbContextFactory.ForComponents();
        var cut = await OpenDrawerAsync(factory, "Prowlarr");
        cut.Find("#prowlarr-base-url").Change("prowlarr:9696");

        await cut.InvokeAsync(() => cut.Find(".slide-over-drawer-panel form").Submit());

        cut.WaitForElement(".slide-over-drawer-panel .alert-danger");
    }

    [Fact]
    public void ThePrerender_HandsOverTheStatuses()
    {
        Interactive = false;
        statuses.GetStatusesAsync(Arg.Any<CancellationToken>())
            .Returns([new ConnectionStatus("prowlarr", true, false, "http://prowlarr:9696")]);

        var cut = Render<SettingsConnections>();

        var status = Assert.Single(cut.Instance.PrerenderedStatuses!);
        Assert.Equal(("prowlarr", "http://prowlarr:9696"), (status.Key, status.Summary));
    }

    [Fact]
    public void TheHandedOverStatuses_RoundTripThroughJson()
    {
        List<ConnectionStatus> statuses = [new("jellyfin", true, false, "http://jellyfin:8096"), new("prowlarr", false, true, "Not configured")];

        var back = HandoverJson.RoundTrip(statuses);

        Assert.Equal(statuses, back);
    }
}
