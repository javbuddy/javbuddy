using System.Collections.Concurrent;
using System.Diagnostics;
using Javbuddy.E2ETests.Fixtures;
using Javbuddy.E2ETests.Support;
using Javbuddy.Services.Common;
using Javbuddy.Services.Images;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Playwright;
using SkiaSharp;
using static Microsoft.Playwright.Assertions;

namespace Javbuddy.E2ETests.Flows;

[Collection(E2ECollection.Name)]
public class ActorPhotosLoadingTests(E2EFixture fixture)
{
    private const int PhotoCount = 10020;

    [Theory]
    [InlineData(1440, false)]
    [InlineData(390, false)]
    [InlineData(1440, true)]
    public Task LargeGallery_ShowsAnyPositionAtOnce_WithABoundedDom(int viewportWidth, bool withoutObserver) =>
        WithLargeGalleryAsync($"GalleryScale{viewportWidth}{withoutObserver}", viewportWidth, withoutObserver, async (page, actorName, photoRequests) =>
        {
            Assert.InRange(photoRequests.Count, 1, withoutObserver ? 400 : 150);
            await AssertLayoutMatchesAsync(page);

            // The bottom, in one jump: the batches in between used to be loaded first (#471).
            var jump = Stopwatch.StartNew();
            await ScrollToAsync(page, 1);
            await WaitForVisiblePhotosAsync(page);
            Assert.InRange(jump.Elapsed, TimeSpan.Zero, TimeSpan.FromSeconds(5));
            await AssertLayoutMatchesAsync(page);
            await page.Locator(".actor-photo-tile").Last.ClickAsync();
            await Expect(page.Locator(".gallery-index")).ToHaveTextAsync($"{PhotoCount} / {PhotoCount}");
            await page.GetByRole(AriaRole.Button, new() { Name = "Close", Exact = true }).ClickAsync();

            foreach (var position in new[] { 0.31, 0.77, 0.5 })
            {
                await ScrollToAsync(page, position);
                await WaitForVisiblePhotosAsync(page);
                await AssertLayoutMatchesAsync(page);
            }

            // Another list starts over, and the module follows its new container.
            await page.EvaluateAsync("window.scrollTo(0, 0)");
            var search = page.GetByPlaceholder("Filter by actor or album…");
            await search.FillAsync("no-matching-actor-303");
            await Expect(page.Locator(".actor-photo-tile")).ToHaveCountAsync(0);
            await search.FillAsync(actorName);
            await WaitForVisiblePhotosAsync(page);
            await ScrollToAsync(page, 1);
            await WaitForVisiblePhotosAsync(page);

            await page.EvaluateAsync("Blazor.navigateTo('/actors')");
            await Expect(page.Locator("h1")).ToHaveTextAsync("Actors");
            await page.EvaluateAsync("Blazor.navigateTo('/actors/photos')");
            // Unfiltered, the list can start with photos other tests left, whose files are gone.
            await page.GetByPlaceholder("Filter by actor or album…").WaitForInteractiveAsync();
            await page.FilterActorPhotosAsync(actorName);
            await WaitForVisiblePhotosAsync(page);
        });

