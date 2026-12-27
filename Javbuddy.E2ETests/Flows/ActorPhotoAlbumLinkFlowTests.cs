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
            await page.Locator(".actor-photo-tile").First.ClickAsync();
            await page.Locator(".gallery-lightbox").GetByRole(AriaRole.Link, new() { Name = "Summer Gravure" }).ClickAsync();

            var gallery = page.Locator(".actor-photo-gallery");
            await Expect(gallery.Locator(".actor-photo-album-pill.active")).ToHaveTextAsync("Summer Gravure (40)");
            await Expect(gallery.Locator(".actor-photo-tile")).ToHaveCountAsync(40);
            await Expect(gallery.GetByRole(AriaRole.Button, new() { Name = "Show fewer photos" })).ToBeAttachedAsync();
            await Expect(page.Locator(".gallery-lightbox")).ToHaveCountAsync(0);
            await Expect(gallery.Locator(".actor-photo-tile").First).ToBeInViewportAsync();
            // Uncovered by the fixed top bar.
            await page.WaitForFunctionAsync("""
                () => {
                    const heading = document.querySelector('.actor-photo-gallery .card-title');
                    const { left, top } = heading.getBoundingClientRect();
                    return heading.contains(document.elementFromPoint(left + 2, top + 2));
                }
                """);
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
}
