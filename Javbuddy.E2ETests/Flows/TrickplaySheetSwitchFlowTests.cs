using Javbuddy.E2ETests.Fixtures;
using Javbuddy.E2ETests.Support;
using Javbuddy.Models;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace Javbuddy.E2ETests.Flows;

/// <summary>Scrubbing onto a trickplay tile sheet that hadn't loaded yet pointed the
/// thumb at it straight away, so the preview showed its black background until the sheet arrived.
/// The thumb must keep the previous thumbnail until the new sheet is ready. The thumb records the
/// sheet it last drew in data-sheet.</summary>
[Collection(E2ECollection.Name)]
public class TrickplaySheetSwitchFlowTests
{
    private static readonly byte[] TinyWebp = Convert.FromBase64String("UklGRiQAAABXRUJQVlA4IBgAAAAwAQCdASoBAAEAAwA0JaQAA3AA/vuUAAA=");

    private const string SaveData = "Object.defineProperty(navigator, 'connection', { value: { saveData: true } });";

    // `thumbnails()` makes the thumbnails of a movie with 10 sheets, one thumbnail each, 1 s apart. Its sheets' downloads
    // wait for `finish(index)`; `log` has each one's start, and its cancelling.
    private const string FakeSheets = """
        const log = [];
        const waiting = new Map();
        window.fetch = (url, { signal }) => new Promise((resolve, reject) => {
            const index = Number(url.split('/').pop());
            log.push(`get ${index}`);
            waiting.set(index, resolve);
            signal.addEventListener('abort', () => { if (!waiting.delete(index)) return; log.push(`cancel ${index}`); reject(new Error('aborted')); });
        });
        const settle = () => new Promise((resolve) => setTimeout(resolve, 50));
        const finish = async (index, status = 200) => {
            const canvas = new OffscreenCanvas(10, 10);
            canvas.getContext('2d');
            const resolve = waiting.get(index);
            waiting.delete(index);
            resolve(new Response(await canvas.convertToBlob(), { status }));
            await settle();
        };
        const layout = { width: 320, height: 160, tileWidth: 1, tileHeight: 1, thumbnailCount: 10, intervalMs: 1000, durationSeconds: 10, tileUrlTemplate: '/fake-sheet/{index}' };
        const scrubBar = await import(new URL('./Components/Shared/ScrubBar.razor.js', document.baseURI).href);
        const thumb = document.createElement('div');
        const thumbnails = () => scrubBar.trickplayThumbnails(thumb, layout);
        """;

    private readonly E2EFixture fixture;

    public TrickplaySheetSwitchFlowTests(E2EFixture fixture)
    {
        this.fixture = fixture;
        fixture.ResetFakes();
    }

