using Javbuddy.E2ETests.Fixtures;
using Javbuddy.E2ETests.Support;
using Javbuddy.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace Javbuddy.E2ETests.Flows;

/// <summary>On a phone the open album list lies over the Movies section, whose Filter and Sort buttons must not show
/// through it or take its taps, and the arrows stay in place while stepping: a matter of real stacking and layout.</summary>
[Collection(E2ECollection.Name)]
public class ActorAlbumPickerFlowTests(E2EFixture fixture)
{
    [Fact]
    public async Task OnAPhone_TheArrowsStayPut_AndTheOpenListCoversTheMoviesToolbar()
    {
        fixture.ResetFakes();
        var actor = await DbSeeding.SeedActorAsync(fixture.DbFactory, "AlbumPickerPhone");
        await DbSeeding.SeedActorPhotosAsync(fixture.DbFactory, actor.Id, 12, [(Guid.NewGuid(), 1.5)]);
        const string codePrefix = "ALBPICK";
        await DbSeeding.SeedManyMoviesAsync(fixture.DbFactory, 3, codePrefix);
        await using (var db = await fixture.DbFactory.CreateDbContextAsync())
        {
            var photos = await db.ActorPhotos.Where(p => p.ActorId == actor.Id).ToListAsync();
            foreach (var (i, photo) in photos.Index()) photo.Album = new ActorAlbum { ActorId = actor.Id, Name = i == 5 ? "Set 06 with a much longer name than the others" : $"Set {i + 1:00}" };
            var movieIds = await db.Movies.Where(m => m.Code.StartsWith(codePrefix + "-")).Select(m => m.Id).ToListAsync();
            db.MovieActors.AddRange(movieIds.Select(id => new MovieActor { MovieId = id, ActorId = actor.Id }));
            await db.SaveChangesAsync();
        }
        try
        {
            var page = await fixture.NewPhonePageAsync();
            await page.GotoInteractiveAsync($"/actors/{Uri.EscapeDataString($"{actor.LastName} {actor.FirstName}".Trim())}");
            var toggle = page.Locator(".actor-album-menu > button");
            var list = page.Locator(".actor-album-list");
            await toggle.ClickAsync();
            await list.GetByText("Set 05").ClickAsync();
            await Expect(page.Locator(".actor-photo-tile")).ToHaveCountAsync(1);

            // Stepping to a longer name leaves the arrow under the finger.
            var next = page.GetByRole(AriaRole.Button, new() { Name = "Next album" });
            var arrowX = (await next.BoundingBoxAsync())!.X;
            await next.ClickAsync();
            await Expect(toggle).ToContainTextAsync("Set 06 with a much longer name");
            Assert.Equal(arrowX, (await next.BoundingBoxAsync())!.X, 0.5);

            var filter = page.Locator(".actor-detail-movies .sort-dropdown-wrapper button").First;
            // The Filter button in the lower part of the screen, where the list docks.
            await filter.EvaluateAsync("e => window.scrollTo({ top: e.getBoundingClientRect().top + scrollY - innerHeight * 0.7, behavior: 'instant' })");
            await toggle.ClickAsync();
            await Expect(list).ToBeVisibleAsync();

            Assert.Equal("", await page.EvaluateAsync<string>("""
                () => {
                    const menu = document.querySelector('.actor-album-menu .sort-dropdown-menu');
                    const button = document.querySelector('.actor-detail-movies .sort-dropdown-wrapper button').getBoundingClientRect();
                    const box = menu.getBoundingClientRect();
                    const x = button.left + button.width / 2, y = button.top + button.height / 2;
                    if (x < box.left || x > box.right || y < box.top || y > box.bottom) return 'the Filter button is not behind the list';
                    const hit = document.elementFromPoint(x, y);
                    return menu.contains(hit) ? '' : `${hit.tagName} ${hit.textContent.trim()} is over the list`;
                }
                """));

            // The list keeps its height, so the search box doesn't drop towards the keyboard while typing.
            var search = page.GetByLabel("Search albums");
            var searchY = (await search.BoundingBoxAsync())!.Y;
            await search.FillAsync("Set 05");
            await Expect(list.GetByRole(AriaRole.Button)).ToHaveCountAsync(1);
            Assert.Equal(searchY, (await search.BoundingBoxAsync())!.Y, 0.5);
            await page.AssertNoBlazorErrorAsync();
        }
        finally
        {
            await fixture.CloseOpenPagesAsync();
            await using var db = await fixture.DbFactory.CreateDbContextAsync();
            await db.Movies.Where(m => m.Code.StartsWith(codePrefix + "-")).ExecuteDeleteAsync();
            await db.Actors.Where(a => a.Id == actor.Id).ExecuteDeleteAsync();
        }
    }
}
