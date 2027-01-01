using Javbuddy.E2ETests.Fixtures;
using Javbuddy.E2ETests.Support;
using Javbuddy.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace Javbuddy.E2ETests.Flows;

/// <summary>An actor's album lists are a matter of real stacking, keys and scrolling: on a phone they lie over the Movies
/// section, whose Filter and Sort buttons must not show through or take their taps, and in the photo viewer they have to
/// keep the wheel and Escape for themselves.</summary>
[Collection(E2ECollection.Name)]
public class ActorAlbumsFlowTests(E2EFixture fixture)
{
    [Fact]
    public async Task OnAPhone_TheMoveListCoversTheMoviesToolbar_AndKeepsItsHeight()
    {
        const string codePrefix = "ALBMOVE";
        var actor = await SeedAsync("AlbumsPhone", codePrefix);
        try
        {
            var page = await fixture.NewPhonePageAsync();
            await page.GotoInteractiveAsync(UrlOf(actor));
            await page.GetByRole(AriaRole.Button, new() { Name = "Select", Exact = true }).ClickAsync();
            await page.Locator(".actor-photo-tile").First.ClickAsync();
            var toggle = page.GetByRole(AriaRole.Button, new() { Name = "Move to album" });
            var list = page.Locator(".actor-album-list");

            var filter = page.Locator(".actor-detail-movies .sort-dropdown-wrapper button").First;
            // The Filter button in the lower part of the screen, where the list docks; the selection bar stays on screen.
            await filter.EvaluateAsync("e => window.scrollTo({ top: e.getBoundingClientRect().top + scrollY - innerHeight * 0.7, behavior: 'instant' })");
            await toggle.ClickAsync();
            await Expect(list).ToBeVisibleAsync();

            Assert.Equal("", await page.EvaluateAsync<string>("""
                () => {
                    const menu = document.querySelector('.actor-photo-selection-bar .sort-dropdown-menu');
                    const button = document.querySelector('.actor-detail-movies .sort-dropdown-wrapper button').getBoundingClientRect();
                    const box = menu.getBoundingClientRect();
                    const x = button.left + button.width / 2, y = button.top + button.height / 2;
                    if (x < box.left || x > box.right || y < box.top || y > box.bottom) return 'the Filter button is not behind the list';
                    const hit = document.elementFromPoint(x, y);
                    return menu.contains(hit) ? '' : `${hit.tagName} ${hit.textContent.trim()} is over the list`;
                }
                """));

            // The list keeps its height, so the search box doesn't drop towards the keyboard while typing.
            var search = page.GetByLabel("Search, or name a new album…");
            var searchY = (await search.BoundingBoxAsync())!.Y;
            await search.FillAsync("Set 05");
            await Expect(list.GetByRole(AriaRole.Button)).ToHaveCountAsync(1);
            Assert.Equal(searchY, (await search.BoundingBoxAsync())!.Y, 0.5);

            // The notice is where the next list docks, so it makes way for it.
            await list.GetByRole(AriaRole.Button).ClickAsync();
            var undo = page.GetByRole(AriaRole.Button, new() { Name = "Undo" });
            await Expect(undo).ToBeVisibleAsync();
            await page.Locator(".actor-photo-tile").First.ClickAsync();
            await page.GetByRole(AriaRole.Button, new() { Name = "Album:" }).ClickAsync();
            await Expect(list).ToBeVisibleAsync();
            await Expect(undo).ToBeHiddenAsync();
            await page.AssertNoBlazorErrorAsync();
        }
        finally
        {
            await CleanUpAsync(actor, codePrefix);
        }
    }

