using System.Text.RegularExpressions;
using Javbuddy.E2ETests.Fixtures;
using Javbuddy.E2ETests.Support;
using Javbuddy.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace Javbuddy.E2ETests.Flows;

/// <summary>Playing a movie records how long its video really ran, measured in the browser; Statistics shows it, and
/// clearing the history empties it.</summary>
[Collection(E2ECollection.Name)]
public class WatchHistoryFlowTests
{
    private readonly E2EFixture fixture;

    public WatchHistoryFlowTests(E2EFixture fixture)
    {
        this.fixture = fixture;
        fixture.ResetFakes();
    }

    [Fact]
    public async Task PlayingAMovie_RecordsItsRunningTime_WithoutThePause_UntilItIsCleared()
    {
        var movie = await DbSeeding.SeedMovieAsync(fixture.DbFactory, "E2E-WATCH-1", MovieStatus.Got);
        await DbSeeding.SeedPlayableVideoAsync(fixture.App.Services, fixture.DbFactory, movie);
        await using var db = await fixture.DbFactory.CreateDbContextAsync();
        db.MovieFiles.Add(new MovieFile { MovieId = movie.Id, FileName = movie.Code + ".webm", IsPrimary = true });
        await db.SaveChangesAsync();
        await db.Movies.Where(m => m.Id == movie.Id).ExecuteUpdateAsync(u => u.SetProperty(m => m.MediaDurationSeconds, 3));

        var page = await fixture.NewPageAsync();
        try
        {
            await page.GotoInteractiveAsync($"/movies/{movie.Code}");
            await page.GetByRole(AriaRole.Button, new() { Name = "Play", Exact = true }).First.ClickAsync();
            // Paused past half the movie, which makes it a play; the pause itself mustn't count.
            await page.WaitForFunctionAsync("() => { const v = document.querySelector('video.video-player-video'); if (!(v?.currentTime > 2)) return false; v.pause(); return true; }");
            var position = await page.EvaluateAsync<double>("() => document.querySelector('video.video-player-video').currentTime");
            await page.WaitForTimeoutAsync(2000);
            await page.Locator(".video-player-modal-backdrop").PressAsync("Escape");
            await Expect(page.Locator("video.video-player-video")).ToHaveCountAsync(0);

            var playbacks = db.MoviePlaybacks.AsNoTracking().Where(p => p.MovieId == movie.Id);
            for (var i = 0; i < 50 && !await playbacks.AnyAsync(); i++) await Task.Delay(100);
            Assert.InRange((await playbacks.SingleAsync()).SecondsPlayed, position - 0.8, position + 0.3);

            await page.GotoInteractiveAsync("/system/statistics?view=watched");
            var tab = page.Locator("#stats-panel-watched");
            await Expect(tab.GetByRole(AriaRole.Link, new() { Name = movie.Code })).ToBeVisibleAsync();
            await tab.GetByRole(AriaRole.Button, new() { Name = "Clear watch history" }).ClickAsync();
            await page.GetByRole(AriaRole.Button, new() { Name = "Clear", Exact = true }).ClickAsync();

            await Expect(tab).ToContainTextAsync(new Regex("Nothing recorded yet"));
            Assert.False(await playbacks.AnyAsync());
            await page.AssertNoBlazorErrorAsync();
        }
        finally
        {
            await page.CloseAsync();
        }
    }
}