    // The circuit replaces the server-rendered photos; the ones already shown must not go away or fade in again.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task AReload_ShowsThePhotosOnce(bool actorPage) =>
        WithLargeGalleryAsync($"GalleryFlash{actorPage}", 1440, false, async (page, actorName, _) =>
        {
            // Unfiltered, the list can start with photos other tests left, whose files are gone: put these first.
            await using (var db = await fixture.DbFactory.CreateDbContextAsync())
            {
                await db.ActorPhotos.Where(p => p.Actor!.FirstName == actorName)
                    .ExecuteUpdateAsync(set => set.SetProperty(p => p.UploadedAt, new DateTime(2090, 1, 1, 0, 0, 0, DateTimeKind.Utc)));
            }
            if (actorPage) await page.GotoInteractiveAsync($"/actors/{actorName}");
            await page.AddInitScriptAsync("""
                // A slow connection, so the server-rendered photos are on screen before the circuit replaces them. Not a
                // routed WebSocket or request: routing turns off the browser's cache.
                const send = WebSocket.prototype.send;
                WebSocket.prototype.send = function (data) { setTimeout(() => send.call(this, data), 400); };
                window.photoFrames = [];
                window.shownBeforeTheCircuit = false;
                (function frame() {
                    const images = [...document.querySelectorAll('.actor-photo-tile')]
                        .filter(t => { const r = t.getBoundingClientRect(); return r.bottom > 0 && r.top < innerHeight; })
                        .map(t => t.querySelector('.actor-photo-tile-img'));
                    const opacity = images.length ? Math.min(...images.map(i => i.complete ? Number(getComputedStyle(i).opacity) : 0)) : -1;
                    photoFrames.push(opacity);
                    if (opacity === 1 && !document.querySelector('.actor-photos-timeline[data-grid-running]')) shownBeforeTheCircuit = true;
                    requestAnimationFrame(frame);
                })();
                """);
            await page.ReloadAsync();
            await page.Locator(".actor-photos-timeline[data-grid-running]").WaitForAsync();
            await page.WaitForFunctionAsync("() => photoFrames.at(-1) === 1");
            await page.WaitForTimeoutAsync(300);

            Assert.True(await page.EvaluateAsync<bool>("() => shownBeforeTheCircuit"));
            var frames = await page.EvaluateAsync<double[]>("() => photoFrames");
            var firstShown = Array.IndexOf(frames, 1);
            Assert.All(frames.Skip(firstShown), opacity => Assert.Equal(1, opacity));
        });

    [Fact]
    public Task LightboxAndResize_KeepThePhotosOnScreen_AndEverySizeLaysOut() =>
        WithLargeGalleryAsync("GalleryAnchor", 1440, false, async (page, _, _) =>
        {
            await ScrollToAsync(page, 0.5);
            await WaitForVisiblePhotosAsync(page);
            var photo = await TopPhotoAsync(page);

            // It hides the page's scrollbar, so the grid's width changes and changes back. Headless Chromium has no
            // scrollbar to hide, so this takes its place.
            var fullWidthHeight = await TotalHeightAsync(page);
            await page.AddStyleTagAsync(new() { Content = "html:not(:has(.gallery-lightbox)) .actor-photos-timeline { margin-right: 15px; }" });
            // The rendered rows can keep their height, so wait for the server's new layout itself.
            await Expect(page.Locator($".actor-photos-timeline[data-total-height='{fullWidthHeight}']")).ToHaveCountAsync(0);
            await AssertLayoutMatchesAsync(page);
            var height = await TotalHeightAsync(page);
            await page.Locator($".actor-photo-tile:has(img[data-src='{photo}'])").ClickAsync();
            await Expect(page.Locator(".gallery-lightbox")).ToBeVisibleAsync();
            await Expect(page.Locator($".actor-photos-timeline[data-total-height='{height}']")).ToHaveCountAsync(0);
            await page.GetByRole(AriaRole.Button, new() { Name = "Close", Exact = true }).ClickAsync();
            await Expect(page.Locator($".actor-photos-timeline[data-total-height='{height}']")).ToHaveCountAsync(1);
            await WaitForPhotoOnScreenAsync(page, photo);

            await page.SetViewportSizeAsync(1000, 900);
            await WaitForPhotoOnScreenAsync(page, photo);
            await AssertLayoutMatchesAsync(page);

            // The other sizes have rows of their own, wherever the page is scrolled to.
            foreach (var size in new[] { "Large", "Small" })
            {
                await page.EvaluateAsync("window.scrollTo(0, 0)");
                await page.GetByRole(AriaRole.Button, new() { Name = "Size:" }).ClickAsync();
                await page.Locator(".sort-dropdown-item", new() { HasText = size }).ClickAsync();
                await Expect(page.Locator($".actor-photos-timeline.density-{size.ToLowerInvariant()}")).ToHaveCountAsync(1);
                await AssertLayoutMatchesAsync(page);
                await ScrollToAsync(page, 0.6);
                await WaitForVisiblePhotosAsync(page);
                await AssertLayoutMatchesAsync(page);
            }
        });

