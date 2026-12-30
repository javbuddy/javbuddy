using Javbuddy.Data;
using Javbuddy.E2ETests.Fixtures;
using Javbuddy.E2ETests.Support;
using Javbuddy.Models;
using Javbuddy.Services.Movies;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace Javbuddy.E2ETests.Flows;

/// <summary>VR 2D mode in Movie Cleanup's player. Needs a real browser: the unwarp
/// is a WebGL canvas fed by the real &lt;video&gt; (the app's own local stream), which bUnit
/// can't run.</summary>
[Collection(E2ECollection.Name)]
public class MovieCleanupVrModeFlowTests
{
    private readonly E2EFixture fixture;

    public MovieCleanupVrModeFlowTests(E2EFixture fixture)
    {
        this.fixture = fixture;
        fixture.ResetFakes();
    }

    [Fact]
    public async Task Canvas_SpansFullPlayerHeight_WithoutBlackBarAtBottom()
    {
        var page = await OpenCleanupOnVrMovieAsync("E2E-VR-FULL-HEIGHT");
        await page.PickVrViewAsync("Equirectangular");
        await Expect(page.Locator(".vr-viewer-canvas")).ToBeVisibleAsync();
        await WaitForCanvasPixelsAsync(page);

        // 1. Verify canvas spans the full player area height without a 3.5rem gap
        var areaRect = await page.Locator(".video-player-area").BoundingBoxAsync();
        var canvasRect = await page.Locator(".vr-viewer-canvas").BoundingBoxAsync();
        Assert.NotNull(areaRect);
        Assert.NotNull(canvasRect);
        Assert.Equal(areaRect.Height, canvasRect.Height);
        Assert.Equal(areaRect.Width, canvasRect.Width);

        // 2. Verify video element is transparent so the canvas shows through
        var isTransparent = await page.EvaluateAsync<bool>("""
            () => {
                const video = document.querySelector('video.cleanup-video');
                const cs = window.getComputedStyle(video);
                return cs.backgroundColor === 'rgba(0, 0, 0, 0)' || cs.backgroundColor === 'transparent';
            }
        """);
        Assert.True(isTransparent);

        // 3. Verify non-black pixels at the bottom of the player area (within the bottom 56px where the black bar used to be)
        var bytes = await page.Locator(".video-player-area").ScreenshotAsync();
        using var bitmap = SkiaSharp.SKBitmap.Decode(bytes);
        var pixelNearBottom = bitmap.GetPixel(bitmap.Width / 2, bitmap.Height - 10);
        Assert.True(pixelNearBottom.Red > 0 || pixelNearBottom.Green > 0 || pixelNearBottom.Blue > 0,
            $"Expected non-black pixel at bottom of canvas, but got R={pixelNearBottom.Red}, G={pixelNearBottom.Green}, B={pixelNearBottom.Blue}");
    }



    [Fact]
    public async Task Toggle_UnwarpsTheVideo_DragLooksAround_AndToggleOffRestoresPlayback()
    {
        var page = await OpenCleanupOnVrMovieAsync("E2E-VR-1");

        await page.PickVrViewAsync("Equirectangular");
        await Expect(page.Locator(".vr-viewer-canvas")).ToBeVisibleAsync();
        await Expect(page.Locator(".vr-viewer-error")).ToBeHiddenAsync();

        // The canvas gets real, non-black frames from the video.
        await WaitForCanvasPixelsAsync(page);
        var before = await CanvasSignatureAsync(page);

        var video = await page.Locator("video.cleanup-video").BoundingBoxAsync();
        var (x, y) = (video!.X + video.Width / 2, video.Y + video.Height / 3);
        await page.Mouse.MoveAsync(x, y);
        await page.Mouse.DownAsync();
        await page.Mouse.MoveAsync(x - 60, y + 20, new() { Steps = 8 });
        await page.Mouse.UpAsync();

        Assert.NotEqual(before, await WaitForChangedSignatureAsync(page, before));

        await page.PickVrViewAsync("Off");
        await Expect(page.Locator(".vr-viewer")).ToHaveCountAsync(0);
        await WaitForVideoDataAsync(page);
        Assert.Null(await page.Locator("video.cleanup-video").GetAttributeAsync("crossorigin"));
    }

