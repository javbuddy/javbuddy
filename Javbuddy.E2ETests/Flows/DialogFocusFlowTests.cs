using Javbuddy.E2ETests.Fixtures;
using Javbuddy.E2ETests.Support;
using Javbuddy.Models;
using Javbuddy.Services.Movies;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace Javbuddy.E2ETests.Flows;

/// <summary>Dialogs, drawers and image viewers hold the keyboard focus and give it back to what opened them, and a
/// confirmation opened over one of them can be used while the layer below can't. Tab order, focus and the inert attribute
/// only exist in a real browser.</summary>
[Collection(E2ECollection.Name)]
public class DialogFocusFlowTests
{
    // A 1x1 PNG.
    private static readonly byte[] Png = Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg==");

    private readonly E2EFixture fixture;

    public DialogFocusFlowTests(E2EFixture fixture)
    {
        this.fixture = fixture;
        fixture.ResetFakes();
    }

    // The confirmation is a sibling of the image viewer it opens over, not inside it.
    [Fact]
    public async Task Stacked_DeleteConfirmationOverTheImageViewer_CanBeUsed_AndLeavesTheViewerUsable()
    {
        var (page, _) = await OpenMovieWithImagesAsync("E2E-FOCUS-IMG1");
        await page.Locator(".fanart-thumb-btn").First.ClickAsync();
        var viewer = page.Locator(".gallery-lightbox");
        await Expect(viewer.Locator(".gallery-index")).ToHaveTextAsync("1 / 3");
        var delete = viewer.Locator(".movie-image-viewer-delete-btn");
        var confirm = page.Locator(".delete-confirm-backdrop");

        await delete.ClickAsync();
        await Expect(confirm.Locator(".delete-confirm-cancel-btn")).ToBeFocusedAsync();
        await confirm.Locator(".delete-confirm-cancel-btn").ClickAsync();
        await Expect(confirm).ToHaveCountAsync(0);
        await PressUntilAsync(page, "ArrowRight", viewer.Locator(".gallery-index"), "2 / 3");

        // Escape closes the confirmation only, then the viewer.
        await delete.ClickAsync();
        await Expect(confirm.Locator(".delete-confirm-cancel-btn")).ToBeFocusedAsync();
        await page.Keyboard.PressAsync("Escape");
        await Expect(confirm).ToHaveCountAsync(0);
        await Expect(viewer).ToHaveCountAsync(1);

        // A real click on Delete, hit-tested.
        await delete.ClickAsync();
        await confirm.Locator(".delete-confirm-confirm-btn").ClickAsync();
        await Expect(viewer.Locator(".gallery-index")).ToHaveTextAsync("2 / 2");
        await Expect(confirm).ToHaveCountAsync(0);
        await page.Keyboard.PressAsync("Escape");
        await Expect(viewer).ToHaveCountAsync(0);
        await AssertPageIsUsableAsync(page);
    }

    // Both opened while the focus script was still loading: the calls for the two can arrive in either order.
    [Fact]
    public async Task Stacked_TheLayerOpenedLastIsOnTop_WhicheverIsRegisteredFirst()
    {
        var page = await fixture.NewPageAsync();
        await page.GotoInteractiveAsync("/settings/metadata");

        var state = await page.EvaluateAsync<string>(
            """
            async () => {
                const { init } = await import(new URL('./Components/Shared/InertBackground.razor.js', document.baseURI));
                const add = id => {
                    const root = document.createElement('div');
                    Object.assign(root, { id, tabIndex: 0 });
                    root.dataset.modalRoot = '';
                    root.append(document.createElement('button'));
                    return document.body.appendChild(root);
                };
                const lower = add('lower'), upper = add('upper');
                lower.firstChild.focus();
                init(upper, 1e9 + 1);
                init(lower, 1e9);
                const open = `${document.activeElement.id} lower=${lower.inert} upper=${upper.inert}`;
                upper.remove();
                await new Promise(resolve => setTimeout(resolve));
                return `${open}; ${document.activeElement === lower.firstChild} lower=${lower.inert}`;
            }
            """);

        Assert.Equal("upper lower=true upper=false; true lower=false", state);
    }

