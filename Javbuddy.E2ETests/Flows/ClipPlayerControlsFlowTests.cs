using Javbuddy.E2ETests.Fixtures;
using Javbuddy.E2ETests.Support;
using Javbuddy.Models;
using Javbuddy.Services.Scenes;
using Microsoft.Extensions.DependencyInjection;
using static Microsoft.Playwright.Assertions;

namespace Javbuddy.E2ETests.Flows;

/// <summary>The clip player's control bar matches the movie player's scrub bar: the CC button sits in it beside the
/// volume rather than floating over the video (the player column hands it to ClipControls), and the volume slider
/// pops up over the speaker icon on hover instead of showing permanently.</summary>
[Collection(E2ECollection.Name)]
public class ClipPlayerControlsFlowTests(E2EFixture fixture)
{
    private async Task<Microsoft.Playwright.IPage> OpenClipAsync(string code)
    {
        var movie = await DbSeeding.SeedMovieAsync(fixture.DbFactory, code, MovieStatus.Got);
        await using (var db = await fixture.DbFactory.CreateDbContextAsync())
        {
            var m = (await db.Movies.FindAsync(movie.Id))!;
            m.MediaDurationSeconds = 3;
            await db.SaveChangesAsync();
            await DbSeeding.SeedPlayableVideoAsync(fixture.App.Services, fixture.DbFactory, m);
        }
        await File.WriteAllTextAsync(Path.Combine(DbSeeding.PlayableLibraryRoot, movie.Code, movie.Code + ".en.srt"),
            "1\n00:00:00,000 --> 00:00:02,000\nHello\n");
        using (var scope = fixture.App.Services.CreateScope())
        {
            await scope.ServiceProvider.GetRequiredService<IMovieHighlightService>().AddHighlightAsync(movie.Id, 0.5, 2.5, code);
        }

        var page = await fixture.NewPageAsync();
        await page.GotoInteractiveAsync("/movies/scenes?view=highlights");
        // Loop on, so the 2 s clip doesn't close itself under the assertions.
        await page.EvaluateAsync("() => localStorage.setItem('javbuddy-clip-loop', '1')");
        await page.Locator(".scene-wall-card-highlight", new() { HasText = code }).ClickAsync();
        await page.WaitForFunctionAsync("() => { const v = document.querySelector('video.video-player-video'); return v && v.readyState >= 2 && !v.error; }");
        await Expect(page.Locator(".clip-controls-time")).Not.ToBeEmptyAsync();
        return page;
    }

    [Fact]
    public async Task ClipPlayer_ShowsTheCcButtonInItsControlBar()
    {
        var page = await OpenClipAsync("E2E-CLIPCC-1");
        var cc = page.Locator(".clip-controls .video-player-subtitles-in-bar .video-player-subtitles-button");
        await Expect(cc).ToBeVisibleAsync();
        await Expect(page.Locator(".video-player-subtitles-overlay")).ToHaveCountAsync(0);

        // Beside the volume: on the controls' row, before the mute button.
        var ccBox = (await cc.BoundingBoxAsync())!;
        var muteBox = (await page.Locator(".clip-controls-mute").BoundingBoxAsync())!;
        Assert.True(ccBox.X + ccBox.Width <= muteBox.X + 1, "The CC button should sit before the mute button.");

        await cc.ClickAsync();
        await Expect(page.Locator(".video-player-subtitles-menu")).ToBeVisibleAsync();
        await page.AssertNoBlazorErrorAsync();
    }

    [Fact]
    public async Task ClipPlayer_VolumeSliderPopsUpOverTheSpeakerIconOnHover()
    {
        var page = await OpenClipAsync("E2E-CLIPVOL-1");
        var slider = page.Locator(".clip-controls-volume");
        await Expect(slider).ToBeHiddenAsync();

        await page.Locator(".clip-controls-mute").HoverAsync();

        await Expect(slider).ToBeVisibleAsync();
        var sliderBox = (await slider.BoundingBoxAsync())!;
        var muteBox = (await page.Locator(".clip-controls-mute").BoundingBoxAsync())!;
        Assert.True(sliderBox.Y + sliderBox.Height <= muteBox.Y + 1, "The slider should float above the speaker icon.");

        await page.Mouse.MoveAsync(5, 5);
        await Expect(slider).ToBeHiddenAsync();
    }