    // Only the left eye goes to the GPU; a browser without VideoFrame, or one that can't crop, gets the whole frame.
    // Either way the same view must be drawn.
    [Fact]
    public async Task LeftEyeUpload_DrawsTheSameViewAsTheWholeFrame()
    {
        var cropped = await DrawPausedFrameAsync("E2E-VR-CROP-1", "");
        var withoutVideoFrame = await DrawPausedFrameAsync("E2E-VR-CROP-2", "delete window.VideoFrame;");
        var cropFails = await DrawPausedFrameAsync("E2E-VR-CROP-3", "window.VideoFrame = class { constructor() { throw new Error('no crop'); } };");
        // As in Safari: the crop is reported, but the whole frame is uploaded, without an error.
        var cropIgnored = await DrawPausedFrameAsync("E2E-VR-CROP-5", """
            const upload = WebGLRenderingContext.prototype.texImage2D;
            const Original = window.VideoFrame;
            window.VideoFrame = function (source, init) {
                const frame = new Original(source, init);
                if (init?.visibleRect) frame.whole = source.clone();
                return frame;
            };
            WebGLRenderingContext.prototype.texImage2D = function (...args) {
                args[args.length - 1] = args.at(-1).whole ?? args.at(-1);
                upload.apply(this, args);
            };
            """);

        Assert.Equal("VideoFrame", cropped.Source);
        Assert.Equal(0.5, cropped.WidthShare, 2);
        Assert.Equal("HTMLVideoElement", withoutVideoFrame.Source);
        Assert.Equal("HTMLVideoElement", cropFails.Source);
        Assert.Equal("HTMLVideoElement", cropIgnored.Source);
        AssertSameView(withoutVideoFrame.Signature, cropped.Signature);
        AssertSameView(withoutVideoFrame.Signature, cropFails.Signature);
        AssertSameView(withoutVideoFrame.Signature, cropIgnored.Signature);
    }

    // Chromium can refuse the first frame right after the video loaded; that mustn't switch cropping off for good.
    [Fact]
    public async Task LeftEyeUpload_CropsAgain_AfterTheVideoHadNoFrameYet()
    {
        var page = await OpenCleanupOnVrMovieAsync("E2E-VR-CROP-4");
        await page.EvaluateAsync("""
            () => {
                document.querySelector('video.cleanup-video').pause();
                const Original = window.VideoFrame;
                let refused = false;
                window.VideoFrame = function (source, init) {
                    if (refused || !(source instanceof HTMLVideoElement)) return new Original(source, init);
                    refused = true;
                    throw new DOMException('no frame yet', 'InvalidStateError');
                };
                window.vrUploads = [];
                const original = WebGLRenderingContext.prototype.texImage2D;
                WebGLRenderingContext.prototype.texImage2D = function (...args) {
                    original.apply(this, args);
                    // Without the viewer's own small test frame.
                    if (args.at(-1).codedWidth !== 32 && args.at(-1).displayWidth !== 16) window.vrUploads.push(args.at(-1).constructor.name);
                };
            }
            """);

        await page.PickVrViewAsync("Equirectangular");
        await page.WaitForFunctionAsync("() => window.vrUploads[0] === 'HTMLVideoElement'");
        await page.EvaluateAsync("() => { document.querySelector('video.cleanup-video').currentTime = 0.5; }");

        await page.WaitForFunctionAsync("() => window.vrUploads.at(-1) === 'VideoFrame'");
    }

    private sealed record DrawnFrame(IPage Page, string Source, double WidthShare, string Signature);

    // Draws the frame at one fixed position, and tells what the viewer uploaded for it.
    private async Task<DrawnFrame> DrawPausedFrameAsync(string code, string setup, string? view = null)
    {
        var page = await OpenCleanupOnVrMovieAsync(code);
        await page.EvaluateAsync($$"""
            async () => {
                {{setup}}
                const video = document.querySelector('video.cleanup-video');
                video.pause();
                await new Promise(done => { video.addEventListener('seeked', done, { once: true }); video.currentTime = 0.5; });
                const original = WebGLRenderingContext.prototype.texImage2D;
                WebGLRenderingContext.prototype.texImage2D = function (...args) {
                    const source = args[args.length - 1];
                    original.apply(this, args);
                    window.vrUpload = { source: source.constructor.name, widthShare: (source.visibleRect?.width ?? video.videoWidth) / video.videoWidth };
                };
            }
            """);
        await page.PickVrViewAsync("Equirectangular");
        await WaitForCanvasPixelsAsync(page);
        if (view is not null)
        {
            var before = await CanvasSignatureAsync(page);
            await page.PickVrViewAsync(view);
            await WaitForChangedSignatureAsync(page, before);
        }
        return new(
            page,
            await page.EvaluateAsync<string>("() => window.vrUpload.source"),
            await page.EvaluateAsync<double>("() => window.vrUpload.widthShare"),
            await CanvasSignatureAsync(page));
    }