    [Fact]
    public async Task Stacked_ConfirmationOverTheSceneRemovalDialog_CanBeUsed_AndLeavesTheDialogUsable()
    {
        var movie = await DbSeeding.SeedMovieAsync(fixture.DbFactory, "E2E-FOCUS-REMOVE", MovieStatus.Got);
        await using (var db = await fixture.DbFactory.CreateDbContextAsync())
        {
            (await db.Movies.FindAsync(movie.Id))!.MediaDurationSeconds = 3;
            db.Scenes.Add(new Scene { MovieId = movie.Id, StartSeconds = 0, EndSeconds = 1, Title = "First" });
            db.Scenes.Add(new Scene { MovieId = movie.Id, StartSeconds = 1, EndSeconds = 3, Title = "Second" });
            await db.SaveChangesAsync();
        }
        await DbSeeding.SeedPlayableVideoAsync(fixture.App.Services, fixture.DbFactory, movie);

        var page = await fixture.NewPageAsync();
        await page.GotoInteractiveAsync($"/movies/{movie.Code}");
        await page.GetByRole(AriaRole.Button, new() { Name = "Tools" }).ClickAsync();
        await page.Locator(".toolbar-menu-list").GetByText("Remove scenes…").ClickAsync();
        var dialog = page.Locator(".modal-shell-backdrop:not(.delete-confirm-backdrop)");
        await dialog.Locator(".scene-removal-row input").First.CheckAsync();
        var remove = dialog.Locator(".btn-danger");
        await remove.ClickAsync();
        var confirm = page.Locator(".delete-confirm-backdrop");
        await Expect(confirm.Locator(".delete-confirm-cancel-btn")).ToBeFocusedAsync();

        await confirm.Locator(".delete-confirm-cancel-btn").ClickAsync();
        await Expect(confirm).ToHaveCountAsync(0);
        await dialog.Locator(".scene-removal-row input").First.UncheckAsync();
        await Expect(remove).ToBeDisabledAsync();
        await page.Keyboard.PressAsync("Escape");
        await Expect(dialog).ToHaveCountAsync(0);
        await AssertPageIsUsableAsync(page);
    }

    [Fact]
    public async Task Stacked_DumpDeleteConfirmationOverTheDrawer_CanBeUsed_AndLeavesTheDrawerUsable()
    {
        var settingsId = await R18DevDumpSeeding.EnableSourceAsync(fixture.DbFactory);
        R18DevDumpSeeding.Write(fixture.App.Services, []);
        try
        {
            var page = await fixture.NewPageAsync();
            await page.GotoInteractiveAsync("/settings/metadata");
            await page.Locator(".status-tile", new() { HasText = "r18.dev" }).First.ClickAsync();
            var drawer = page.Locator(".slide-over-drawer-overlay");
            var deleteDump = drawer.GetByRole(AriaRole.Button, new() { Name = "Delete dump" });
            await deleteDump.ClickAsync();
            var confirm = page.Locator(".delete-confirm-backdrop");
            await Expect(confirm.Locator(".delete-confirm-cancel-btn")).ToBeFocusedAsync();
            await page.Keyboard.PressAsync("Escape");
            await Expect(confirm).ToHaveCountAsync(0);
            await Expect(drawer).ToHaveCountAsync(1);

            await deleteDump.ClickAsync();
            await confirm.Locator(".delete-confirm-confirm-btn").ClickAsync();
            await Expect(confirm).ToHaveCountAsync(0);
            await Expect(drawer.GetByText("Dump deleted.")).ToBeVisibleAsync();
            await drawer.Locator(".slide-over-drawer-close-btn").ClickAsync();
            await Expect(drawer).ToHaveCountAsync(0);
            await AssertPageIsUsableAsync(page);
        }
        finally
        {
            await fixture.CloseOpenPagesAsync();
            R18DevDumpSeeding.Delete(fixture.App.Services);
            await R18DevDumpSeeding.RemoveSourceAsync(fixture.DbFactory, settingsId);
        }
    }

