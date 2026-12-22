using Javbuddy.E2ETests.Fixtures;
using Javbuddy.E2ETests.Support;
using Javbuddy.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.Playwright;

namespace Javbuddy.E2ETests.Flows;

/// <summary>Actor Detail restores the scroll position it saved for the actor, retrying each frame while the page is
/// still too short to reach it. A position the page can't reach any more must not keep the user from scrolling
/// away. Needs a real browser: it's about real scrolling against a real layout.</summary>
[Collection(E2ECollection.Name)]
public class ActorDetailScrollRestoreFlowTests(E2EFixture fixture)
{
    [Fact]
    public async Task GoingBackFromAMovie_PaintsTheFilmographyAtTheSavedPosition_NotAtTheTopFirst()
    {
        fixture.ResetFakes();
        var actor = await DbSeeding.SeedActorAsync(fixture.DbFactory, "ScrollBack Actor");
        await DbSeeding.SeedManyMoviesAsync(fixture.DbFactory, 400, "SCROLLBACK");
        // Photos above the filmography, as most actors have: the gallery's inline script also runs when the circuit
        // re-renders the page, and measuring the grid before the rest of the page was back used to clamp the scroll.
        await DbSeeding.SeedActorPhotosAsync(fixture.DbFactory, actor.Id, 40,
            [(Guid.NewGuid(), 0.75), (Guid.NewGuid(), 1.5), (Guid.NewGuid(), 1)]);
        try
        {
            await using (var db = await fixture.DbFactory.CreateDbContextAsync())
            {
                var movieIds = await db.Movies.Where(m => m.Code!.StartsWith("SCROLLBACK-")).Select(m => m.Id).ToListAsync();
                db.MovieActors.AddRange(movieIds.Select(id => new MovieActor { MovieId = id, ActorId = actor.Id }));
                await db.SaveChangesAsync();
            }

            var routeName = $"{actor.LastName} {actor.FirstName}".Trim();
            var actorPath = $"/actors/{Uri.EscapeDataString(routeName)}";
            var page = await fixture.NewPageAsync();
            await page.SetViewportSizeAsync(1280, 720);
            // A typed URL with a trailing slash is the same page, and its grid follows the scrolling too.
            await page.GotoInteractiveAsync(actorPath + "/");
            await page.EvaluateAsync("() => window.scrollTo({ top: 8000, behavior: 'instant' })");
            await page.WaitForFunctionAsync("() => document.querySelector('.actor-detail-movies .virtualized-grid-spacer').dataset.windowStart !== '0'");

            await page.GotoInteractiveAsync(actorPath);
            var saved = await ScrollUntilSavedAsync(page, $"javbuddy-actor-detail-scroll-{routeName}", 8000);
            // Far enough down that the windowed grid has moved on from its first cards.
            await page.WaitForFunctionAsync("() => document.querySelector('.actor-detail-movies .virtualized-grid-spacer').dataset.windowStart !== '0'");
            var cards = await page.Locator(".actor-detail-movies .poster-card").CountAsync();
            Assert.True(cards < 300, $"{cards} of 400 cards rendered: the grid isn't windowed.");

            // A poster already on screen, as a user would click: Playwright scrolls one that isn't into view first, and
            // the page would come back where that left it, not at the saved position.
            var onScreen = await page.EvaluateAsync<int>(
                "() => [...document.querySelectorAll('.actor-detail-movies .poster-card')].findIndex(c => { const r = c.getBoundingClientRect(); return r.top >= 0 && r.bottom <= innerHeight; })");
            Assert.True(onScreen >= 0, "no poster is fully on screen at the saved position");
            await page.Locator(".actor-detail-movies .poster-card").Nth(onScreen).ClickAsync();
            await page.WaitForURLAsync("**/movies/**");
            await page.Locator("main h1").First.WaitForAsync();
            // Going back only once the movie page is interactive and has been open a moment, as a user would: going
            // back sooner, the circuit doesn't render the actor page again when it comes back, and that render is
            // what used to move the scroll position (the photo gallery's script measured a page cut off below it).
            await page.Locator("main .page-toolbar button").WaitForInteractiveAsync();
            await page.WaitForTimeoutAsync(1000);

            // Every frame the filmography is on screen for, from the first one, until its own module has started
            // (it clears data-scroll-restoring) and a little after: the early restore has to land before the first
            // paint, and the circuit re-rendering the page must not move it. Enhanced navigation keeps this document.
            await page.EvaluateAsync(
                """
                path => {
                    window.__scrollFrames = [];
                    const tick = () => {
                        if (location.pathname === path && document.querySelector('.actor-detail-movies')) window.__scrollFrames.push(Math.round(scrollY));
                        requestAnimationFrame(tick);
                    };
                    requestAnimationFrame(tick);
                }
                """, actorPath);
            await page.GoBackAsync();
            await page.WaitForFunctionAsync(
                "() => document.querySelector('.actor-detail-movies') && !document.documentElement.hasAttribute('data-scroll-restoring')",
                null, new() { PollingInterval = 20 });
            await page.WaitForTimeoutAsync(300);

            var frames = await page.EvaluateAsync<int[]>("() => window.__scrollFrames");
            Assert.NotEmpty(frames);
            Assert.All(frames, y => Assert.InRange(y, saved - 2, saved + 2));
        }
        finally
        {
            await fixture.CloseOpenPagesAsync();
            await using var db = await fixture.DbFactory.CreateDbContextAsync();
            await db.MovieActors.Where(ma => ma.ActorId == actor.Id).ExecuteDeleteAsync();
            await db.Movies.Where(m => m.Code!.StartsWith("SCROLLBACK-")).ExecuteDeleteAsync();
            await db.ActorPhotos.Where(p => p.ActorId == actor.Id).ExecuteDeleteAsync();
            await db.Actors.Where(a => a.Id == actor.Id).ExecuteDeleteAsync();
        }
    }

