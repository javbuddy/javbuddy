using Javbuddy.E2ETests.Fixtures;
using Javbuddy.E2ETests.Support;
using Javbuddy.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace Javbuddy.E2ETests.SmokeTests;

[Collection(E2ECollection.Name)]
public class MovieTagsPageTests(E2EFixture fixture)
{
    [Fact]
    public async Task TagsPage_RendersAllTagsPanel_WithSeededTag()
    {
        await using (var db = await fixture.DbFactory.CreateDbContextAsync())
        {
            db.Tags.Add(new Tag { Name = "E2E Seeded Tag" });
            await db.SaveChangesAsync();
        }

        var page = await fixture.NewPageAsync();
        await page.GotoInteractiveAsync("/movies/tags");

        await Expect(page).ToHaveTitleAsync("Tags · Javbuddy");
        await Expect(page.GetByRole(AriaRole.Heading, new() { Name = "Tags", Exact = true })).ToBeVisibleAsync();
        await Expect(page.GetByText("E2E Seeded Tag")).ToBeVisibleAsync();
    }

    [Fact]
    public async Task TagsPage_AddIgnoredTag_AppearsInList()
    {
        var page = await fixture.NewPageAsync();
        await page.GotoInteractiveAsync("/movies/tags");

        await page.GetByRole(AriaRole.Button, new() { Name = "Ignored Tags" }).ClickAsync();
        await page.GetByPlaceholder("e.g. Sample").FillAsync("E2E Ignored Value");
        await page.GetByRole(AriaRole.Button, new() { Name = "Add", Exact = true }).ClickAsync();

        await Expect(page.GetByText("E2E Ignored Value")).ToBeVisibleAsync();

        await using var db = await fixture.DbFactory.CreateDbContextAsync();
        Assert.True(await db.IgnoredTags.AnyAsync(i => i.Value == "E2E Ignored Value"));
    }

    [Fact]
    public async Task TagsPage_BulkApprove_ClearsNeedsReviewForSelectedTags()
    {
        await using (var db = await fixture.DbFactory.CreateDbContextAsync())
        {
            db.Tags.AddRange(
                new Tag { Name = "E2E Bulk Tag One", NeedsReview = true },
                new Tag { Name = "E2E Bulk Tag Two", NeedsReview = true });
            await db.SaveChangesAsync();
        }

        var page = await fixture.NewPageAsync();
        await page.GotoInteractiveAsync("/movies/tags");

        await page.GetByRole(AriaRole.Checkbox, new() { Name = "Select E2E Bulk Tag One" }).CheckAsync();
        await page.GetByRole(AriaRole.Checkbox, new() { Name = "Select E2E Bulk Tag Two" }).CheckAsync();

        await Expect(page.GetByText("2 selected")).ToBeVisibleAsync();
        await page.GetByRole(AriaRole.Button, new() { Name = "Approve all" }).ClickAsync();

        await Expect(page.GetByText("Approved 2 tags.")).ToBeVisibleAsync();

        await using var db2 = await fixture.DbFactory.CreateDbContextAsync();
        Assert.False(await db2.Tags.AnyAsync(t => (t.Name == "E2E Bulk Tag One" || t.Name == "E2E Bulk Tag Two") && t.NeedsReview));
    }

    [Fact]
    public async Task NavMenu_TagsLink_NavigatesToTagsPage()
    {
        var page = await fixture.NewPageAsync();
        await page.GotoInteractiveAsync("/");

        await page.GetByRole(AriaRole.Link, new() { Name = "Tags" }).ClickAsync();

        await Expect(page).ToHaveURLAsync(new System.Text.RegularExpressions.Regex("/movies/tags$"));
        await Expect(page.GetByRole(AriaRole.Heading, new() { Name = "Tags", Exact = true })).ToBeVisibleAsync();
    }

    [Fact]
    public async Task TagsPage_CreateNewTag_AppearsInListAndDatabase()
    {
        var page = await fixture.NewPageAsync();
        await page.GotoInteractiveAsync("/movies/tags");

        await page.GetByRole(AriaRole.Button, new() { Name = "Create Tag" }).ClickAsync();
        await page.GetByPlaceholder("e.g. Cosplay").FillAsync("E2E Custom Tag");
        await page.GetByRole(AriaRole.Button, new() { Name = "Create", Exact = true }).ClickAsync();

        await Expect(page.GetByText("Tag \"E2E Custom Tag\" created.")).ToBeVisibleAsync();
        await Expect(page.GetByText("E2E Custom Tag", new() { Exact = true })).ToBeVisibleAsync();

        await using var db = await fixture.DbFactory.CreateDbContextAsync();
        var tag = await db.Tags.FirstOrDefaultAsync(t => t.Name == "E2E Custom Tag");
        Assert.NotNull(tag);
        Assert.False(tag.NeedsReview);
    }

    private async Task<List<int>> SeedTagsAsync(IEnumerable<string> names)
    {
        await using var db = await fixture.DbFactory.CreateDbContextAsync();
        var tags = names.Select(n => new Tag { Name = n }).ToList();
        db.Tags.AddRange(tags);
        await db.SaveChangesAsync();
        return [.. tags.Select(t => t.Id)];
    }

