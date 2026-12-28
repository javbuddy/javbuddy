using Javbuddy.E2ETests.Fixtures;
using Javbuddy.E2ETests.Support;
using Javbuddy.Models;
using Javbuddy.Services.Javinizer;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace Javbuddy.E2ETests.Flows;

/// <summary>Sorting a finished download from its files to the library, through the real queue worker and HTTP client.</summary>
[Collection(E2ECollection.Name)]
public class TorrentSortFlowTests(E2EFixture fixture)
{
    [Fact]
    public async Task ClearDownload_IsLookedUpByItself_AndSortedWithOneClick()
    {
        fixture.ResetFakes();
        const string code = "EFLW-051", folder = $"/synthetic-downloads/{code}";
        fixture.FakeJavinizer.Folders[folder] = [Video(folder, $"{code}.mp4", 2_900_000_000, code), Video(folder, "ad.mp4", 1_900_000, code)];
        await WithPageAsync(code, folder, async page =>
        {
            await Expect(page.Locator(".sort-section").First).ToContainTextAsync("Left out: ad.mp4");
            await page.GetByRole(AriaRole.Button, new() { Name = "Sort into library" }).ClickAsync();
            await Expect(page.GetByText("Sorted into your library.")).ToBeVisibleAsync(new() { Timeout = 20_000 });
        });
    }

    [Fact]
    public async Task FromTheQueuePage_ADownloadIsLookedUp_AndSortedWithoutOpeningIt()
    {
        fixture.ResetFakes();
        const string code = "EFLW-053", folder = $"/synthetic-downloads/{code}";
        fixture.FakeJavinizer.Folders[folder] = [Video(folder, $"{code}.mp4", 2_900_000_000, code)];
        var movie = await DbSeeding.SeedMovieAsync(fixture.DbFactory, code);
        await DbSeeding.SeedTorrentDownloadAsync(fixture.DbFactory, movie, TorrentDownloadStatus.Completed, contentPath: folder);
        var page = await fixture.NewPageAsync();
        await page.GotoInteractiveAsync("/activity/queue");
        ILocator RowIn(string group) => page.Locator($".queue-group-{group} .queue-row", new() { Has = page.GetByRole(AriaRole.Link, new() { Name = code, Exact = true }) });

        await RowIn("notready").GetByRole(AriaRole.Button, new() { Name = "Look up" }).ClickAsync();
        // The button is gone and the row moves to another group: the keyboard focus goes with it.
        await Expect(RowIn("ready")).ToBeFocusedAsync(new() { Timeout = 20_000 });
        await RowIn("ready").GetByRole(AriaRole.Button, new() { NameRegex = new("Quick sort|Add to queue") }).ClickAsync(new() { Timeout = 20_000 });

        await Expect(RowIn("sortedtoday")).ToContainTextAsync("Torrent still in qBittorrent", new() { Timeout = 20_000 });
        await page.AssertNoBlazorErrorAsync();
    }

    [Fact]
    public async Task UnclearDownload_ShowsItsFiles_WhichCanBeBrowsedAndChosen()
    {
        fixture.ResetFakes();
        const string code = "EFLW-052", folder = $"/synthetic-downloads/{code}", bonus = $"{folder}/Bonus";
        fixture.FakeJavinizer.Folders[folder] = [Video(folder, $"{code}.mp4", 2_900_000_000, code), new() { Name = "Bonus", Path = bonus, IsDir = true }];
        fixture.FakeJavinizer.Folders[bonus] = [Video(bonus, $"{code}-bonus.mp4", 90_000_000, code)];
        await WithPageAsync(code, folder, async page =>
        {
            var use = page.GetByRole(AriaRole.Button, new() { Name = "Use 1 file" });
            await Expect(use).ToBeEnabledAsync();

            await page.GetByRole(AriaRole.Button, new() { Name = "Bonus", Exact = true }).ClickAsync();
            await Expect(page.Locator(".sort-row", new() { HasText = "bonus.mp4" })).ToContainTextAsync("Check");
            await page.GetByRole(AriaRole.Checkbox, new() { Name = $"Select {code}-bonus.mp4" }).ClickAsync();
            // The files don't exist, so there is nothing Javbuddy could merge.
            await Expect(page.Locator(".sort-selected-movie")).ToContainTextAsync("Not merged.");
            await page.GetByRole(AriaRole.Button, new() { Name = $"Leave out {code}-bonus.mp4" }).ClickAsync();
            await page.GetByRole(AriaRole.Button, new() { Name = "Back", Exact = true }).ClickAsync();
            await Expect(page.GetByRole(AriaRole.Checkbox, new() { Name = $"Select {code}.mp4" })).ToBeCheckedAsync();

            await use.ClickAsync();
            // The button is gone: the keyboard focus stays in its section.
            await Expect(page.Locator(".sort-section").First).ToBeFocusedAsync();
            await Expect(page.Locator(".sort-movie-title")).ToContainTextAsync(code);
            await Expect(page.GetByRole(AriaRole.Button, new() { Name = "Sort into library" })).ToBeEnabledAsync();
        });
    }

    [Fact]
    public async Task OnAPhone_TheSortButtonStaysInView()
    {
        fixture.ResetFakes();
        const string code = "EFLW-054", folder = $"/synthetic-downloads/{code}";
        fixture.FakeJavinizer.Folders[folder] = [Video(folder, $"{code}.mp4", 2_900_000_000, code)];
        await WithPageAsync(code, folder, async page =>
        {
            var sort = page.GetByRole(AriaRole.Button, new() { Name = "Sort into library" });
            await Expect(sort).ToBeEnabledAsync();
            await page.EvaluateAsync("window.scrollTo(0, 0)");

            await Expect(sort).ToBeInViewportAsync(new() { Ratio = 1 });
        }, phone: true);
    }

    private static FileInfoDto Video(string folder, string name, long size, string code) =>
        new() { Name = name, Path = $"{folder}/{name}", Size = size, Matched = true, MovieId = code };

    private async Task WithPageAsync(string code, string folder, Func<IPage, Task> act, bool phone = false)
    {
        var movie = await DbSeeding.SeedMovieAsync(fixture.DbFactory, code);
        var download = await DbSeeding.SeedTorrentDownloadAsync(fixture.DbFactory, movie, TorrentDownloadStatus.Completed, contentPath: folder);
        var page = phone ? await fixture.NewPhonePageAsync() : await fixture.NewPageAsync();
        try
        {
            await page.GotoInteractiveAsync($"/activity/sort/{download.Id}");
            await act(page);
            await page.AssertNoBlazorErrorAsync();
        }
        finally
        {
            await page.CloseAsync();
        }
    }
}
