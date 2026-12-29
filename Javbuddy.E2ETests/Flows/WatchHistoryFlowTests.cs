using System.Text.RegularExpressions;
using Javbuddy.E2ETests.Fixtures;
using Javbuddy.E2ETests.Support;
using Javbuddy.Models;
using Javbuddy.Services.Playback;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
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
            // Paused well past half the movie, which makes it a play; the pause itself mustn't count.
            await page.WaitForFunctionAsync("() => { const v = document.querySelector('video.video-player-video'); if (!(v?.currentTime > 2.5)) return false; v.pause(); return true; }");
            var position = await page.EvaluateAsync<double>("() => document.querySelector('video.video-player-video').currentTime");
            await page.WaitForTimeoutAsync(2000);
            await page.Locator(".video-player-modal-backdrop").PressAsync("Escape");
            await Expect(page.Locator("video.video-player-video")).ToHaveCountAsync(0);

            var playbacks = db.MoviePlaybacks.AsNoTracking().Where(p => p.MovieId == movie.Id);
            for (var i = 0; i < 50 && !await playbacks.AnyAsync(); i++) await Task.Delay(100);
            Assert.InRange((await playbacks.SingleAsync()).SecondsPlayed, position - 0.8, position + 0.3);
            // The open movie page shows it without a reload.
            await Expect(page.Locator(".movie-detail-badge-watched")).ToContainTextAsync("Watched once");

            await page.GotoInteractiveAsync("/system/statistics?view=watched");
            var tab = page.Locator("#stats-panel-watched");
            await Expect(tab.GetByRole(AriaRole.Link, new() { Name = movie.Code })).ToBeVisibleAsync();

            await page.GotoInteractiveAsync("/settings/ui");
            await page.GetByRole(AriaRole.Button, new() { Name = "Clear watch history" }).ClickAsync();
            await page.GetByRole(AriaRole.Button, new() { Name = "Clear", Exact = true }).ClickAsync();
            await Expect(page.GetByText("Cleared.")).ToBeVisibleAsync();
            await page.GotoInteractiveAsync("/system/statistics?view=watched");

            await Expect(tab).ToContainTextAsync(new Regex("Nothing recorded yet"));
            Assert.False(await playbacks.AnyAsync());
            await page.AssertNoBlazorErrorAsync();
        }
        finally
        {
            await page.CloseAsync();
        }
    }

    [Theory]
    [InlineData(1000, true)]
    [InlineData(4000, false)]
    public async Task AShortClip_IsRecorded_WhenTheTabIsClosed_AndSoonAfterItStarts(int playMilliseconds, bool closeTab)
    {
        var code = closeTab ? "E2E-WATCH-3" : "E2E-WATCH-4";
        var movie = await DbSeeding.SeedMovieAsync(fixture.DbFactory, code, MovieStatus.Got);
        await DbSeeding.SeedPlayableVideoAsync(fixture.App.Services, fixture.DbFactory, movie);
        await using var db = await fixture.DbFactory.CreateDbContextAsync();
        db.MovieFiles.Add(new MovieFile { MovieId = movie.Id, FileName = movie.Code + ".webm", IsPrimary = true });
        db.MovieHighlights.Add(new MovieHighlight { MovieId = movie.Id, StartSeconds = 0.5, EndSeconds = 1.5, Title = "Short" });
        await db.SaveChangesAsync();
        var playbacks = db.MoviePlaybacks.AsNoTracking().Where(p => p.MovieId == movie.Id);

        var page = await fixture.NewPageAsync();
        try
        {
            await page.GotoInteractiveAsync("/movies/scenes?view=highlights");
            await page.EvaluateAsync("() => localStorage.setItem('javbuddy-clip-loop', '1')");
            await page.Locator(".scene-wall-card-highlight", new() { HasText = movie.Code }).ClickAsync();
            await page.WaitForFunctionAsync("() => document.querySelector('video.video-player-video')?.currentTime > 0.6");
            await page.WaitForTimeoutAsync(playMilliseconds);
            if (closeTab) await page.CloseAsync();

            for (var i = 0; i < 30 && !await playbacks.AnyAsync(); i++) await Task.Delay(100);
            Assert.InRange((await playbacks.SingleAsync()).SecondsPlayed, 0.6, 8);
        }
        finally
        {
            await page.CloseAsync();
        }
    }

    [Fact]
    public async Task ALoopingClip_CountsItsTimeButNotAsAPlayOfTheMovie_AndNothingWhileTheHistoryIsOff()
    {
        var movie = await DbSeeding.SeedMovieAsync(fixture.DbFactory, "E2E-WATCH-2", MovieStatus.Got);
        await DbSeeding.SeedPlayableVideoAsync(fixture.App.Services, fixture.DbFactory, movie);
        await using var db = await fixture.DbFactory.CreateDbContextAsync();
        db.MovieFiles.Add(new MovieFile { MovieId = movie.Id, FileName = movie.Code + ".webm", IsPrimary = true });
        var highlight = new MovieHighlight { MovieId = movie.Id, StartSeconds = 0.5, EndSeconds = 1.5, Title = "Looped" };
        db.MovieHighlights.Add(highlight);
        await db.SaveChangesAsync();
        await db.Movies.Where(m => m.Id == movie.Id).ExecuteUpdateAsync(u => u.SetProperty(m => m.MediaDurationSeconds, 3));
        var playbacks = db.MoviePlaybacks.AsNoTracking().Where(p => p.MovieId == movie.Id);

        var page = await fixture.NewPageAsync();
        async Task PlayClipAsync()
        {
            await page.GotoInteractiveAsync("/movies/scenes?view=highlights");
            await page.EvaluateAsync("() => localStorage.setItem('javbuddy-clip-loop', '1')");
            await page.Locator(".scene-wall-card-highlight", new() { HasText = movie.Code }).ClickAsync();
            await page.WaitForFunctionAsync("() => document.querySelector('video.video-player-video')?.currentTime > 0.6");
            await page.WaitForTimeoutAsync(3000);
            await page.Locator(".video-player-modal-backdrop").PressAsync("Escape");
            await Expect(page.Locator("video.video-player-video")).ToHaveCountAsync(0);
        }
        try
        {
            await PlayClipAsync();
            for (var i = 0; i < 50 && !await playbacks.AnyAsync(); i++) await Task.Delay(100);
            var playback = await playbacks.SingleAsync();
            Assert.Equal((PlaybackKind.Highlight, highlight.Id, 1), (playback.Kind, playback.HighlightId, playback.ClipSeconds));
            // More than the clip is long, and than half the movie, which would make a play of the movie itself.
            Assert.InRange(playback.SecondsPlayed, 1.6, 5);

            await page.GotoInteractiveAsync("/system/statistics?view=watched");
            var clips = page.Locator("#stats-panel-watched .stat-card", new() { HasText = "Most played clips" });
            await clips.GetByRole(AriaRole.Button, new() { Name = "Highlights" }).ClickAsync();
            await Expect(clips.GetByRole(AriaRole.Link, new() { Name = $"{movie.Code} · Looped" })).ToBeVisibleAsync();
            await Expect(page.Locator("#stats-panel-watched .stat-card", new() { HasText = "Most played movies" })).Not.ToContainTextAsync(movie.Code);

            await page.GotoInteractiveAsync("/settings/ui");
            await page.GetByLabel("Record what is watched").UncheckAsync();
            for (var i = 0; i < 50 && !await db.WatchHistorySettings.AnyAsync(s => !s.Enabled); i++) await Task.Delay(100);
            await PlayClipAsync();
            await page.GotoInteractiveAsync("/system/statistics?view=watched");
            await Expect(page.GetByRole(AriaRole.Tab, new() { Name = "Overview" })).ToHaveAttributeAsync("aria-selected", "true");
            await Expect(page.GetByRole(AriaRole.Tab, new() { Name = "Watched" })).ToHaveCountAsync(0);
            Assert.Equal(playback.SecondsPlayed, (await playbacks.SingleAsync()).SecondsPlayed);
            await page.AssertNoBlazorErrorAsync();
        }
        finally
        {
            await page.CloseAsync();
            // The other flows share the app, and its cached statistics.
            using var scope = fixture.App.Services.CreateScope();
            await scope.ServiceProvider.GetRequiredService<IWatchHistorySettingsService>().SaveAsync(true);
            await scope.ServiceProvider.GetRequiredService<IPlaybackHistoryService>().ClearAsync();
        }
    }
}
