using Javbuddy.E2ETests.Fixtures;
using Javbuddy.E2ETests.Support;
using Javbuddy.Models;
using Javbuddy.Services.Infrastructure;
using Javbuddy.Services.QBittorrent;
using Javbuddy.Services.Scenes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Playwright;
using SkiaSharp;
using static Microsoft.Playwright.Assertions;

namespace Javbuddy.E2ETests.Flows;

/// <summary>Phone layouts and touch input, in a real touch-enabled phone viewport: what bUnit can't render (CSS
/// isolation, media and container queries) or drive (touch gestures, the player's idle chrome).</summary>
[Collection(E2ECollection.Name)]
public class MobileFlowTests(E2EFixture fixture)
{
    private static Task<float> WidthAsync(IPage page, string selector) =>
        page.EvaluateAsync<float>($"() => document.querySelector('{selector}').getBoundingClientRect().width");

    private static Task<float> LeftAsync(IPage page, string selector) =>
        page.EvaluateAsync<float>($"() => document.querySelector('{selector}').getBoundingClientRect().left");

    [Fact]
    public async Task MovieDetail_OnAPhone_ShowsItsDetails_BelowTheCoverInPortraitAndBesideItInLandscape()
    {
        var movie = await DbSeeding.SeedMovieAsync(fixture.DbFactory, "E2E-MOBILE-DETAIL-1");

        // Portrait: one column, the details as wide as the cover, below it.
        var page = await fixture.NewPhonePageAsync(390, 844);
        await page.GotoInteractiveAsync($"/movies/{movie.Code}");
        await Expect(page.Locator(".movie-detail-title")).ToBeVisibleAsync();
        Assert.True(await WidthAsync(page, ".movie-detail-main") > 250, "The details should get the page's width in portrait.");
        Assert.Equal(await LeftAsync(page, ".movie-detail-sidebar"), await LeftAsync(page, ".movie-detail-main"));

        // Landscape: the sidebar menu is back, and the cover shrinks so the details stay beside it.
        page = await fixture.NewPhonePageAsync(667, 375);
        await page.GotoInteractiveAsync($"/movies/{movie.Code}");
        Assert.True(await WidthAsync(page, ".movie-detail-main") > 150, "The details shouldn't be squeezed out beside the cover in landscape.");
        Assert.True(await LeftAsync(page, ".movie-detail-main") > await LeftAsync(page, ".movie-detail-sidebar") + 100, "The details should sit beside the cover.");
        Assert.Equal(667, await page.EvaluateAsync<int>("() => document.documentElement.scrollWidth"));
    }

    [Fact]
    public async Task CropDialogs_OnAPhone_ShowTheImageAtFullWidth_WithTheCropBoxInside()
    {
        fixture.ResetFakes();
        var movie = await DbSeeding.SeedMovieAsync(fixture.DbFactory, "E2E-MOBILE-CROP-1", MovieStatus.Missing);
        await using (var db = await fixture.DbFactory.CreateDbContextAsync())
        {
            db.Actors.Add(new Actor { FirstName = "Phone", LastName = "Cropper" });
            await db.SaveChangesAsync();
        }
        using var bmp = new SKBitmap(800, 538);
        using (var canvas = new SKCanvas(bmp)) canvas.Clear(SKColors.SteelBlue);
        using var image = SKImage.FromBitmap(bmp);
        var upload = new FilePayload { Name = "cover.png", MimeType = "image/png", Buffer = image.Encode(SKEncodedImageFormat.Png, 100).ToArray() };

        // Crop Cover.
        var page = await fixture.NewPhonePageAsync();
        await page.GotoInteractiveAsync($"/movies/{movie.Code}");
        await page.GetByRole(AriaRole.Button, new() { Name = "Tools" }).ClickAsync();
        await page.GetByRole(AriaRole.Menuitem, new() { Name = "Crop Cover" }).ClickAsync();
        var modal = page.Locator(".modal-shell-panel");
        await modal.GetByRole(AriaRole.Button, new() { Name = "Upload" }).ClickAsync();
        await modal.Locator("input[type='file']").SetInputFilesAsync(upload);
        await AssertCropperFillsTheDialogAsync(page);

        // Change Portrait.
        page = await fixture.NewPhonePageAsync();
        await page.GotoInteractiveAsync($"/actors/{Uri.EscapeDataString("Cropper Phone")}");
        await page.Locator(".actor-hero-avatar").ClickAsync();
        await page.Locator(".modal-shell-panel input[type='file']").SetInputFilesAsync(upload);
        await AssertCropperFillsTheDialogAsync(page);
    }