    // A call the connection drops under never gets an answer, neither one in flight nor one sent before Blazor notices.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task LostConnection_LoadsTheCurrentPosition_AfterReconnecting(bool duringACall)
    {
        var connection = new CircuitConnection();
        return WithLargeGalleryAsync($"GalleryReconnect{duringACall}", 1440, false, async (page, actorName, _) =>
        {
            if (duringACall)
            {
                var sent = connection.DropRepliesUntilSent("SetViewport");
                await ScrollToAsync(page, 0.3);
                await sent;
            }
            await connection.CloseAsync();
            await Expect(page.Locator("#components-reconnect-modal")).ToBeVisibleAsync();
            await ScrollToAsync(page, 0.8);
            // The grid looks at the scroll position a frame later; it has to do that while the connection is still down.
            await page.EvaluateAsync("() => new Promise(r => requestAnimationFrame(() => requestAnimationFrame(() => setTimeout(r, 100))))");
            connection.Restore();
            await Expect(page.Locator("#components-reconnect-modal")).Not.ToBeVisibleAsync(new() { Timeout = 20000 });

            // The same circuit came back, not a new page.
            await Expect(page.GetByPlaceholder("Filter by actor or album…")).ToHaveValueAsync(actorName);
            await WaitForVisiblePhotosAsync(page);
            await AssertLayoutMatchesAsync(page);
        }, connection);
    }

    // The server already uses the new width by then, but the page's position is still one in the old layout (#489).
    [Theory]
    [InlineData(1000)]
    [InlineData(1440)] // resized back while the connection is down
    public Task ConnectionLostDuringAResize_KeepsThePhotosOnScreen(int widthAfterwards)
    {
        var connection = new CircuitConnection();
        return WithLargeGalleryAsync($"GalleryResizeLost{widthAfterwards}", 1440, false, async (page, _, _) =>
        {
            await ScrollToAsync(page, 0.5);
            await WaitForVisiblePhotosAsync(page);
            await AssertLayoutMatchesAsync(page);
            var photo = await TopPhotoAsync(page);

            var sent = connection.DropRepliesUntilSent("OnLayoutMetricsChanged");
            await page.SetViewportSizeAsync(1000, 900);
            await sent;
            // Time for the server to act on it.
            await Task.Delay(500);
            await connection.CloseAsync();
            await Expect(page.Locator("#components-reconnect-modal")).ToBeVisibleAsync();
            await page.SetViewportSizeAsync(widthAfterwards, 900);
            connection.Restore();
            await Expect(page.Locator("#components-reconnect-modal")).Not.ToBeVisibleAsync(new() { Timeout = 20000 });

            await WaitForPhotoOnScreenAsync(page, photo);
            await AssertLayoutMatchesAsync(page);
            await WaitForPhotoOnScreenAsync(page, photo);
        }, connection);
    }

    // Five squares are a hair too wide for this grid, but Chromium rounds after scaling and would fit them (#489).
    [Fact]
    public Task ScaledDisplay_BreaksRowsWhereTheServerDoes() =>
        WithLargeGalleryAsync("GalleryScaled", 1440, false, async (page, _, _) =>
        {
            var height = await TotalHeightAsync(page);
            await page.AddStyleTagAsync(new() { Content = ".actor-photos-timeline { width: 1115.98px; }" });
            await Expect(page.Locator($".actor-photos-timeline[data-total-height='{height}']")).ToHaveCountAsync(0);
            await AssertLayoutMatchesAsync(page);
            await ScrollToAsync(page, 0.5);
            await WaitForVisiblePhotosAsync(page);
            await AssertLayoutMatchesAsync(page);
        }, displayScale: "1.1", aspectRatio: 1);