    [Fact]
    public async Task InTheViewer_TheMoveListTakesTheWheelAndEscape_AndAMoveCanBeUndone()
    {
        const string codePrefix = "ALBVIEW";
        var actor = await SeedAsync("AlbumsViewer", codePrefix);
        try
        {
            var page = await fixture.NewPageAsync();
            await page.GotoInteractiveAsync(UrlOf(actor));
            await page.Locator(".actor-photo-tile").First.ClickAsync();
            var viewer = page.Locator(".gallery-lightbox[data-escape-bound]");
            await Expect(viewer).ToBeVisibleAsync();
            var toggle = viewer.GetByRole(AriaRole.Button, new() { Name = "Album:" });
            var list = viewer.Locator(".actor-album-list");

            await page.Keyboard.PressAsync("m");
            await Expect(page.GetByLabel("Search, or name a new album…")).ToBeFocusedAsync();
            await list.HoverAsync();
            await page.Mouse.WheelAsync(0, 200);
            await page.WaitForFunctionAsync("() => document.querySelector('.actor-album-list').scrollTop > 50");
            await Expect(viewer.Locator(".gallery-image.is-zoomed")).ToHaveCountAsync(0);

            await page.Keyboard.PressAsync("Escape");
            await Expect(list).ToHaveCountAsync(0);
            // The focus is back on the button, whose Escape doesn't close the viewer either while the list is open.
            await Expect(toggle).ToBeFocusedAsync();
            await page.Keyboard.PressAsync("Enter");
            await Expect(list).ToBeVisibleAsync();
            await toggle.FocusAsync();
            await page.Keyboard.PressAsync("Escape");
            await Expect(list).ToHaveCountAsync(0);
            await Expect(viewer).ToBeVisibleAsync();

            await toggle.ClickAsync();
            await page.GetByLabel("Search, or name a new album…").FillAsync("Garden");
            await page.Keyboard.PressAsync("Enter");
            await Expect(toggle).ToContainTextAsync("Album: Garden");
            await viewer.GetByRole(AriaRole.Button, new() { Name = "Undo" }).ClickAsync();
            await Expect(toggle).ToContainTextAsync("Album: Set 01");
            await page.AssertNoBlazorErrorAsync();
        }
        finally
        {
            await CleanUpAsync(actor, codePrefix);
        }
    }

    private static string UrlOf(Actor actor) => $"/actors/{Uri.EscapeDataString($"{actor.LastName} {actor.FirstName}".Trim())}";

    // Twelve albums with a photo each, the newest photo in the first, and three movies.
    private async Task<Actor> SeedAsync(string name, string codePrefix)
    {
        fixture.ResetFakes();
        var actor = await DbSeeding.SeedActorAsync(fixture.DbFactory, name);
        await DbSeeding.SeedActorPhotosAsync(fixture.DbFactory, actor.Id, 12, [(Guid.NewGuid(), 1.5)]);
        await DbSeeding.SeedManyMoviesAsync(fixture.DbFactory, 3, codePrefix);
        await using var db = await fixture.DbFactory.CreateDbContextAsync();
        var photos = await db.ActorPhotos.Where(p => p.ActorId == actor.Id).OrderByDescending(p => p.UploadedAt).ToListAsync();
        foreach (var (i, photo) in photos.Index()) photo.Album = new ActorAlbum { ActorId = actor.Id, Name = $"Set {i + 1:00}" };
        var movieIds = await db.Movies.Where(m => m.Code.StartsWith(codePrefix + "-")).Select(m => m.Id).ToListAsync();
        db.MovieActors.AddRange(movieIds.Select(id => new MovieActor { MovieId = id, ActorId = actor.Id }));
        await db.SaveChangesAsync();
        return actor;
    }

    private async Task CleanUpAsync(Actor actor, string codePrefix)
    {
        await fixture.CloseOpenPagesAsync();
        await using var db = await fixture.DbFactory.CreateDbContextAsync();
        await db.Movies.Where(m => m.Code.StartsWith(codePrefix + "-")).ExecuteDeleteAsync();
        await db.Actors.Where(a => a.Id == actor.Id).ExecuteDeleteAsync();
    }
}