    private static async Task AssertCropperFillsTheDialogAsync(IPage page)
    {
        await Expect(page.Locator(".cropper-viewport[data-ready] .cropper-crop-box")).ToBeVisibleAsync();
        var viewport = (await page.Locator(".cropper-viewport").BoundingBoxAsync())!;
        var box = (await page.Locator(".cropper-crop-box").BoundingBoxAsync())!;
        Assert.True(viewport.Width > 280, $"The cropper should fill the dialog's width, but is {viewport.Width}px wide.");
        Assert.True(box.X >= viewport.X - 1 && box.X + box.Width <= viewport.X + viewport.Width + 1, "The crop box should sit inside the visible cropper.");
    }

    [Fact]
    public async Task PhoneMenu_OpensUnderTheHeader_WhenScrolledDown_WithItsLabels_EvenWithTheSidebarCollapsed()
    {
        var page = await fixture.NewPhonePageAsync();
        await page.GotoInteractiveAsync("/system/status");
        // The collapsed, icons-only sidebar is a desktop preference; the phone menu has room for the labels.
        await page.EvaluateAsync("() => document.documentElement.setAttribute('data-sidebar-collapsed', 'true')");
        await page.EvaluateAsync("() => window.scrollTo(0, 600)");
        await page.WaitForFunctionAsync("() => window.scrollY > 0");

        await page.Locator(".navbar-toggler").ClickAsync();

        var menu = page.Locator(".nav-scrollable");
        await Expect(menu).ToBeVisibleAsync();
        var header = (await page.Locator(".app-header").BoundingBoxAsync())!;
        var box = (await menu.BoundingBoxAsync())!;
        Assert.InRange(box.Y, header.Y + header.Height - 1, header.Y + header.Height + 1);
        await Expect(page.Locator(".nav-label", new() { HasText = "Movies" }).First).ToBeVisibleAsync();
    }

    [Fact]
    public async Task DatabaseMaintenanceNotice_OnAPhone_LeavesAMenuDockedAtTheBottomReadable()
    {
        await DbSeeding.SeedMovieAsync(fixture.DbFactory, "E2E-MOBILE-VACUUM-1");
        var page = await fixture.NewPhonePageAsync(360, 740);
        await page.GotoInteractiveAsync("/");
        var notice = page.Locator(".database-maintenance-notice");
        await Expect(notice).ToHaveCountAsync(0);

        using (await fixture.App.Services.GetRequiredService<DatabaseMaintenanceGate>().EnterExclusiveAsync().WaitAsync(TimeSpan.FromSeconds(30)))
        {
            await Expect(notice).ToBeVisibleAsync();
            await page.GetByRole(AriaRole.Button, new() { Name = "Sort" }).First.ClickAsync();
            var menu = page.Locator(".sort-dropdown-menu");
            await Expect(menu).ToBeVisibleAsync();

            var menuBox = (await menu.BoundingBoxAsync())!;
            var noticeBox = (await notice.BoundingBoxAsync())!;
            Assert.True(menuBox.Y + menuBox.Height <= noticeBox.Y, $"The menu ends at {menuBox.Y + menuBox.Height}px, under the notice at {noticeBox.Y}px.");
        }

        await Expect(notice).ToHaveCountAsync(0);
    }

    [Fact]
    public async Task StackedTables_OnAPhone_NameTheValuesTheirHiddenHeaderExplained()
    {
        await DbSeeding.SeedMovieAsync(fixture.DbFactory, "E2E-MOBILE-LABEL-1", MovieStatus.Missing);
        var page = await fixture.NewPhonePageAsync();
        await page.GotoInteractiveAsync("/missing");

        var date = page.Locator(".missing-row-item [data-label='Release Date']").First;
        await Expect(date).ToBeVisibleAsync();
        Assert.NotEqual("none", await date.EvaluateAsync<string>("e => getComputedStyle(e, '::before').content"));
    }

