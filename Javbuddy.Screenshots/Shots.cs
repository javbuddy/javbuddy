using System.Text.RegularExpressions;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace Javbuddy.Screenshots;

/// <summary>The pictures of docs/screenshots.md, in its order.</summary>
internal sealed class Shots(ScreenshotBrowser browser, DemoSeeder seeder, DemoServices services, string address, string workFolder)
{
    private const string Movie = "/movies/" + DemoData.Featured;

    public async Task TakeAsync()
    {
        await browser.TakeAsync("movies", "/");
        await TakeFiltersAsync();
        await browser.TakeAsync("r18dev-search", "/", async page =>
        {
            await page.GetByRole(AriaRole.Button, new() { Name = "All releases (r18.dev)" }).ClickAsync();
            await page.GetByPlaceholder(new Regex("code or title", RegexOptions.IgnoreCase)).FillAsync("PCRN");
            await page.WaitForTimeoutAsync(1500);
            return null;
        });

        await browser.TakeAsync("movie-detail-full", Movie, whole: true);
        await TakeTimelineAsync();
        await browser.TakeAsync("scene-editor", Movie, async page =>
        {
            await page.GetByRole(AriaRole.Button, new() { Name = "Edit scenes" }).ClickAsync();
            await ShowFrameAsync(page, 1872);
            return null;
        }, oneTheme: true);
        await browser.TakeAsync("scene-removal", $"/movies/{DemoData.SceneRemoval}", async page =>
        {
            await ToolAsync(page, "Remove scenes…");
            var dialog = page.Locator(".modal-shell-panel");
            await dialog.GetByRole(AriaRole.Button, new() { Name = "Keep only" }).ClickAsync();
            await dialog.Locator(".scene-removal-keep-menu").GetByText(new Regex("Mizuno")).ClickAsync();
            await page.Keyboard.PressAsync("Escape");
            await Expect(dialog.Locator(".dropdown-backdrop")).ToBeHiddenAsync();
            await dialog.Locator(".scene-removal-segment-removed").HoverAsync();
            return null;
        });
        await browser.TakeAsync("vr-player", $"/movies/{DemoData.Vr}", async page =>
        {
            await page.GetByRole(AriaRole.Button, new() { Name = "Play", Exact = true }).First.ClickAsync();
            await ShowFrameAsync(page, 1500);
            return null;
        }, oneTheme: true);
        await browser.TakeAsync("image-viewer", Movie, async page =>
        {
            await page.Locator(".fanart-thumb-btn").Nth(2).ClickAsync();
            return null;
        }, oneTheme: true);
        await browser.TakeAsync("nfo-conflict", $"/movies/{DemoData.NfoConflict}", async page =>
        {
            await page.GetByRole(AriaRole.Button, new() { NameRegex = new("NFO") }).ClickAsync();
            await Expect(page.Locator(".monaco-diff-editor .line-insert").First).ToBeVisibleAsync();
            return null;
        });

        foreach (var mode in new[] { "review", "cleanup" })
        {
            await browser.TakeAsync(mode, $"/movies/{mode}", async page =>
            {
                await page.Locator("#cleanup-order").SelectOptionAsync(mode == "review" ? "ByActress" : "OldestAdded");
                await page.WaitForTimeoutAsync(1500);
                await ShowFrameAsync(page, 1900);
                if (mode == "review") await Expect(page.Locator(".apex-marker").First).ToBeVisibleAsync();
                return null;
            }, whole: true);
        }
        await browser.TakeAsync("library-import", "/add/import");
        await browser.TakeAsync("discover", "/movies/discover");
        foreach (var phone in new[] { false, true })
        {
            await browser.TakeAsync(phone ? "discover-swipe-phone" : "discover-swipe", "/movies/discover", async page =>
            {
                // A phone starts with it.
                if (!phone) await page.Locator(".discover-view-toggle").GetByRole(AriaRole.Button, new() { Name = "Swipe" }).ClickAsync();
                await Expect(page.Locator(".deck-card.is-top")).ToBeVisibleAsync();
                return null;
            }, phone: phone);
        }
        await browser.TakeAsync("missing", "/missing");
        await browser.TakeAsync("prowlarr-search", $"/movies/{DemoServices.Searched.Code}", async page =>
        {
            await page.GetByRole(AriaRole.Button, new() { Name = "Search Prowlarr" }).ClickAsync();
            await Expect(page.GetByRole(AriaRole.Button, new() { Name = "Grab" }).First).ToBeVisibleAsync();
            return null;
        });
        await seeder.MarkReleasesNewAsync();
        await browser.TakeAsync("activity-queue", "/activity/queue", whole: true);
        await browser.TakeAsync("torrent-sort", $"/activity/sort/{services.SortedDownloadId}", async page =>
        {
            await Expect(page.GetByRole(AriaRole.Button, new() { Name = "Sort into library" })).ToBeEnabledAsync();
            return null;
        }, whole: true);

        await browser.TakeAsync("scenes", "/movies/scenes");
        await browser.TakeAsync("actors", "/actors");
        var sora = Uri.EscapeDataString(await seeder.DisplayNameAsync(DemoData.Sora));
        var hana = Uri.EscapeDataString(await seeder.DisplayNameAsync(DemoData.Hana));
        await browser.TakeAsync("actor-detail", $"/actors/{sora}", async page =>
        {
            // The sections load as they scroll into view.
            await ScrollThroughAsync(page);
            return null;
        }, whole: true);
        await browser.TakeAsync("actor-missing", $"/actors/{hana}/missing");
        var picture = Path.Combine(workFolder, "portrait.jpg");
        await File.WriteAllBytesAsync(picture, DemoArt.Photo("Sora · new portrait", 270, 800, 1000));
        await browser.TakeAsync("photo-editor", $"/actors/{sora}", async page =>
        {
            await page.GetByRole(AriaRole.Button, new() { Name = "Change Photo" }).ClickAsync();
            var dialog = page.Locator(".modal-shell-panel");
            await dialog.Locator("input[type='file']").SetInputFilesAsync(picture);
            await Expect(dialog.Locator(".cropper-viewport[data-ready]")).ToBeVisibleAsync();
            return null;
        });
        await browser.TakeAsync("cover-crop", Movie, async page =>
        {
            await ToolAsync(page, "Crop Cover");
            await Expect(page.Locator(".modal-shell-panel .cropper-viewport[data-ready]")).ToBeVisibleAsync();
            return null;
        });
        await browser.TakeAsync("actor-photos", "/actors/photos");
        await browser.TakeAsync("tags", "/movies/tags");
        await browser.TakeAsync("system-status", "/system/status", async page =>
        {
            // What tells about this machine and this run.
            await page.EvaluateAsync("""
                address => {
                    const about = { 'Data Directory': '/data', 'AppData Directory': '/app', 'Environment': 'Production', 'Uptime': '6d 04:12:37' };
                    for (const row of document.querySelectorAll('.about-row')) {
                        const value = about[row.querySelector('.about-label').textContent.trim()];
                        if (value) row.lastElementChild.replaceWith(Object.assign(document.createElement('span'), { textContent: value }));
                    }
                    for (const code of document.querySelectorAll('.copyable-text code')) code.textContent = code.textContent.replace(address, 'http://javbuddy:8080/');
                }
                """, address);
            return null;
        }, whole: true);
        await browser.TakeAsync("tasks", "/system/tasks");
        await browser.TakeAsync("backups", "/system/backups", whole: true);

        // Before the storage tab, whose neutral folders these don't need.
        foreach (var tab in new[] { "overview", "library", "actors", "scenes", "watched" })
        {
            await browser.TakeAsync(tab == "overview" ? "statistics" : $"statistics-{tab}", $"/system/statistics?view={tab}", whole: true);
        }

        foreach (var card in new[] { "opening", "calendar", "months", "actors", "taste", "discoveries", "library", "summary" }) await TakeRecapAsync(card);
        foreach (var card in new[] { "movies", "birthday", "clips" }) await TakeRecapAsync(card, phone: true);

        var duplicate = await seeder.AddDuplicateActorAsync();
        await browser.TakeAsync("merge-dialog", $"/actors/{Uri.EscapeDataString(duplicate)}", async page =>
        {
            await page.GetByRole(AriaRole.Button, new() { NameRegex = new("^Merge") }).First.ClickAsync();
            await page.Locator(".modal-shell-panel").GetByText("Suggested").ClickAsync();
            await Expect(page.Locator(".modal-shell-panel")).Not.ToContainTextAsync("Select an actor from the list below");
            return null;
        });

        await seeder.UseNeutralAddressesAsync();
        await browser.TakeAsync("settings-connections", "/settings/connections");
        await browser.TakeAsync("statistics-storage", "/system/statistics?view=storage", whole: true);
    }

