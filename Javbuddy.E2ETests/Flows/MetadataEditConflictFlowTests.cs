using Javbuddy.E2ETests.Fixtures;
using Javbuddy.E2ETests.Support;
using Javbuddy.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace Javbuddy.E2ETests.Flows;

/// <summary>Edit Metadata saved after the movie changed elsewhere while the dialog was open.</summary>
[Collection(E2ECollection.Name)]
public class MetadataEditConflictFlowTests
{
    private readonly E2EFixture fixture;

    public MetadataEditConflictFlowTests(E2EFixture fixture)
    {
        this.fixture = fixture;
        fixture.ResetFakes();
    }

    [Fact]
    public async Task ASaveKeepsOtherChanges_AndIsRefusedOverTheSameField_WhichReopeningThePageResolves()
    {
        var movie = await DbSeeding.SeedMovieAsync(fixture.DbFactory, "E2E-CONFLICT-1", MovieStatus.Got);
        var page = await fixture.NewPageAsync();
        try
        {
            await page.GotoInteractiveAsync($"/movies/{movie.Code}");

            // Another field changed meanwhile: both are kept.
            await OpenAsync(page);
            await EditElsewhereAsync(movie.Id, m => m.MetaStudio = "Studio elsewhere");
            await page.Locator("#metadata-meta-title").FillAsync("My title");
            await Save(page).ClickAsync();
            await Expect(page.Locator("#metadata-meta-title")).ToHaveCountAsync(0);
            Assert.Equal(("My title", "Studio elsewhere"), await StoredAsync(movie.Id));

            // The same field: refused, naming it, with what was typed still there.
            await OpenAsync(page);
            await Expect(page.Locator("#metadata-studio")).ToHaveValueAsync("Studio elsewhere");
            await EditElsewhereAsync(movie.Id, m => m.MetaTitle = "Title elsewhere");
            await page.Locator("#metadata-meta-title").FillAsync("My second title");
            await Save(page).ClickAsync();
            var error = page.GetByRole(AriaRole.Dialog).Locator(".alert-danger");
            await Expect(error).ToContainTextAsync("title", new() { IgnoreCase = true });
            await Expect(page.Locator("#metadata-meta-title")).ToHaveValueAsync("My second title");
            Assert.Equal(("Title elsewhere", "Studio elsewhere"), await StoredAsync(movie.Id));

            // Reloaded, as the message asks, the edit goes through.
            await page.GotoInteractiveAsync($"/movies/{movie.Code}");
            await OpenAsync(page);
            await Expect(page.Locator("#metadata-meta-title")).ToHaveValueAsync("Title elsewhere");
            await page.Locator("#metadata-meta-title").FillAsync("My second title");
            await Save(page).ClickAsync();
            await Expect(page.Locator("#metadata-meta-title")).ToHaveCountAsync(0);
            Assert.Equal(("My second title", "Studio elsewhere"), await StoredAsync(movie.Id));
            await Expect(page.Locator("#blazor-error-ui")).ToBeHiddenAsync();
        }
        finally
        {
            await page.CloseAsync();
        }
    }

    private static ILocator Save(IPage page) => page.GetByRole(AriaRole.Dialog).GetByRole(AriaRole.Button, new() { Name = "Save", Exact = true });

    private static async Task OpenAsync(IPage page)
    {
        await page.GetByRole(AriaRole.Button, new() { Name = "Edit metadata", Exact = true }).ClickAsync();
        await Expect(page.Locator("#metadata-meta-title")).ToBeVisibleAsync();
    }

    private async Task EditElsewhereAsync(int id, Action<Movie> edit)
    {
        await using var db = await fixture.DbFactory.CreateDbContextAsync();
        edit(await db.Movies.SingleAsync(m => m.Id == id));
        await db.SaveChangesAsync();
    }

    private async Task<(string?, string?)> StoredAsync(int id)
    {
        await using var db = await fixture.DbFactory.CreateDbContextAsync();
        var movie = await db.Movies.AsNoTracking().SingleAsync(m => m.Id == id);
        return (movie.MetaTitle, movie.MetaStudio);
    }
}
