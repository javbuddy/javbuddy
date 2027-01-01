using Javbuddy.E2ETests.Fixtures;
using Javbuddy.E2ETests.Support;
using Javbuddy.Models;
using Javbuddy.Services.Images;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace Javbuddy.E2ETests.Flows;

/// <summary>Movie Detail shows a blurred stand-in behind the cover and the cast's portraits until they have loaded
/// (app-shell.js paints the BlurHash), which needs a real browser to see.</summary>
[Collection(E2ECollection.Name)]
public class MovieDetailImagePlaceholderFlowTests(E2EFixture fixture)
{
    private const string Hash = "LEHV6nWB2yk8pyo0adR*.7kCMdnj";
    private static readonly byte[] TinyWebp = Convert.FromBase64String("UklGRiQAAABXRUJQVlA4IBgAAAAwAQCdASoBAAEAAwA0JaQAA3AA/vuUAAA=");
    private const string Picture = "<svg xmlns='http://www.w3.org/2000/svg' width='200' height='300'><rect width='200' height='300' fill='red'/></svg>";

    [Fact]
    public async Task CoverAndPortrait_ShowTheirBlur_UntilTheyHaveLoaded()
    {
        const string code = "E2E-MDBLUR-1";
        await using (var db = await fixture.DbFactory.CreateDbContextAsync())
        {
            var actor = new Actor { FirstName = "Blurry", LastName = "Portrait" };
            var movie = new Movie { Code = code, Status = MovieStatus.Got, MetaTitle = "Blurred cover", MetaSourceName = "r18dev", MetaActresses = "Blurry Portrait", MetaFetchedAt = DateTime.UtcNow };
            db.AddRange(actor, movie);
            await db.SaveChangesAsync();
            db.Add(new MovieActor { MovieId = movie.Id, ActorId = actor.Id });
            db.Add(new CachedImage { Code = code, Role = "poster", Variant = "thumb", StorageId = Guid.NewGuid(), BlurHash = Hash });
            db.Add(new ActorImage { ActorId = actor.Id, Variant = "thumb", SourceMovieCode = "custom", StorageId = Guid.NewGuid(), BlurHash = Hash });
            await db.SaveChangesAsync();
        }

        var page = await fixture.NewPageAsync();
        var (thumbLoaded, loaded) = (new TaskCompletionSource(), new TaskCompletionSource());
        async Task AnswerLaterAsync(IRoute route)
        {
            await (route.Request.Url.Contains("/poster/thumb") ? thumbLoaded : loaded).Task;
            await route.FulfillAsync(new() { ContentType = "image/svg+xml", Body = Picture });
        }
        await page.RouteAsync("**/image-cache/**", route => route.FulfillAsync(new() { ContentType = "image/svg+xml", Body = Picture }));
        await page.RouteAsync("**/poster/full*", AnswerLaterAsync);
        await page.RouteAsync("**/poster/thumb*", AnswerLaterAsync);
        await page.RouteAsync("**/fanart/thumb*", AnswerLaterAsync);
        await page.RouteAsync("**/actor-image/**", AnswerLaterAsync);

        // From the grid, so that the page comes in by an enhanced navigation, as it usually does.
        await page.GotoInteractiveAsync($"/?q={code}");
        await page.Locator($"a.poster-card[href*='{code}']").ClickAsync();

        await page.Locator(".movie-detail-poster").WaitForInteractiveAsync();
        foreach (var selector in new[] { ".movie-detail-poster", ".movie-detail-cast-avatar-photo" })
        {
            var box = page.Locator(selector);
            Assert.StartsWith("url(\"data:image/png", await box.EvaluateAsync<string>("e => getComputedStyle(e).backgroundImage"));
            // Hidden, or a slow line would paint it from top to bottom over the blur.
            await Expect(box.Locator("img").First).ToHaveCSSAsync("visibility", "hidden");
        }

        // The cover's thumbnail comes first, and stands in for it.
        var thumb = page.Locator(".movie-detail-poster-thumb");
        await Expect(thumb).ToHaveCSSAsync("visibility", "hidden");
        thumbLoaded.SetResult();
        await Expect(thumb).ToHaveCSSAsync("visibility", "visible");
        await Expect(page.Locator(".movie-detail-poster img").First).ToHaveCSSAsync("visibility", "hidden");

        var backdrop = page.Locator(".movie-detail-backdrop");
        await Expect(backdrop).ToHaveCSSAsync("visibility", "hidden");

        loaded.SetResult();
        await Expect(backdrop).ToHaveCSSAsync("visibility", "visible");
        await Expect(backdrop).ToHaveCSSAsync("opacity", "0.2");
        foreach (var selector in new[] { ".movie-detail-poster img", ".movie-detail-cast-avatar-photo img" })
        {
            await Expect(page.Locator(selector).First).ToHaveJSPropertyAsync("naturalWidth", 200);
            // It replaces its stand-in at once, without a fade.
            await Expect(page.Locator(selector).First).ToHaveCSSAsync("visibility", "visible");
            await Expect(page.Locator(selector).First).ToHaveCSSAsync("opacity", "1");
        }
        // Nothing of the blur is left where the image doesn't cover its element.
        foreach (var selector in new[] { ".movie-detail-poster", ".movie-detail-cast-avatar-photo" })
        {
            await Expect(page.Locator(selector)).ToHaveCSSAsync("background-image", "none");
            Assert.Equal("", await page.Locator(selector).EvaluateAsync<string>("e => e.style.backgroundColor"));
        }
        await page.AssertNoBlazorErrorAsync();
    }