    [Theory]
    [InlineData("/missing", ".missing-sortable", ".missing-header > span:first-child", "▼", "▲")]
    [InlineData("/activity/torrents", ".activity-header .activity-sort-btn", ".activity-header > span:last-child", "Name", "Name ▲")]
    public async Task StackedTables_OnAPhone_KeepTheirSortControls(string url, string sortControl, string otherColumn, string before, string after)
    {
        fixture.ResetFakes();
        fixture.FakeQBittorrent.Torrents.Add(new QBittorrentTorrentDto { Hash = "e2e-mobile-sort", Name = "E2E-MOBILE-SORT", State = "downloading" });
        await DbSeeding.SeedMovieAsync(fixture.DbFactory, "E2E-MOBILE-SORT-" + url.Length, MovieStatus.Missing);
        var page = await fixture.NewPhonePageAsync();
        await page.GotoInteractiveAsync(url);

        await Expect(page.Locator(sortControl).First).ToBeVisibleAsync();
        await Expect(page.Locator(otherColumn)).ToBeHiddenAsync();
        var control = page.Locator(sortControl).First;
        await Expect(control).ToContainTextAsync(before);
        await control.TapAsync();
        await Expect(control).ToContainTextAsync(after, new() { UseInnerText = true });
    }

    [Fact]
    public async Task Queue_OnAPhone_CanSelectEveryRow()
    {
        fixture.ResetFakes();
        const string hash = "e2e-mobile-select";
        fixture.FakeQBittorrent.Torrents.Add(new QBittorrentTorrentDto { Hash = hash, Name = "E2E-MOBILE-SELECT", State = "downloading", Tags = "E2E-MOBILE-SELECT" });
        var movie = await DbSeeding.SeedMovieAsync(fixture.DbFactory, "E2E-MOBILE-SELECT");
        await DbSeeding.SeedTorrentDownloadAsync(fixture.DbFactory, movie, hash: hash);
        var page = await fixture.NewPhonePageAsync();
        await page.GotoInteractiveAsync("/activity/queue");

        await page.GetByRole(AriaRole.Checkbox, new() { Name = "Select all: Not ready yet" }).TapAsync();

        await Expect(page.Locator(".queue-group-notready .queue-row input[type=checkbox]:not(:checked)")).ToHaveCountAsync(0);
        await Expect(page.GetByRole(AriaRole.Button, new() { NameRegex = new("Remove .*selected") })).ToBeEnabledAsync();
    }

    [Fact]
    public async Task Dialog_OnAPhone_KeepsItsCloseButtonOnScreen_WithAnUnbrokenTitle()
    {
        var movie = await DbSeeding.SeedMovieAsync(fixture.DbFactory, "E2E-MOBILE-TITLE-1", MovieStatus.Missing, "E2E-MOBILE-TITLE-1_1080p_h265_remastered_edition");
        var page = await fixture.NewPhonePageAsync(360, 740);
        await page.GotoInteractiveAsync($"/movies/{movie.Code}");
        await page.GetByRole(AriaRole.Button, new() { Name = "Tools" }).ClickAsync();
        await page.GetByRole(AriaRole.Menuitem, new() { Name = "Crop Cover" }).ClickAsync();

        var panel = (await page.Locator(".modal-shell-panel").BoundingBoxAsync())!;
        var close = (await page.Locator(".modal-shell-close-btn").BoundingBoxAsync())!;
        Assert.True(close.X + close.Width <= panel.X + panel.Width, $"Close ends at {close.X + close.Width}px, outside the dialog ending at {panel.X + panel.Width}px.");
    }

    [Theory]
    [InlineData(390)]
    [InlineData(667)]
    [InlineData(932)]
    public async Task SystemStatus_OnAPhone_DoesNotScrollSideways(int width)
    {
        var page = await fixture.NewPhonePageAsync(width, 390);
        await page.GotoInteractiveAsync("/system/status");
        await Expect(page.Locator(".disk-space-row:not(.disk-space-header)").First).ToBeVisibleAsync();

        Assert.Equal(width, await page.EvaluateAsync<int>("() => document.documentElement.scrollWidth"));

        await page.GetByText("Claude Code setup").ClickAsync();
        await Expect(page.Locator(".api-access-panel")).ToBeVisibleAsync();
        Assert.Equal(width, await page.EvaluateAsync<int>("() => document.documentElement.scrollWidth"));
    }