    /// <summary>A failed Next leaves the player on its clip. The script had handed the clip over by then and must take it
    /// back, or every button and the clip's end stay dead. It runs here against a stand-in for .NET whose first answer
    /// comes late and is that the clip stays, and whose second fails.</summary>
    [Fact]
    public async Task ClipControls_GoOnWithAClipThatStays()
    {
        var page = await OpenClipAsync("E2E-CLIPSTAY-1");
        await page.EvaluateAsync("""
            async () => {
                const module = await import(new URL('./Components/Shared/ClipControls.razor.js', document.baseURI).href);
                localStorage.removeItem('javbuddy-clip-loop');
                window.calls = [];
                const answers = [() => new Promise((resolve) => { window.answer = resolve; }), () => Promise.reject(new Error('gone'))];
                const dotnet = { invokeMethodAsync: (method) => { window.calls.push(method); return (answers.shift() ?? (() => Promise.resolve(false)))(); } };
                document.querySelector('video.video-player-video').pause();
                const controls = document.querySelector('.clip-controls').cloneNode(true);
                document.querySelector('.clip-controls').replaceWith(controls);
                module.init(controls, dotnet, { videoSelector: 'video.video-player-video', startSeconds: 0.5, endSeconds: 1.5, playlist: true, hasPrevious: true }, 'e2e-stay');
            }
            """);
        Task ExpectCallsAsync(string calls) => page.WaitForFunctionAsync("calls => window.calls.join() === calls", calls);
        Task ExpectPausedAtTheEndAsync() => page.WaitForFunctionAsync("() => { const v = document.querySelector('video.video-player-video'); return v.paused && v.currentTime >= 1.4; }");

        // Its end asks for the next clip once; Next is ignored until that is answered, and works again afterwards.
        await ExpectCallsAsync("ClipEndedAsync");
        await page.Keyboard.PressAsync("n");
        await ExpectCallsAsync("ClipEndedAsync");
        await page.EvaluateAsync("() => window.answer(false)");
        await ExpectPausedAtTheEndAsync();
        await page.Keyboard.PressAsync("n");
        await ExpectCallsAsync("ClipEndedAsync,NextAsync");

        // Play restarts the clip, which ends at its end again, and only once.
        await page.Locator(".clip-controls-play").ClickAsync();
        await page.WaitForFunctionAsync("() => document.querySelector('video.video-player-video').currentTime < 1.2");
        await ExpectCallsAsync("ClipEndedAsync,NextAsync,RestartedAsync,ClipEndedAsync");
        await ExpectPausedAtTheEndAsync();
        await page.WaitForTimeoutAsync(500);
        await ExpectCallsAsync("ClipEndedAsync,NextAsync,RestartedAsync,ClipEndedAsync");
    }

    /// <summary>A lost connection leaves a call unanswered. The script then asks whether the clip was left, against a
    /// stand-in for .NET again, and the first call's answer, should it still come, counts for nothing.</summary>
    [Fact]
    public async Task ClipControls_AskAgainAfterALostConnection_AndIgnoreALateAnswer()
    {
        var page = await OpenClipAsync("E2E-CLIPLATE-1");
        var calls = await page.EvaluateAsync<string[]>("""
            async () => {
                const module = await import(new URL('./Components/Shared/ClipControls.razor.js', document.baseURI).href);
                const settle = () => new Promise((resolve) => setTimeout(resolve, 50));
                const connection = (state) => document.dispatchEvent(new CustomEvent('components-reconnect-state-changed', { detail: { state } }));
                const calls = [];
                const answers = [];
                const dotnet = { invokeMethodAsync: (method, clip) => { calls.push(`${method} ${clip}`); return new Promise((resolve) => answers.push(resolve)); } };
                document.querySelector('video.video-player-video').pause();
                const controls = document.querySelector('.clip-controls').cloneNode(true);
                document.querySelector('.clip-controls').replaceWith(controls);
                const options = { videoSelector: 'video.video-player-video', startSeconds: 0.5, endSeconds: 2.5, playlist: true, hasPrevious: true, clip: 'a' };
                module.init(controls, dotnet, options, 'e2e-late');
                document.querySelector('video.video-player-video').pause();
                const next = async () => {
                    document.body.dispatchEvent(new KeyboardEvent('keydown', { key: 'n', bubbles: true }));
                    await settle();
                };

                // With nothing to wait for, a reconnect asks nothing.
                connection('show');
                connection('hide');
                await next();
                // The answer is lost; until .NET says the clip stays, Next is ignored.
                connection('show');
                connection('hide');
                await next();
                answers[1](false);
                await settle();
                await next();
                // The first call's late answer isn't the third's.
                answers[0](false);
                await settle();
                await next();
                // Another clip is on by the time the last one is answered.
                module.init(controls, dotnet, { ...options, clip: 'b' }, 'e2e-late');
                document.querySelector('video.video-player-video').pause();
                await next();
                answers[2](false);
                await settle();
                await next();
                // .NET has left b, but its call that starts the next clip was lost: asks on every reconnect until it comes.
                answers[3](true);
                await settle();
                connection('hide');
                answers[4](true);
                await settle();
                connection('hide');
                module.dispose('e2e-late');
                connection('hide');
                await settle();
                return calls;
            }
            """);

        Assert.Equal(["NextAsync a", "HasLeftAsync a", "NextAsync a", "NextAsync b", "HasLeftAsync b", "HasLeftAsync b"], calls);
    }