    private static void AssertDifferentView(string expected, string actual) =>
        Assert.ThrowsAny<Xunit.Sdk.XunitException>(() => AssertSameView(expected, actual));

    // The two uploads may convert colors with slightly different rounding.
    private static void AssertSameView(string expected, string actual)
    {
        static int[] Values(string signature) => [.. signature.Split(',', ';').Where(v => v.Length > 0).Select(int.Parse)];
        var (a, b) = (Values(expected), Values(actual));
        Assert.Equal(a.Length, b.Length);
        Assert.All(a.Zip(b), pair => Assert.InRange(pair.Second, pair.First - 12, pair.First + 12));
    }

    // Same view cropped or not, and a full turn brings the start back: a 360° picture has no sides to stop at.
    [Fact]
    public async Task TopBottom360_DrawsTheSameViewCroppedOrNot_AndTurnsAllTheWayAround()
    {
        // The cropped one last: opening a page closes the one before, and this one is dragged below.
        var whole = await DrawPausedFrameAsync("E2E-VR-360-1", "delete window.VideoFrame;", "360° top-bottom");
        var cropped = await DrawPausedFrameAsync("E2E-VR-360-2", "", "360° top-bottom");

        Assert.Equal("VideoFrame", cropped.Source);
        Assert.Equal(1, cropped.WidthShare, 2);
        Assert.Equal("HTMLVideoElement", whole.Source);
        AssertSameView(whole.Signature, cropped.Signature);

        // A drag over the canvas's height turns the view by its 75°, so 24 of them are exactly 5 full turns.
        var page = cropped.Page;
        var video = await page.Locator("video.cleanup-video").BoundingBoxAsync();
        var height = await page.EvaluateAsync<int>("() => document.querySelector('.vr-viewer-canvas').clientHeight");
        Assert.True(video!.Width > height + 2);
        var (x, y) = ((int)(video.X + (video.Width + height) / 2), (int)(video.Y + video.Height / 3));
        for (var i = 1; i <= 24; i++)
        {
            await page.Mouse.MoveAsync(x, y);
            await page.Mouse.DownAsync();
            await page.Mouse.MoveAsync(x - height, y);
            await page.Mouse.UpAsync();
            if (i == 2) AssertDifferentView(cropped.Signature, await WaitForChangedSignatureAsync(page, cropped.Signature));
        }
        await page.EvaluateAsync("() => new Promise(done => requestAnimationFrame(() => requestAnimationFrame(done)))");
        AssertSameView(cropped.Signature, await CanvasSignatureAsync(page));

        // Looking ahead again after full turns stays looking ahead in a view that has sides.
        await page.PickVrViewAsync("Equirectangular");
        var ahead = await WaitForChangedSignatureAsync(page, cropped.Signature);
        await page.PickVrViewAsync("Off");
        await page.PickVrViewAsync("Equirectangular");
        await WaitForCanvasPixelsAsync(page);
        AssertSameView(await CanvasSignatureAsync(page), ahead);
    }

