using System.Diagnostics;
using Javbuddy.E2ETests.Fixtures;
using Javbuddy.E2ETests.Support;
using Javbuddy.Models;
using Javbuddy.Services.Movies;
using Javbuddy.Services.Scenes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace Javbuddy.E2ETests.Flows;

/// <summary>What the players do when a video is gone or can't be decoded. Which of the two sets of N / P keys hears a press,
/// where the focus goes, what a version list shows after a refused pick and when a video reports an error are the browser's.</summary>
[Collection(E2ECollection.Name)]
public class PlayerFailureFlowTests
{
    private const string Video = "video.video-player-video";

    private readonly E2EFixture fixture;

    public PlayerFailureFlowTests(E2EFixture fixture)
    {
        this.fixture = fixture;
        fixture.ResetFakes();
    }

    private static string FilePath(string code) => Path.Combine(DbSeeding.PlayableLibraryRoot, code, code + ".webm");

    private async Task<Movie> SeedAsync(string code)
    {
        var movie = await DbSeeding.SeedMovieAsync(fixture.DbFactory, code, MovieStatus.Got);
        await DbSeeding.SeedPlayableVideoAsync(fixture.App.Services, fixture.DbFactory, movie);
        return movie;
    }

    [Fact]
    public async Task AClipPlaylist_StopsAtAMissingFile_AndGoesOnByOneClipAtATime()
    {
        for (var i = 1; i <= 4; i++)
        {
            var movie = await SeedAsync($"E2E-GONECLIP-{i}");
            using var scope = fixture.App.Services.CreateScope();
            await scope.ServiceProvider.GetRequiredService<IMovieHighlightService>().AddHighlightAsync(movie.Id, 0.5, 2.5, $"Goneclip {i}");
        }
        var page = await fixture.NewPageAsync();
        await page.GotoInteractiveAsync("/movies/scenes?view=highlights");
        // Loop on, so a clip doesn't move on by itself.
        await page.EvaluateAsync("() => localStorage.setItem('javbuddy-clip-loop', '1')");
        await page.Locator(".scene-wall-search").FillAsync("Goneclip");
        await Expect(page.Locator(".scene-wall-card-highlight")).ToHaveCountAsync(4);
        await page.Locator(".play-all-btn", new() { HasText = "Play all" }).ClickAsync();
        var position = page.Locator(".clip-player-position");
        await Expect(position).ToHaveTextAsync("1 / 4");
        await PlayingAsync();
        await page.Keyboard.PressAsync("n");
        await Expect(position).ToHaveTextAsync("2 / 4");
        File.Delete(FilePath((await page.Locator(".video-player-modal-code").TextContentAsync())!));
        await PlayingAsync();
        await page.Keyboard.PressAsync("p");
        await Expect(position).ToHaveTextAsync("1 / 4");
        await PlayingAsync();

        // By keyboard, so the focus is on a button that goes away with the clip.
        await page.Locator(".clip-controls-next").FocusAsync();
        await page.Keyboard.PressAsync("Enter");
        await Expect(page.Locator(".video-player-error-text")).ToHaveTextAsync("Video file not available locally.");
        await Expect(position).ToHaveTextAsync("2 / 4");
        await page.Keyboard.PressAsync("n");
        await PlayingAsync();
        await Expect(position).ToHaveTextAsync("3 / 4");

        await page.Keyboard.PressAsync("p");
        await Expect(position).ToHaveTextAsync("2 / 4");
        await page.GetByRole(AriaRole.Button, new() { Name = "Next", Exact = true }).FocusAsync();
        await page.Keyboard.PressAsync("Enter");
        await PlayingAsync();
        await Expect(position).ToHaveTextAsync("3 / 4");
        await page.Keyboard.PressAsync("n");
        await Expect(position).ToHaveTextAsync("4 / 4");
        await PlayingAsync();
        await page.Keyboard.PressAsync("Escape");
        await Expect(page.Locator(".video-player-modal-backdrop")).ToHaveCountAsync(0);
        await page.AssertNoBlazorErrorAsync();

        async Task PlayingAsync()
        {
            await page.WaitForFunctionAsync($"() => document.querySelector('{Video}')?.readyState >= 2");
            await page.WaitForFunctionAsync("() => document.querySelector('.clip-controls-time')?.textContent.endsWith('0:02')");
        }
    }

