using Javbuddy.E2ETests.Fixtures;
using Javbuddy.E2ETests.Support;
using Javbuddy.Models;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace Javbuddy.E2ETests.Flows;

/// <summary>The hit-testing between a toolbar menu's backdrop and a sibling menu's button is CSS, which bUnit
/// can't see, so this runs in a real browser.</summary>
[Collection(E2ECollection.Name)]
public class ToolbarMenuSwitchFlowTests
{
    private readonly E2EFixture fixture;

    public ToolbarMenuSwitchFlowTests(E2EFixture fixture)
    {
        this.fixture = fixture;
        fixture.ResetFakes();
    }

    [Fact]
    public async Task ClickingAnotherToolbarMenu_SwitchesMenusInOneClick_AndOutsideClickStillCloses()
    {
        var movie = await DbSeeding.SeedMovieAsync(fixture.DbFactory, "E2E-MENU-1", MovieStatus.Got);
        var page = await fixture.NewPageAsync();

        await page.GotoInteractiveAsync($"/movies/{movie.Code}");
        var refresh = page.Locator("button.toolbar-menu-btn", new() { HasText = "Refresh" });
        var tools = page.Locator("button.toolbar-menu-btn", new() { HasText = "Tools" });

        await refresh.ClickAsync();
        await Expect(refresh).ToHaveAttributeAsync("aria-expanded", "true");

        await tools.ClickAsync();
        await Expect(tools).ToHaveAttributeAsync("aria-expanded", "true");
        await Expect(refresh).ToHaveAttributeAsync("aria-expanded", "false");
        await Expect(page.Locator(".toolbar-menu-list")).ToHaveCountAsync(1);

        await page.Mouse.ClickAsync(5, 400);
        await Expect(page.Locator(".toolbar-menu-list")).ToHaveCountAsync(0);

        await tools.ClickAsync();
        await page.Keyboard.PressAsync("Escape");
        await Expect(page.Locator(".toolbar-menu-list")).ToHaveCountAsync(0);
    }

    // SF-3: the entry that had the focus goes with the menu, and the focus went with it.
    [Fact]
    public async Task AMenuClosedWithTheKeyboard_GivesTheFocusBackToItsButton()
    {
        var movie = await DbSeeding.SeedMovieAsync(fixture.DbFactory, "E2E-MENU-2", MovieStatus.Got);
        await DbSeeding.SeedPlayableVideoAsync(fixture.App.Services, fixture.DbFactory, movie);
        await using (var db = await fixture.DbFactory.CreateDbContextAsync())
        {
            db.MovieHighlights.Add(new MovieHighlight { MovieId = movie.Id, StartSeconds = 0, EndSeconds = 1 });
            await db.SaveChangesAsync();
        }
        var page = await fixture.NewPageAsync();
        await page.GotoInteractiveAsync($"/movies/{movie.Code}");
        var tools = page.Locator("button.toolbar-menu-btn", new() { HasText = "Tools" });
        var play = page.GetByRole(AriaRole.Button, new() { Name = "More ways to play" });

        foreach (var (button, menu) in new[] { (tools, page.Locator(".toolbar-menu-list")), (play, page.Locator(".movie-detail-play-menu")) })
        {
            await button.FocusAsync();
            await page.Keyboard.PressAsync("Enter");
            await Expect(menu).ToBeVisibleAsync();
            await page.Keyboard.PressAsync("Tab");
            await Expect(menu.GetByRole(AriaRole.Menuitem).First).ToBeFocusedAsync();
            await page.Keyboard.PressAsync("Escape");
            await Expect(menu).ToHaveCountAsync(0);
            await Expect(button).ToBeFocusedAsync();

            // A click elsewhere closes the menu as well, but the focus stays where the click put it.
            await button.ClickAsync();
            await Expect(menu).ToBeVisibleAsync();
            await page.Mouse.ClickAsync(5, 400);
            await Expect(menu).ToHaveCountAsync(0);
            await Expect(button).Not.ToBeFocusedAsync();
        }

        await play.FocusAsync();
        await page.Keyboard.PressAsync("Enter");
        await Expect(page.Locator(".movie-detail-play-menu")).ToBeVisibleAsync();
        await page.Keyboard.PressAsync("Tab");
        await Expect(page.GetByRole(AriaRole.Menuitem).First).ToBeFocusedAsync();
        await page.Keyboard.PressAsync("Enter");
        await page.WaitForSelectorAsync(".video-player-modal-backdrop[data-keys-bound]", new() { State = WaitForSelectorState.Attached });
        await page.Keyboard.PressAsync("Escape");
        await Expect(page.Locator(".video-player-modal-backdrop")).ToHaveCountAsync(0);
        await Expect(play).ToBeFocusedAsync();
        await page.AssertNoBlazorErrorAsync();
    }

    // #797: the menu is visible a round trip before its Escape is bound, here for as long as the test likes.
    [Theory]
    [InlineData("button.toolbar-menu-btn", "Tools", ".toolbar-menu-list")]
    [InlineData(".sort-dropdown-wrapper > button", "Sort", ".sort-dropdown-menu")]
    public async Task EscapePressedBeforeTheMenuIsBound_ClosesItOnceItIs(string buttons, string label, string list)
    {
        var movie = await DbSeeding.SeedMovieAsync(fixture.DbFactory, $"E2E-MENU-{label}", MovieStatus.Got);
        var page = await fixture.NewPageAsync();
        await page.GotoInteractiveAsync(label == "Tools" ? $"/movies/{movie.Code}" : "/");
        await page.EvaluateAsync(
            """
            () => {
                const bind = window.javbuddyKeys.bindEscape;
                window.heldBindings = [];
                window.javbuddyKeys.bindEscape = (...args) => { window.heldBindings.push(() => bind(...args)); };
            }
            """);
        var button = page.Locator(buttons, new() { HasText = label });
        var menu = page.Locator(list);

        await button.FocusAsync();
        await page.Keyboard.PressAsync("Enter");
        await Expect(menu).ToBeVisibleAsync();
        await page.WaitForFunctionAsync("() => window.heldBindings.length === 1");
        await page.Keyboard.PressAsync("Tab");
        await Expect(menu.Locator(":focus")).ToHaveCountAsync(1);
        await page.Keyboard.PressAsync("Escape");
        await page.EvaluateAsync("() => window.heldBindings.forEach(bind => bind())");

        await Expect(menu).ToHaveCountAsync(0);
        await Expect(button).ToBeFocusedAsync();
        await page.AssertNoBlazorErrorAsync();
    }
}