    [Fact]
    public async Task ScrubBarPreview_KeepsThePreviousThumbnail_UntilTheNextSheetLoads()
    {
        var movie = await DbSeeding.SeedMovieAsync(fixture.DbFactory, "E2E-TP-SHEET-1", MovieStatus.Got);
        await DbSeeding.SeedPlayableVideoAsync(fixture.App.Services, fixture.DbFactory, movie);
        // One thumbnail per sheet, one per second: each second of the 3 s video is its own sheet.
        var identity = await DbSeeding.SeedLocalTrickplayAsync(fixture.DbFactory, movie, tileWidth: 1, tileHeight: 1);

        var page = await fixture.NewPageAsync();
        var sheet1Requested = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseSheet1 = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            await page.RouteAsync(new System.Text.RegularExpressions.Regex(@"/trickplay/\d+/[^/]+/\d+\.webp"), async route =>
            {
                if (route.Request.Url.EndsWith($"/{identity}/1.webp", StringComparison.Ordinal))
                {
                    sheet1Requested.TrySetResult();
                    await releaseSheet1.Task;
                }
                await route.FulfillAsync(new() { ContentType = "image/webp", BodyBytes = TinyWebp });
            });

            await page.GotoInteractiveAsync($"/movies/{movie.Code}");
            var track = page.Locator(".video-player-column .scrub-bar-track");
            await page.Locator("button.movie-detail-badge-play").ClickUntilVisibleAsync(track);
            await Expect(track).ToBeVisibleAsync();
            await page.WaitForFunctionAsync("() => document.querySelector('.scrub-bar-thumb')?.style.width !== ''");
            var box = (await track.BoundingBoxAsync())!;

            await track.HoverAsync(new() { Position = new Position { X = box.Width * 0.1f, Y = box.Height / 2 } });
            await page.WaitForFunctionAsync($"() => document.querySelector('.scrub-bar-thumb').dataset.sheet?.endsWith('/{identity}/0.webp')");

            await track.HoverAsync(new() { Position = new Position { X = box.Width * 0.5f, Y = box.Height / 2 } });
            await sheet1Requested.Task.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.EndsWith($"/{identity}/0.webp", await page.EvalOnSelectorAsync<string>(".scrub-bar-thumb", "t => t.dataset.sheet"));

            releaseSheet1.TrySetResult();
            await page.WaitForFunctionAsync($"() => document.querySelector('.scrub-bar-thumb').dataset.sheet?.endsWith('/{identity}/1.webp')");
            await page.AssertNoBlazorErrorAsync();
        }
        finally
        {
            releaseSheet1.TrySetResult();
            await page.CloseAsync();
        }
    }

    [Fact]
    public async Task ScrubBarHover_PreloadsEverySheet()
    {
        // The first hover downloads every sheet ahead of the pointer.
        var movie = await DbSeeding.SeedMovieAsync(fixture.DbFactory, "E2E-TP-PRELOAD-1", MovieStatus.Got);
        await DbSeeding.SeedPlayableVideoAsync(fixture.App.Services, fixture.DbFactory, movie);
        var identity = await DbSeeding.SeedLocalTrickplayAsync(fixture.DbFactory, movie, tileWidth: 1, tileHeight: 1);

        var page = await fixture.NewPageAsync();
        // Saving data: nothing loads before the hover, however long the video plays.
        await page.AddInitScriptAsync(SaveData);
        var requested = new System.Collections.Concurrent.ConcurrentDictionary<string, bool>();
        try
        {
            var sheetUrl = new System.Text.RegularExpressions.Regex(@"/trickplay/\d+/[^/]+/(\d+)\.webp");
            await page.RouteAsync(sheetUrl, async route =>
            {
                requested[sheetUrl.Match(route.Request.Url).Groups[1].Value] = true;
                await route.FulfillAsync(new() { ContentType = "image/webp", BodyBytes = TinyWebp });
            });

            await page.GotoInteractiveAsync($"/movies/{movie.Code}");
            var track = page.Locator(".video-player-column .scrub-bar-track");
            await page.Locator("button.movie-detail-badge-play").ClickUntilVisibleAsync(track);
            await Expect(track).ToBeVisibleAsync();
            await page.WaitForFunctionAsync("() => document.querySelector('.scrub-bar-thumb')?.style.width !== ''");
            await page.WaitForFunctionAsync("() => document.querySelector('.video-player-column video').currentTime > 0");
            await page.WaitForTimeoutAsync(2500);
            Assert.Empty(requested);

            var box = (await track.BoundingBoxAsync())!;
            await track.HoverAsync(new() { Position = new Position { X = box.Width * 0.1f, Y = box.Height / 2 } });

            var deadline = DateTime.UtcNow.AddSeconds(10);
            while (requested.Count < 3 && DateTime.UtcNow < deadline) await Task.Delay(50);
            Assert.Equal(["0", "1", "2"], requested.Keys.Order());
            await page.WaitForFunctionAsync($"() => document.querySelector('.scrub-bar-thumb').dataset.sheet?.endsWith('/{identity}/0.webp')");
        }
        finally
        {
            await page.CloseAsync();
        }
    }

    [Fact]
    public async Task ScrubBarHover_ShowsTheHoveredSheet_WithoutWaitingForTheFirst()
    {
        var movie = await DbSeeding.SeedMovieAsync(fixture.DbFactory, "E2E-TP-HOVERED-1", MovieStatus.Got);
        await DbSeeding.SeedPlayableVideoAsync(fixture.App.Services, fixture.DbFactory, movie);
        var identity = await DbSeeding.SeedLocalTrickplayAsync(fixture.DbFactory, movie, tileWidth: 1, tileHeight: 1);

        var page = await fixture.NewPageAsync();
        var releaseOthers = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            await page.RouteAsync(new System.Text.RegularExpressions.Regex(@"/trickplay/\d+/[^/]+/\d+\.webp"), async route =>
            {
                if (!route.Request.Url.EndsWith("/2.webp", StringComparison.Ordinal)) await releaseOthers.Task;
                await route.FulfillAsync(new() { ContentType = "image/webp", BodyBytes = TinyWebp });
            });

            await page.GotoInteractiveAsync($"/movies/{movie.Code}");
            var track = page.Locator(".video-player-column .scrub-bar-track");
            await page.Locator("button.movie-detail-badge-play").ClickUntilVisibleAsync(track);
            await Expect(track).ToBeVisibleAsync();
            await page.WaitForFunctionAsync("() => document.querySelector('.scrub-bar-thumb')?.style.width !== ''");
            var box = (await track.BoundingBoxAsync())!;

            await track.HoverAsync(new() { Position = new Position { X = box.Width * 0.9f, Y = box.Height / 2 } });
            await page.WaitForFunctionAsync($"() => document.querySelector('.scrub-bar-thumb').dataset.sheet?.endsWith('/{identity}/2.webp')");
        }
        finally
        {
            releaseOthers.TrySetResult();
            await page.CloseAsync();
        }
    }

    [Fact]
    public async Task PlayingVideo_DownloadsEverySheet_BeforeAnyHover()
    {
        var movie = await DbSeeding.SeedMovieAsync(fixture.DbFactory, "E2E-TP-WARM-1", MovieStatus.Got);
        await DbSeeding.SeedPlayableVideoAsync(fixture.App.Services, fixture.DbFactory, movie);
        await DbSeeding.SeedLocalTrickplayAsync(fixture.DbFactory, movie, tileWidth: 1, tileHeight: 1);

        var page = await fixture.NewPageAsync();
        var requested = new System.Collections.Concurrent.ConcurrentDictionary<string, bool>();
        try
        {
            var sheetUrl = new System.Text.RegularExpressions.Regex(@"/trickplay/\d+/[^/]+/(\d+)\.webp");
            await page.RouteAsync(sheetUrl, async route =>
            {
                requested[sheetUrl.Match(route.Request.Url).Groups[1].Value] = true;
                await route.FulfillAsync(new() { ContentType = "image/webp", BodyBytes = TinyWebp });
            });

            await page.GotoInteractiveAsync($"/movies/{movie.Code}");
            var track = page.Locator(".video-player-column .scrub-bar-track");
            await page.Locator("button.movie-detail-badge-play").ClickUntilVisibleAsync(track);
            await Expect(track).ToBeVisibleAsync();

            var deadline = DateTime.UtcNow.AddSeconds(15);
            while (requested.Count < 3 && DateTime.UtcNow < deadline) await Task.Delay(50);
            Assert.Equal(["0", "1", "2"], requested.Keys.Order());
            // Downloaded only: nothing was hovered, so nothing is drawn.
            Assert.Null(await page.EvalOnSelectorAsync<string?>(".scrub-bar-thumb", "t => t.dataset.sheet ?? null"));
        }
        finally
        {
            await page.CloseAsync();
        }
    }

    [Fact]
    public async Task SweepingOverSheets_CancelsAPassedOne_ForTheHoveredOne()
    {
        var log = await RunWithFakeSheetsAsync("""
            const show = thumbnails();
            show.preload(0);
            show(5);
            show(9);
            scrubBar.releaseTrickplayThumbnails(thumb);
            return log;
            """);

        Assert.Equal(["get 0", "get 1", "get 5", "cancel 0", "get 9", "cancel 1", "cancel 5", "cancel 9"], log);
    }

    [Fact]
    public async Task FailedSheet_IsTriedAgain_OnTheNextHoverOnly()
    {
        var log = await RunWithFakeSheetsAsync("""
            const show = thumbnails();
            show.preload(4, 4, 4);
            await finish(4, 404);
            show(4);
            log.push('next hover');
            show.preload(4, 4, 4);
            await finish(4);
            for (let i = 0; i < 200 && !thumb.dataset.sheet; i++) await settle();
            log.push(`shown ${thumb.dataset.sheet}`);
            return log;
            """);

        Assert.Equal(["get 4", "next hover", "get 4", "shown /fake-sheet/4"], log);
    }

    /// <summary>The thumbnails can arrive while the pointer already rests on the bar, which then gets no pointerenter.</summary>
    [Fact]
    public async Task Warming_LoadsTheOtherSheets_WhenAHoverCameFirst()
    {
        var log = await RunWithFakeSheetsAsync("""
            const show = thumbnails();
            show(5);
            log.push('warming');
            show.warm({ currentTime: 0, readyState: 4, ended: false });
            scrubBar.releaseTrickplayThumbnails(thumb);
            return log;
            """);

        Assert.Equal(["get 5", "warming", "get 4", "cancel 5", "cancel 4"], log);
    }

    [Fact]
    public async Task EnteringTheScrubBarOnAHighlight_LoadsTheSheetOfItsStart()
    {
        var log = await RunWithFakeSheetsAsync("""
            const host = document.createElement('div');
            host.style.cssText = 'position:fixed;inset:0 auto auto 0;z-index:99999;width:500px;height:20px';
            host.innerHTML = `<div class="scrub-bar-track-wrap"><div class="scrub-bar-track" style="width:500px;height:20px">
                <div class="highlight-segment" data-start="2" style="position:absolute;inset:0"></div></div></div>
                <div class="scrub-bar-progress"></div><div class="scrub-bar-preview"><div class="scrub-bar-thumb"></div><span class="scrub-bar-time"></span></div>`;
            document.body.append(host);
            scrubBar.init(host, layout, '#e2e-none', 'e2e-highlight');
            host.querySelector('.scrub-bar-track-wrap').dispatchEvent(new PointerEvent('pointerenter', { clientX: 400, clientY: 10 }));
            const first = log[0];
            scrubBar.dispose('e2e-highlight');
            host.remove();
            return [first];
            """);

        Assert.Equal(["get 2"], log);
    }

    [Fact]
    public async Task Warming_StopsWhileBuffering_AndWhenThePlayerGoes()
    {
        var log = await RunWithFakeSheetsAsync("""
            const show = thumbnails();
            const video = { currentTime: 3, readyState: 4, ended: false };
            show.warm(video);
            video.readyState = 2;
            await finish(3);
            log.push('recovered');
            video.readyState = 4;
            show.warm(video);
            await finish(2);
            log.push(`shown ${thumb.dataset.sheet}`);
            scrubBar.releaseTrickplayThumbnails(thumb);
            await settle();
            return log;
            """);

        Assert.Equal(["get 3", "recovered", "get 2", "get 4", "shown undefined", "cancel 4"], log);
    }

    [Fact]
    public async Task ClipControls_StopWarming_WhenTheTrickplayGoes()
    {
        var movie = await DbSeeding.SeedMovieAsync(fixture.DbFactory, "E2E-TP-CLIPSWITCH-1", MovieStatus.Got);
        await DbSeeding.SeedPlayableVideoAsync(fixture.App.Services, fixture.DbFactory, movie);
        var log = await RunWithFakeSheetsAsync($$"""
            const clipControls = await import(new URL('./Components/Shared/ClipControls.razor.js', document.baseURI).href);
            const host = document.createElement('div');
            host.className = 'video-player-column';
            host.innerHTML = `<video id="e2e-clip" muted src="/stream/movies/{{movie.Id}}"></video><div class="controls">`
                + ['track-wrap', 'track', 'progress', 'preview', 'thumb', 'preview-time', 'time'].map((name) => `<div class="clip-controls-${name}"></div>`).join('')
                + ['play', 'mute', 'fullscreen'].map((name) => `<button class="clip-controls-${name}"></button>`).join('')
                + '<input type="range" class="clip-controls-volume"></div>';
            document.body.append(host);
            host.querySelector('video').muted = true;
            clipControls.init(host.querySelector('.controls'), { invokeMethodAsync: () => new Promise(() => { }) },
                { videoSelector: '#e2e-clip', startSeconds: 0, endSeconds: null, clip: 'a', trickplay: layout }, 'e2e-switch');
            for (let i = 0; i < 200 && log.length === 0; i++) await settle();
            clipControls.setTrickplay('e2e-switch', null);
            await settle();
            log.push('closing');
            clipControls.dispose('e2e-switch');
            return log.map((entry) => entry.split(' ')[0]);
            """);

        Assert.Equal(["get", "cancel", "closing"], log);
    }

    private async Task<string[]> RunWithFakeSheetsAsync(string script)
    {
        var page = await fixture.NewPageAsync();
        try
        {
            await page.GotoInteractiveAsync("/");
            return await page.EvaluateAsync<string[]>($"async () => {{ {FakeSheets}\n{script}\n }}");
        }
        finally
        {
            await page.CloseAsync();
        }
    }
}