    /// <summary>The same clip started again, because its place changed or .NET repeated a call that did arrive, is left as
    /// it is; another one plays from its start.</summary>
    [Fact]
    public async Task ClipControls_StartedAgainOnTheSameClip_KeepItsPlayback()
    {
        var page = await OpenClipAsync("E2E-CLIPSAME-1");
        var states = await page.EvaluateAsync<string[]>("""
            async () => {
                const module = await import(new URL('./Components/Shared/ClipControls.razor.js', document.baseURI).href);
                const settle = () => new Promise((resolve) => setTimeout(resolve, 200));
                const video = document.querySelector('video.video-player-video');
                const controls = document.querySelector('.clip-controls').cloneNode(true);
                document.querySelector('.clip-controls').replaceWith(controls);
                const states = [];
                const init = async (options) => {
                    module.init(controls, { invokeMethodAsync: () => new Promise(() => { }) },
                        { videoSelector: 'video.video-player-video', startSeconds: 0.5, endSeconds: 2.5, playlist: true, ...options }, 'e2e-same');
                    await settle();
                    states.push(`${video.paused ? 'paused' : 'playing'} ${video.currentTime >= 1.9 ? 'there' : 'from its start'}`);
                };
                await init({ clip: 'a' });
                video.pause();
                video.currentTime = 2;
                await settle();
                await init({ clip: 'a', hasPrevious: true });
                await init({ clip: 'b', hasPrevious: true });
                module.dispose('e2e-same');
                return states;
            }
            """);

        Assert.Equal(["playing from its start", "paused there", "playing from its start"], states);
    }

    /// <summary>A clip's end that got lost with the connection is told again, once .NET has said the clip is still on. When
    /// the next one then can't be loaded, that is it.</summary>
    [Fact]
    public async Task ClipControls_TellALostEndAgain_ButNotOneThatFailed()
    {
        var page = await OpenClipAsync("E2E-CLIPEND-1");
        var calls = await page.EvaluateAsync<string[]>("""
            async () => {
                const module = await import(new URL('./Components/Shared/ClipControls.razor.js', document.baseURI).href);
                localStorage.removeItem('javbuddy-clip-loop');
                const settle = () => new Promise((resolve) => setTimeout(resolve, 50));
                const reconnect = () => document.dispatchEvent(new CustomEvent('components-reconnect-state-changed', { detail: { state: 'hide' } }));
                const calls = [];
                const answers = [];
                const dotnet = { invokeMethodAsync: (method, clip) => { calls.push(`${method} ${clip}`); return new Promise((resolve) => answers.push(resolve)); } };
                const video = document.querySelector('video.video-player-video');
                video.pause();
                const controls = document.querySelector('.clip-controls').cloneNode(true);
                document.querySelector('.clip-controls').replaceWith(controls);
                module.init(controls, dotnet, { videoSelector: 'video.video-player-video', startSeconds: 0.5, endSeconds: 1, playlist: true, hasPrevious: true, clip: 'a' }, 'e2e-end');
                for (let i = 0; i < 100 && calls.length === 0; i++) await settle();

                // Lost, and so is the first question about it.
                reconnect();
                reconnect();
                answers[2](false);
                await settle();
                // Told again; now the next clip fails to load.
                answers[3](false);
                await settle();
                reconnect();
                await settle();
                module.dispose('e2e-end');
                return [...calls, video.paused ? 'paused' : 'playing'];
            }
            """);

        Assert.Equal(["ClipEndedAsync a", "HasLeftAsync a", "HasLeftAsync a", "ClipEndedAsync a", "paused"], calls);
    }
}