    // One eye of a flat 3D film, whole and in its own shape: compared with the same half of the frame drawn by a 2D canvas.
    [Theory]
    [InlineData("E2E-VR-FLAT-TB", "3D full top-bottom", 1, 2)]
    [InlineData("E2E-VR-FLAT-SBS", "3D full side-by-side", 2, 1)]
    public async Task Flat3D_DrawsOneEyeInItsOwnShape_CroppedOrNot_AndDoesNotLookAround(string code, string view, int across, int down)
    {
        var whole = await DrawPausedFrameAsync(code + "-1", "delete window.VideoFrame;", view);
        var cropped = await DrawPausedFrameAsync(code + "-2", "", view);
        Assert.Equal("HTMLVideoElement", whole.Source);
        Assert.Equal("VideoFrame", cropped.Source);
        AssertSameView(whole.Signature, cropped.Signature);

        var page = cropped.Page;
        var differences = await page.EvaluateAsync<double[]>("""
            ([across, down]) => {
                const video = document.querySelector('video.cleanup-video');
                const canvas = document.querySelector('.vr-viewer-canvas');
                const [w, h] = [video.videoWidth / across, video.videoHeight / down];
                const scale = Math.min(canvas.width / w, canvas.height / h);
                const pixels = (draw) => {
                    const copy = document.createElement('canvas');
                    [copy.width, copy.height] = [canvas.width, canvas.height];
                    const context = copy.getContext('2d', { willReadFrequently: true });
                    context.fillRect(0, 0, copy.width, copy.height);
                    draw(context);
                    return context.getImageData(0, 0, copy.width, copy.height).data;
                };
                const drawn = pixels(c => c.drawImage(canvas, 0, 0));
                const difference = (top) => {
                    const expected = pixels(c => c.drawImage(video, 0, top, w, h,
                        (canvas.width - w * scale) / 2, (canvas.height - h * scale) / 2, w * scale, h * scale));
                    return drawn.reduce((sum, value, i) => sum + Math.abs(value - expected[i]), 0) / drawn.length;
                };
                return [difference(0), difference(video.videoHeight - h)];
            }
            """, new[] { across, down });
        Assert.InRange(differences[0], 0, 3);
        // The clip's left and right eye are the same picture, so only top and bottom can be told apart.
        if (down == 2) Assert.True(differences[1] > differences[0] * 2, $"The other half must differ: {differences[0]} and {differences[1]}");

        var video = await page.Locator("video.cleanup-video").BoundingBoxAsync();
        var (x, y) = (video!.X + video.Width / 2, video.Y + video.Height / 3);
        await page.Mouse.MoveAsync(x, y);
        await page.Mouse.DownAsync();
        await page.Mouse.MoveAsync(x - 60, y + 20, new() { Steps = 8 });
        await page.EvaluateAsync("() => new Promise(done => requestAnimationFrame(() => requestAnimationFrame(done)))");
        Assert.Equal(cropped.Signature, await CanvasSignatureAsync(page));
        await page.Mouse.UpAsync();

        // Nor did the drag turn the view that a projection picked next starts from: straight ahead, as in a new viewer.
        // Without a view to drag it was a click, which plays the video: back to the one frame.
        await page.WaitForFunctionAsync("() => !document.querySelector('video.cleanup-video').paused");
        await page.EvaluateAsync("""
            async () => {
                const video = document.querySelector('video.cleanup-video');
                video.pause();
                await new Promise(done => { video.addEventListener('seeked', done, { once: true }); video.currentTime = 0.5; });
            }
            """);
        await page.EvaluateAsync("() => new Promise(done => requestAnimationFrame(() => requestAnimationFrame(done)))");
        await page.PickVrViewAsync("Equirectangular");
        await page.WaitForFunctionAsync("() => document.querySelector('.vr-viewer').dataset.projection === 'equirect'");
        await page.EvaluateAsync("() => new Promise(done => requestAnimationFrame(() => requestAnimationFrame(done)))");
        var next = await CanvasSignatureAsync(page);
        await page.PickVrViewAsync("Off");
        await page.PickVrViewAsync("Equirectangular");
        await WaitForCanvasPixelsAsync(page);
        AssertSameView(await CanvasSignatureAsync(page), next);
    }

    [Fact]
    public async Task AnotherProjection_RedrawsTheView()
    {
        var page = await OpenCleanupOnVrMovieAsync("E2E-VR-2");

        await page.PickVrViewAsync("Equirectangular");
        await WaitForCanvasPixelsAsync(page);
        var equirect = await CanvasSignatureAsync(page);

        await page.PickVrViewAsync("Fisheye");

        await WaitForChangedSignatureAsync(page, equirect);
    }

