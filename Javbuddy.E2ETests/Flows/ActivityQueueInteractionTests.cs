using Javbuddy.E2ETests.Fixtures;
using Javbuddy.E2ETests.Support;
using Javbuddy.Models;
using Javbuddy.Services.QBittorrent;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace Javbuddy.E2ETests.Flows;

[Collection(E2ECollection.Name)]
public class ActivityQueueInteractionTests
{
    private readonly E2EFixture fixture;

    public ActivityQueueInteractionTests(E2EFixture fixture)
    {
        this.fixture = fixture;
        fixture.ResetFakes();
    }

    [Fact]
    public async Task RemoveSelected_DeletesFromQBittorrentAndDropsRowFromQueue()
    {
        const string hash = "e2e-remove-hash-1";
        // qBittorrent has to report it before it's tracked: the app's background qBittorrent sync marks
        // a tracked hash it doesn't list as removed, which dropped the row whenever a sync landed first.
        fixture.FakeQBittorrent.Torrents.Add(new QBittorrentTorrentDto { Hash = hash, Name = "E2E-REMOVE-1", State = "downloading", Tags = "E2E-REMOVE-1" });
        var movie = await DbSeeding.SeedMovieAsync(fixture.DbFactory, "E2E-REMOVE-1");
        await DbSeeding.SeedTorrentDownloadAsync(fixture.DbFactory, movie, hash: hash);
        var page = await fixture.NewPageAsync();

        await page.GotoInteractiveAsync("/activity/queue");
        var row = page.Locator(".queue-row", new() { Has = page.GetByRole(AriaRole.Link, new() { Name = movie.Code }) });
        await Expect(row).ToBeVisibleAsync();

        await row.Locator("input[type=checkbox]").CheckAsync();
        await page.GetByRole(AriaRole.Button, new() { Name = "Remove 1 selected" }).ClickAsync();
        await page.GetByRole(AriaRole.Button, new() { Name = "Remove torrent" }).ClickAsync();

        await Expect(row).ToBeHiddenAsync();
        Assert.Contains(hash, fixture.FakeQBittorrent.DeletedHashes);
    }

    /// <summary>What a new order of the queue does to a row, for instance one made in another tab.</summary>
    [Fact]
    public async Task AFocusedRowThatMoves_KeepsTheFocus_UnlessTheUserClickedBesideIt()
    {
        var movie = await DbSeeding.SeedMovieAsync(fixture.DbFactory, "E2E-FOCUS-1");
        await DbSeeding.SeedTorrentDownloadAsync(fixture.DbFactory, movie, TorrentDownloadStatus.Completed);
        var page = await fixture.NewPageAsync();
        await page.GotoInteractiveAsync("/activity/queue");
        var row = page.Locator(".queue-row", new() { Has = page.GetByRole(AriaRole.Link, new() { Name = movie.Code, Exact = true }) });
        await Expect(row).ToBeVisibleAsync();
        const string move = "row.parentElement.insertBefore(row, row.parentElement.firstChild); await new Promise(done => setTimeout(done, 50));";

        // Again until the page's script has loaded, which is what listens for the focus.
        Assert.True(await row.EvaluateAsync<bool>($$"""
            async row => {
                const link = row.querySelector('a');
                for (let attempt = 0; attempt < 100; attempt++) {
                    link.blur();
                    link.focus();
                    {{move}}
                    if (document.activeElement === link) return true;
                }
                return false;
            }
            """));

        await page.Locator("h1").First.ClickAsync();
        await row.EvaluateAsync($$"""async row => { {{move}} }""");
        await Expect(row.Locator(":focus")).ToHaveCountAsync(0);
    }
}
