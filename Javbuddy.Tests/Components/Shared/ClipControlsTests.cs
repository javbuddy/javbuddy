using Bunit;
using Javbuddy.Components.Shared;
using Javbuddy.Services.Trickplay;
using Microsoft.AspNetCore.Components;

namespace Javbuddy.Tests.Components.Shared;

public class ClipControlsTests : BunitContext
{
    private const string ModulePath = "./Components/Shared/ClipControls.razor.js";
    private static readonly TrickplayLayout Trickplay = new(320, 180, 5, 5, 100, 10000, 1000, "http://jf/tile_{index}.jpg");

    private readonly BunitJSModuleInterop module;

    public ClipControlsTests()
    {
        module = JSInterop.SetupModule(ModulePath);
        module.Mode = JSRuntimeMode.Loose;
    }

    private IRenderedComponent<ClipControls> RenderControls(TrickplayLayout? trickplay = null, double? end = 100.5, Action? onEnded = null) =>
        Render<ClipControls>(p => p
            .Add(x => x.VideoSelector, "video.video-player-video")
            .Add(x => x.StartSeconds, 90d)
            .Add(x => x.EndSeconds, end)
            .Add(x => x.Trickplay, trickplay)
            .Add(x => x.OnEnded, onEnded ?? (() => { })));

    [Fact]
    public void RendersTheClipControls_AndHandsTheRangeToTheModule()
    {
        var cut = RenderControls(Trickplay);

        foreach (var selector in new[] { ".clip-controls-play", ".clip-controls-track", ".clip-controls-time", ".clip-controls-mute", ".clip-controls-volume", ".clip-controls-loop", ".clip-controls-fullscreen" })
        {
            Assert.Single(cut.FindAll(selector));
        }
        var init = Assert.Single(module.Invocations, i => i.Identifier == "init");
        var options = Assert.IsType<ClipControls.ClipRange>(init.Arguments[2]);
        Assert.Equal(new ClipControls.ClipRange("video.video-player-video", 90, 100.5, Trickplay, Playlist: false, HasPrevious: false), options);
        Assert.Empty(cut.FindAll(".clip-controls-prev, .clip-controls-next"));
    }

    [Fact]
    public void TheCcButtonTheColumnHandsDown_SitsBeforeTheMuteButton()
    {
        var cut = Render<CascadingValue<RenderFragment?>>(p => p
            .Add(x => x.Name, "PlayerExtraControls")
            .Add(x => x.Value, (RenderFragment)(b => b.AddMarkupContent(0, "<button class=\"test-cc\"></button>")))
            .AddChildContent<ClipControls>(c => c
                .Add(x => x.VideoSelector, "video.video-player-video")
                .Add(x => x.OnEnded, () => { })));

        var bar = cut.Find(".clip-controls");
        var children = bar.Children.Select(e => e.ClassList.Contains("test-cc") ? "cc" : e.ClassList.Contains("clip-controls-volume-group") ? "volume" : "").Where(x => x != "").ToList();
        Assert.Equal(["cc", "volume"], children);
    }

    [Fact]
    public void Highlights_AreCutToTheClip_WhichRunsToTheMoviesEndWithoutAnEnd()
    {
        // An open-ended clip at 1:30 of a 3:00 movie is 1:30 long.
        var cut = Render<ClipControls>(p => p
            .Add(x => x.VideoSelector, "video.video-player-video")
            .Add(x => x.StartSeconds, 90d)
            .Add(x => x.EndSeconds, (double?)null)
            .Add(x => x.MovieDurationSeconds, 180d)
            .Add(x => x.Highlights, [new Javbuddy.Services.Scenes.HighlightItem(1, 1, "Kiss", null, 80, 135, false, 2)]));

        var segment = cut.Find(".clip-controls-track-wrap .highlight-segment");
        Assert.Equal("0", segment.GetAttribute("data-start"));
        Assert.Equal("left:0%;width:50%;top:0px", segment.GetAttribute("style"));
    }

    [Fact]
    public void WithoutHighlights_ThereIsNoHighlightTrack() =>
        Assert.Empty(RenderControls().FindAll(".highlight-segments"));