    [Fact]
    public async Task FullscreenButton_EntersAndExitsFullscreen_WithUnwarpedCanvasAndDrag()
    {
        var page = await OpenCleanupOnVrMovieAsync("E2E-VR-FS-1");

        await page.PickVrViewAsync("Equirectangular");
        await Expect(page.Locator(".vr-viewer-canvas")).ToBeVisibleAsync();
        await WaitForCanvasPixelsAsync(page);

        // Native controls fullscreen button is hidden via controlslist
        Assert.Equal("nofullscreen", await page.Locator("video.cleanup-video").GetAttributeAsync("controlslist"));

        // The scrub bar's button is the only fullscreen button: the viewer adds none of its own.
        Assert.Equal(0, await page.Locator(".vr-viewer button").CountAsync());
        var fsButton = page.Locator(".scrub-bar-fullscreen");
        await Expect(fsButton).ToBeVisibleAsync();
        await Expect(page.Locator(".scrub-bar-fs-icon-enter")).ToBeVisibleAsync();
        await Expect(page.Locator(".scrub-bar-fs-icon-exit")).ToBeHiddenAsync();

        // Click the fullscreen button to enter fullscreen on the player column.
        await fsButton.ClickAsync();

        await page.WaitForFunctionAsync("() => document.fullscreenElement?.classList.contains('cleanup-player-column')");
        await Expect(page.Locator(".scrub-bar-fs-icon-exit")).ToBeVisibleAsync();
        await Expect(page.Locator(".scrub-bar-fs-icon-enter")).ToBeHiddenAsync();

        // Canvas is visible and rendered at fullscreen dimensions
        await Expect(page.Locator(".vr-viewer-canvas")).ToBeVisibleAsync();
        await page.PickVrViewAsync("Fisheye");
        var canvasBox = await page.Locator(".vr-viewer-canvas").BoundingBoxAsync();
        var areaBox = await page.Locator(".video-player-area").BoundingBoxAsync();
        Assert.NotNull(canvasBox);
        Assert.NotNull(areaBox);
        Assert.Equal(areaBox.Width, canvasBox.Width);
        Assert.Equal(areaBox.Height, canvasBox.Height);

        // Canvas renders real pixels and dragging looks around
        await WaitForCanvasPixelsAsync(page);
        var before = await CanvasSignatureAsync(page);
        var videoBox = await page.Locator("video.cleanup-video").BoundingBoxAsync();
        var (x, y) = (videoBox!.X + videoBox.Width / 2, videoBox.Y + videoBox.Height / 3);
        await page.Mouse.MoveAsync(x, y);
        await page.Mouse.DownAsync();
        await page.Mouse.MoveAsync(x - 60, y + 20, new() { Steps = 8 });
        await page.Mouse.UpAsync();

        var changed = await WaitForChangedSignatureAsync(page, before);
        Assert.NotEqual(before, changed);

        // Click again to exit fullscreen
        await fsButton.ClickAsync();
        await page.WaitForFunctionAsync("() => document.fullscreenElement === null");
        await Expect(page.Locator(".scrub-bar-fs-icon-enter")).ToBeVisibleAsync();
        await Expect(page.Locator(".scrub-bar-fs-icon-exit")).ToBeHiddenAsync();
    }

    [Fact]
    public async Task DoubleClick_TogglesFullscreen()
    {
        var page = await OpenCleanupOnVrMovieAsync("E2E-VR-FS-2");

        await page.PickVrViewAsync("Equirectangular");
        await Expect(page.Locator(".vr-viewer-canvas")).ToBeVisibleAsync();
        await WaitForCanvasPixelsAsync(page);

        var video = page.Locator("video.cleanup-video");
        var videoBox = await video.BoundingBoxAsync();
        var (x, y) = (videoBox!.X + videoBox.Width / 2, videoBox.Y + videoBox.Height / 3);

        // Double click outside the bottom controls strip enters fullscreen
        await page.Mouse.DblClickAsync(x, y);
        await page.WaitForFunctionAsync("() => document.fullscreenElement?.classList.contains('cleanup-player-column')");

        // Double click again exits fullscreen
        await page.Mouse.DblClickAsync(x, y);
        await page.WaitForFunctionAsync("() => document.fullscreenElement === null");
    }

    [Fact]
    public async Task VideoDirectFullscreen_Fallback_ResetsObjectPosition()
    {
        var page = await OpenCleanupOnVrMovieAsync("E2E-VR-FS-3");

        await page.PickVrViewAsync("Equirectangular");
        await Expect(page.Locator(".vr-viewer-canvas")).ToBeVisibleAsync();
        await WaitForCanvasPixelsAsync(page);

        // When not in fullscreen, the video's picture is pushed offscreen to -100000px
        var posBefore = await page.EvaluateAsync<string>("() => window.getComputedStyle(document.querySelector('video.cleanup-video')).objectPosition");
        Assert.Contains("-100000px", posBefore);

        // If the video element itself enters fullscreen (e.g. Firefox fallback), the fullscreen CSS rule resets it
        var posInFs = await page.EvaluateAsync<string>(@"async () => {
            const video = document.querySelector('video.cleanup-video');
            // Directly call native requestFullscreen on the prototype to test CSS pseudo-class fallback
            await HTMLVideoElement.prototype.requestFullscreen.call(video);
            return window.getComputedStyle(video).objectPosition;
        }");

        Assert.Equal("50% 50%", posInFs);
    }

