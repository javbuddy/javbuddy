using Javbuddy.E2ETests.Fixtures;
using Javbuddy.E2ETests.Support;
using Javbuddy.Models;
using Microsoft.EntityFrameworkCore;

namespace Javbuddy.E2ETests.Flows;

/// <summary>Actor Detail restores the scroll position it saved for the actor, retrying each frame while the page is
/// still too short to reach it. A position the page can't reach any more must not keep the user from scrolling
/// away. Needs a real browser: it's about real scrolling against a real layout.</summary>
[Collection(E2ECollection.Name)]
public class ActorDetailScrollRestoreFlowTests(E2EFixture fixture)
{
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