    [Fact]
    public async Task InAPlaylist_PreviousAndNext_AreOfferedAndPassedOn()
    {
        var previous = 0;
        var next = 0;
        var cut = Render<ClipControls>(p => p
            .Add(x => x.VideoSelector, "video.video-player-video")
            .Add(x => x.StartSeconds, 90d)
            .Add(x => x.EndSeconds, 100.5)
            .Add(x => x.HasPrevious, true)
            .Add(x => x.OnPrevious, () => previous++)
            .Add(x => x.OnNext, () => next++));

        Assert.Single(cut.FindAll(".clip-controls-prev"));
        Assert.Single(cut.FindAll(".clip-controls-next"));
        var options = Assert.IsType<ClipControls.ClipRange>(Assert.Single(module.Invocations, i => i.Identifier == "init").Arguments[2]);
        Assert.True(options.Playlist);
        Assert.True(options.HasPrevious);

        await cut.InvokeAsync(() => cut.Instance.PreviousAsync(null));
        await cut.InvokeAsync(() => cut.Instance.NextAsync(null));

        Assert.Equal((1, 1), (previous, next));
    }

    [Fact]
    public async Task HandingOver_SaysWhetherTheClipWasLeft_SoTheModuleGoesOnWithOneThatStays()
    {
        IRenderedComponent<ClipControls>? cut = null;
        var moves = false;
        void Move()
        {
            if (moves) cut!.Render(p => p.Add(x => x.ClipKey, cut!.Instance.ClipKey + "+"));
        }
        cut = Render<ClipControls>(p => p
            .Add(x => x.VideoSelector, "video.video-player-video")
            .Add(x => x.ClipKey, "Scene:1")
            .Add(x => x.OnEnded, Move)
            .Add(x => x.OnPrevious, Move)
            .Add(x => x.OnNext, Move));

        Func<string?, Task<bool>>[] handOvers = [cut.Instance.ClipEndedAsync, cut.Instance.NextAsync, cut.Instance.PreviousAsync];
        foreach (var handOver in handOvers) Assert.False(await cut.InvokeAsync(() => handOver(cut.Instance.ClipKey)));
        moves = true;
        foreach (var handOver in handOvers) Assert.True(await cut.InvokeAsync(() => handOver(cut.Instance.ClipKey)));
    }

    [Fact]
    public async Task AfterALostConnection_AClipIsLeftOnlyOnce()
    {
        IRenderedComponent<ClipControls>? cut = null;
        var loading = new TaskCompletionSource();
        var moves = 0;
        cut = Render<ClipControls>(p => p
            .Add(x => x.VideoSelector, "video.video-player-video")
            .Add(x => x.ClipKey, "Scene:1")
            .Add(x => x.OnNext, async () =>
            {
                await loading.Task;
                cut!.Render(q => q.Add(x => x.ClipKey, $"Scene:{++moves + 1}"));
            }));
        Assert.Equal("Scene:1", Assert.IsType<ClipControls.ClipRange>(Assert.Single(module.Invocations, i => i.Identifier == "init").Arguments[2]).Clip);
        // A call that never got here.
        Assert.False(await cut.InvokeAsync(() => cut.Instance.HasLeftAsync("Scene:1")));

        // One that did, asked about before the next clip has loaded.
        var next = cut.InvokeAsync(() => cut.Instance.NextAsync("Scene:1"));
        var asked = cut.InvokeAsync(() => cut.Instance.HasLeftAsync("Scene:1"));
        Assert.False(asked.IsCompleted);
        loading.SetResult();
        Assert.True(await asked);
        Assert.True(await next);

        // The same press once more is still about the first clip.
        Assert.True(await cut.InvokeAsync(() => cut.Instance.NextAsync("Scene:1")));
        Assert.Equal(1, moves);
    }

    [Fact]
    public async Task AskedAboutAClipLeftBefore_StartsTheModuleOnThePresentOne_OnceItsVideoIsThere()
    {
        List<string?> Started() => [.. module.Invocations.Where(i => i.Identifier == "init").Select(i => ((ClipControls.ClipRange)i.Arguments[2]!).Clip)];
        var cut = Render<ClipControls>(p => p
            .Add(x => x.VideoSelector, "video.video-player-video")
            .Add(x => x.ClipKey, "Scene:1")
            .Add(x => x.OnNext, () => { }));
        Task<bool> AskAsync(string clip) => cut.InvokeAsync(() => cut.Instance.HasLeftAsync(clip));

        // Its video is still loading, so the module hasn't been told of the second clip yet and will be.
        cut.Render(p => p.Add(x => x.ClipKey, "Scene:2").Add(x => x.StreamReady, false));
        Assert.True(await AskAsync("Scene:1"));
        Assert.Equal(["Scene:1"], Started());
        cut.Render(p => p.Add(x => x.StreamReady, true));
        Assert.Equal(["Scene:1", "Scene:2"], Started());

        // Still asking about the first: that call was lost.
        Assert.True(await AskAsync("Scene:1"));
        Assert.Equal(["Scene:1", "Scene:2", "Scene:2"], Started());

        Assert.False(await AskAsync("Scene:2"));
        Assert.Equal(3, Started().Count);
    }

