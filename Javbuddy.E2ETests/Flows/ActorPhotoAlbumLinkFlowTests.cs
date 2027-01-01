using Javbuddy.E2ETests.Fixtures;
using Javbuddy.E2ETests.Support;
using Javbuddy.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace Javbuddy.E2ETests.Flows;

/// <summary>The album link in the Photos page's viewer opens the album on the actor's page and scrolls to it, which
/// needs real navigation and layout.</summary>
[Collection(E2ECollection.Name)]
public class ActorPhotoAlbumLinkFlowTests(E2EFixture fixture)
{
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task AlbumLinkInTheViewer_OpensTheAlbumsPhotos(bool phone, bool photosBelowMovies)
    {
        fixture.ResetFakes();
        var actor = await DbSeeding.SeedActorAsync(fixture.DbFactory, $"AlbumLink{phone}{photosBelowMovies}");
        await DbSeeding.SeedActorPhotosAsync(fixture.DbFactory, actor.Id, 60, [(Guid.NewGuid(), 0.75), (Guid.NewGuid(), 1.5)]);
        var codePrefix = $"ALB{(phone ? "P" : "D")}{(photosBelowMovies ? "M" : "")}";
        await DbSeeding.SeedManyMoviesAsync(fixture.DbFactory, 60, codePrefix);
        await using (var db = await fixture.DbFactory.CreateDbContextAsync())
        {
            var photos = await db.ActorPhotos.Where(p => p.ActorId == actor.Id).OrderByDescending(p => p.UploadedAt).Take(40).ToListAsync();
            var album = new ActorAlbum { ActorId = actor.Id, Name = "Summer Gravure" };
            photos.ForEach(photo => photo.Album = album);
            var movieIds = await db.Movies.Where(m => m.Code.StartsWith(codePrefix + "-")).Select(m => m.Id).ToListAsync();
            db.MovieActors.AddRange(movieIds.Select(id => new MovieActor { MovieId = id, ActorId = actor.Id }));
            await db.SaveChangesAsync();
        }
        try
        {
            var page = phone ? await fixture.NewPhonePageAsync() : await fixture.NewPageAsync();
            if (photosBelowMovies)
            {
                await page.Context.AddCookiesAsync([new() { Name = "ls-actor-detail-sections", Value = "Movies%2CPhotos", Url = fixture.App.ServerAddress }]);
            }
            await page.GotoInteractiveAsync("/actors/photos");
            await page.FilterActorPhotosAsync(actor.FirstName);
            await FollowAlbumLinkAsync(page);

            var gallery = page.Locator(".actor-photo-gallery");
            await Expect(gallery.Locator(".actor-photo-album-pill.active")).ToHaveTextAsync("Summer Gravure (40)");
            // Only the rows around the viewport are in the page, so maybe not all 40; the next button says they're not cut.
            await Expect(gallery.Locator(".actor-photo-tile").Nth(10)).ToBeAttachedAsync();
            await Expect(gallery.GetByRole(AriaRole.Button, new() { Name = "Show fewer photos" })).ToBeAttachedAsync();
            await Expect(page.Locator(".gallery-lightbox")).ToHaveCountAsync(0);
            await Expect(gallery.Locator(".actor-photo-tile").First).ToBeInViewportAsync();
            await ExpectAtThePhotosAsync(page);

            // The filmography restores the position the page was left at, but not over the link.
            var storageKey = $"javbuddy-actor-detail-scroll-{$"{actor.LastName} {actor.FirstName}".Trim()}";
            var bottom = await page.EvaluateAsync<int>("() => document.documentElement.scrollHeight");
            await page.EvaluateAsync("() => window.scrollTo({ top: document.documentElement.scrollHeight - innerHeight - 400, behavior: 'instant' })");
            await page.WaitForFunctionAsync(
                "([key, bottom]) => Math.abs(Number(sessionStorage.getItem(key)) - scrollY) < 1 && scrollY > bottom / 2", new object[] { storageKey, bottom });
            var left = await page.EvaluateAsync<double>("() => scrollY");
            await page.EvaluateAsync("Blazor.navigateTo('/actors/photos')");
            await page.GetByPlaceholder("Filter by actor or album…").WaitForInteractiveAsync();
            await page.FilterActorPhotosAsync(actor.FirstName);
            await FollowAlbumLinkAsync(page);
            await Expect(gallery.Locator(".actor-photo-album-pill.active")).ToHaveTextAsync("Summer Gravure (40)");
            await ExpectAtThePhotosAsync(page);

            // Going back to the actor's page does restore it, without showing the photos first.
            await page.EvaluateAsync("top => window.scrollTo({ top, behavior: 'instant' })", left);
            await page.WaitForFunctionAsync(
                "([key, top]) => Math.abs(Number(sessionStorage.getItem(key)) - top) < 2", new object[] { storageKey, left });
            await page.EvaluateAsync("Blazor.navigateTo('/system/status')");
            await page.WaitForURLAsync("**/system/status");
            await page.Locator(".actor-photo-gallery").WaitForAsync(new() { State = WaitForSelectorState.Detached });
            await page.WaitForTimeoutAsync(1000);
            await page.EvaluateAsync("""
                () => {
                    window.__scrollFrames = [];
                    const tick = () => {
                        if (document.querySelector('.actor-photo-gallery')) window.__scrollFrames.push(Math.round(scrollY));
                        requestAnimationFrame(tick);
                    };
                    requestAnimationFrame(tick);
                }
                """);
            await page.GoBackAsync();
            await page.WaitForFunctionAsync("() => window.__scrollFrames.length > 0");
            await page.WaitForTimeoutAsync(1500);
            var frames = await page.EvaluateAsync<int[]>("() => window.__scrollFrames");
            Assert.All(frames, y => Assert.InRange(y, left - 2, left + 2));
            await page.AssertNoBlazorErrorAsync();
        }
        finally
        {
            await fixture.CloseOpenPagesAsync();
            await using var db = await fixture.DbFactory.CreateDbContextAsync();
            await db.Movies.Where(m => m.Code.StartsWith(codePrefix + "-")).ExecuteDeleteAsync();
            await db.Actors.Where(a => a.Id == actor.Id).ExecuteDeleteAsync();
        }
    }

    private static async Task FollowAlbumLinkAsync(IPage page)
    {
        await page.Locator(".actor-photo-tile").First.ClickAsync();
        await page.Locator(".gallery-lightbox").GetByRole(AriaRole.Link, new() { Name = "Summer Gravure" }).ClickAsync();
    }

    // At the top of the section and uncovered by the fixed top bar, once the filmography's module has started (it
    // drops the hash) and had time to move the page.
    private static async Task ExpectAtThePhotosAsync(IPage page)
    {
        await page.WaitForFunctionAsync("() => location.pathname !== '/actors/photos' && location.hash === ''");
        await page.WaitForTimeoutAsync(500);
        await page.WaitForFunctionAsync("""
            () => {
                const heading = document.querySelector('.actor-photo-gallery .card-title');
                const { left, top } = heading.getBoundingClientRect();
                return top < 200 && heading.contains(document.elementFromPoint(left + 2, top + 2));
            }
            """);
    }
}
