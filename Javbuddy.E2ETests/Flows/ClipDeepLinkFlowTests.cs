using Javbuddy.E2ETests.Fixtures;
using Javbuddy.E2ETests.Support;
using Javbuddy.Models;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace Javbuddy.E2ETests.Flows;

/// <summary>Links to a clip (<c>/movies/{code}?scene=</c>, <c>?t=</c>) open the player on Movie Detail, also when the
/// movie has too many clips for the prerender to hand over, and when the page is already open. Needs a real browser: on
/// an enhanced navigation the page being left still gets the new address's query.</summary>
[Collection(E2ECollection.Name)]
public class ClipDeepLinkFlowTests
{
    private readonly E2EFixture fixture;

    public ClipDeepLinkFlowTests(E2EFixture fixture)
    {
        this.fixture = fixture;
        fixture.ResetFakes();
    }

    // Titles this long put a movie's clips well over MovieDetail's 40 KB handover budget.
    private async Task<(Movie Movie, int LastSceneId)> SeedMovieWithManyScenesAsync(string code)
    {
        var movie = await DbSeeding.SeedMovieAsync(fixture.DbFactory, code);
        await DbSeeding.SeedPlayableVideoAsync(fixture.App.Services, fixture.DbFactory, movie);
        await using var db = await fixture.DbFactory.CreateDbContextAsync();
        var scenes = Enumerable.Range(0, 300).Select(i => new Scene
        {
            MovieId = movie.Id,
            StartSeconds = i * 0.01,
            EndSeconds = i * 0.01 + 0.01,
            Title = $"Scene {i} " + new string('x', 150),
        }).ToList();
        db.AddRange(scenes);
        await db.SaveChangesAsync();
        return (movie, scenes[^1].Id);
    }

    private static Task FollowLinkAsync(IPage page, string href) => page.EvaluateAsync(
        "href => { const a = document.createElement('a'); a.href = href; document.querySelector('main').appendChild(a); a.click(); a.remove(); }", href);

    [Fact]
    public async Task ALinkToAClip_OpensThePlayer_OnAFreshPage_TheSameMovie_AndAnotherMovie()
    {
        var (first, firstScene) = await SeedMovieWithManyScenesAsync("E2E-LINK-1");
        var (second, _) = await SeedMovieWithManyScenesAsync("E2E-LINK-2");
        var page = await fixture.NewPageAsync();
        var player = page.Locator(".video-player-modal-backdrop");

        await page.GotoInteractiveAsync($"/movies/{first.Code}?scene={firstScene}");
        await Expect(player).ToBeVisibleAsync();
        await player.Locator(".video-player-modal-close-btn").ClickAsync();
        await Expect(player).ToHaveCountAsync(0);

        await FollowLinkAsync(page, $"/movies/{first.Code}?t=1.5");
        await Expect(player).ToBeVisibleAsync();
        await player.Locator(".video-player-modal-close-btn").ClickAsync();
        await Expect(player).ToHaveCountAsync(0);

        // Records any player shown while the first movie is still on the page.
        await page.EvaluateAsync("""
            code => {
                window.wrongPlayer = false;
                new MutationObserver(() => {
                    const shown = document.querySelector('.video-player-modal-code');
                    if (shown && shown.textContent.includes(code)) window.wrongPlayer = true;
                }).observe(document.body, { childList: true, subtree: true });
            }
            """, first.Code);
        await FollowLinkAsync(page, $"/movies/{second.Code}?t=2");
        await Expect(player).ToBeVisibleAsync();
        await Expect(player).ToContainTextAsync(second.Code);
        Assert.False(await page.EvaluateAsync<bool>("window.wrongPlayer"));
        await page.AssertNoBlazorErrorAsync();
    }
}