    [Fact]
    public async Task AVersionThatsGone_LeavesTheOtherPlaying_AndTheListOnIt()
    {
        var movie = await SeedAsync("E2E-GONEVERSION-1");
        await using (var db = await fixture.DbFactory.CreateDbContextAsync())
        {
            db.MovieFiles.Add(new MovieFile { MovieId = movie.Id, FileName = movie.Code + ".webm", IsPrimary = true });
            db.MovieFiles.Add(new MovieFile { MovieId = movie.Id, FileName = movie.Code + "-4K.webm" });
            await db.SaveChangesAsync();
        }
        var page = await fixture.NewPageAsync();
        await page.GotoInteractiveAsync($"/movies/{movie.Code}");
        await page.Locator("button.movie-detail-badge-play").ClickAsync();
        await page.WaitForFunctionAsync($"() => document.querySelector('{Video}')?.readyState >= 2");
        await page.EvaluateAsync($"() => document.querySelector('{Video}').dataset.same = 'yes'");
        var versions = page.Locator(".video-player-version-select");
        var playing = await versions.InputValueAsync();

        await versions.SelectOptionAsync(new SelectOptionValue { Index = 1 });

        await Expect(page.Locator(".video-player-version-error")).ToBeVisibleAsync();
        await Expect(versions).ToHaveValueAsync(playing);
        await Expect(page.Locator(Video)).ToHaveAttributeAsync("data-same", "yes");
        await page.AssertNoBlazorErrorAsync();
    }

    [Fact]
    public async Task AVideoTheBrowserCantDecode_SaysSo()
    {
        var movie = await SeedAsync("E2E-UNDECODABLE-1");
        await File.WriteAllBytesAsync(FilePath(movie.Code), [.. Enumerable.Range(0, 50_000).Select(i => (byte)(i * 7))]);
        var page = await fixture.NewPageAsync();
        await page.GotoInteractiveAsync($"/movies/{movie.Code}");

        await page.Locator("button.movie-detail-badge-play").ClickAsync();

        await Expect(page.Locator(".video-player-failed")).ToBeVisibleAsync();
        await Expect(page.Locator(".video-player-modal-close-btn")).ToBeVisibleAsync();
        await page.AssertNoBlazorErrorAsync();
    }

    // A VR180 movie opens in VR 2D by itself, and its video has often failed before the viewer's script is there.
    [Fact]
    public async Task AVrVideoTheBrowserCantDecode_SaysSo()
    {
        var movie = await SeedAsync("E2E-UNDECODABLE-VR-1");
        await SetVrTypeAsync(movie);
        await File.WriteAllBytesAsync(FilePath(movie.Code), [.. Enumerable.Range(0, 50_000).Select(i => (byte)(i * 7))]);
        var page = await fixture.NewPageAsync();
        await page.GotoInteractiveAsync($"/movies/{movie.Code}");

        await page.Locator("button.movie-detail-badge-play").ClickAsync();

        await Expect(page.Locator(".vr-viewer-canvas")).ToBeVisibleAsync();
        await Expect(page.Locator(".video-player-failed")).ToContainTextAsync("can't play this video");
        await page.AssertNoBlazorErrorAsync();
    }

