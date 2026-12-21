using Javbuddy.E2ETests.Fixtures;
using Javbuddy.E2ETests.Support;
using Javbuddy.Models;
using Javbuddy.Services.Scenes;
using Microsoft.Extensions.DependencyInjection;
using static Microsoft.Playwright.Assertions;

namespace Javbuddy.E2ETests.Flows;

/// <summary>Following "Edit in movie" from the Scenes wall's open clip player navigates with the player still
/// mounted, so its components are disposed after their elements left the DOM. Their window shortcut handlers must
/// still be torn down, or the leaked F handler (which calls preventDefault) makes the destination player's own F
/// shortcut bail out.</summary>
[Collection(E2ECollection.Name)]
public class ClipPlayerNavigationLeakFlowTests(E2EFixture fixture)
{
    [Fact]
    public async Task EditInMovie_FromTheOpenClipPlayer_LeavesNoFullscreenShortcutHandlerBehind()
    {
        const string code = "E2E-CLIPLEAK-1";
        var movie = await DbSeeding.SeedMovieAsync(fixture.DbFactory, code, MovieStatus.Got);
        await using (var db = await fixture.DbFactory.CreateDbContextAsync())
        {
            var m = (await db.Movies.FindAsync(movie.Id))!;
            m.MediaDurationSeconds = 3;
            await db.SaveChangesAsync();
            await DbSeeding.SeedPlayableVideoAsync(fixture.App.Services, fixture.DbFactory, m);
        }
        using (var scope = fixture.App.Services.CreateScope())
        {
            await scope.ServiceProvider.GetRequiredService<IMovieHighlightService>().AddHighlightAsync(movie.Id, 0.5, 2.5, code);
        }

        var page = await fixture.NewPageAsync();
        await page.GotoInteractiveAsync("/movies/scenes?view=highlights");
        await page.EvaluateAsync("() => localStorage.setItem('javbuddy-clip-loop', '1')");
        await page.Locator(".scene-wall-card-highlight", new() { HasText = code }).ClickAsync();
        await page.WaitForFunctionAsync("() => { const v = document.querySelector('video.video-player-video'); return v && v.readyState >= 2 && !v.error; }");
        await Expect(page.Locator(".clip-controls-time")).Not.ToBeEmptyAsync();

        await page.EvaluateAsync("() => { window.__oldVideo = document.querySelector('video.video-player-video'); }");
        await page.Locator(".clip-player-edit-btn").ClickAsync();
        await page.WaitForURLAsync($"**/movies/{code}?highlight=*");
        // Wait for the old player to actually leave the DOM: the URL changes before the destination page renders.
        await page.WaitForFunctionAsync("() => !window.__oldVideo.isConnected");
        await Expect(page.Locator("video.video-player-video")).ToBeVisibleAsync();
        await page.WaitForFunctionAsync("() => { const v = document.querySelector('video.video-player-video'); return v && v.readyState >= 2 && !v.error; }");
        await Expect(page.Locator(".scrub-bar-fullscreen, .clip-controls-fullscreen").First).ToBeVisibleAsync();

        await page.Locator("body").ClickAsync(new() { Position = new() { X = 2, Y = 2 } });
        await page.Keyboard.PressAsync("f");

        await page.WaitForFunctionAsync("() => document.fullscreenElement !== null");
        await Expect(page.Locator("#blazor-error-ui")).Not.ToBeVisibleAsync();
    }
}
