using Bunit;
using Javbuddy.Components.Shared;
using Javbuddy.Services.Movies;
using Javbuddy.Services.Trickplay;
using Microsoft.AspNetCore.Components;

namespace Javbuddy.Tests.Components.Shared;

public class VideoPlayerColumnTests : BunitContext
{
    private static readonly TrickplayLayout Trickplay = new(
        Width: 320, Height: 180, TileWidth: 10, TileHeight: 10, ThumbnailCount: 18, IntervalMs: 10000,
        DurationSeconds: 180, TileUrlTemplate: "/trickplay/1/0123456789abcdef/{index}.webp");

    public VideoPlayerColumnTests()
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
    }

    private static readonly IReadOnlyList<SubtitleTrack> TwoTracks =
        [new("/subtitles/movies/1/0", "English", "en"), new("/subtitles/movies/1/1", "Japanese", "ja")];

    [Fact]
    public void Subtitles_RenderAsTracks_WithOnlyTheFirstDefault_AndACcButton()
    {
        var cut = Render<VideoPlayerColumn>(p => p
            .Add(x => x.VideoClass, "test-video")
            .Add(x => x.Src, "/stream/movies/1")
            .Add(x => x.Subtitles, TwoTracks));

        var tracks = cut.FindAll("video track");
        Assert.Equal(["/subtitles/movies/1/0", "/subtitles/movies/1/1"], tracks.Select(t => t.GetAttribute("src")));
        Assert.True(tracks[0].HasAttribute("default"));
        Assert.False(tracks[1].HasAttribute("default"));
        Assert.Contains("player-menu-button-on", cut.Find(".player-menu-subtitles .player-menu-button").ClassList);
    }

    [Fact]
    public void NoSubtitles_OrVrMode_ShowsNoCcButton()
    {
        var none = Render<VideoPlayerColumn>(p => p.Add(x => x.VideoClass, "v").Add(x => x.Src, "/s"));
        var vr = Render<VideoPlayerColumn>(p => p.Add(x => x.VideoClass, "v").Add(x => x.Src, "/s")
            .Add(x => x.Subtitles, TwoTracks).Add(x => x.VrView, "equirect"));

        Assert.Empty(none.FindAll(".player-menu-subtitles .player-menu-button"));
        Assert.Empty(vr.FindAll(".player-menu-subtitles .player-menu-button"));
    }

    [Fact]
    public void WithTheScrubBarControls_TheCcButtonSitsInTheBarBeforeTheMute()
    {
        var cut = Render<VideoPlayerColumn>(p => p
            .Add(x => x.VideoClass, "test-video")
            .Add(x => x.Src, "/stream/movies/1")
            .Add(x => x.DurationSeconds, 180d)
            .Add(x => x.ShowTimeline, true)
            .Add(x => x.Subtitles, TwoTracks));

        Assert.Single(cut.FindAll(".scrub-bar .player-menu-subtitles.player-menu-in-bar .player-menu-button"));
        Assert.Empty(cut.FindAll(".video-player-corner"));
        Assert.Contains("player-menu-subtitles", cut.Find(".scrub-bar-volume-group").PreviousElementSibling!.ClassList);
    }

    [Fact]
    public void CcMenu_ListsOffAndTheTracks_AndPicksOne()
    {
        var cut = Render<VideoPlayerColumn>(p => p
            .Add(x => x.VideoClass, "test-video")
            .Add(x => x.Src, "/stream/movies/1")
            .Add(x => x.Subtitles, TwoTracks));

        Assert.Empty(cut.FindAll(".player-menu-panel"));
        cut.Find(".player-menu-subtitles .player-menu-button").Click();
        var items = cut.FindAll(".player-menu-item");
        Assert.Equal(["Off", "English", "Japanese", "Small", "Medium", "Large", "Extra large", "Transparent", "Semi-transparent", "Solid"],
            items.Select(i => i.TextContent.Replace("✓", "").Trim()));
        Assert.Equal("true", items[1].GetAttribute("aria-checked"));

        items[2].Click();

        Assert.Empty(cut.FindAll(".player-menu-panel"));
        Assert.Contains("Japanese", cut.Find(".player-menu-subtitles .player-menu-button").GetAttribute("title"));
        JSInterop.VerifyInvoke("setSubtitleTrack", 2); // once for the new tracks, once for the pick
        JSInterop.VerifyInvoke("saveSubtitlePrefs");
    }

    [Fact]
    public void CcMenu_Off_TurnsSubtitlesOff_AndTheNextClipStaysOff()
    {
        var cut = Render<VideoPlayerColumn>(p => p
            .Add(x => x.VideoClass, "test-video")
            .Add(x => x.Src, "/stream/movies/1")
            .Add(x => x.Subtitles, TwoTracks));
        cut.Find(".player-menu-subtitles .player-menu-button").Click();
        cut.FindAll(".player-menu-item")[0].Click();
        Assert.DoesNotContain("player-menu-button-on", cut.Find(".player-menu-subtitles .player-menu-button").ClassList);

        cut.Render(p => p.Add(x => x.Subtitles, [new SubtitleTrack("/subtitles/movies/2/0", "French", "fr")]));

        Assert.DoesNotContain("player-menu-button-on", cut.Find(".player-menu-subtitles .player-menu-button").ClassList);
        Assert.False(cut.Find("video track").HasAttribute("default"));
    }

    [Fact]
    public void CcMenu_SizeAndBackground_AreAppliedAndSaved()
    {
        var cut = Render<VideoPlayerColumn>(p => p
            .Add(x => x.VideoClass, "test-video")
            .Add(x => x.Src, "/stream/movies/1")
            .Add(x => x.Subtitles, TwoTracks));
        cut.Find(".player-menu-subtitles .player-menu-button").Click();

        cut.FindAll(".player-menu-item").First(i => i.TextContent.Contains("Large")).Click();
        cut.FindAll(".player-menu-item").First(i => i.TextContent.Contains("Solid")).Click();

        var style = JSInterop.Invocations.Where(i => i.Identifier == "applySubtitleStyle").Last();
        Assert.Equal(["video.test-video", "large", "solid"], style.Arguments.Select(a => a?.ToString()));
        Assert.Equal(2, JSInterop.Invocations.Count(i => i.Identifier == "saveSubtitlePrefs"));
    }

    [Fact]
    public void ChangingTheTracks_ResetsToTheFirst_AndAlwaysSetsTheTrack()
    {
        var cut = Render<VideoPlayerColumn>(p => p
            .Add(x => x.VideoClass, "test-video")
            .Add(x => x.Src, "/stream/movies/1")
            .Add(x => x.Subtitles, TwoTracks));
        cut.Find(".player-menu-subtitles .player-menu-button").Click();
        cut.FindAll(".player-menu-item")[2].Click();

        cut.Render(p => p.Add(x => x.Subtitles, [new SubtitleTrack("/subtitles/movies/1/0?fileId=2", "French", "fr")]));
        Assert.Contains("player-menu-button-on", cut.Find(".player-menu-subtitles .player-menu-button").ClassList);

        var before = JSInterop.Invocations.Count(i => i.Identifier == "setSubtitleTrack");
        cut.Render(p => p.Add(x => x.Subtitles, []));
        Assert.True(JSInterop.Invocations.Count(i => i.Identifier == "setSubtitleTrack") > before);
    }

    [Fact]
    public void WithoutSrc_OnlyTheChildContentIsShown()
    {
        var cut = Render<VideoPlayerColumn>(p => p
            .Add(x => x.VideoClass, "test-video")
            .Add(x => x.Trickplay, Trickplay)
            .AddChildContent("<img class=\"test-poster\" />"));

        Assert.Single(cut.FindAll(".video-player-area .test-poster"));
        Assert.Empty(cut.FindAll("video"));
        Assert.Empty(cut.FindAll(".scrub-bar"));
    }

    [Fact]
    public void WithoutTrickplayOrTimeline_TheNativeSeekBarStays()
    {
        var shown = new List<bool>();
        var cut = Render<VideoPlayerColumn>(p => p
            .Add(x => x.VideoClass, "test-video")
            .Add(x => x.Src, "/stream/movies/1")
            .Add(x => x.DurationSeconds, 180d)
            .Add(x => x.ScrubBarShownChanged, shown.Add));

        var video = cut.Find("video.test-video");
        Assert.DoesNotContain("video-player-scrub", video.ClassList);
        Assert.False(video.HasAttribute("controlslist"));
        Assert.Empty(cut.FindAll(".scrub-bar"));
        Assert.Equal([false], shown);
    }

    [Fact]
    public void WithTheTimeline_TheScrubBarReplacesTheNativeSeekBar_AndTakesTheTrickplayOnceItLoads()
    {
        var shown = new List<bool>();
        var cut = Render<VideoPlayerColumn>(p => p
            .Add(x => x.VideoClass, "test-video")
            .Add(x => x.Src, "/stream/movies/1")
            .Add(x => x.DurationSeconds, 180d)
            .Add(x => x.ShowTimeline, true)
            .Add(x => x.ScrubBarShownChanged, shown.Add));

        var scrubBar = cut.FindComponent<ScrubBar>();
        Assert.Null(scrubBar.Instance.Trickplay);
        Assert.Equal("video.test-video", scrubBar.Instance.VideoSelector);
        Assert.Contains("video-player-scrub", cut.Find("video.test-video").ClassList);
        Assert.Equal([true], shown);

        cut.Render(p => p.Add(x => x.Trickplay, Trickplay));

        Assert.Same(Trickplay, cut.FindComponent<ScrubBar>().Instance.Trickplay);
        Assert.Equal([true], shown);
    }

    [Fact]
    public void TheHostsControls_ReplaceTheScrubBar()
    {
        RenderFragment controls = b => b.AddMarkupContent(0, "<div class=\"test-controls\"></div>");
        var cut = Render<VideoPlayerColumn>(p => p
            .Add(x => x.VideoClass, "test-video")
            .Add(x => x.Src, "/stream/movies/1")
            .Add(x => x.Trickplay, Trickplay)
            .Add(x => x.NativeControls, false)
            .Add(x => x.Controls, controls));

        Assert.Single(cut.FindAll(".video-player-column > .test-controls"));
        Assert.Empty(cut.FindAll(".scrub-bar"));
        Assert.False(cut.Find("video.test-video").HasAttribute("controls"));
    }

    [Fact]
    public void TheHostsControls_GetTheCcButtonToPlaceInTheirBar_InsteadOfTheFloatingOne()
    {
        var cut = Render<VideoPlayerColumn>(p => p
            .Add(x => x.VideoClass, "test-video")
            .Add(x => x.Src, "/stream/movies/1")
            .Add(x => x.NativeControls, false)
            .Add(x => x.Subtitles, TwoTracks)
            .Add(x => x.Controls, (RenderFragment)(b =>
            {
                b.OpenComponent<ExtraControlsProbe>(0);
                b.CloseComponent();
            })));

        Assert.Empty(cut.FindAll(".video-player-corner"));
        Assert.Single(cut.FindAll(".probe .player-menu-subtitles.player-menu-in-bar .player-menu-button"));
    }

    [Fact]
    public void TheHostsControls_GetNoCcButton_WithoutSubtitles()
    {
        var cut = Render<VideoPlayerColumn>(p => p
            .Add(x => x.VideoClass, "test-video")
            .Add(x => x.Src, "/stream/movies/1")
            .Add(x => x.NativeControls, false)
            .Add(x => x.Controls, (RenderFragment)(b =>
            {
                b.OpenComponent<ExtraControlsProbe>(0);
                b.CloseComponent();
            })));

        Assert.Empty(cut.FindAll(".player-menu-subtitles .player-menu-button"));
    }

    [Fact]
    public void AVrVideo_WithoutABar_HasBothMenusOverTheVideo()
    {
        var cut = Render<VideoPlayerColumn>(p => p
            .Add(x => x.VideoClass, "test-video")
            .Add(x => x.Src, "/stream/movies/1")
            .Add(x => x.IsVr, true)
            .Add(x => x.Subtitles, TwoTracks));

        Assert.Equal(2, cut.FindAll(".video-player-corner .player-menu-over-video").Count);

        cut.Render(p => p.Add(x => x.VrView, "equirect"));

        Assert.Single(cut.FindAll(".video-player-corner .player-menu"));
        Assert.Single(cut.FindAll(".player-menu-vr"));
    }

    [Fact]
    public void TheHostsControls_GetTheVrMenuToPlaceInTheirBar()
    {
        var cut = Render<VideoPlayerColumn>(p => p
            .Add(x => x.VideoClass, "test-video")
            .Add(x => x.Src, "/stream/movies/1")
            .Add(x => x.NativeControls, false)
            .Add(x => x.IsVr, true)
            .Add(x => x.Controls, (RenderFragment)(b =>
            {
                b.OpenComponent<ExtraControlsProbe>(0);
                b.CloseComponent();
            })));

        Assert.Single(cut.FindAll(".probe .player-menu-vr.player-menu-in-bar"));
        Assert.Empty(cut.FindAll(".video-player-corner"));
    }

    [Fact]
    public void AnOpenMenu_DoesNotCarryOver_ToAnotherVideo_OrPastTheVrView()
    {
        var cut = Render<VideoPlayerColumn>(p => p
            .Add(x => x.VideoClass, "test-video")
            .Add(x => x.Src, "/stream/movies/1")
            .Add(x => x.IsVr, true)
            .Add(x => x.Subtitles, TwoTracks));

        cut.Find(".player-menu-vr .player-menu-button").Click();
        cut.Render(p => p.Add(x => x.Src, "/stream/movies/2"));
        Assert.Empty(cut.FindAll(".player-menu-panel"));

        cut.Find(".player-menu-subtitles .player-menu-button").Click();
        cut.Render(p => p.Add(x => x.VrView, "equirect"));
        cut.Render(p => p.Add(x => x.VrView, null));
        Assert.Empty(cut.FindAll(".player-menu-panel"));
    }

    [Fact]
    public void PickingAnotherProjection_KeepsTheViewer()
    {
        var cut = Render<VideoPlayerColumn>(p => p
            .Add(x => x.VideoClass, "test-video")
            .Add(x => x.Src, "/stream/movies/1")
            .Add(x => x.VrView, "equirect"));
        var viewer = cut.FindComponent<VrViewer>().Instance;

        cut.Render(p => p.Add(x => x.VrView, "fisheye"));

        // The same one, so it keeps the direction looked in.
        Assert.Same(viewer, cut.FindComponent<VrViewer>().Instance);
        Assert.Equal("fisheye", cut.Find(".vr-viewer").GetAttribute("data-projection"));
    }

    /// <summary>A host's controls: draws what the column hands down for its bar.</summary>
    private sealed class ExtraControlsProbe : ComponentBase
    {
        [CascadingParameter(Name = "PlayerExtraControls")] public RenderFragment? ExtraControls { get; set; }

        protected override void BuildRenderTree(Microsoft.AspNetCore.Components.Rendering.RenderTreeBuilder builder)
        {
            builder.OpenElement(0, "div");
            builder.AddAttribute(1, "class", "probe");
            builder.AddContent(2, ExtraControls);
            builder.CloseElement();
        }
    }

    [Fact]
    public void WithTheScrubBar_ThePlayerControlsReplaceTheBrowsers_InVrModeToo()
    {
        var cut = Render<VideoPlayerColumn>(p => p
            .Add(x => x.VideoClass, "test-video")
            .Add(x => x.Src, "/stream/movies/1")
            .Add(x => x.Trickplay, Trickplay));

        Assert.False(cut.Find("video.test-video").HasAttribute("controls"));
        Assert.True(cut.FindComponent<ScrubBar>().Instance.PlayerControls);

        cut.Render(p => p.Add(x => x.VrView, "equirect").Add(x => x.Subtitles, TwoTracks));

        Assert.False(cut.Find("video.test-video").HasAttribute("controls"));
        Assert.True(cut.FindComponent<ScrubBar>().Instance.PlayerControls);
        // The viewer draws the video itself, so no subtitles, in the bar neither.
        Assert.Empty(cut.FindAll(".player-menu-subtitles .player-menu-button"));
    }

    [Fact]
    public void WithoutAScrubBar_VrModeKeepsTheBrowsersControls()
    {
        var cut = Render<VideoPlayerColumn>(p => p
            .Add(x => x.VideoClass, "test-video")
            .Add(x => x.Src, "/stream/movies/1")
            .Add(x => x.VrView, "equirect"));

        Assert.True(cut.Find("video.test-video").HasAttribute("controls"));
        Assert.Empty(cut.FindComponents<ScrubBar>());
        // The viewer takes the player fullscreen; the browser's own double-click would do it to the bare video.
        Assert.Equal("nofullscreen", cut.Find("video.test-video").GetAttribute("controlslist"));
    }

    [Fact]
    public void AnotherStream_ForgetsTheVideosOwnLength()
    {
        var module = JSInterop.SetupModule("./Components/Shared/VideoPlayerColumn.razor.js");
        module.Setup<double?>("duration", "video.test-video").SetResult(180d);
        var cut = Render<VideoPlayerColumn>(p => p
            .Add(x => x.VideoClass, "test-video")
            .Add(x => x.Src, "/stream/movies/1")
            .Add(x => x.ShowTimeline, true));
        cut.Find("video.test-video").TriggerEvent("ondurationchange", new EventArgs());
        cut.WaitForAssertion(() => Assert.Equal(180d, cut.FindComponent<ScrubBar>().Instance.DurationSeconds));

        // A clip of the same file keeps it; another movie's stream waits for its own.
        cut.Render(p => p.Add(x => x.Src, "/stream/movies/1#t=10,20"));
        Assert.Single(cut.FindAll(".scrub-bar"));
        cut.Render(p => p.Add(x => x.Src, "/stream/movies/2"));
        Assert.Empty(cut.FindAll(".scrub-bar"));
    }

    // What the browser says is wrong with the video.
    private JSRuntimeInvocationHandler<string?>? videoFailure;

    private void SetUpVideoFailure(string? failure)
    {
        videoFailure ??= JSInterop.SetupModule("./Components/Shared/VideoPlayerColumn.razor.js").Setup<string?>("videoFailure", _ => true);
        videoFailure.SetResult(failure);
    }

    private IRenderedComponent<VideoPlayerColumn> RenderFailed(string? failure, string onEvent = "onerror", bool vrMode = false)
    {
        SetUpVideoFailure(failure);
        var cut = Render<VideoPlayerColumn>(p => p
            .Add(x => x.VideoClass, "test-video")
            .Add(x => x.Src, "/stream/movies/1")
            .Add(x => x.VrView, vrMode ? "equirect" : null));
        Assert.Empty(cut.FindAll(".video-player-failed"));
        EventArgs args = onEvent == "onerror" ? new Microsoft.AspNetCore.Components.Web.ErrorEventArgs() : EventArgs.Empty;
        cut.Find("video.test-video").TriggerEvent(onEvent, args);
        return cut;
    }

    [Fact]
    public void ASkippedDamagedPart_ShowsANotice_AndNoFailure_UntilAnotherSrc()
    {
        var cut = RenderFailed("skipped");

        Assert.Contains("damaged part", cut.Find(".video-player-skipped[role=status]").TextContent);
        Assert.Empty(cut.FindAll(".video-player-failed"));
        // Another clip of the same movie.
        cut.Render(p => p.Add(x => x.Src, "/stream/movies/1#t=10,20"));
        Assert.Empty(cut.FindAll(".video-player-skipped"));
    }

    [Fact]
    public void AVideoGivenUpAsDamaged_KeepsItsMessage_UntilItPlays()
    {
        var cut = RenderFailed("skipped");
        SetUpVideoFailure("damaged");
        cut.Find("video.test-video").TriggerEvent("onerror", new Microsoft.AspNetCore.Components.Web.ErrorEventArgs());

        // It is loaded again, to wait before the damage.
        cut.Find("video.test-video").TriggerEvent("ondurationchange", EventArgs.Empty);
        Assert.Contains("file is damaged", cut.Find(".video-player-failed").TextContent);

        SetUpVideoFailure(null);
        cut.Find("video.test-video").TriggerEvent("onplaying", EventArgs.Empty);
        Assert.Empty(cut.FindAll(".video-player-failed"));
        Assert.Empty(cut.FindAll(".video-player-skipped"));
    }

    [Theory]
    [InlineData("unsupported", "onerror", "can't play this video")]
    [InlineData("network", "onerror", "connection to the video file was lost")]
    [InlineData("noPicture", "onloadeddata", "can't show its picture")]
    [InlineData("damaged", "onerror", "file is damaged")]
    public void AVideoThatDoesntPlay_SaysWhy_UntilAnotherStream(string failure, string onEvent, string message)
    {
        var cut = RenderFailed(failure, onEvent);

        Assert.Contains(message, cut.Find(".video-player-failed[role=alert]").TextContent);
        cut.Render(p => p.Add(x => x.Src, "/stream/movies/1#t=10,20"));
        Assert.Single(cut.FindAll(".video-player-failed"));
        cut.Render(p => p.Add(x => x.Src, "/stream/movies/2"));
        Assert.Empty(cut.FindAll(".video-player-failed"));
    }

    [Fact]
    public void AVideoWithAPicture_ShowsNoMessage()
    {
        var cut = RenderFailed(null, "onloadeddata");

        Assert.Empty(cut.FindAll(".video-player-failed"));
    }

    [Fact]
    public void AVideoThatLoadsAfterAll_TakesTheMessageAway()
    {
        var cut = RenderFailed("unsupported");

        cut.Find("video.test-video").TriggerEvent("ondurationchange", EventArgs.Empty);

        Assert.Empty(cut.FindAll(".video-player-failed"));
    }

    [Fact]
    public void APictureThatComesLate_TakesTheMessageAway()
    {
        var cut = RenderFailed("noPicture", "onloadeddata");
        // A length says nothing about the picture.
        cut.Find("video.test-video").TriggerEvent("ondurationchange", EventArgs.Empty);
        Assert.Single(cut.FindAll(".video-player-failed"));
        SetUpVideoFailure(null);

        cut.Find("video.test-video").TriggerEvent("onplaying", EventArgs.Empty);

        Assert.Empty(cut.FindAll(".video-player-failed"));
    }

    [Fact]
    public void InVrMode_TheMessageIsShownToo() =>
        Assert.Single(RenderFailed("unsupported", vrMode: true).FindAll(".video-player-failed"));
}