    [Fact]
    public async Task GoingFromOneActorStraightToAnother_DoesNotRestoreTheFirstActorsPosition()
    {
        fixture.ResetFakes();
        var first = await DbSeeding.SeedActorAsync(fixture.DbFactory, "ScrollFrom Actor");
        var second = await DbSeeding.SeedActorAsync(fixture.DbFactory, "ScrollTo Actor");
        await DbSeeding.SeedManyMoviesAsync(fixture.DbFactory, 80, "SCROLLA2A");
        try
        {
            await using (var db = await fixture.DbFactory.CreateDbContextAsync())
            {
                var movieIds = await db.Movies.Where(m => m.Code!.StartsWith("SCROLLA2A-")).Select(m => m.Id).ToListAsync();
                db.MovieActors.AddRange(movieIds.SelectMany(id => new[]
                {
                    new MovieActor { MovieId = id, ActorId = first.Id },
                    new MovieActor { MovieId = id, ActorId = second.Id },
                }));
                await db.SaveChangesAsync();
            }

            var firstRoute = $"{first.LastName} {first.FirstName}".Trim();
            var secondPath = $"/actors/{Uri.EscapeDataString($"{second.LastName} {second.FirstName}".Trim())}";
            var page = await fixture.NewPageAsync();
            await page.SetViewportSizeAsync(1280, 720);
            await page.GotoInteractiveAsync($"/actors/{Uri.EscapeDataString(firstRoute)}");
            await ScrollUntilSavedAsync(page, $"javbuddy-actor-detail-scroll-{firstRoute}", 1400);

            // The way the search box gets there: the same page component, so the first actor's section is still in the
            // DOM when the second actor's markup lands.
            await page.EvaluateAsync("path => Blazor.navigateTo(path)", secondPath);
            await page.WaitForURLAsync($"**{secondPath}");
            await page.WaitForFunctionAsync(
                "() => document.title.includes('ScrollTo') && document.querySelector('.actor-detail-movies .poster-card')",
                null, new() { PollingInterval = 20 });
            await page.WaitForTimeoutAsync(500);

            Assert.Equal(0, await page.EvaluateAsync<double>("() => scrollY"));
        }
        finally
        {
            await fixture.CloseOpenPagesAsync();
            await using var db = await fixture.DbFactory.CreateDbContextAsync();
            await db.MovieActors.Where(ma => ma.ActorId == first.Id || ma.ActorId == second.Id).ExecuteDeleteAsync();
            await db.Movies.Where(m => m.Code!.StartsWith("SCROLLA2A-")).ExecuteDeleteAsync();
            await db.Actors.Where(a => a.Id == first.Id || a.Id == second.Id).ExecuteDeleteAsync();
        }
    }

