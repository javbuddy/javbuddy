using System.Text.RegularExpressions;
using Javbuddy.E2ETests.Fixtures;
using Javbuddy.E2ETests.Support;
using static Microsoft.Playwright.Assertions;

namespace Javbuddy.E2ETests.SmokeTests;

/// <summary>The page for a download whose folder javinizer-go can't find: it says so and lets the user enter the right one.
/// Flows/TorrentSortFlowTests sorts one.</summary>
[Collection(E2ECollection.Name)]
public class TorrentSortPageTests(E2EFixture fixture)
{
    [Fact]
    public async Task FolderNotFound_RendersTheFileBrowser()
    {
        fixture.ResetFakes();
        var movie = await DbSeeding.SeedMovieAsync(fixture.DbFactory, "E2E-SORT-1");
        var download = await DbSeeding.SeedTorrentDownloadAsync(fixture.DbFactory, movie);
        var page = await fixture.NewPageAsync();

        await page.GotoInteractiveAsync($"/activity/sort/{download.Id}");

        await Expect(page).ToHaveTitleAsync($"Sort {movie.Code} · Javbuddy");
        await Expect(page.Locator("h1.sort-title")).ToContainTextAsync(movie.Code);

        await Expect(page.GetByLabel("Folder, as javinizer-go sees it")).ToBeVisibleAsync();
        await Expect(page.Locator(".sort-card .alert-danger")).ToBeVisibleAsync();
        await Expect(page.Locator("nav.nav a.nav-link", new() { HasText = "Activity" })).ToHaveClassAsync(new Regex("active"));
    }
}
