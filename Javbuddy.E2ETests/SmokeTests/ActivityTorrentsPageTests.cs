using System.Text.RegularExpressions;
using Javbuddy.E2ETests.Fixtures;
using Javbuddy.E2ETests.Support;
using Javbuddy.Services.QBittorrent;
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
}
