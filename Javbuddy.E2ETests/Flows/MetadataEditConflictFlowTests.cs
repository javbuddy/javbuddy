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
    public async Task ASaveKeepsOtherChanges_AndIsRefusedOverTheSameField_UntilToldToReplaceIt()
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
            var conflict = page.GetByRole(AriaRole.Dialog).GetByRole(AriaRole.Alert);
            await Expect(conflict).ToContainTextAsync("Display Title is now “Title elsewhere”");
            await Expect(page.Locator("#metadata-meta-title")).ToHaveValueAsync("My second title");
            Assert.Equal(("Title elsewhere", "Studio elsewhere"), await StoredAsync(movie.Id));

            await page.GetByRole(AriaRole.Button, new() { Name = "Replace with my edits" }).ClickAsync();
            await Expect(page.Locator("#metadata-meta-title")).ToHaveCountAsync(0);
            Assert.Equal(("My second title", "Studio elsewhere"), await StoredAsync(movie.Id));
            await Expect(page.Locator("#blazor-error-ui")).ToBeHiddenAsync();
        }
        finally
        {
            await page.CloseAsync();
        }
    }

    [Fact]
    public async Task OnAPhone_TheRefusalIsScrolledToAndFocused_AndLongValuesStayInside()
    {
        var movie = await DbSeeding.SeedMovieAsync(fixture.DbFactory, "E2E-CONFLICT-2", MovieStatus.Got);
        var page = await fixture.NewPageAsync();
        try
        {
            await page.SetViewportSizeAsync(390, 844);
            await page.GotoInteractiveAsync($"/movies/{movie.Code}");
            await OpenAsync(page);
            await EditElsewhereAsync(movie.Id, m => (m.MetaTitle, m.MetaStudio, m.MetaDescription) =
                (new string('T', 300), new string('S', 300), string.Join(' ', Enumerable.Repeat("overview", 300))));
            await page.Locator("#metadata-meta-title").FillAsync("Mine");
            await page.Locator("#metadata-studio").FillAsync("Mine");
            await page.Locator("#metadata-description").FillAsync("Mine");
            await Save(page).ClickAsync();

            var conflict = page.Locator(".metadata-editor-conflict");
            await Expect(conflict).ToBeFocusedAsync();
            await Expect(conflict.GetByText("Nothing was saved yet")).ToBeInViewportAsync();
            await Expect(conflict.GetByRole(AriaRole.Button)).ToBeInViewportAsync();
            Assert.True(await conflict.EvaluateAsync<bool>("el => el.scrollWidth <= el.clientWidth && el.closest('.modal-shell-body').scrollWidth <= el.closest('.modal-shell-body').clientWidth"));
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