    private Task TakeRecapAsync(string card, bool phone = false) =>
        browser.TakeAsync(phone ? $"wrapped-phone-{card}" : $"wrapped-{card}", $"/system/wrapped/{DemoData.RecapYear}?card={card}", async page =>
        {
            // Shows the card as it ends up.
            await page.EmulateMediaAsync(new() { ReducedMotion = ReducedMotion.Reduce });
            await Expect(page.Locator($".wr-theme-{card} article.wr-card")).ToBeVisibleAsync();
            await Expect(page.Locator(".wr-entrance-waits")).ToHaveCountAsync(0);
            return null;
        }, oneTheme: true, phone: phone);

    private async Task TakeFiltersAsync()
    {
        await browser.TakeAsync("filter-actor-cup-height", "/", async page =>
        {
            var menu = await OpenFilterAsync(page);
            await GroupAsync(menu, "Actor");
            await GroupAsync(menu, "Cup Size");
            foreach (var cup in new[] { "C", "D" }) await menu.GetByRole(AriaRole.Button, new() { Name = cup, Exact = true }).ClickAsync();
            await GroupAsync(menu, "Cup Size");
            await GroupAsync(menu, "Height");
            await RangeAsync(menu, 0, 163);
            // The menu is higher than the window.
            var menuBox = await WholeMenuAsync(page, menu);
            await page.SetViewportSizeAsync(1600, (int)(menuBox!.Y + menuBox.Height) + 24);
            return null;
        });
        await browser.TakeAsync("filter-menu", "/", async page =>
        {
            var menu = await OpenFilterAsync(page);
            await GroupAsync(menu, "Genre");
            foreach (var genre in new[] { "Drama", "Romance" }) await ItemAsync(menu, genre);
            await GroupAsync(menu, "Clips");
            await GroupAsync(menu, "Scenes");
            await RangeAsync(menu, 0, 1);
            await RangeAsync(menu, 1, 3);
            return await PartOfMenuAsync(page, menu, "Genre", "Highlights");
        }, oneTheme: true);
        await browser.TakeAsync("filter-combined", "/", async page =>
        {
            var menu = await OpenFilterAsync(page);
            await GroupAsync(menu, "Video");
            await GroupAsync(menu, "Codec");
            await ItemAsync(menu, "AVC");
            await GroupAsync(menu, "Studio");
            foreach (var studio in new[] { "Paper Crane", "Velvet Orbit" }) await ItemAsync(menu, studio);
            return await PartOfMenuAsync(page, menu, "Video", "Label");
        }, oneTheme: true);
        await browser.TakeAsync("filter-actor-age", "/", async page =>
        {
            var menu = await OpenFilterAsync(page);
            await GroupAsync(menu, "Actor");
            await GroupAsync(menu, "Cup Size");
            foreach (var cup in new[] { "B", "C" }) await menu.GetByRole(AriaRole.Button, new() { Name = cup, Exact = true }).ClickAsync();
            await GroupAsync(menu, "Age");
            await RangeAsync(menu, 0, 28);
            await RangeAsync(menu, 1, 34);
            return await PartOfMenuAsync(page, menu, "Actor", "Cast size");
        }, oneTheme: true);
    }

