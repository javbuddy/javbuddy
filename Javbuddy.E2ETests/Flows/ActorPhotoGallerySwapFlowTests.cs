using Javbuddy.E2ETests.Fixtures;
using Javbuddy.E2ETests.Support;
using Javbuddy.Models;
using Javbuddy.Services.Images;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using SkiaSharp;
using static Microsoft.Playwright.Assertions;

namespace Javbuddy.E2ETests.Flows;

/// <summary>Blazor inserts new elements for the gallery's tiles when the page comes back through an enhanced
/// navigation and again when its circuit starts. A photo the page has already shown must stay on screen through
/// both, not go blank and fade in again. Needs a real browser: it's about what is painted frame by frame.</summary>
[Collection(E2ECollection.Name)]
public class ActorPhotoGallerySwapFlowTests(E2EFixture fixture)
{
    [Fact]
    public async Task ComingBackToTheActor_KeepsTheAlreadyShownPhotosOnScreen()
    {
        fixture.ResetFakes();
        var actor = await DbSeeding.SeedActorAsync(fixture.DbFactory, "SwapKeep Photos");
        var movie = await DbSeeding.SeedMovieAsync(fixture.DbFactory, "SWAPKEEP-001");
        var cache = fixture.App.Services.GetRequiredService<ILocalImageCache>();
        var storageId = Guid.NewGuid();
        var path = cache.GetStoragePath(storageId);
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            using (var bitmap = new SKBitmap(300, 200))
            {
                bitmap.Erase(SKColors.CornflowerBlue);
                using var image = SKImage.FromBitmap(bitmap);
                using var encoded = image.Encode(SKEncodedImageFormat.Webp, 80);
                await File.WriteAllBytesAsync(path, encoded.ToArray());
            }
            await DbSeeding.SeedActorPhotosAsync(fixture.DbFactory, actor.Id, 12, [(storageId, 1.5)]);
            await using (var db = await fixture.DbFactory.CreateDbContextAsync())
            {
                db.MovieActors.Add(new MovieActor { MovieId = movie.Id, ActorId = actor.Id });
                await db.SaveChangesAsync();
            }

            var actorPath = $"/actors/{Uri.EscapeDataString($"{actor.LastName} {actor.FirstName}".Trim())}";
            var page = await fixture.NewPageAsync();
            await page.SetViewportSizeAsync(1440, 1000);
            await page.GotoInteractiveAsync(actorPath);
            await page.WaitForFunctionAsync(
                "() => [...document.querySelectorAll('.actor-photo-gallery .actor-photo-tile-img')].filter(i => i.naturalWidth > 0).length >= 6");

            // To the movie and back, both through enhanced navigation (the same document, as a click in the app).
            var loadedCount = await page.EvaluateAsync<int>("""
                () => {
                    window.__loadedTiles = new Set([...document.querySelectorAll('.actor-photo-gallery .actor-photo-tile-img')]
                        .filter(i => i.getAttribute('src') && i.naturalWidth > 0).map(i => i.dataset.src));
                    return window.__loadedTiles.size;
                }
                """);
            await page.Locator($".actor-detail-movies a[href^='/movies/{movie.Code}']").First.ClickAsync();
            await page.WaitForURLAsync($"**/movies/{movie.Code}**");
            await Expect(page.Locator(".actor-photo-gallery")).ToHaveCountAsync(0);

            // Every frame from here on: a photo that was loaded before must have its src and be fully visible. The
            // elements are counted as they're inserted, not per frame: the circuit can replace the prerendered tiles
            // within one frame, and then no frame ever shows the first ones.
            await page.EvaluateAsync("""
                () => {
                    const swap = window.__swap = { blank: [], elements: 0, checked: 0, sampling: true };
                    const loadedTiles = () => [...document.querySelectorAll('.actor-photo-gallery .actor-photo-tile-img')]
                        .filter(img => window.__loadedTiles.has(img.dataset.src));
                    const inserted = new WeakSet();
                    new MutationObserver(() => {
                        for (const img of loadedTiles()) {
                            if (!inserted.has(img)) { inserted.add(img); swap.elements++; }
                        }
                    }).observe(document, { childList: true, subtree: true });
                    const tick = () => {
                        const tiles = loadedTiles();
                        for (const img of tiles) {
                            const opacity = +getComputedStyle(img).opacity;
                            if (!img.getAttribute('src') || opacity < 0.99) {
                                swap.blank.push(`${img.dataset.src} src=${!!img.getAttribute('src')} opacity=${opacity.toFixed(2)}`);
                            }
                        }
                        swap.checked = tiles.length;
                        if (swap.sampling) requestAnimationFrame(tick);
                    };
                    requestAnimationFrame(tick);
                }
                """);
            await page.Locator($"a[href='{actorPath}']").First.ClickAsync();

            // The loaded tiles of the enhanced navigation's page, then their replacements when the circuit starts.
            await page.WaitForFunctionAsync($"() => window.__swap.elements >= {loadedCount * 2}");
            await page.WaitForTimeoutAsync(500);
            var blank = await page.EvaluateAsync<string[]>("() => { window.__swap.sampling = false; return window.__swap.blank; }");

            // The last frame checked every photo, so "nothing went blank" isn't said of a gallery that wasn't there.
            Assert.Equal(loadedCount, await page.EvaluateAsync<int>("() => window.__swap.checked"));
            Assert.True(blank.Length == 0, $"Already-shown photos went blank: {string.Join("; ", blank.Distinct().Take(5))}");
            await Expect(page.Locator("#blazor-error-ui")).Not.ToBeVisibleAsync();
        }
        finally
        {
            await fixture.CloseOpenPagesAsync();
            await using var db = await fixture.DbFactory.CreateDbContextAsync();
            await db.MovieActors.Where(ma => ma.ActorId == actor.Id).ExecuteDeleteAsync();
            await db.Movies.Where(m => m.Id == movie.Id).ExecuteDeleteAsync();
            await db.ActorPhotos.Where(p => p.ActorId == actor.Id).ExecuteDeleteAsync();
            await db.Actors.Where(a => a.Id == actor.Id).ExecuteDeleteAsync();
            File.Delete(path);
        }
    }
}
