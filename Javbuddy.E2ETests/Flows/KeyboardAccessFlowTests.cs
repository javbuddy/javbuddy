using System.Text.RegularExpressions;
using Javbuddy.E2ETests.Fixtures;
using Javbuddy.E2ETests.Support;
using Javbuddy.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace Javbuddy.E2ETests.Flows;

/// <summary>Results and thumbnails reached with Tab and picked with Enter. Where the focus goes, and what a clipped grid
/// does with it, only a browser knows.</summary>
[Collection(E2ECollection.Name)]
public class KeyboardAccessFlowTests
{
    private readonly E2EFixture fixture;

    public KeyboardAccessFlowTests(E2EFixture fixture)
    {
        this.fixture = fixture;
        fixture.ResetFakes();
    }

    [Fact]
    public async Task HeaderSearch_TabReachesTheResults_AndLeavingThemClosesTheList()
    {
        await DbSeeding.SeedActorAsync(fixture.DbFactory, "Kbdsearch Rin");
        var page = await fixture.NewPageAsync();
        await page.GotoInteractiveAsync("/actors");
        var actor = page.Locator(".search-dropdown a.search-result", new() { HasText = "Kbdsearch Rin" });
        var last = page.Locator(".search-dropdown a.search-result").Last;

        await SearchAsync();
        await page.Keyboard.PressAsync("Tab");
        await Expect(actor).ToBeFocusedAsync();
        await page.Keyboard.PressAsync("Tab");
        await Expect(last).ToBeFocusedAsync();
        await page.Keyboard.PressAsync("Tab");
        await Expect(page.Locator(".search-dropdown")).ToHaveCountAsync(0);
        await Expect(page.Locator("input.search-input")).ToHaveValueAsync("");

        await SearchAsync();
        await page.Keyboard.PressAsync("Tab");
        await Expect(actor).ToBeFocusedAsync();
        await page.Keyboard.PressAsync("Enter");
        await Expect(page).ToHaveURLAsync(new Regex("/actors/.*Kbdsearch"));
        await Expect(page.Locator(".search-dropdown")).ToHaveCountAsync(0);
        await page.AssertNoBlazorErrorAsync();

        async Task SearchAsync()
        {
            await page.Locator("input.search-input").FillAsync("Kbdsearch");
            await Expect(actor).ToBeVisibleAsync();
        }
    }

    [Fact]
    public async Task AddingATag_WorksWithTheKeyboardAlone_AndKeepsTheFocusInTheBox()
    {
        var movie = await DbSeeding.SeedMovieAsync(fixture.DbFactory, "E2E-KBD-1", MovieStatus.Got);
        var actor = await DbSeeding.SeedActorAsync(fixture.DbFactory, "Kbdtag Mei");
        await using (var db = await fixture.DbFactory.CreateDbContextAsync())
        {
            (await db.Movies.FindAsync(movie.Id))!.MetaActresses = actor.DisplayName;
            db.MovieActors.Add(new MovieActor { MovieId = movie.Id, ActorId = actor.Id });
            db.Tags.Add(new Tag { Name = "E2E Kbdtag", IsActorTag = true });
            await db.SaveChangesAsync();
        }

        var page = await fixture.NewPageAsync();
        await page.GotoInteractiveAsync($"/movies/{movie.Code}");
        await page.GetByRole(AriaRole.Button, new() { Name = "Edit Cast" }).ClickAsync();
        var pills = page.Locator(".actor-pills").First;
        await pills.Locator(".actor-pill-add").ClickAsync();
        var input = pills.Locator("input.tag-search-input");
        await input.FillAsync("E2E Kbdt");
        await Expect(pills.Locator(".tag-search-candidate")).ToBeVisibleAsync();

        await page.Keyboard.PressAsync("Tab");
        await Expect(pills.Locator(".tag-search-candidate")).ToBeFocusedAsync();
        await page.Keyboard.PressAsync("Enter");

        await Expect(pills.Locator(".actor-pills-row .actor-pill").First).ToHaveTextAsync("E2E Kbdtag");
        await Expect(input).ToBeFocusedAsync();
        await page.AssertNoBlazorErrorAsync();
    }

