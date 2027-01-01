using Javbuddy.E2ETests.Fixtures;
using Javbuddy.E2ETests.Support;
using Javbuddy.Models;
using Javbuddy.Services.Movies;
using Javbuddy.Services.Scenes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace Javbuddy.E2ETests.Flows;

/// <summary>The volume and mute set in one player are what the next one starts with, whichever player it is
/// (player-volume.js).</summary>
[Collection(E2ECollection.Name)]
public class PlayerVolumeFlowTests
{
    private const string Video = "video.video-player-media";

    private readonly E2EFixture fixture;

    public PlayerVolumeFlowTests(E2EFixture fixture)
    {
        this.fixture = fixture;
        fixture.ResetFakes();
    }

    [Fact]
    public async Task VolumeAndMute_CarryOverToEveryPlayer()
    {
        var (movie, actor) = await SeedAsync("E2E-VOLUME-1");
        var page = await fixture.NewPageAsync();

        await OpenMovieAsync(page, movie);
        await ExpectSoundAsync(page, 1, muted: false);
        await page.Locator(".scrub-bar-mute").HoverAsync();
        await page.Locator(".scrub-bar-volume").FillAsync("0.3");
        await ExpectSoundAsync(page, 0.3, muted: false);

        await OpenClipAsync(page, movie.Code);
        await ExpectSoundAsync(page, 0.3, muted: false);
        await Expect(page.Locator(".clip-controls-volume")).ToHaveValueAsync("0.3");
        await page.Locator(".clip-controls-mute").ClickAsync();
        await ExpectSoundAsync(page, 0.3, muted: true);

        fixture.App.Services.GetRequiredService<IMovieCleanupSessionTracker>().ClearSession();
        await page.GotoInteractiveAsync($"/movies/review?actorId={actor.Id}");
        await ExpectSoundAsync(page, 0.3, muted: true);
        await Expect(page.Locator(".scrub-bar-muted")).ToBeVisibleAsync();

        // Unmuting goes back to the remembered volume, not to full.
        await page.Locator(".scrub-bar-mute").ClickAsync();
        await ExpectSoundAsync(page, 0.3, muted: false);
        await OpenMovieAsync(page, movie);
        await ExpectSoundAsync(page, 0.3, muted: false);
        await page.AssertNoBlazorErrorAsync();
    }

    /// <summary>A clip is muted when the browser blocks its sound. That isn't the user's choice, so the next player
    /// has its sound.</summary>
    [Fact]
    public async Task AMuteByTheBrowser_IsNotRemembered()
    {
        var (movie, _) = await SeedAsync("E2E-VOLUME-2");
        var page = await fixture.NewPageAsync();
        await page.AddInitScriptAsync("""
            if (sessionStorage.getItem('e2e-block-sound')) {
                const play = HTMLMediaElement.prototype.play;
                HTMLMediaElement.prototype.play = function () {
                    return this.muted ? play.call(this) : Promise.reject(new DOMException('blocked', 'NotAllowedError'));
                };
            }
            """);

        await OpenMovieAsync(page, movie);
        await page.Locator(".scrub-bar-mute").HoverAsync();
        await page.Locator(".scrub-bar-volume").FillAsync("0.6");
        await ExpectSoundAsync(page, 0.6, muted: false);

        await page.EvaluateAsync("() => sessionStorage.setItem('e2e-block-sound', '1')");
        await OpenClipAsync(page, movie.Code);
        await page.Locator(Video).EvaluateAsync("v => v.pause()");
        await page.Locator(".clip-controls-track-wrap").ClickAsync();
        await ExpectSoundAsync(page, 0.6, muted: true);

        await page.EvaluateAsync("() => sessionStorage.removeItem('e2e-block-sound')");
        await OpenMovieAsync(page, movie);
        await ExpectSoundAsync(page, 0.6, muted: false);
    }

    private async Task<(Movie Movie, Actor Actor)> SeedAsync(string code)
    {
        var actor = await DbSeeding.SeedActorAsync(fixture.DbFactory, code + " Actor", isFavorite: true);
        var movie = await DbSeeding.SeedMovieAsync(fixture.DbFactory, code, MovieStatus.Got);
        await DbSeeding.SeedPlayableVideoAsync(fixture.App.Services, fixture.DbFactory, movie);
        await using (var db = await fixture.DbFactory.CreateDbContextAsync())
        {
            await db.Movies.Where(m => m.Id == movie.Id).ExecuteUpdateAsync(u => u.SetProperty(m => m.MediaDurationSeconds, 3));
            db.MovieActors.Add(new MovieActor { MovieId = movie.Id, ActorId = actor.Id });
            await db.SaveChangesAsync();
        }
        using var scope = fixture.App.Services.CreateScope();
        await scope.ServiceProvider.GetRequiredService<IMovieHighlightService>().AddHighlightAsync(movie.Id, 0.5, 2.5, code);
        return (movie, actor);
    }

    private static async Task OpenMovieAsync(IPage page, Movie movie)
    {
        await page.GotoInteractiveAsync($"/movies/{movie.Code}");
        await page.Locator("button.movie-detail-split-play-first").ClickAsync();
        await Expect(page.Locator(".scrub-bar-clock")).Not.ToBeEmptyAsync();
    }

    private static async Task OpenClipAsync(IPage page, string title)
    {
        await page.GotoInteractiveAsync("/movies/scenes?view=highlights");
        // Loop on, so the 2 s clip doesn't close itself under the assertions.
        await page.EvaluateAsync("() => localStorage.setItem('javbuddy-clip-loop', '1')");
        await page.Locator(".scene-wall-card-highlight", new() { HasText = title }).ClickAsync();
        await Expect(page.Locator(".clip-controls-time")).Not.ToBeEmptyAsync();
    }

    private static Task ExpectSoundAsync(IPage page, double volume, bool muted) => page.WaitForFunctionAsync(
        "([selector, volume, muted]) => { const v = document.querySelector(selector); return v && v.readyState >= 1 && Math.abs(v.volume - volume) < 0.001 && v.muted === muted; }",
        new object[] { Video, volume, muted });
}