    private async Task DeleteTagsAsync(List<int> ids)
    {
        await using var db = await fixture.DbFactory.CreateDbContextAsync();
        await db.Tags.Where(t => ids.Contains(t.Id)).ExecuteDeleteAsync();
    }

    [Fact]
    // Each row wraps, so nothing is cut off; and the table's box mustn't become Virtualize's scroll container, which
    // would render every row.
    public async Task TagsTable_OnANarrowWindow_FitsItsBox_AndStaysWindowed()
    {
        var ids = await SeedTagsAsync(Enumerable.Range(0, 300).Select(i => $"E2EWIN {i:D4}"));
        try
        {
            var page = await fixture.NewPageAsync(new() { ViewportSize = new() { Width = 700, Height = 800 } });
            await page.GotoInteractiveAsync("/movies/tags");
            await page.GetByPlaceholder("Search tags…").FillAsync("E2EWIN");
            var firstName = page.Locator(".movie-tags-table tbody tr td:nth-child(2)").First;
            await Expect(firstName).ToHaveTextAsync("E2EWIN 0000");

            Assert.Equal(700, await page.EvaluateAsync<int>("() => document.documentElement.scrollWidth"));
            Assert.False(await page.EvaluateAsync<bool>("() => { const box = document.querySelector('.tags-table-scroll'); box.scrollLeft = 10000; return box.scrollLeft > 0; }"),
                "The table is wider than its box.");
            var rows = await page.Locator(".movie-tags-table tbody tr td:nth-child(2)").CountAsync();
            Assert.True(rows < 100, $"{rows} of 300 rows rendered: the table isn't windowed.");

            await page.EvaluateAsync("() => window.scrollTo(0, document.documentElement.scrollHeight)");
            await Expect(page.GetByText("E2EWIN 0299", new() { Exact = true })).ToBeVisibleAsync();
        }
        finally
        {
            await DeleteTagsAsync(ids);
        }
    }

    [Fact]
    // Sized from their content, the columns would shift whenever rows with longer or shorter names scroll into
    // the window; with every row rendered (before windowing) they never moved.
    public async Task TagsTable_KeepsItsColumnsInPlace_AsRowsScrollIntoTheWindow()
    {
        var ids = await SeedTagsAsync(Enumerable.Range(0, 300).Select(i => i < 150
            ? $"E2ECOL A{i:D3}"
            : $"E2ECOL Z{i:D3} with a much longer name that takes up a good deal more of the row than the first ones do"));
        try
        {
            var page = await fixture.NewPageAsync(new() { ViewportSize = new() { Width = 1400, Height = 900 } });
            await page.GotoInteractiveAsync("/movies/tags");
            await page.GetByPlaceholder("Search tags…").FillAsync("E2ECOL");
            await Expect(page.Locator(".movie-tags-table tbody tr td:nth-child(2)").First).ToHaveTextAsync("E2ECOL A000");
            const string columns = "() => [...document.querySelectorAll('.movie-tags-table thead th')].map(th => Math.round(th.getBoundingClientRect().left)).join(',')";
            var atTop = await page.EvaluateAsync<string>(columns);

            await page.EvaluateAsync("() => window.scrollTo(0, document.documentElement.scrollHeight)");
            await Expect(page.GetByText(new System.Text.RegularExpressions.Regex("^E2ECOL Z299"))).ToBeVisibleAsync();

            Assert.Equal(atTop, await page.EvaluateAsync<string>(columns));
        }
        finally
        {
            await DeleteTagsAsync(ids);
        }
    }

    [Fact]
    // Too many tags to hand over from the prerender: the interactive render starts from the first rows and loads the rest.
    // (That no placeholders show meanwhile is MovieTagsTests' to check: here the database answers at once.)
    public async Task TagsPage_WithALargeCatalog_CountsAndSearchesAllOfIt()
    {
        var ids = await SeedTagsAsync(Enumerable.Range(0, 3000).Select(i => $"!E2ELARGE {i:D4} {Guid.NewGuid():N}{Guid.NewGuid():N}"));
        try
        {
            var page = await fixture.NewPageAsync();
            await page.GotoInteractiveAsync("/movies/tags");

            await Expect(page.Locator(".tags-panel-header")).ToContainTextAsync(new System.Text.RegularExpressions.Regex(@"\b3\d{3} tags total"));
            await Expect(page.Locator(".movie-tags-table tbody tr td:nth-child(2)").First).ToContainTextAsync("!E2ELARGE 0000");
            await page.GetByPlaceholder("Search tags…").FillAsync("!E2ELARGE 2999");
            await Expect(page.Locator(".movie-tags-table tbody tr td:nth-child(2)").First).ToContainTextAsync("!E2ELARGE 2999");
            await page.AssertNoBlazorErrorAsync();
        }
        finally
        {
            await DeleteTagsAsync(ids);
        }
    }
}