    // One layer takes the place of another: the viewer closes and the crop dialog opens.
    [Fact]
    public async Task Stacked_CropCoverFromThePosterViewer_CanBeUsed()
    {
        var (page, _) = await OpenMovieWithImagesAsync("E2E-FOCUS-CROP");
        var poster = page.Locator(".movie-detail-poster-clickable");
        await poster.FocusAsync();
        await page.Keyboard.PressAsync("Enter");
        await page.Locator(".image-lightbox-crop-btn").ClickAsync();
        var dialog = page.Locator(".modal-shell-backdrop");
        await Expect(dialog).ToHaveCountAsync(1);
        await Expect(page.Locator(".image-lightbox-backdrop")).ToHaveCountAsync(0);
        await dialog.GetByRole(AriaRole.Button, new() { Name = "Cancel" }).ClickAsync();
        await Expect(dialog).ToHaveCountAsync(0);
        await AssertPageIsUsableAsync(page);
    }

    [Fact]
    public async Task CropCoverFromThePosterViewer_KeepsTheFocus_AndGivesItBackToThePoster()
    {
        var (page, _) = await OpenMovieWithImagesAsync("E2E-FOCUS-CROP2");
        var poster = page.Locator(".movie-detail-poster-clickable");
        await poster.FocusAsync();
        await page.Keyboard.PressAsync("Enter");
        // The viewer has the focus once it knows what had it before; a click any sooner leaves nothing to give it back to.
        await Expect(page.Locator(".image-lightbox-backdrop")).ToBeFocusedAsync();
        await page.Locator(".image-lightbox-crop-btn").ClickAsync();
        var dialog = page.Locator(".modal-shell-backdrop");
        await Expect(dialog).ToBeFocusedAsync();
        await AssertTabStaysInAsync(page, ".modal-shell-backdrop", 20);

        await dialog.GetByRole(AriaRole.Button, new() { Name = "Cancel" }).ClickAsync();

        await Expect(dialog).ToHaveCountAsync(0);
        await Expect(poster).ToBeFocusedAsync();
    }

    // Deleting the dump disables the button that opened the confirmation, so the focus can't go back to it: the drawer
    // below takes it, and hears Escape.
    [Fact]
    public async Task ConfirmationWhoseButtonIsGone_GivesTheFocusToTheDrawerBelow()
    {
        var settingsId = await R18DevDumpSeeding.EnableSourceAsync(fixture.DbFactory);
        R18DevDumpSeeding.Write(fixture.App.Services, []);
        try
        {
            var page = await fixture.NewPageAsync();
            await page.GotoInteractiveAsync("/settings/metadata");
            var tile = page.Locator(".status-tile", new() { HasText = "r18.dev" }).First;
            await tile.ClickAsync();
            var drawer = page.Locator(".slide-over-drawer-overlay");
            await Expect(drawer).ToBeFocusedAsync();
            await drawer.GetByRole(AriaRole.Button, new() { Name = "Delete dump" }).ClickAsync();
            await Expect(page.Locator(".delete-confirm-cancel-btn")).ToBeFocusedAsync();
            await AssertTabStaysInAsync(page, ".delete-confirm-backdrop", 12);
            await page.Locator(".delete-confirm-confirm-btn").ClickAsync();
            await Expect(page.Locator(".delete-confirm-backdrop")).ToHaveCountAsync(0);
            await AssertFocusInAsync(page, ".slide-over-drawer-overlay");
            await page.Keyboard.PressAsync("Escape");
            await Expect(drawer).ToHaveCountAsync(0);
            await Expect(tile).ToBeFocusedAsync();
        }
        finally
        {
            await fixture.CloseOpenPagesAsync();
            R18DevDumpSeeding.Delete(fixture.App.Services);
            await R18DevDumpSeeding.RemoveSourceAsync(fixture.DbFactory, settingsId);
        }
    }

    [Fact]
    public async Task Dialog_KeepsTheFocus_AndGivesItBackToTheButtonThatOpenedIt()
    {
        await DbSeeding.SeedMovieAsync(fixture.DbFactory, "E2E-FOCUS-OPTIONS");
        var page = await fixture.NewPageAsync();
        await page.GotoInteractiveAsync("/");
        var options = page.GetByRole(AriaRole.Button, new() { Name = "Options", Exact = true });
        await options.FocusAsync();
        await page.Keyboard.PressAsync("Enter");
        await Expect(page.Locator(".modal-shell-backdrop")).ToBeFocusedAsync();
        await AssertTabStaysInAsync(page, ".modal-shell-backdrop", 40);

        await page.Keyboard.PressAsync("Escape");

        await Expect(page.Locator(".modal-shell-backdrop")).ToHaveCountAsync(0);
        await Expect(options).ToBeFocusedAsync();
        await AssertPageIsUsableAsync(page);
    }

