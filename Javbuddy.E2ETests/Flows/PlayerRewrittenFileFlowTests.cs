using System.Diagnostics;
using Javbuddy.E2ETests.Fixtures;
using Javbuddy.E2ETests.Support;
using Javbuddy.Models;
using static Microsoft.Playwright.Assertions;

namespace Javbuddy.E2ETests.Flows;

/// <summary>Playing a movie again after its file was rewritten in place (scenes removed, B-frames repaired) shows the new
/// file, without reloading the page. The browser keeps a video it played in memory under its URL for as long as the page
/// lives, whatever the response's cache headers say.</summary>
[Collection(E2ECollection.Name)]
public class PlayerRewrittenFileFlowTests
{
    private const string Loaded = "() => document.querySelector('video.video-player-video')?.readyState >= 2";
    private const string Duration = "() => document.querySelector('video.video-player-video').duration";

    private readonly E2EFixture fixture;

    public PlayerRewrittenFileFlowTests(E2EFixture fixture)
    {
        this.fixture = fixture;
        fixture.ResetFakes();
    }

    [Fact]
    public async Task AMovieCutAfterItWasPlayed_PlaysTheNewFile_WithoutAPageReload()
    {
        var movie = await DbSeeding.SeedMovieAsync(fixture.DbFactory, "E2E-REWRITE-1", MovieStatus.Got);
        await DbSeeding.SeedPlayableVideoAsync(fixture.App.Services, fixture.DbFactory, movie);
        var path = Path.Combine(DbSeeding.PlayableLibraryRoot, movie.Code, movie.Code + ".webm");
        var staging = path + ".tmp";

        var page = await fixture.NewPageAsync();
        try
        {
            await page.GotoInteractiveAsync($"/movies/{movie.Code}");
            await page.Locator("button.movie-detail-badge-play").ClickAsync();
            await page.WaitForFunctionAsync(Loaded);
            Assert.InRange(await page.EvaluateAsync<double>(Duration), 2.5, 3.5);
            await page.Locator(".video-player-modal-backdrop").PressAsync("Escape");
            await Expect(page.Locator("video.video-player-video")).ToHaveCountAsync(0);

            using (var ffmpeg = Process.Start("ffmpeg", ["-v", "error", "-y", "-i", path, "-t", "1", "-c", "copy", "-f", "webm", staging]))
            {
                await ffmpeg.WaitForExitAsync();
                Assert.Equal(0, ffmpeg.ExitCode);
            }
            File.Move(staging, path, overwrite: true);

            await page.Locator("button.movie-detail-badge-play").ClickAsync();
            await page.WaitForFunctionAsync(Loaded);
            Assert.InRange(await page.EvaluateAsync<double>(Duration), 0.5, 1.5);
            await page.AssertNoBlazorErrorAsync();
        }
        finally
        {
            await page.CloseAsync();
        }
    }
}