    private async Task TakeTimelineAsync()
    {
        const string at4933 = "2973";
        await browser.TakeAsync("movie-trickplay", Movie, page => HoverTimelineAsync(page, async section =>
        {
            var bar = await section.Locator(".movie-scenes-timeline-bar").BoundingBoxAsync();
            await page.Mouse.MoveAsync(bar!.X + bar.Width * float.Parse(at4933) / 7080, bar.Y + bar.Height / 2, new() { Steps = 5 });
        }), oneTheme: true);
        await browser.TakeAsync("highlight-trickplay", Movie, page => HoverTimelineAsync(page, async section =>
        {
            var pin = await section.GetByRole(AriaRole.Button, new() { NameRegex = new("Best moment") }).First.BoundingBoxAsync();
            await page.Mouse.MoveAsync(pin!.X + pin.Width * 0.55f, pin.Y + pin.Height / 2, new() { Steps = 5 });
        }), oneTheme: true);
        await browser.TakeAsync("apex-preview", Movie, page => HoverTimelineAsync(page, async section =>
        {
            await section.Locator(".movie-scenes-timeline-apex").First.HoverAsync(new() { Force = true });
            await page.WaitForTimeoutAsync(1200);
        }), oneTheme: true);
    }

    // The timeline with the room above it that its previews take.
    private static async Task<Clip?> HoverTimelineAsync(IPage page, Func<ILocator, Task> hover)
    {
        var section = page.Locator(".movie-scenes-timeline");
        await page.EvaluateAsync("window.scrollTo(0, 400)");
        await page.WaitForSelectorAsync("[data-hover-bound]", new() { State = WaitForSelectorState.Attached });
        await hover(section);
        await page.WaitForTimeoutAsync(500);
        const float above = 250, margin = 12;
        var box = (await section.BoundingBoxAsync())!;
        return new Clip { X = box.X - margin, Y = box.Y - above, Width = box.Width + 2 * margin, Height = box.Height + above + margin };
    }