    // The browser reports no error for this one: it plays the sound.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AVideoWithSoundButNoPicture_SaysSo(bool vr)
    {
        var movie = await SeedAsync($"E2E-NOPICTURE-{(vr ? 2 : 1)}");
        if (vr) await SetVrTypeAsync(movie);
        await WriteVideoWithoutPictureAsync(FilePath(movie.Code));
        var page = await fixture.NewPageAsync();
        await page.GotoInteractiveAsync($"/movies/{movie.Code}");

        await page.Locator("button.movie-detail-badge-play").ClickAsync();

        await page.WaitForFunctionAsync($"() => document.querySelector('{Video}')?.readyState >= 2");
        await Expect(page.Locator(".video-player-failed")).ToContainTextAsync("can't show its picture");
        Assert.True(await page.EvaluateAsync<bool>($"() => document.querySelector('{Video}').error === null"));
        await page.AssertNoBlazorErrorAsync();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AVideoThatPlays_ShowsNoMessage(bool vr)
    {
        var movie = await SeedAsync($"E2E-PLAYSFINE-{(vr ? 2 : 1)}");
        if (vr) await SetVrTypeAsync(movie);
        var page = await fixture.NewPageAsync();
        await page.GotoInteractiveAsync($"/movies/{movie.Code}");
        // Counts the message even if it is only there for a moment.
        await page.EvaluateAsync("""
            () => {
                window.failedSeen = 0;
                new MutationObserver(() => { if (document.querySelector('.video-player-failed')) window.failedSeen++; })
                    .observe(document.body, { childList: true, subtree: true });
            }
            """);

        await page.Locator("button.movie-detail-badge-play").ClickAsync();

        // Past the second a missing size is waited for.
        await page.WaitForFunctionAsync($"() => document.querySelector('{Video}')?.currentTime > 1.5");
        Assert.Equal(0, await page.EvaluateAsync<int>("() => window.failedSeen"));
        await page.AssertNoBlazorErrorAsync();
    }

    [Fact]
    public async Task BackToAMissingFirstClip_KeepsTheKeys()
    {
        for (var i = 1; i <= 2; i++)
        {
            var movie = await SeedAsync($"E2E-ALLGONE-{i}");
            using var scope = fixture.App.Services.CreateScope();
            await scope.ServiceProvider.GetRequiredService<IMovieHighlightService>().AddHighlightAsync(movie.Id, 0.5, 2.5, $"Allgone {i}");
        }
        var page = await fixture.NewPageAsync();
        await page.GotoInteractiveAsync("/movies/scenes?view=highlights");
        await page.Locator(".scene-wall-search").FillAsync("Allgone");
        await Expect(page.Locator(".scene-wall-card-highlight")).ToHaveCountAsync(2);
        for (var i = 1; i <= 2; i++) File.Delete(FilePath($"E2E-ALLGONE-{i}"));
        await page.Locator(".play-all-btn", new() { HasText = "Play all" }).ClickAsync();
        var position = page.Locator(".clip-player-position");
        await Expect(page.Locator(".video-player-error-text")).ToBeVisibleAsync();
        await Expect(position).ToHaveTextAsync("1 / 2");
        await page.GetByRole(AriaRole.Button, new() { Name = "Next", Exact = true }).FocusAsync();
        await page.Keyboard.PressAsync("Enter");
        await Expect(position).ToHaveTextAsync("2 / 2");
        var previous = page.GetByRole(AriaRole.Button, new() { Name = "Previous", Exact = true });
        await Expect(previous).ToBeEnabledAsync();

        // Clip 1 has no Previous, so the button with the focus gets disabled.
        await previous.FocusAsync();
        await page.Keyboard.PressAsync("Enter");

        await Expect(position).ToHaveTextAsync("1 / 2");
        await Expect(previous).ToBeDisabledAsync();
        await Expect(page.Locator(".video-player-modal-backdrop")).ToBeFocusedAsync();
        await page.Keyboard.PressAsync("n");
        await Expect(position).ToHaveTextAsync("2 / 2");
        await page.Keyboard.PressAsync("Escape");
        await Expect(page.Locator(".video-player-modal-backdrop")).ToHaveCountAsync(0);
        await page.AssertNoBlazorErrorAsync();
    }

    private async Task SetVrTypeAsync(Movie movie)
    {
        await using var db = await fixture.DbFactory.CreateDbContextAsync();
        await db.Movies.Where(m => m.Id == movie.Id).ExecuteUpdateAsync(u => u.SetProperty(m => m.VrType, VrFormat.Vr180Sbs));
    }

    // MPEG-4 Part 2, which no Chromium decodes, with Opus sound: like HEVC on a computer without a decoder for it.
    private static async Task WriteVideoWithoutPictureAsync(string path)
    {
        using var process = Process.Start(new ProcessStartInfo("ffmpeg",
            ["-v", "error", "-nostdin", "-y", "-f", "lavfi", "-i", "testsrc2=s=160x90:r=25:d=3", "-f", "lavfi", "-i", "sine=440:d=3",
             "-c:v", "mpeg4", "-c:a", "libopus", "-f", "mp4", path])
        { RedirectStandardError = true })!;
        var stderr = await process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        Assert.True(process.ExitCode == 0, $"ffmpeg failed: {stderr}");
    }
}
