using System.Text.RegularExpressions;
using Javbuddy.E2ETests.Fixtures;
using Javbuddy.E2ETests.Support;
using Javbuddy.Services.QBittorrent;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace Javbuddy.E2ETests.SmokeTests;

[Collection(E2ECollection.Name)]
public class ActivityTorrentsPageTests
{
    private readonly E2EFixture fixture;

    public ActivityTorrentsPageTests(E2EFixture fixture)
    {
        this.fixture = fixture;
        fixture.ResetFakes();
    }

    [Fact]
    public async Task Torrents_ListsAnUntrackedTorrentWithASortAction()
    {
        fixture.FakeQBittorrent.Torrents =
        [
            new QBittorrentTorrentDto { Hash = "e2etorrents0001", Name = "[site] E2E-TORRENTS-1 1080p", Progress = 1, State = "stalledUP", Category = "" }
        ];
        var page = await fixture.NewPageAsync();

        await page.GotoInteractiveAsync("/activity/torrents");

        await Expect(page).ToHaveTitleAsync("Torrents · Javbuddy");
        await Expect(page.Locator("h1.activity-torrents-title")).ToHaveTextAsync("Torrents");
        var row = page.Locator(".activity-row-torrents", new() { HasText = "E2E-TORRENTS-1" });
        await Expect(row.Locator("button.activity-sort-link")).ToBeVisibleAsync();
        await Expect(page.Locator("nav.nav a.nav-sublink", new() { HasText = "Torrents" })).ToHaveClassAsync(new Regex("active"));
    }

    /// <summary>Needs a real browser: leaving through the menu is an enhanced navigation on a live circuit, where the
    /// view is read back from the browser's cookie and the page being left still sees the location change.</summary>
    [Fact]
    public async Task Torrents_RemembersItsFiltersAndSort_WhenLeftAndReenteredThroughTheMenu()
    {
        fixture.FakeQBittorrent.Torrents =
        [
            new QBittorrentTorrentDto { Hash = "e2etorrents0002", Name = "E2E-VIEW-2", Progress = 1, State = "stalledUP", Category = "" }
        ];
        var page = await fixture.NewPageAsync();
        await page.GotoInteractiveAsync("/activity/torrents");
        var status = page.Locator("select[aria-label=Status]");
        var queueLink = page.Locator("nav.nav a.nav-sublink", new() { HasText = "Queue" });
        var torrentsLink = page.Locator("nav.nav a.nav-sublink", new() { HasText = "Torrents" });
        var restored = new Regex(@"/activity/torrents\?status=finished&sort=name$");

        await status.SelectOptionAsync("Finished");
        await Expect(page).ToHaveURLAsync(new Regex(@"\?status=finished$"));
        await page.Locator(".activity-sort-btn", new() { HasText = "Name" }).ClickAsync();
        await Expect(page).ToHaveURLAsync(restored);

        // Twice: the second round runs on a circuit whose HttpContext predates the cookie.
        for (var round = 0; round < 2; round++)
        {
            await queueLink.ClickAsync();
            await Expect(page).ToHaveURLAsync(new Regex("/activity/queue$"));
            await torrentsLink.ClickAsync();
            await Expect(page).ToHaveURLAsync(restored);
            await Expect(status).ToHaveValueAsync("Finished");
        }

        await page.GetByRole(AriaRole.Button, new() { Name = "Clear filters" }).ClickAsync();
        await Expect(page).ToHaveURLAsync(new Regex(@"/activity/torrents\?sort=name$"));
        await queueLink.ClickAsync();
        await Expect(page).ToHaveURLAsync(new Regex("/activity/queue$"));
        await torrentsLink.ClickAsync();
        await Expect(page).ToHaveURLAsync(new Regex(@"/activity/torrents\?sort=name$"));
        await Expect(status).ToHaveValueAsync("All");

        // A full load, as after a browser restart.
        await page.GotoInteractiveAsync("/activity/torrents");
        await Expect(page).ToHaveURLAsync(new Regex(@"/activity/torrents\?sort=name$"));
    }
}