    [Fact]
    public async Task FullscreenVideo_HidesNativeTimelineAndFullscreenButton()
    {
        var page = await OpenCleanupOnVrMovieAsync("E2E-VR-FS-4");

        var result = await page.EvaluateAsync<bool[]>(@"async () => {
            const video = document.querySelector('video.cleanup-video');
            video.classList.add('video-player-scrub');

            let hidesTimeline = false;
            let hidesFsBtn = false;
            for (const sheet of document.styleSheets) {
                try {
                    for (const rule of sheet.cssRules) {
                        if (rule.selectorText && rule.selectorText.includes('.video-player-scrub') && rule.selectorText.includes('webkit-media-controls-timeline')) {
                            if (rule.style.display.includes('none')) hidesTimeline = true;
                        }
                        if (rule.selectorText && rule.selectorText.includes('.video-player-scrub') && rule.selectorText.includes('webkit-media-controls-fullscreen-button')) {
                            if (rule.style.display.includes('none')) hidesFsBtn = true;
                        }
                    }
                } catch (e) {}
            }

            return [hidesTimeline, hidesFsBtn];
        }");

        Assert.True(result[0], "Timeline should be hidden on video-player-scrub");
        Assert.True(result[1], "Native fullscreen button should be hidden on video-player-scrub");
    }

    [Fact]
    public async Task FullscreenVideo_WhenScrubBarPresent_FullscreenButtonTogglesContainer()
    {
        var page = await OpenCleanupOnVrMovieAsync("E2E-VR-FS-5");

        var fsClass = await page.EvaluateAsync<string>(@"async () => {
            const video = document.querySelector('video.cleanup-video');
            const container = video.closest('.cleanup-player-column');
            await container.requestFullscreen();
            const el = document.fullscreenElement;
            await document.exitFullscreen();
            return el?.className ?? 'none';
        }");

        Assert.Contains("cleanup-player-column", fsClass);
    }

    // The bar sits on the card here, which is near-white in the light theme; fullscreen puts it on black.
    [Theory]
    [InlineData("light")]
    [InlineData("dark")]
    public async Task ScrubBarControls_HaveEnoughContrast_OnTheCardAndInFullscreen(string theme)
    {
        var page = await OpenCleanupOnVrMovieAsync("E2E-VR-CONTRAST-" + theme);
        await page.EvaluateAsync("theme => window.lsTheme.set(theme)", theme);
        await Expect(page.Locator(".scrub-bar-clock")).ToBeVisibleAsync();

        await page.WaitForFunctionAsync(ReadableScript);
        await page.Locator(".scrub-bar-fullscreen").ClickAsync();
        await Expect(page.Locator(".scrub-bar-is-fullscreen")).ToBeVisibleAsync();
        await page.WaitForFunctionAsync(ReadableScript);
    }

    // WCAG AA against the nearest opaque background: 4.5:1 for the clock's text, 3:1 for the icons. Waited for, as
    // the colors change with a transition.
    private const string ReadableScript = """
        () => {
            const rgba = (s) => s.match(/[\d.]+/g).map(Number);
            const luminance = (c) => {
                const [r, g, b] = c.map(v => v / 255).map(v => v <= 0.04045 ? v / 12.92 : ((v + 0.055) / 1.055) ** 2.4);
                return 0.2126 * r + 0.7152 * g + 0.0722 * b;
            };
            const contrast = (el) => {
                let host = el;
                while ((rgba(getComputedStyle(host).backgroundColor)[3] ?? 1) < 1) host = host.parentElement;
                const [a, b] = [getComputedStyle(el).color, getComputedStyle(host).backgroundColor].map(s => luminance(rgba(s).slice(0, 3)));
                return (Math.max(a, b) + 0.05) / (Math.min(a, b) + 0.05);
            };
            return contrast(document.querySelector('.scrub-bar-clock')) >= 4.5
                && ['play', 'mute', 'fullscreen'].every(n => contrast(document.querySelector('.scrub-bar-' + n)) >= 3);
        }
        """;