    [Fact]
    public async Task HandingOver_ThatClosesThePlayer_LeavesTheClip()
    {
        ClipControls? controls = null;
        var cut = RenderControls(onEnded: () => _ = controls!.DisposeAsync().AsTask());
        controls = cut.Instance;

        Assert.True(await cut.InvokeAsync(() => controls.ClipEndedAsync(null)));
    }

    [Fact]
    public void AnotherClipWithTheSameRange_StillReinitialisesTheModule()
    {
        // e.g. two single-scene movies in a row: both scenes run 0 → the end of their file.
        var cut = Render<ClipControls>(p => p
            .Add(x => x.VideoSelector, "video.video-player-video")
            .Add(x => x.ClipKey, "Scene:1")
            .Add(x => x.EndSeconds, (double?)null)
            .Add(x => x.HasPrevious, true)
            .Add(x => x.OnNext, () => { }));

        cut.Render(p => p.Add(x => x.ClipKey, "Scene:2"));

        Assert.Equal(2, module.Invocations.Count(i => i.Identifier == "init"));
    }

    [Fact]
    public void AnotherClip_WaitsForItsVideo_BeforeReinitialising()
    {
        var cut = RenderControls();

        // Another movie's clip: the player still shows the previous video until its stream is ready.
        cut.Render(p => p.Add(x => x.StartSeconds, 30d).Add(x => x.StreamReady, false));
        Assert.Single(module.Invocations, i => i.Identifier == "init");

        cut.Render(p => p.Add(x => x.StreamReady, true));
        var options = Assert.IsType<ClipControls.ClipRange>(module.Invocations.Where(i => i.Identifier == "init").Last().Arguments[2]);
        Assert.Equal(30d, options.StartSeconds);
    }

    [Fact]
    public void AnotherClip_ReinitialisesTheModuleWithItsRange()
    {
        var cut = RenderControls();

        cut.Render(p => p.Add(x => x.StartSeconds, 200d).Add(x => x.EndSeconds, 230d));

        var inits = module.Invocations.Where(i => i.Identifier == "init").ToList();
        Assert.Equal(2, inits.Count);
        var options = Assert.IsType<ClipControls.ClipRange>(inits[1].Arguments[2]);
        Assert.Equal((200d, (double?)230d), (options.StartSeconds, options.EndSeconds));
    }

    [Theory]
    [InlineData(true, "true")]
    [InlineData(false, "false")]
    public void TheRememberedLoopChoice_IsShown(bool remembered, string pressed)
    {
        module.Setup<bool>("init", _ => true).SetResult(remembered);

        var cut = RenderControls();

        Assert.Equal(pressed, cut.Find(".clip-controls-loop").GetAttribute("aria-pressed"));
    }

    [Fact]
    public void Loop_Toggles_AndIsPassedOnToBeRemembered()
    {
        var cut = RenderControls();

        cut.Find(".clip-controls-loop").Click();

        Assert.Equal("true", cut.Find(".clip-controls-loop").GetAttribute("aria-pressed"));
        var setLoop = Assert.Single(module.Invocations, i => i.Identifier == "setLoop");
        Assert.Equal(true, setLoop.Arguments[1]);
        Assert.Equal(Assert.Single(module.Invocations, i => i.Identifier == "init").Arguments[3], setLoop.Arguments[0]);
    }

    [Fact]
    public async Task Dispose_UsesTheSameStringKeyAsInit()
    {
        var cut = RenderControls();

        await cut.Instance.DisposeAsync();

        // Keyed by a string, not the element: the element has left the DOM by the time this runs, where Blazor
        // can't resolve it, so the window Space/F/N/P handlers would stay bound to the old video.
        var init = Assert.Single(module.Invocations, i => i.Identifier == "init");
        var dispose = Assert.Single(module.Invocations, i => i.Identifier == "dispose");
        Assert.IsType<string>(dispose.Arguments[0]);
        Assert.Equal(init.Arguments[3], dispose.Arguments[0]);
    }

    [Fact]
    public async Task ReachingTheEnd_WithoutLoop_FiresOnEnded()
    {
        var ended = false;
        var cut = RenderControls(onEnded: () => ended = true);

        await cut.InvokeAsync(() => cut.Instance.ClipEndedAsync(null));

        Assert.True(ended);
    }

    [Fact]
    public void TrickplayArrivingLater_IsHandedToTheModule()
    {
        var cut = RenderControls();

        cut.Render(p => p.Add(x => x.Trickplay, Trickplay));

        Assert.Equal(Trickplay, Assert.Single(module.Invocations, i => i.Identifier == "setTrickplay").Arguments[1]);
    }
}