    [Fact]
    public async Task ActorsTable_OnAPhone_ScrollsInItsOwnArea_AndStillLoadsMoreRows()
    {
        // Removed again below: this many would push other tests' actors out of the Actors page's first window.
        var seeded = new List<int>();
        try
        {
            for (var i = 0; i < 150; i++)
            {
                seeded.Add((await DbSeeding.SeedActorAsync(fixture.DbFactory, $"Mobiletable{i:000} Actor")).Id);
            }
            var page = await fixture.NewPhonePageAsync(360, 740);
            await page.GotoInteractiveAsync("/actors");
            await page.GetByRole(AriaRole.Button, new() { Name = "Table", Exact = true }).ClickAsync();
            await Expect(page.Locator(".actor-table-header")).ToBeVisibleAsync();

            Assert.Equal(360, await page.EvaluateAsync<int>("() => document.documentElement.scrollWidth"));
            // The columns past the screen are reached by scrolling the table, where each row, with its divider, is as
            // wide as the header.
            Assert.True(await page.EvaluateAsync<bool>("() => { const box = document.querySelector('.actor-table-scroll'); box.scrollLeft = 10000; return box.scrollLeft > 0; }"));
            Assert.Equal(await WidthAsync(page, ".actor-table-header"), await WidthAsync(page, ".actor-grid .actor-row"));
            Assert.True(await page.EvaluateAsync<bool>("() => document.querySelector('.actor-table-scroll').scrollWidth <= Math.ceil(document.querySelector('.actor-table-header').getBoundingClientRect().width) + 1"), "No cell should spill past the width the rows share.");

            // The windowed grid still follows the page's scroll from inside the box.
            var first = await page.Locator(".actor-grid .actor-row .actor-name-text").First.InnerTextAsync();
            await page.EvaluateAsync("() => window.scrollTo(0, document.documentElement.scrollHeight)");
            await Expect(page.Locator(".actor-grid .actor-row .actor-name-text").First).Not.ToHaveTextAsync(first);
        }
        finally
        {
            await using var db = await fixture.DbFactory.CreateDbContextAsync();
            await db.Actors.Where(a => seeded.Contains(a.Id)).ExecuteDeleteAsync();
        }
    }

    [Theory]
    [InlineData(641)]
    [InlineData(667)]
    public async Task Tags_OnANarrowWindow_DoesNotScrollSideways(int width)
    {
        var page = await fixture.NewPhonePageAsync(width, 375);
        await page.GotoInteractiveAsync("/movies/tags");
        await Expect(page.GetByRole(AriaRole.Button, new() { Name = "Run Library Discovery" })).ToBeVisibleAsync();

        Assert.Equal(width, await page.EvaluateAsync<int>("() => document.documentElement.scrollWidth"));
    }

    [Theory]
    [InlineData(320)]
    [InlineData(360)]
    public async Task PhotoViewer_OnAPhone_KeepsItsCounterOnOneLine_AndCloseOnScreen(int width)
    {
        var actor = await DbSeeding.SeedActorAsync(fixture.DbFactory, $"Mobileviewer{width}");
        await DbSeeding.SeedActorPhotosAsync(fixture.DbFactory, actor.Id, 120, [(Guid.NewGuid(), 0.7)]);
        var page = await fixture.NewPhonePageAsync(width, 740);
        await page.GotoInteractiveAsync($"/actors/{Uri.EscapeDataString(actor.FirstName)}");
        await page.Locator(".actor-photo-tile").First.ClickAsync();

        var index = page.Locator(".gallery-index");
        await Expect(index).ToHaveTextAsync("1 / 120");
        Assert.True((await index.BoundingBoxAsync())!.Height < 30, "The counter should be one line.");
        var close = (await page.GetByRole(AriaRole.Button, new() { Name = "Close", Exact = true }).BoundingBoxAsync())!;
        Assert.True(close.X + close.Width <= width, $"Close ends at {close.X + close.Width}px on a {width}px screen.");
    }

    /// <summary>Whether a tap <paramref name="above"/> pixels above the element's top edge still lands on it.</summary>
    private static Task<bool> TakesTapsAboveAsync(ILocator element, int above) => element.EvaluateAsync<bool>(
        "(e, above) => { e.scrollIntoView({ block: 'center' }); const b = e.getBoundingClientRect(); return e.contains(document.elementFromPoint(b.left + b.width / 2, b.top - above)); }", above);