    [Fact]
    public async Task Backdrop_StaysOff_ForWhoeverTurnedItOff()
    {
        const string code = "E2E-MDNOBACK-1";
        await using (var db = await fixture.DbFactory.CreateDbContextAsync())
        {
            db.Add(new Movie { Code = code, Status = MovieStatus.Got, MetaTitle = "No backdrop", MetaSourceName = "r18dev", MetaFetchedAt = DateTime.UtcNow });
            await db.SaveChangesAsync();
        }
        var page = await fixture.NewPageAsync();
        await page.Context.AddCookiesAsync([new() { Name = "ls-movie-backdrop", Value = "false", Url = fixture.App.ServerAddress }]);

        await page.GotoInteractiveAsync($"/movies/{code}");

        await Expect(page.Locator(".movie-detail-backdrop")).ToHaveCSSAsync("opacity", "0");
    }

    [Fact]
    public async Task HoveringTheCover_IsAnimated_ButNotByThePageOpeningUnderThePointer()
    {
        const string code = "E2E-MDREST-1";
        await using (var db = await fixture.DbFactory.CreateDbContextAsync())
        {
            db.Add(new Movie { Code = code, Status = MovieStatus.Got, MetaTitle = "Hovered cover", MetaSourceName = "r18dev", MetaFetchedAt = DateTime.UtcNow });
            await db.SaveChangesAsync();
        }
        var page = await fixture.NewPageAsync();
        await page.RouteAsync("**/image-cache/**", route => route.FulfillAsync(new() { ContentType = "image/svg+xml", Body = Picture }));
        await page.AddInitScriptAsync("""
            window.animated = 0;
            document.addEventListener('transitionrun', e => { if (e.target.matches('.movie-detail-poster-clickable')) window.animated++; }, true);
            """);
        var cover = page.Locator(".movie-detail-poster-clickable");
        await page.GotoAsync($"/movies/{code}");
        await cover.WaitForInteractiveAsync();
        var box = (await cover.BoundingBoxAsync())!;

        // From the grid, with the pointer where the cover will be.
        await page.GotoInteractiveAsync($"/?q={code}");
        await page.Mouse.MoveAsync(box.X + box.Width / 2, box.Y + box.Height / 2);
        await page.Locator($"a.poster-card[href*='{code}']").EvaluateAsync("e => e.click()");
        await cover.WaitForInteractiveAsync();
        await Expect(cover).ToHaveCSSAsync("opacity", "0.88");
        Assert.Equal(0, await page.EvaluateAsync<int>("() => window.animated"));

        await page.Mouse.MoveAsync(0, 0);
        await Expect(cover).ToHaveCSSAsync("opacity", "1");
        await page.EvaluateAsync("() => { window.animated = 0; }");
        await cover.HoverAsync();
        await Expect(cover).ToHaveCSSAsync("opacity", "0.88");
        Assert.NotEqual(0, await page.EvaluateAsync<int>("() => window.animated"));
    }

    // The circuit replaces the prerendered page with its own render, whose images are then loaded already. The preview's cover
    // leaves part of its box free, where a blur that came back would flash. No request is intercepted here: that turns off
    // the browser's image cache, and a new element would then have to load its image again.
    [Fact]
    public async Task PreviewCover_DoesNotShowItsBlurAgain_WhenItIsInsertedWithItsImageLoaded()
    {
        const string code = "E2E-PVBLUR-1", coverUrl = "https://example.com/cover.jpg";
        var cache = fixture.App.Services.GetRequiredService<ILocalImageCache>();
        await using (var db = await fixture.DbFactory.CreateDbContextAsync())
        {
            foreach (var variant in new[] { "thumb", "full" })
            {
                var storageId = Guid.NewGuid();
                var path = cache.GetStoragePath(storageId);
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                await File.WriteAllBytesAsync(path, TinyWebp);
                db.Add(new CachedImage { Code = code, Role = "poster", Variant = variant, StorageId = storageId, SourceUrl = coverUrl, BlurHash = Hash });
            }
            await db.SaveChangesAsync();
        }
        var settingsId = await R18DevDumpSeeding.EnableSourceAsync(fixture.DbFactory);
        R18DevDumpSeeding.Write(fixture.App.Services, [new(code, "Maker", "2026-01-01", "Blurred preview", coverUrl)]);
        try
        {
            var page = await fixture.NewPageAsync();
            await page.GotoAsync($"/movies/{code}");
            await page.GetByRole(AriaRole.Button, new() { Name = "Search Prowlarr" }).WaitForInteractiveAsync();
            var cover = page.Locator(".movie-hero-poster");
            await Expect(cover.Locator("img")).ToHaveJSPropertyAsync("naturalWidth", 1);
            await Expect(cover).ToHaveCSSAsync("background-image", "none");

            var drawn = await cover.EvaluateAsync<string>("""
                async e => {
                    const again = e.cloneNode(true);
                    again.style.backgroundColor = 'rgb(1, 2, 3)';
                    e.replaceWith(again);
                    if (!again.querySelector('img').complete) return 'the image was not loaded';
                    // After app-shell.js's observer has run for the insertion, and before the browser can draw.
                    await Promise.resolve();
                    return again.style.backgroundImage + again.style.backgroundColor;
                }
                """);
            Assert.Equal("", drawn);
            await page.AssertNoBlazorErrorAsync();
        }
        finally
        {
            await fixture.CloseOpenPagesAsync();
            R18DevDumpSeeding.Delete(fixture.App.Services);
            await R18DevDumpSeeding.RemoveSourceAsync(fixture.DbFactory, settingsId);
        }
    }
}