    [Fact]
    public async Task DialogPickedFromAMenuWithTheKeyboard_GivesTheFocusBackToTheMenusButton()
    {
        var (page, _) = await OpenMovieWithImagesAsync("E2E-FOCUS-MENU");
        var tools = page.GetByRole(AriaRole.Button, new() { Name = "Tools", Exact = true });
        var item = page.GetByRole(AriaRole.Menuitem, new() { Name = "Repair Video" });
        var dialog = page.Locator(".modal-shell-backdrop");
        await tools.FocusAsync();
        await page.Keyboard.PressAsync("Enter");
        await item.FocusAsync();
        await page.Keyboard.PressAsync("Enter");
        await Expect(dialog).ToBeFocusedAsync();
        await page.Keyboard.PressAsync("Escape");
        await Expect(dialog).ToHaveCountAsync(0);
        await Expect(tools).ToBeFocusedAsync();
        await Expect(page.Locator(".toolbar-menu-list")).ToHaveCountAsync(0);

        // With the mouse it opens and closes as before.
        await tools.ClickAsync();
        await item.ClickAsync();
        await Expect(dialog).ToBeFocusedAsync();
        await page.Keyboard.PressAsync("Escape");
        await Expect(dialog).ToHaveCountAsync(0);
        await AssertPageIsUsableAsync(page);
    }

    // Back within the page keeps the dialog, but makes the header and sidebar match the server's markup, without inert.
    [Fact]
    public async Task EnhancedNavigationWithinThePage_LeavesThePageBehindTheDialogInert()
    {
        await DbSeeding.SeedMovieAsync(fixture.DbFactory, "E2E-FOCUS-NAV");
        var page = await fixture.NewPageAsync();
        await page.GotoInteractiveAsync("/");
        await page.EvaluateAsync("() => { window.loads = 0; Blazor.addEventListener('enhancedload', () => window.loads++); Blazor.navigateTo('/?q=E2E-FOCUS-NAV'); }");
        await page.WaitForFunctionAsync("() => window.loads === 1");
        await page.GetByRole(AriaRole.Button, new() { Name = "Options", Exact = true }).ClickAsync();
        var dialog = page.Locator(".modal-shell-backdrop");
        await Expect(dialog).ToBeFocusedAsync();
        await Expect(page.Locator(".app-header")).ToHaveAttributeAsync("inert", "");

        await page.EvaluateAsync("() => history.back()");
        await page.WaitForFunctionAsync("() => window.loads === 2");

        await Expect(dialog).ToHaveCountAsync(1);
        await Expect(page.Locator(".app-header")).ToHaveAttributeAsync("inert", "");
        await Expect(page.Locator(".sidebar")).ToHaveAttributeAsync("inert", "");
        await AssertTabStaysInAsync(page, ".modal-shell-backdrop", 20);
        await page.Keyboard.PressAsync("Escape");
        await Expect(dialog).ToHaveCountAsync(0);
        await AssertPageIsUsableAsync(page);
    }