    // The page is interactive before its filmography module has started tracking the scroll, and a scroll made before
    // then is never saved. Nudges the page a pixel at a time until the module has saved where it sits.
    private static async Task<int> ScrollUntilSavedAsync(IPage page, string storageKey, int top)
    {
        await page.EvaluateAsync("top => window.scrollTo({ top, behavior: 'instant' })", top);
        await page.WaitForFunctionAsync(
            """
            ([key, top]) => {
                if (sessionStorage.getItem(key) === String(Math.round(scrollY))) return true;
                window.scrollTo({ top: Math.round(scrollY) === top ? top + 1 : top, behavior: 'instant' });
                return false;
            }
            """,
            new object[] { storageKey, top }, new() { PollingInterval = 100 });
        return int.Parse(await page.EvaluateAsync<string>("key => sessionStorage.getItem(key)", storageKey), System.Globalization.CultureInfo.InvariantCulture);
    }

    [Fact]
    public async Task AnUnreachableSavedPosition_DoesNotPinThePage_OnceTheUserScrolls()
    {
        fixture.ResetFakes();
        var actor = await DbSeeding.SeedActorAsync(fixture.DbFactory, "ScrollPin Actor");
        var movie = await DbSeeding.SeedMovieAsync(fixture.DbFactory, "SCROLLPIN-001");
        try
        {
            await using (var db = await fixture.DbFactory.CreateDbContextAsync())
            {
                db.MovieActors.Add(new MovieActor { MovieId = movie.Id, ActorId = actor.Id });
                await db.SaveChangesAsync();
            }

            var routeName = $"{actor.LastName} {actor.FirstName}".Trim();
            var actorPath = $"/actors/{Uri.EscapeDataString(routeName)}";
            var page = await fixture.NewPageAsync();
            // Short enough that the page scrolls.
            await page.SetViewportSizeAsync(1280, 400);
            await page.GotoInteractiveAsync(actorPath);
            var maxScroll = await page.EvaluateAsync<double>("() => document.documentElement.scrollHeight - innerHeight");
            Assert.True(maxScroll > 200, $"The page needs to scroll for this test; it only scrolls {maxScroll}px.");

            // Saved while the page was taller (the gallery expanded, say): the page can't reach it any more.
            // Set from another page: the grid saves its own position when it starts and as the page is left, over this one.
            await page.GotoInteractiveAsync("/system/status");
            await page.EvaluateAsync(
                "([key, top]) => sessionStorage.setItem(key, String(top))",
                new object[] { $"javbuddy-actor-detail-scroll-{routeName}", maxScroll + 400 });
            await page.GotoInteractiveAsync(actorPath);
            await page.WaitForFunctionAsync($"() => scrollY >= {maxScroll} - 1", null, new() { PollingInterval = 20 });

            // The restore keeps retrying for up to two seconds; a scroll up must win well before that.
            await page.Mouse.MoveAsync(640, 200);
            await page.Mouse.WheelAsync(0, -150);
            await page.WaitForFunctionAsync(
                $"() => scrollY < {maxScroll} - 100", null, new() { PollingInterval = 20, Timeout = 1000 });
        }
        finally
        {
            await fixture.CloseOpenPagesAsync();
            await using var db = await fixture.DbFactory.CreateDbContextAsync();
            await db.MovieActors.Where(ma => ma.ActorId == actor.Id).ExecuteDeleteAsync();
            await db.Movies.Where(m => m.Id == movie.Id).ExecuteDeleteAsync();
            await db.Actors.Where(a => a.Id == actor.Id).ExecuteDeleteAsync();
        }
    }
}
