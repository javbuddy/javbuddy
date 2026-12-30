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

    // Chrome gives a video up at a damaged frame. The keyframes are 5 s apart, so going on 1 s later runs into the same
    // damage again and only a longer skip gets past it.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ADamagedPart_IsSkipped(bool vr)
    {
        var movie = await SeedAsync($"E2E-DAMAGED-{(vr ? 2 : 1)}");
        if (vr) await SetVrTypeAsync(movie);
        await WriteDamagedVideoAsync(FilePath(movie.Code), "between(n,50,52)");
        var page = await fixture.NewPageAsync();
        await page.GotoInteractiveAsync($"/movies/{movie.Code}");

        await page.Locator("button.movie-detail-badge-play").ClickAsync();

        await Expect(page.Locator(".video-player-skipped")).ToBeVisibleAsync();
        await page.WaitForFunctionAsync($"() => {{ const v = document.querySelector('{Video}'); return v.currentTime > 6 && !v.paused && !v.error; }}");
        await Expect(page.Locator(".video-player-failed")).ToHaveCountAsync(0);
        await page.AssertNoBlazorErrorAsync();
    }

    [Fact]
    public async Task ASeekIntoADamagedPart_WhilePaused_StaysPaused()
    {
        var movie = await SeedAsync("E2E-DAMAGED-3");
        await WriteDamagedVideoAsync(FilePath(movie.Code), "between(n,125,127)");
        var page = await fixture.NewPageAsync();
        await page.GotoInteractiveAsync($"/movies/{movie.Code}");
        await page.Locator("button.movie-detail-badge-play").ClickAsync();
        await page.WaitForFunctionAsync($"() => document.querySelector('{Video}')?.currentTime > 0.2");
        await page.EvaluateAsync($"() => document.querySelector('{Video}').pause()");

        await page.EvaluateAsync($"() => {{ document.querySelector('{Video}').currentTime = 6; }}");

        await page.WaitForFunctionAsync($"() => {{ const v = document.querySelector('{Video}'); return v.currentTime > 6 && v.readyState >= 2 && !v.error; }}");
        Assert.True(await page.EvaluateAsync<bool>($"() => document.querySelector('{Video}').paused"));
        await page.AssertNoBlazorErrorAsync();
    }

    // The short one runs out of video to skip to, the long one out of attempts.
    [Theory]
    [InlineData(4, 15)]
    [InlineData(5, 90)]
    public async Task AVideoDamagedToTheEnd_SaysSo_AndStillPlaysWhatComesBefore(int number, int seconds)
    {
        var page = await OpenDamagedMovieAsync($"E2E-DAMAGED-{number}", "gte(n,50)", seconds);

        var failed = page.Locator(".video-player-failed");
        await Expect(failed).ToContainTextAsync("file is damaged");
        await page.WaitForFunctionAsync($"() => {{ const v = document.querySelector('{Video}'); return v?.readyState >= 2 && v.paused && !v.error && v.currentTime < 2; }}");

        await page.EvaluateAsync($"() => {{ const v = document.querySelector('{Video}'); v.currentTime = 0; v.play(); }}");
        await Expect(failed).ToHaveCountAsync(0);
        await Expect(failed).ToContainTextAsync("file is damaged");
        await page.AssertNoBlazorErrorAsync();
    }

    // "emptied" comes with each new load of the video, so the user acts in the middle of the attempts.
    [Fact]
    public async Task ASeekWhileADamagedPartIsSkipped_Wins()
    {
        var page = await OpenDamagedMovieAsync("E2E-DAMAGED-6", "between(n,50,52)",
            beforePlay: $"document.addEventListener('emptied', e => {{ if (e.target.matches?.('{Video}')) e.target.currentTime = 11; }}, {{ capture: true, once: true }})");

        await page.WaitForFunctionAsync($"() => document.querySelector('{Video}')?.currentTime > 11.3");
        Assert.InRange(await page.EvaluateAsync<double>($"() => {{ const p = document.querySelector('{Video}').played; return p.start(p.length - 1); }}"), 10.9, 11.2);
        await page.AssertNoBlazorErrorAsync();
    }

    [Fact]
    public async Task APauseWhileADamagedPartIsSkipped_Holds()
    {
        var page = await OpenDamagedMovieAsync("E2E-DAMAGED-7", "between(n,50,52)",
            beforePlay: $"document.addEventListener('emptied', e => {{ if (e.target.matches?.('{Video}')) e.target.pause(); }}, {{ capture: true, once: true }})");

        await page.WaitForFunctionAsync($"() => {{ const v = document.querySelector('{Video}'); return v?.currentTime >= 5 && v.readyState >= 2 && !v.error; }}");
        Assert.True(await page.EvaluateAsync<bool>($"() => document.querySelector('{Video}').paused"));
        await page.AssertNoBlazorErrorAsync();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AClipThatStartsDamaged_SaysSo_AndNeitherClosesNorKeepsTrying(bool loop)
    {
        // Only a place after the clip's end would play. With nothing of it shown, it could be the format as well.
        var page = await OpenDamagedClipAsync($"E2E-DAMAGEDCLIP-{(loop ? 2 : 1)}", "between(n,125,127)", 5, 8, loop);

        await Expect(page.Locator(".video-player-failed")).ToContainTextAsync("or the file is damaged");
        var loads = await LoadsAsync(page);
        await page.WaitForTimeoutAsync(1000);
        Assert.Equal(loads, await LoadsAsync(page));
        await Expect(page.Locator(".video-player-failed")).ToBeVisibleAsync();
        await page.AssertNoBlazorErrorAsync();
    }

    [Fact]
    public async Task ALoopingClip_GoesStraightPastDamageItKnows()
    {
        var page = await OpenDamagedClipAsync("E2E-DAMAGEDCLIP-3", "between(n,50,52)", 1, 7.5, loop: true);
        await PastTheDamageAsync();
        var loads = await LoadsAsync(page);
        await page.WaitForFunctionAsync($"() => document.querySelector('{Video}').currentTime < 2");

        await PastTheDamageAsync();

        Assert.Equal(loads + 1, await LoadsAsync(page));
        await Expect(page.Locator(".video-player-failed")).ToHaveCountAsync(0);
        await page.AssertNoBlazorErrorAsync();

        Task PastTheDamageAsync() => page.WaitForFunctionAsync(
            $"() => {{ const v = document.querySelector('{Video}'); return v?.currentTime > 5.2 && !v.paused && !v.error; }}");
    }

    [Fact]
    public async Task AHighlightPlayedFromTheEditor_StopsWhenASkipPassesItsEnd()
    {
        var page = await OpenDamagedMovieAsync("E2E-DAMAGED-8", "between(n,50,52)",
            beforePlay: "document.addEventListener('loadeddata', async e => { (await import('/Components/Shared/ClipEditor.razor.js')).playClip('" + Video + "', 1, 4); }, { capture: true, once: true })");

        await page.WaitForFunctionAsync($"() => {{ const v = document.querySelector('{Video}'); return v?.currentTime >= 4 && v.readyState >= 2 && v.paused && !v.error; }}");
        await page.WaitForTimeoutAsync(500);
        Assert.True(await page.EvaluateAsync<bool>($"() => document.querySelector('{Video}').paused"));
        await page.AssertNoBlazorErrorAsync();
    }

    private async Task<IPage> OpenDamagedMovieAsync(string code, string damaged, int seconds = 15, string beforePlay = "")
    {
        var movie = await SeedAsync(code);
        await WriteDamagedVideoAsync(FilePath(code), damaged, seconds);
        var page = await fixture.NewPageAsync();
        await page.GotoInteractiveAsync($"/movies/{movie.Code}");
        await page.EvaluateAsync($"() => {{ {beforePlay} }}");
        await page.Locator("button.movie-detail-badge-play").ClickAsync();
        return page;
    }

    private async Task<IPage> OpenDamagedClipAsync(string code, string damaged, double start, double end, bool loop)
    {
        var movie = await SeedAsync(code);
        await WriteDamagedVideoAsync(FilePath(code), damaged);
        using (var scope = fixture.App.Services.CreateScope())
        {
            await scope.ServiceProvider.GetRequiredService<IMovieHighlightService>().AddHighlightAsync(movie.Id, start, end, code);
        }
        var page = await fixture.NewPageAsync();
        await page.GotoInteractiveAsync("/movies/scenes?view=highlights");
        await page.EvaluateAsync($$"""
            () => {
                localStorage.setItem('javbuddy-clip-loop', '{{(loop ? 1 : 0)}}');
                window.videoLoads = 0;
                document.addEventListener('emptied', e => { if (e.target.matches?.('{{Video}}')) window.videoLoads++; }, true);
            }
            """);
        await page.Locator(".scene-wall-search").FillAsync(code);
        await page.Locator(".scene-wall-card-highlight", new() { HasText = code }).ClickAsync();
        return page;
    }

    private static Task<int> LoadsAsync(IPage page) => page.EvaluateAsync<int>("() => window.videoLoads");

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
    private static Task WriteVideoWithoutPictureAsync(string path) => RunFfmpegAsync(
        "-f", "lavfi", "-i", "testsrc2=s=160x90:r=25:d=3", "-f", "lavfi", "-i", "sine=440:d=3",
        "-c:v", "mpeg4", "-c:a", "libopus", "-f", "mp4", path);

    // 25 frames per second, a keyframe every 5 s. Every byte of the frames n that `damaged` picks is changed.
    private static Task WriteDamagedVideoAsync(string path, string damaged, int seconds = 15) => RunFfmpegAsync(
        "-f", "lavfi", "-i", $"testsrc2=s=160x90:r=25:d={seconds}", "-f", "lavfi", "-i", $"sine=440:d={seconds}",
        "-c:v", "libvpx", "-g", "125", "-keyint_min", "125", "-deadline", "realtime", "-cpu-used", "8", "-b:v", "200k",
        "-bsf:v", $"noise=amount='if({damaged},1,0)'", "-c:a", "libopus", "-f", "webm", path);

    private static async Task RunFfmpegAsync(params string[] args)
    {
        using var process = Process.Start(new ProcessStartInfo("ffmpeg", ["-v", "error", "-nostdin", "-y", .. args])
        { RedirectStandardError = true })!;
        var stderr = await process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        Assert.True(process.ExitCode == 0, $"ffmpeg failed: {stderr}");
    }
}