    // The tiles behind the drawer are buttons: Enter on one opened a second drawer, or swapped the form in the open one.
    [Theory]
    [InlineData("/settings/metadata", "r18.dev", "Studio sources")]
    [InlineData("/settings/connections", "Prowlarr", "Jellyfin")]
    public async Task Drawer_KeepsTheFocusFromTheTilesBehindIt_AndGivesItBackToItsOwn(string url, string opened, string other)
    {
        var page = await fixture.NewPageAsync();
        await page.GotoInteractiveAsync(url);
        var tile = page.Locator(".status-tile", new() { Has = page.GetByText(opened, new() { Exact = true }) });
        await tile.FocusAsync();
        await page.Keyboard.PressAsync("Enter");
        var drawer = page.Locator(".slide-over-drawer-overlay");
        await Expect(drawer).ToBeFocusedAsync();

        await page.Keyboard.PressAsync("Shift+Tab");
        await AssertFocusInAsync(page, ".slide-over-drawer-overlay");
        await page.Locator(".status-tile", new() { Has = page.GetByText(other, new() { Exact = true }) }).EvaluateAsync("t => t.focus()");
        await page.Keyboard.PressAsync("Enter");
        await page.WaitForTimeoutAsync(300);
        await Expect(drawer).ToHaveCountAsync(1);
        await Expect(drawer.Locator("h2").First).ToHaveTextAsync(opened);

        await page.Keyboard.PressAsync("Escape");
        await Expect(drawer).ToHaveCountAsync(0);
        await Expect(tile).ToBeFocusedAsync();
        await AssertPageIsUsableAsync(page);
    }

    [Fact]
    public async Task ImageViewer_KeepsTheFocus_AndGivesItBackToTheThumbnail_AsItsConfirmationDoesToDelete()
    {
        var (page, _) = await OpenMovieWithImagesAsync("E2E-FOCUS-IMG2");
        var thumb = page.Locator(".fanart-thumb-btn").Nth(1);
        await thumb.FocusAsync();
        await page.Keyboard.PressAsync("Enter");
        var viewer = page.Locator(".gallery-lightbox");
        await Expect(viewer).ToBeFocusedAsync();
        await AssertTabStaysInAsync(page, ".gallery-lightbox", 20);

        var delete = viewer.Locator(".movie-image-viewer-delete-btn");
        await delete.FocusAsync();
        await page.Keyboard.PressAsync("Enter");
        await Expect(page.Locator(".delete-confirm-cancel-btn")).ToBeFocusedAsync();
        await AssertTabStaysInAsync(page, ".delete-confirm-backdrop", 12);
        await page.Keyboard.PressAsync("Escape");
        await Expect(delete).ToBeFocusedAsync();
        await Expect(page.Locator(".app-header")).ToHaveAttributeAsync("inert", "");
        await page.Keyboard.PressAsync("ArrowRight");
        await Expect(viewer.Locator(".gallery-index")).ToHaveTextAsync("3 / 3");

        // Keys still reach the viewer when nothing in it has the focus.
        await page.EvaluateAsync("() => document.activeElement.blur()");
        await page.Keyboard.PressAsync("ArrowLeft");
        await Expect(viewer.Locator(".gallery-index")).ToHaveTextAsync("2 / 3");
        await page.EvaluateAsync("() => document.activeElement.blur()");
        await page.Keyboard.PressAsync("Escape");
        await Expect(viewer).ToHaveCountAsync(0);
        await Expect(thumb).ToBeFocusedAsync();
        await AssertPageIsUsableAsync(page);
    }