    [Fact]
    public Task ScrollingWhileALayoutIsReported_IsKept()
    {
        var connection = new CircuitConnection();
        return WithLargeGalleryAsync("GallerySlow", 1440, false, async (page, _, _) =>
        {
            await ScrollToAsync(page, 0.5);
            await WaitForVisiblePhotosAsync(page);
            connection.ReplyDelay = TimeSpan.FromMilliseconds(400);
            var height = await TotalHeightAsync(page);

            // Enough for another layout, too little to move the photos far by itself.
            await page.AddStyleTagAsync(new() { Content = ".actor-photos-timeline { margin-right: 40px; }" });
            await page.EvaluateAsync("() => new Promise(r => requestAnimationFrame(() => requestAnimationFrame(() => { scrollBy(0, 1400); r(); })))");
            // Too soon and the answer was already in: this wouldn't test anything.
            Assert.Equal(height, await TotalHeightAsync(page));
            var moved = await page.EvaluateAsync<double>("""
                async height => {
                    const timeline = document.querySelector('.actor-photos-timeline');
                    const tile = [...document.querySelectorAll('.actor-photo-tile')].find(t => t.getBoundingClientRect().top >= 0);
                    const top = tile.getBoundingClientRect().top;
                    const deadline = performance.now() + 5000;
                    while (timeline.dataset.totalHeight === height && performance.now() < deadline) await new Promise(r => setTimeout(r, 20));
                    await new Promise(r => setTimeout(r, 1000));
                    return timeline.dataset.totalHeight === height || !tile.isConnected ? NaN : tile.getBoundingClientRect().top - top;
                }
                """, height);

            // The photo at the top is still within two rows of where the user scrolled it to; undone, it's 1400 px off.
            const double twoRows = 2 * (JustifiedGridLayout.DefaultTileHeight + JustifiedGridLayout.TileGap);
            Assert.InRange(moved, -twoRows, twoRows);
        }, connection);
    }

    private static Task<string> TotalHeightAsync(IPage page) =>
        page.EvaluateAsync<string>("document.querySelector('.actor-photos-timeline').dataset.totalHeight");

    private async Task WithLargeGalleryAsync(
        string actorName, int viewportWidth, bool withoutObserver, Func<IPage, string, ConcurrentQueue<string>, Task> test,
        CircuitConnection? connection = null, string? displayScale = null, double? aspectRatio = null)
    {
        fixture.ResetFakes();
        var actor = await DbSeeding.SeedActorAsync(fixture.DbFactory, actorName);
        var cache = fixture.App.Services.GetRequiredService<ILocalImageCache>();
        var images = new List<(Guid StorageId, double AspectRatio)>();
        var imagePaths = new List<string>();
        IBrowser? scaledBrowser = null;
        try
        {
            // 200 and 367 don't divide evenly by the height, like most real photos.
            foreach (var width in new[] { 200, 300, 450, 367 })
            {
                var storageId = Guid.NewGuid();
                var path = cache.GetStoragePath(storageId);
                imagePaths.Add(path);
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                using var bitmap = new SKBitmap(width, 300);
                bitmap.Erase(SKColors.CornflowerBlue);
                using var image = SKImage.FromBitmap(bitmap);
                using var encoded = image.Encode(SKEncodedImageFormat.Webp, 80);
                await File.WriteAllBytesAsync(path, encoded.ToArray());
                images.Add((storageId, aspectRatio ?? width / 300d));
            }
            await DbSeeding.SeedActorPhotosAsync(fixture.DbFactory, actor.Id, PhotoCount, images);

            IPage page;
            if (displayScale is { } scale)
            {
                // The context's DeviceScaleFactor doesn't change how Chromium rounds its layout; a scaled display does,
                // like zoom. A set viewport would undo it.
                scaledBrowser = await fixture.Browser.BrowserType.LaunchAsync(new()
                {
                    ExecutablePath = Environment.GetEnvironmentVariable("PLAYWRIGHT_CHROMIUM_EXECUTABLE_PATH") is { Length: > 0 } path ? path : null,
                    Args = [$"--force-device-scale-factor={scale}", $"--window-size={viewportWidth},900"],
                });
                page = await scaledBrowser.NewPageAsync(new() { BaseURL = fixture.App.ServerAddress, ViewportSize = ViewportSize.NoViewport });
            }
            else
            {
                page = await fixture.NewPageAsync();
                await page.SetViewportSizeAsync(viewportWidth, 900);
            }
            if (connection is not null) await connection.AttachAsync(page);
            if (withoutObserver) await page.AddInitScriptAsync("delete window.IntersectionObserver;");
            var errors = new ConcurrentQueue<string>();
            var photoRequests = new ConcurrentQueue<string>();
            page.PageError += (_, error) => errors.Enqueue(error);
            page.Request += (_, request) =>
            {
                if (request.Url.Contains("/actor-photo/", StringComparison.Ordinal)) photoRequests.Enqueue(request.Url);
            };
            await page.GotoInteractiveAsync("/actors/photos");
            // Filtering also makes this independent of other tests' photos in the shared fixture.
            await page.FilterActorPhotosAsync(actor.FirstName);
            await WaitForVisiblePhotosAsync(page);

            await test(page, actor.FirstName, photoRequests);

            await page.AssertNoBlazorErrorAsync();
            Assert.Empty(errors);
        }
        finally
        {
            await fixture.CloseOpenPagesAsync();
            if (scaledBrowser is not null) await scaledBrowser.DisposeAsync();
            await using var db = await fixture.DbFactory.CreateDbContextAsync();
            await db.ActorPhotos.Where(p => p.ActorId == actor.Id).ExecuteDeleteAsync();
            await db.Actors.Where(a => a.Id == actor.Id).ExecuteDeleteAsync();
            foreach (var path in imagePaths) File.Delete(path);
        }
    }

