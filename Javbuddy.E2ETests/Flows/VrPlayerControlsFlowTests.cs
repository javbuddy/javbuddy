using System.Text.RegularExpressions;
using Javbuddy.E2ETests.Fixtures;
using Javbuddy.E2ETests.Support;
using Javbuddy.Models;
using Microsoft.EntityFrameworkCore;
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
    public async Task Vr2d_HasOneSetOfControls_AReachablePicker_AndLeavesFullscreen()
    {
        var movie = await DbSeeding.SeedMovieAsync(fixture.DbFactory, "E2E-VR-CONTROLS-1", MovieStatus.Got);
        await DbSeeding.SeedPlayableVideoAsync(fixture.App.Services, fixture.DbFactory, movie);
        await using (var db = await fixture.DbFactory.CreateDbContextAsync())
        {
            await db.Movies.Where(m => m.Id == movie.Id).ExecuteUpdateAsync(u => u
                .SetProperty(m => m.MediaDurationSeconds, 3)
                .SetProperty(m => m.VrType, "VR180 SBS"));
        }

        var page = await fixture.NewPageAsync();
        await page.GotoInteractiveAsync($"/movies/{movie.Code}");
        await page.Locator(".movie-detail-badge-play").First.ClickUntilVisibleAsync(page.Locator(".video-player-modal-panel"));

        // It opens in VR 2D by itself, with the scrub bar's controls instead of the browser's.
        var video = page.Locator("video.video-player-video");
        await Expect(page.Locator(".vr-viewer-canvas")).ToBeVisibleAsync();
        await Expect(video).Not.ToHaveAttributeAsync("controls", new Regex(".*"));
        await Expect(page.Locator(".scrub-bar-clock")).ToHaveTextAsync(new Regex(@"^\d+:\d\d / \d+:\d\d$"));

        // Playwright's trial click fails while the header covers the picker.
        await page.Locator(".vr-viewer-projection").ClickAsync(new() { Trial = true });

        // Turned off, the same controls carry on: the play button still works.
        await page.Locator(".video-player-vr-toggle").ClickAsync();
        await Expect(page.Locator(".vr-viewer")).ToHaveCountAsync(0);
        await video.EvaluateAsync("v => { v.loop = true; v.pause(); }");
        await page.Locator(".scrub-bar-play").ClickAsync();
        await page.WaitForFunctionAsync("() => !document.querySelector('video.video-player-video').paused");

        // On again: a double-click takes the player with its controls fullscreen, and another one leaves.
        await page.Locator(".video-player-vr-toggle").ClickAsync();
        await Expect(page.Locator(".vr-viewer-canvas")).ToBeVisibleAsync();
        var box = (await video.BoundingBoxAsync())!;
        var (x, y) = (box.X + box.Width / 2, box.Y + box.Height / 2);
        await page.Mouse.DblClickAsync(x, y);
        await page.WaitForFunctionAsync("() => document.fullscreenElement?.classList.contains('video-player-column')");
        await Expect(page.Locator(".scrub-bar-fs-icon-exit")).ToBeVisibleAsync();
        await page.Mouse.DblClickAsync(x, y);
        await page.WaitForFunctionAsync("() => document.fullscreenElement === null");
        await Expect(page.Locator("#blazor-error-ui")).ToBeHiddenAsync();
    }
}
