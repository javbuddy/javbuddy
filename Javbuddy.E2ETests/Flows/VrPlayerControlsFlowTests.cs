using System.Text.RegularExpressions;
using Javbuddy.E2ETests.Fixtures;
using Javbuddy.E2ETests.Support;
using Javbuddy.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace Javbuddy.E2ETests.Flows;

/// <summary>VR 2D in the full-window player, whose header and scrub bar overlay the video: only a real browser shows
/// what covers what, and which script handles a double-click.</summary>
[Collection(E2ECollection.Name)]
public class VrPlayerControlsFlowTests
{
    private readonly E2EFixture fixture;

    public VrPlayerControlsFlowTests(E2EFixture fixture)
    {
        this.fixture = fixture;
        fixture.ResetFakes();
    }

    [Fact]
    public async Task Vr2d_HasOneSetOfControls_AReachableMenu_AndLeavesFullscreen()
    {
        var page = await fixture.NewPageAsync();
        await OpenPlayerAsync(page, "E2E-VR-CONTROLS-1");

        // It opens in VR 2D by itself, with the scrub bar's controls instead of the browser's.
        var video = page.Locator("video.video-player-video");
        await Expect(page.Locator(".vr-viewer-canvas")).ToBeVisibleAsync();
        await Expect(video).Not.ToHaveAttributeAsync("controls", new Regex(".*"));
        await Expect(page.Locator(".scrub-bar-clock")).ToHaveTextAsync(new Regex(@"^\d+:\d\d / \d+:\d\d$"));

        // Escape closes the menu and leaves the player open, also when a mouse click opened it. Playwright's click
        // fails while something covers the button.
        await page.Locator(".player-menu-vr .player-menu-button").ClickAsync();
        await Expect(page.Locator(".player-menu-panel")).ToBeVisibleAsync();
        await page.Keyboard.PressAsync("Escape");
        await Expect(page.Locator(".player-menu-panel")).ToHaveCountAsync(0);
        await Expect(page.Locator(".vr-viewer-canvas")).ToBeVisibleAsync();

        // Turned off, the same controls carry on: the play button still works.
        await page.PickVrViewAsync("Off");
        await Expect(page.Locator(".vr-viewer")).ToHaveCountAsync(0);
        await video.EvaluateAsync("v => { v.loop = true; v.pause(); }");
        await page.Locator(".scrub-bar-play").ClickAsync();
        await page.WaitForFunctionAsync("() => !document.querySelector('video.video-player-video').paused");

        // On again: a double-click takes the player with its controls fullscreen, and another one leaves.
        await page.PickVrViewAsync("Equirectangular");
        await Expect(page.Locator(".vr-viewer-canvas")).ToBeVisibleAsync();
        var box = (await video.BoundingBoxAsync())!;
        var (x, y) = (box.X + box.Width / 2, box.Y + box.Height / 2);
        await page.Mouse.DblClickAsync(x, y);
        await page.WaitForFunctionAsync("() => document.fullscreenElement?.classList.contains('video-player-column')");
        await Expect(page.Locator(".scrub-bar-fs-icon-exit")).ToBeVisibleAsync();
        await page.Mouse.DblClickAsync(x, y);
        await page.WaitForFunctionAsync("() => document.fullscreenElement === null");
        await page.AssertNoBlazorErrorAsync();
    }

    [Fact]
    public async Task PickingWithTheKeyboard_KeepsTheFocusOnTheButton_SoEscapeStillClosesThePlayer()
    {
        var page = await fixture.NewPageAsync();
        await OpenPlayerAsync(page, "E2E-VR-KEYS-1");
        await page.WaitForSelectorAsync(".video-player-modal-backdrop[data-keys-bound]", new() { State = WaitForSelectorState.Attached });
        var button = page.Locator(".player-menu-vr .player-menu-button");

        await button.FocusAsync();
        await page.Keyboard.PressAsync("Enter");
        await Expect(page.Locator(".player-menu-panel")).ToBeVisibleAsync();
        await page.Keyboard.PressAsync("Tab");
        await Expect(page.Locator(".player-menu-item").First).ToBeFocusedAsync();
        await page.Keyboard.PressAsync("Enter");

        await Expect(page.Locator(".vr-viewer")).ToHaveCountAsync(0);
        await Expect(button).ToBeFocusedAsync();
        await page.Keyboard.PressAsync("Escape");
        await Expect(page.Locator(".video-player-modal-backdrop")).ToHaveCountAsync(0);
    }

    [Fact]
    public async Task AnOpenMenu_KeepsTheControlsOnAPhone_UntilItCloses()
    {
        var page = await fixture.NewPhonePageAsync();
        await OpenPlayerAsync(page, "E2E-VR-IDLE-1");
        // Slowed down, as a loop's seek restarts the idle timer.
        await page.Locator("video.video-player-video").EvaluateAsync("v => { v.loop = true; v.playbackRate = 0.25; }");
        var idle = new Regex("player-idle");
        var panel = page.Locator(".video-player-modal-panel");

        await page.Locator(".player-menu-vr .player-menu-button").TapAsync();
        await Expect(page.Locator(".player-menu-panel")).ToBeVisibleAsync();
        // Longer than the 3 s they stay without a touch.
        await page.WaitForTimeoutAsync(4000);
        await Expect(panel).Not.ToHaveClassAsync(idle);

        await page.Locator(".player-menu-vr .player-menu-item", new() { HasText = "Fisheye" }).TapAsync();
        await Expect(page.Locator(".vr-viewer")).ToHaveAttributeAsync("data-projection", "fisheye");
        await Expect(panel).ToHaveClassAsync(idle, new() { Timeout = 10_000 });
    }

    /// <summary>Opens a VR180 SBS movie's player, which starts in VR 2D.</summary>
    private async Task OpenPlayerAsync(IPage page, string code)
    {
        var movie = await DbSeeding.SeedMovieAsync(fixture.DbFactory, code, MovieStatus.Got);
        await DbSeeding.SeedPlayableVideoAsync(fixture.App.Services, fixture.DbFactory, movie);
        await using (var db = await fixture.DbFactory.CreateDbContextAsync())
        {
            await db.Movies.Where(m => m.Id == movie.Id).ExecuteUpdateAsync(u => u
                .SetProperty(m => m.MediaDurationSeconds, 3)
                .SetProperty(m => m.VrType, "VR180 SBS"));
        }

        await page.GotoInteractiveAsync($"/movies/{movie.Code}");
        await page.Locator(".movie-detail-badge-play").First.ClickUntilVisibleAsync(page.Locator(".video-player-modal-panel"));
        await Expect(page.Locator(".vr-viewer-canvas")).ToBeVisibleAsync();
    }
}