    [Fact]
    public async Task SmallControls_OnATouchScreen_TakeTapsInALargerArea()
    {
        fixture.ResetFakes();
        const string hash = "e2e-mobile-tap";
        fixture.FakeQBittorrent.Torrents.Add(new QBittorrentTorrentDto { Hash = hash, Name = "E2E-MOBILE-TAP", State = "downloading", Tags = "E2E-MOBILE-TAP" });
        var movie = await DbSeeding.SeedMovieAsync(fixture.DbFactory, "E2EMOBILE-TAP1");
        await DbSeeding.SeedTorrentDownloadAsync(fixture.DbFactory, movie, hash: hash);
        await using (var db = await fixture.DbFactory.CreateDbContextAsync())
        {
            (await db.Movies.FindAsync(movie.Id))!.MediaDurationSeconds = 3;
            await db.SaveChangesAsync();
        }
        await DbSeeding.SeedPlayableVideoAsync(fixture.App.Services, fixture.DbFactory, movie);
        using (var scope = fixture.App.Services.CreateScope())
        {
            await scope.ServiceProvider.GetRequiredService<IMovieHighlightService>().AddHighlightAsync(movie.Id, 0.5, 2.5, "Tap target");
        }

        var page = await fixture.NewPhonePageAsync();
        await page.GotoInteractiveAsync("/activity/queue");
        var checkbox = page.Locator(".queue-row input[type=checkbox]").First;
        var box = (await checkbox.BoundingBoxAsync())!;
        await page.Touchscreen.TapAsync(box.X + box.Width / 2, box.Y - 6);
        await Expect(checkbox).ToBeCheckedAsync();

        await page.GotoInteractiveAsync($"/movies/{movie.Code}");
        Assert.True(await TakesTapsAboveAsync(page.Locator(".movie-detail-code-prefix"), 2));
        Assert.True(await TakesTapsAboveAsync(page.Locator(".movie-scenes-fav-btn").First, 3));
        Assert.True(await TakesTapsAboveAsync(page.Locator(".movie-scenes-timeline-pin").First, 2));
    }

    [Fact]
    public async Task SystemStatus_InA1024pxWindowWithAScrollbar_KeepsItsFiveColumns()
    {
        // Headless Chromium draws no scrollbar, so 17px are taken off the window for one.
        var page = await fixture.NewPageAsync(new BrowserNewContextOptions { ViewportSize = new ViewportSize { Width = 1007, Height = 768 } });
        await page.GotoInteractiveAsync("/system/status");
        var row = page.Locator(".disk-space-row:not(.disk-space-header)").First;
        await Expect(row).ToBeVisibleAsync();

        Assert.Equal(5, await row.EvaluateAsync<int>("e => getComputedStyle(e).gridTemplateColumns.split(' ').length"));
    }

    [Fact]
    public async Task PhotoViewer_OnAPhone_CutsALongActorNameShort_AndKeepsCounterAndCloseOnScreen()
    {
        var actor = await DbSeeding.SeedActorAsync(fixture.DbFactory, "Mobileviewerwithaveryveryverylongname");
        await DbSeeding.SeedActorPhotosAsync(fixture.DbFactory, actor.Id, 120, [(Guid.NewGuid(), 0.7)]);
        var page = await fixture.NewPhonePageAsync(320, 640);
        await page.GotoInteractiveAsync("/actors/photos");
        await page.FilterActorPhotosAsync(actor.FirstName);
        await page.GetByRole(AriaRole.Img, new() { Name = actor.FirstName }).First.ClickAsync();

        var counter = page.Locator(".gallery-index");
        await Expect(counter).ToBeVisibleAsync();
        var index = (await counter.BoundingBoxAsync())!;
        var close = (await page.GetByRole(AriaRole.Button, new() { Name = "Close", Exact = true }).BoundingBoxAsync())!;
        Assert.True(index.X + index.Width <= close.X, $"The counter ends at {index.X + index.Width}px, past Close at {close.X}px.");
        Assert.True(close.X + close.Width <= 320, $"Close ends at {close.X + close.Width}px on a 320px screen.");
    }


    private async Task<IPage> OpenLoopingClipOnAPhoneAsync(string code)
    {
        var movie = await DbSeeding.SeedMovieAsync(fixture.DbFactory, code, MovieStatus.Got);
        await using (var db = await fixture.DbFactory.CreateDbContextAsync())
        {
            var m = (await db.Movies.FindAsync(movie.Id))!;
            m.MediaDurationSeconds = 3;
            await db.SaveChangesAsync();
            await DbSeeding.SeedPlayableVideoAsync(fixture.App.Services, fixture.DbFactory, m);
        }
        using (var scope = fixture.App.Services.CreateScope())
        {
            await scope.ServiceProvider.GetRequiredService<IMovieHighlightService>().AddHighlightAsync(movie.Id, 0.5, 2.5, code);
        }

        var page = await fixture.NewPhonePageAsync();
        await page.GotoInteractiveAsync("/movies/scenes?view=highlights");
        // Loop on, so the 2 s clip doesn't close itself under the assertions.
        await page.EvaluateAsync("() => localStorage.setItem('javbuddy-clip-loop', '1')");
        // A tap, as on a phone: a mouse click would leave the pointer hovering where the player's controls
        // open, which (rightly, for a mouse) keeps them on screen.
        await page.Locator(".scene-wall-card-highlight", new() { HasText = code }).TapAsync();
        await page.WaitForFunctionAsync("() => { const v = document.querySelector('video.video-player-video'); return v && v.readyState >= 2 && !v.error; }");
        // The controls' module is running (it fills the time readout), so it won't start the clip again later.
        await Expect(page.Locator(".clip-controls-time")).Not.ToBeEmptyAsync();
        return page;
    }