    private static async Task ToolAsync(IPage page, string name)
    {
        await page.GetByRole(AriaRole.Button, new() { Name = "Tools" }).ClickAsync();
        await page.GetByRole(AriaRole.Menuitem, new() { Name = name }).ClickAsync();
        await Expect(page.Locator(".modal-shell-panel")).ToBeVisibleAsync();
    }

    /// <summary>Stops the player at this second, or at the middle of a shorter video.</summary>
    private static async Task ShowFrameAsync(IPage page, int seconds)
    {
        // Asked again each time, since the page can put another element in its place.
        await page.WaitForFunctionAsync("""
            seconds => {
                const video = document.querySelector('video');
                if (!video || video.readyState < 1) return false;
                video.pause();
                const at = seconds < video.duration ? seconds : video.duration / 2;
                if (Math.abs(video.currentTime - at) > 0.5) video.currentTime = at;
                else return !video.seeking && video.readyState >= 2;
                return false;
            }
            """, seconds, new() { PollingInterval = 200 });
        await page.WaitForTimeoutAsync(800);
    }

    private static async Task ScrollThroughAsync(IPage page)
    {
        for (var i = 0; i < 12; i++)
        {
            await page.Mouse.WheelAsync(0, 700);
            await page.WaitForTimeoutAsync(300);
        }
        await page.EvaluateAsync("window.scrollTo(0, 0)");
    }

    private static async Task<ILocator> OpenFilterAsync(IPage page)
    {
        await page.GetByRole(AriaRole.Button, new() { NameRegex = new("^Filter") }).First.ClickAsync();
        var menu = page.Locator(".sort-dropdown-menu").First;
        await Expect(menu).ToBeVisibleAsync();
        return menu;
    }

    private static ILocator Group(ILocator menu, string name) =>
        menu.Locator("button[aria-expanded]", new() { HasTextRegex = new($@"^\s*{Regex.Escape(name)}\b") }).First;

    private static Task GroupAsync(ILocator menu, string name) => Group(menu, name).ClickAsync();

    private static Task ItemAsync(ILocator menu, string name) =>
        menu.Locator(".sort-dropdown-item:not([aria-expanded])", new() { HasText = name }).First.ClickAsync();

    private static async Task RangeAsync(ILocator menu, int thumb, int value) =>
        await menu.Locator(".height-range-panel").Last.Locator("input[type=range]").Nth(thumb).EvaluateAsync("""
            (input, value) => {
                input.value = value;
                input.dispatchEvent(new Event('input', { bubbles: true }));
                input.dispatchEvent(new Event('change', { bubbles: true }));
            }
            """, value);

    /// <summary>Makes the window high enough for the menu, which scrolls otherwise.</summary>
    private static async Task<Clip?> WholeMenuAsync(IPage page, ILocator menu)
    {
        await page.SetViewportSizeAsync(1600, 1700);
        await page.WaitForTimeoutAsync(800);
        var box = (await menu.BoundingBoxAsync())!;
        return new Clip { X = box.X, Y = box.Y, Width = box.Width, Height = box.Height };
    }

    /// <summary>The menu from one group up to the next one named.</summary>
    private static async Task<Clip?> PartOfMenuAsync(IPage page, ILocator menu, string from, string before)
    {
        var whole = (await WholeMenuAsync(page, menu))!;
        await page.Mouse.MoveAsync(1, 1);
        var top = (await Group(menu, from).BoundingBoxAsync())!.Y;
        var bottom = (await Group(menu, before).BoundingBoxAsync())!.Y;
        return new Clip { X = whole.X, Y = top, Width = whole.Width, Height = bottom - top };
    }
}