    /// <summary>Seeds a movie linked to its own actor and opens Cleanup scoped to
    /// that actor, so the queue holds exactly this movie. Skipping through the unscoped queue
    /// instead meant one SignalR round trip per Got movie other tests left in the shared fixture
    /// DB (hundreds), which made each test here take up to a minute. A
    /// movie with a local file autoplays on load, so the video is already in the page.</summary>
    private async Task<IPage> OpenCleanupOnVrMovieAsync(string code)
    {
        var dbFactory = fixture.App.Services.GetRequiredService<IDbContextFactory<AppDbContext>>();
        var actor = await DbSeeding.SeedActorAsync(dbFactory, "Vrtest " + code);
        var movie = await DbSeeding.SeedMovieAsync(dbFactory, code, MovieStatus.Got);
        await using (var db = await dbFactory.CreateDbContextAsync())
        {
            db.MovieActors.Add(new MovieActor { MovieId = movie.Id, ActorId = actor.Id });
            await db.SaveChangesAsync();
        }
        await DbSeeding.SeedPlayableVideoAsync(fixture.App.Services, dbFactory, movie);
        // A VR format the viewer doesn't open by itself, so each test starts it from the menu.
        await using (var db = await dbFactory.CreateDbContextAsync())
        {
            await db.Movies.Where(m => m.Id == movie.Id).ExecuteUpdateAsync(u => u.SetProperty(m => m.VrType, VrFormat.Vr));
        }
        fixture.App.Services.GetRequiredService<IMovieCleanupSessionTracker>().ClearSession();

        var page = await fixture.NewPageAsync();
        await page.GotoInteractiveAsync($"/movies/cleanup?actorId={actor.Id}");

        await Expect(page.Locator(".cleanup-eligible-pill")).ToHaveTextAsync("1 eligible");
        await Expect(page.Locator(".cleanup-code")).ToHaveTextAsync(code);

        await Expect(page.Locator("video.cleanup-video")).ToBeVisibleAsync();
        await WaitForVideoDataAsync(page);
        return page;
    }

    private static Task WaitForVideoDataAsync(IPage page) =>
        page.WaitForFunctionAsync("() => { const v = document.querySelector('video.cleanup-video'); return v && v.readyState >= 2 && !v.error; }");

    // Samples the unwarped canvas through a 2D canvas: unlike gl.readPixels via getContext('webgl'),
    // drawImage never creates a WebGL context, so polling before the viewer's async init has run
    // can't steal the canvas's context (which would ignore the viewer's context options). The viewer
    // keeps its last frame readable (preserveDrawingBuffer), so this works between redraws.
    private const string SignatureScript = """
        () => {
            const c = document.querySelector('.vr-viewer-canvas');
            if (!c || c.width === 0) return null;
            const copy = document.createElement('canvas');
            copy.width = c.width;
            copy.height = c.height;
            const ctx = copy.getContext('2d', { willReadFrequently: true });
            ctx.drawImage(c, 0, 0);
            let sig = '';
            for (let i = 1; i < 12; i++) {
                for (const fy of [0.3, 0.5, 0.7]) {
                    const d = ctx.getImageData(Math.floor(c.width * i / 12), Math.floor(c.height * fy), 1, 1).data;
                    sig += d[0] + ',' + d[1] + ',' + d[2] + ';';
                }
            }
            return sig;
        }
        """;

    private static async Task<string> CanvasSignatureAsync(IPage page) =>
        await page.EvaluateAsync<string>(SignatureScript);

    private static Task WaitForCanvasPixelsAsync(IPage page) =>
        page.WaitForFunctionAsync($"() => {{ const s = ({SignatureScript})(); return s !== null && s.split(';').some(p => p && p.split(',').some(n => Number(n) > 30)); }}");

    private static async Task<string> WaitForChangedSignatureAsync(IPage page, string previous)
    {
        var handle = await page.WaitForFunctionAsync(
            $"() => {{ const s = ({SignatureScript})(); return s !== null && s !== {System.Text.Json.JsonSerializer.Serialize(previous)} ? s : false; }}");
        return await handle.JsonValueAsync<string>();
    }
}