    private static Task ScrollToAsync(IPage page, double position) =>
        page.EvaluateAsync("position => window.scrollTo(0, (document.documentElement.scrollHeight - innerHeight) * position)", position);

    // Every tile on screen has its image, and they fill the screen but for headings and the page's end.
    private static Task WaitForVisiblePhotosAsync(IPage page) => page.WaitForFunctionAsync("""
        () => {
            if (!document.querySelector('.actor-photos-timeline[data-window-top]')) return false;
            const visible = [...document.querySelectorAll('.actor-photo-tile')].filter(tile => {
                const r = tile.getBoundingClientRect();
                return r.bottom > 0 && r.top < innerHeight;
            });
            const height = visible.length && Math.max(...visible.map(t => t.getBoundingClientRect().bottom)) - Math.min(...visible.map(t => t.getBoundingClientRect().top));
            return height > innerHeight * 0.6 && visible.every(t => t.querySelector('.actor-photo-tile-img').naturalWidth > 0);
        }
        """);

    // The browser broke the rows where the server said it would, or the page would jump as the window moves; and only
    // the rows around the viewport are there.
    private static async Task AssertLayoutMatchesAsync(IPage page)
    {
        await page.WaitForFunctionAsync("""
            () => {
                const timeline = document.querySelector('.actor-photos-timeline');
                const top = timeline.firstElementChild.getBoundingClientRect().top;
                const bottom = timeline.lastElementChild.getBoundingClientRect().bottom;
                return Math.abs(bottom - top - Number(timeline.dataset.totalHeight)) < 2;
            }
            """, null, new() { Timeout = 5000 });
        Assert.InRange(await page.Locator(".actor-photo-tile").CountAsync(), 10, 400);
    }

    // The first photo of the first row that starts on screen.
    private static Task<string> TopPhotoAsync(IPage page) => page.EvaluateAsync<string>("""
        () => [...document.querySelectorAll('.actor-photo-tile')].find(t => t.getBoundingClientRect().top >= 0)
            .querySelector('.actor-photo-tile-img').dataset.src
        """);

    private static async Task WaitForPhotoOnScreenAsync(IPage page, string photo)
    {
        await WaitForVisiblePhotosAsync(page);
        await page.WaitForFunctionAsync("""
            photo => {
                const r = document.querySelector(`.actor-photo-tile-img[data-src='${photo}']`)?.getBoundingClientRect();
                return r && r.bottom > 0 && r.top < innerHeight;
            }
            """, photo, new() { Timeout = 5000 });
    }
}