    // The focus is back on the thumbnail, but that mustn't leave its delete button showing.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ImageViewer_OpenedWithTheMouse_LeavesNoDeleteButtonOnTheThumbnail(bool closeWithEscape)
    {
        var (page, _) = await OpenMovieWithImagesAsync($"E2E-FOCUS-IMG3-{closeWithEscape}");
        var cell = page.Locator(".fanart-thumb-cell").First;
        await cell.Locator(".fanart-thumb-btn").ClickAsync();
        var viewer = page.Locator(".gallery-lightbox");
        await Expect(viewer).ToBeFocusedAsync();
        await page.Mouse.MoveAsync(2, 2);
        if (closeWithEscape) await page.Keyboard.PressAsync("Escape");
        else await viewer.Locator(".gallery-close-btn").ClickAsync();
        await Expect(viewer).ToHaveCountAsync(0);
        await Expect(cell.Locator(".fanart-thumb-btn")).ToBeFocusedAsync();
        await page.Mouse.MoveAsync(2, 2);
        // Longer than its fade, in either direction.
        await page.WaitForTimeoutAsync(300);

        await Expect(cell.Locator(".fanart-thumb-overlay")).ToHaveCSSAsync("opacity", "0");

        // With the keyboard it shows, on the thumbnail and on the button itself.
        await page.Keyboard.PressAsync("Tab");
        await Expect(cell.Locator(".movie-image-delete-btn")).ToBeFocusedAsync();
        await Expect(cell.Locator(".fanart-thumb-overlay")).ToHaveCSSAsync("opacity", "1");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Player_EscapeClosesTheOpenSubtitleMenuFirst_ThenThePlayer(bool withMouse)
    {
        var movie = await SeedMovieWithSubtitlesAsync($"E2E-FOCUS-CC-{withMouse}");
        var page = await fixture.NewPageAsync();
        await page.GotoInteractiveAsync($"/movies/{movie.Code}");
        var play = page.Locator("button.movie-detail-badge-play");
        await play.ClickAsync();
        var player = page.Locator(".video-player-modal-backdrop");
        await page.WaitForSelectorAsync(".video-player-modal-backdrop[data-keys-bound]", new() { State = WaitForSelectorState.Attached });
        await Expect(player).ToBeFocusedAsync();
        await OpenSubtitleMenuAsync(page, withMouse);

        await page.Keyboard.PressAsync("Escape");
        await Expect(page.Locator(".video-player-subtitles-menu")).ToHaveCountAsync(0);
        await page.WaitForTimeoutAsync(300);
        await Expect(player).ToHaveCountAsync(1);
        if (!withMouse) await Expect(page.Locator(".video-player-subtitles-button")).ToBeFocusedAsync();

        await page.Keyboard.PressAsync("Escape");
        await Expect(player).ToHaveCountAsync(0);
        await Expect(play).ToBeFocusedAsync();
        await AssertPageIsUsableAsync(page);
    }

    [Fact]
    public async Task Review_KeysWorkAfterADialogGaveTheFocusBack()
    {
        var movie = await DbSeeding.SeedMovieAsync(fixture.DbFactory, "E2E-FOCUS-REVIEW", MovieStatus.Got);
        await DbSeeding.SeedPlayableVideoAsync(fixture.App.Services, fixture.DbFactory, movie);
        var actor = await DbSeeding.SeedActorAsync(fixture.DbFactory, "Focus Review", isFavorite: true);
        await using (var db = await fixture.DbFactory.CreateDbContextAsync())
        {
            db.MovieActors.Add(new MovieActor { MovieId = movie.Id, ActorId = actor.Id });
            db.Scenes.Add(new Scene { MovieId = movie.Id, StartSeconds = 0, EndSeconds = 2, Title = "Focus scene" });
            await db.SaveChangesAsync();
        }
        fixture.App.Services.GetRequiredService<IMovieCleanupSessionTracker>().ClearSession();
        var page = await fixture.NewPageAsync();
        await page.GotoInteractiveAsync($"/movies/review?actorId={actor.Id}");
        await page.WaitForFunctionAsync("() => { const v = document.querySelector('video.cleanup-video'); return v && v.readyState >= 2 && !v.error; }");

        // Space plays and pauses, and doesn't press the button that has the focus back.
        await page.Locator(".cleanup-cover-clickable").ClickAsync();
        await Expect(page.Locator(".image-lightbox-backdrop")).ToBeFocusedAsync();
        await page.Keyboard.PressAsync("Escape");
        await Expect(page.Locator(".image-lightbox-backdrop")).ToHaveCountAsync(0);
        await Expect(page.Locator(".cleanup-cover-clickable")).ToBeFocusedAsync();
        await AssertSpaceTogglesAsync();
        await Expect(page.Locator(".image-lightbox-backdrop")).ToHaveCountAsync(0);

        await page.Locator(".scene-editor-delete-btn").ClickAsync();
        await Expect(page.Locator(".delete-confirm-cancel-btn")).ToBeFocusedAsync();
        await page.Keyboard.PressAsync("Escape");
        await Expect(page.Locator(".delete-confirm-backdrop")).ToHaveCountAsync(0);
        await AssertSpaceTogglesAsync();
        await Expect(page.Locator(".delete-confirm-backdrop")).ToHaveCountAsync(0);
        await page.Keyboard.PressAsync("n");
        await Expect(page.Locator("video.cleanup-video")).ToHaveCountAsync(0);
        await page.AssertNoBlazorErrorAsync();

        async Task AssertSpaceTogglesAsync()
        {
            var paused = await page.EvaluateAsync<bool>("() => document.querySelector('video.cleanup-video').paused");
            await page.Keyboard.PressAsync("Space");
            await page.WaitForTimeoutAsync(300);
            Assert.Equal(!paused, await page.EvaluateAsync<bool>("() => document.querySelector('video.cleanup-video').paused"));
        }
    }

    private static async Task OpenSubtitleMenuAsync(IPage page, bool withMouse)
    {
        var button = page.Locator(".video-player-subtitles-button");
        if (withMouse)
        {
            await button.ClickAsync();
            await Expect(page.Locator(".video-player-subtitles-menu")).ToBeVisibleAsync();
            return;
        }
        await button.FocusAsync();
        await page.Keyboard.PressAsync("Enter");
        await Expect(page.Locator(".video-player-subtitles-menu")).ToBeVisibleAsync();
        await page.Keyboard.PressAsync("Tab");
        await Expect(page.Locator(".video-player-subtitles-item").First).ToBeFocusedAsync();
    }

    private async Task<Movie> SeedMovieWithSubtitlesAsync(string code)
    {
        var movie = await DbSeeding.SeedMovieAsync(fixture.DbFactory, code, MovieStatus.Got);
        await DbSeeding.SeedPlayableVideoAsync(fixture.App.Services, fixture.DbFactory, movie);
        await File.WriteAllTextAsync(Path.Combine(DbSeeding.PlayableLibraryRoot, code, $"{code}.en.srt"), "1\n00:00:00,500 --> 00:00:02,000\nHello\n");
        return movie;
    }

    private async Task<(IPage Page, Movie Movie)> OpenMovieWithImagesAsync(string code)
    {
        var movie = await DbSeeding.SeedMovieAsync(fixture.DbFactory, code, MovieStatus.Got);
        await DbSeeding.SeedPlayableVideoAsync(fixture.App.Services, fixture.DbFactory, movie);
        await using (var db = await fixture.DbFactory.CreateDbContextAsync())
        {
            // Only a movie with fetched metadata has a poster to open.
            await db.Movies.Where(m => m.Id == movie.Id).ExecuteUpdateAsync(u => u.SetProperty(m => m.MetaSourceName, "test"));
        }
        var folder = Directory.CreateDirectory(Path.Combine(DbSeeding.PlayableLibraryRoot, movie.Code, "extrafanart")).FullName;
        foreach (var n in new[] { "fanart1.png", "fanart2.png", "fanart3.png" })
        {
            await File.WriteAllBytesAsync(Path.Combine(folder, n), Png);
        }
        var page = await fixture.NewPageAsync();
        await page.GotoInteractiveAsync($"/movies/{movie.Code}");
        return (page, movie);
    }

    // The key may arrive before the layer has the focus back.
    private static async Task PressUntilAsync(IPage page, string key, ILocator readout, string expected)
    {
        await page.WaitForTimeoutAsync(300);
        await page.Keyboard.PressAsync(key);
        await Expect(readout).ToHaveTextAsync(expected);
    }

    private static async Task AssertTabStaysInAsync(IPage page, string selector, int presses)
    {
        foreach (var key in new[] { "Tab", "Shift+Tab" })
        {
            for (var i = 0; i < presses; i++)
            {
                await page.Keyboard.PressAsync(key);
                await AssertFocusInAsync(page, selector);
            }
        }
    }

    // On <body> is fine: past the last control, Tab goes on to the browser's own.
    private static async Task AssertFocusInAsync(IPage page, string selector) =>
        Assert.Null(await page.EvaluateAsync<string?>(
            """
            selector => {
                const active = document.activeElement;
                return !active || active === document.body || active.closest(selector) ? null : active.tagName + '.' + active.className;
            }
            """, selector));

    private static async Task AssertPageIsUsableAsync(IPage page)
    {
        // The collapsed photo grid makes its own hidden tiles inert; these pages have none.
        await Expect(page.Locator("[inert]")).ToHaveCountAsync(0);
        await page.Locator("input.search-input").ClickAsync();
        await Expect(page.Locator("input.search-input")).ToBeFocusedAsync();
        await page.AssertNoBlazorErrorAsync();
    }
}