    [Fact]
    public async Task ClipPlayer_DraggingAFingerAlongTheTrack_PreviewsAndSeeksThere_WithoutStartingPlayback()
    {
        var page = await OpenLoopingClipOnAPhoneAsync("E2E-MOBILE-SCRUB-1");
        await page.EvaluateAsync("() => document.querySelector('video.video-player-video').pause()");
        await page.EvaluateAsync("() => { const v = document.querySelector('video.video-player-video'); v.currentTime = 0.6; }");
        await page.WaitForFunctionAsync("() => !document.querySelector('video.video-player-video').seeking");

        var track = (await page.Locator(".clip-controls-track-wrap").BoundingBoxAsync())!;
        var y = track.Y + track.Height / 2;
        var from = track.X + track.Width * 0.1f;
        var to = track.X + track.Width * 0.9f;
        var cdp = await page.Context.NewCDPSessionAsync(page);
        await cdp.SendAsync("Input.dispatchTouchEvent", new Dictionary<string, object>
        {
            ["type"] = "touchStart",
            ["touchPoints"] = new[] { new Dictionary<string, object> { ["x"] = from, ["y"] = y } },
        });
        for (var i = 1; i <= 10; i++)
        {
            await cdp.SendAsync("Input.dispatchTouchEvent", new Dictionary<string, object>
            {
                ["type"] = "touchMove",
                ["touchPoints"] = new[] { new Dictionary<string, object> { ["x"] = from + (to - from) * i / 10, ["y"] = y } },
            });
        }

        // The preview follows the finger; the video doesn't move until it's let go.
        await Expect(page.Locator(".clip-controls-preview-visible")).ToBeVisibleAsync();
        Assert.True(await page.EvaluateAsync<double>("() => document.querySelector('video.video-player-video').currentTime") < 1);

        await cdp.SendAsync("Input.dispatchTouchEvent", new Dictionary<string, object>
        {
            ["type"] = "touchEnd",
            ["touchPoints"] = Array.Empty<object>(),
        });

        // 90% of the 0.5 → 2.5 s clip: 2.3 s into the video, still paused.
        await page.WaitForFunctionAsync("() => document.querySelector('video.video-player-video').currentTime > 2");
        Assert.True(await page.EvaluateAsync<bool>("() => document.querySelector('video.video-player-video').paused"));
        await Expect(page.Locator(".clip-controls-preview-visible")).ToHaveCountAsync(0);
    }

    [Fact]
    public async Task ClipPlayer_ATapOnTheVideo_WhileItsControlsAreHidden_OnlyBringsThemBack()
    {
        var page = await OpenLoopingClipOnAPhoneAsync("E2E-MOBILE-REVEAL-1");
        // A quarter speed, so the 2 s clip plays 8 s before it loops: a loop's seek restarts the idle timer.
        await page.EvaluateAsync("() => { document.querySelector('video.video-player-video').playbackRate = 0.25; }");
        var panel = page.Locator(".video-player-modal-panel");
        // Idle-hidden after 3 s of playing untouched.
        await Expect(panel).ToHaveClassAsync(new System.Text.RegularExpressions.Regex("player-idle"), new() { Timeout = 10_000 });

        var video = (await page.Locator("video.video-player-video").BoundingBoxAsync())!;
        await page.Touchscreen.TapAsync(video.X + video.Width / 2, video.Y + video.Height / 3);

        await Expect(panel).Not.ToHaveClassAsync(new System.Text.RegularExpressions.Regex("player-idle"));
        Assert.False(await page.EvaluateAsync<bool>("() => document.querySelector('video.video-player-video').paused"));
    }
}
