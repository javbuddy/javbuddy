using System.Collections.Concurrent;
using Javbuddy.E2ETests.Fixtures;
using Javbuddy.E2ETests.Support;
using Microsoft.EntityFrameworkCore;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace Javbuddy.E2ETests.Flows;

[Collection(E2ECollection.Name)]
public class ActorPhotoGalleryLoadMoreFlowTests(E2EFixture fixture)
{
    // Creating an album selects it, and an empty selection removes the grid element. Going back to All builds
    // a new grid; the load-more observer has to follow it, or "Show all" stops growing past the first batch.
    [Fact]
    public async Task ShowAll_KeepsLoadingBatches_AfterTheGridIsRebuilt()
    {
        fixture.ResetFakes();
        var actor = await DbSeeding.SeedActorAsync(fixture.DbFactory, "GalleryRebuild");
        await DbSeeding.SeedActorPhotosAsync(fixture.DbFactory, actor.Id, 400,
            [(Guid.NewGuid(), 0.75), (Guid.NewGuid(), 1.5), (Guid.NewGuid(), 1)]);
        try
        {
            var page = await fixture.NewPageAsync();
            var errors = new ConcurrentQueue<string>();
            page.PageError += (_, error) => errors.Enqueue(error);
            await page.GotoInteractiveAsync($"/actors/{Uri.EscapeDataString($"{actor.LastName} {actor.FirstName}".Trim())}");

            var tiles = page.Locator(".actor-photo-gallery .actor-photo-tile");
            await Expect(tiles).ToHaveCountAsync(150);
            await page.GetByRole(AriaRole.Button, new() { Name = "Show all 400 photos" }).ClickAsync();
            await page.Locator(".actor-photo-gallery-sentinel").ScrollIntoViewIfNeededAsync();
            await Expect(tiles).ToHaveCountAsync(300);

            var gallery = page.Locator(".actor-photo-gallery");
            await gallery.GetByRole(AriaRole.Button, new() { Name = "Albums", Exact = true }).ClickAsync();
            await gallery.GetByPlaceholder("New album name").FillAsync("Empty");
            await gallery.GetByRole(AriaRole.Button, new() { Name = "Create", Exact = true }).ClickAsync();
            await Expect(gallery.GetByText("No photos in this selection yet.")).ToBeVisibleAsync();

            await gallery.GetByRole(AriaRole.Button, new() { Name = "All (400)" }).ClickAsync();
            await Expect(tiles).ToHaveCountAsync(150);
            await page.Locator(".actor-photo-gallery-sentinel").ScrollIntoViewIfNeededAsync();
            await Expect(tiles).ToHaveCountAsync(300);

            await Expect(page.Locator("#blazor-error-ui")).Not.ToBeVisibleAsync();
            Assert.Empty(errors);
        }
        finally
        {
            await fixture.CloseOpenPagesAsync();
            await using var db = await fixture.DbFactory.CreateDbContextAsync();
            await db.Actors.Where(a => a.Id == actor.Id).ExecuteDeleteAsync();
        }
    }
}