    // Picked with the mouse instead, the player's own keys go on working: the clicked result is gone, but the focus stays in
    // the player (its Escape is heard there) and out of the search field (which would take the M).
    [Theory]
    [InlineData("m")]
    [InlineData("Escape")]
    public async Task PickingATagWithTheMouse_LeavesThePlayersKeysWorking(string key)
    {
        var movie = await DbSeeding.SeedMovieAsync(fixture.DbFactory, $"E2E-KBDMOUSE-{key}", MovieStatus.Got);
        await DbSeeding.SeedPlayableVideoAsync(fixture.App.Services, fixture.DbFactory, movie);
        await using (var db = await fixture.DbFactory.CreateDbContextAsync())
        {
            db.Tags.Add(new Tag { Name = $"E2E Playerpick {key}" });
            await db.SaveChangesAsync();
        }

        var page = await fixture.NewPageAsync();
        await page.GotoInteractiveAsync($"/movies/{movie.Code}");
        await page.Locator("button.movie-scenes-edit-btn").ClickAsync();
        await page.WaitForSelectorAsync(".video-player-modal-backdrop[data-keys-bound]", new() { State = WaitForSelectorState.Attached });
        await page.WaitForFunctionAsync("() => { const v = document.querySelector('video.video-player-video'); return v && v.readyState >= 2 && !v.error; }");
        var tags = page.Locator(".video-player-side-panel .movie-tags-editor");
        await tags.Locator(".movie-tags-toggle").ClickAsync();
        await tags.Locator(".tag-search-input").FillAsync($"E2E Playerpick {key}");
        await tags.Locator(".tag-search-candidate").ClickAsync();
        await Expect(tags.Locator(".movie-tags-chip-remove")).ToHaveCountAsync(1);

        await page.Keyboard.PressAsync(key);

        if (key == "Escape")
        {
            await Expect(page.Locator(".video-player-modal-backdrop")).ToHaveCountAsync(0);
        }
        else
        {
            await Expect(page.Locator(".scene-editor-row")).ToHaveCountAsync(1);
            await Expect(tags.Locator(".tag-search-input")).ToHaveValueAsync("");
        }
        await page.AssertNoBlazorErrorAsync();
    }

    // The collapsed grid holds up to 300 tiles and shows five rows of them.
    [Fact]
    public async Task CollapsedActorPhotos_TabStopsOnlyAtTheVisibleTiles()
    {
        var actor = await DbSeeding.SeedActorAsync(fixture.DbFactory, "KbdGallery");
        await DbSeeding.SeedActorPhotosAsync(fixture.DbFactory, actor.Id, 120, [(Guid.NewGuid(), 1.5)]);
        try
        {
            var page = await fixture.NewPageAsync();
            await page.GotoInteractiveAsync("/actors/KbdGallery");
            var tiles = page.Locator(".actor-photo-gallery .actor-photo-tile");
            var clipped = page.Locator(".actor-photo-gallery .actor-photo-tile[inert]");
            await Expect(tiles).ToHaveCountAsync(120);
            await Expect(clipped).Not.ToHaveCountAsync(0);
            var shown = 120 - await clipped.CountAsync();
            Assert.Equal(0, shown % 5);

            await tiles.Nth(shown - 1).FocusAsync();
            await page.Keyboard.PressAsync("Tab");
            var showAll = page.GetByRole(AriaRole.Button, new() { Name = "Show all 120 photos" });
            await Expect(showAll).ToBeFocusedAsync();

            // A narrower window has fewer tiles in a row.
            await page.SetViewportSizeAsync(900, 800);
            await Expect(clipped).Not.ToHaveCountAsync(120 - shown);

            await showAll.ClickAsync();
            await Expect(clipped).ToHaveCountAsync(0);
            await tiles.Nth(1).FocusAsync();
            await page.Keyboard.PressAsync("Enter");
            await Expect(page.Locator(".gallery-index")).ToHaveTextAsync("2 / 120");
            await page.AssertNoBlazorErrorAsync();
        }
        finally
        {
            await fixture.CloseOpenPagesAsync();
            await using var db = await fixture.DbFactory.CreateDbContextAsync();
            await db.Actors.Where(a => a.Id == actor.Id).ExecuteDeleteAsync();
        }
    }
}
