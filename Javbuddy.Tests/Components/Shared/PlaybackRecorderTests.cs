using Bunit;
using Javbuddy.Components.Shared;
using Javbuddy.Services.Playback;
using Microsoft.JSInterop;
using NSubstitute;

namespace Javbuddy.Tests.Components.Shared;

public class PlaybackRecorderTests : BunitContext
{
    private readonly IPlaybackHistoryService history = Substitute.For<IPlaybackHistoryService>();
    private readonly BunitJSModuleInterop module;

    public PlaybackRecorderTests()
    {
        module = JSInterop.SetupModule("./Components/Shared/PlaybackRecorder.razor.js");
        module.Mode = JSRuntimeMode.Loose;
        history.RecordAsync(Arg.Any<int?>(), Arg.Any<PlaybackTarget>(), Arg.Any<double>()).Returns(9);
    }

    private IRenderedComponent<PlaybackRecorder> RenderRecorder() => Render<PlaybackRecorder>(p => p
        .Add(x => x.Target, new PlaybackTarget(7))
        .Add(x => x.VideoSelector, "video.video-player-video")
        .Add(x => x.Session, new PlaybackSession(history)));

    [Fact]
    public async Task ReportsGoToOnePlayback_AndClosingAddsTheRest()
    {
        module.Setup<double>("stop", _ => true).SetResult(18.5);
        var cut = RenderRecorder();
        var start = Assert.Single(module.Invocations, i => i.Identifier == "start");
        Assert.Equal("video.video-player-video", start.Arguments[1]);
        var target = ((DotNetObjectReference<PlaybackRecorder>)start.Arguments[2]!).Value;

        await target.RecordAsync((string)start.Arguments[0]!, 15);
        history.DidNotReceive().Finish(Arg.Any<int>());
        await cut.Instance.DisposeAsync();

        Received.InOrder(() =>
        {
            history.RecordAsync(9, new PlaybackTarget(7), 3.5);
            history.Finish(7);
        });
        await history.Received(1).RecordAsync(null, new PlaybackTarget(7), 15);
        await history.Received(1).RecordAsync(9, new PlaybackTarget(7), 3.5);
        Assert.Equal(start.Arguments[0], Assert.Single(module.Invocations, i => i.Identifier == "stop").Arguments[0]);
    }

    private string Key => (string)Assert.Single(module.Invocations, i => i.Identifier == "start").Arguments[0]!;

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(double.NaN)]
    public async Task NoTime_RecordsNothing(double seconds)
    {
        await RenderRecorder().Instance.RecordAsync(Key, seconds);

        Assert.Empty(history.ReceivedCalls());
    }

    [Fact]
    public async Task ATotalReportedAgain_OrByAnotherRecorder_AddsNothing()
    {
        var recorder = RenderRecorder().Instance;
        await recorder.RecordAsync(Key, 15);

        await recorder.RecordAsync(Key, 15);
        await recorder.RecordAsync("left over from before a resume", 500);

        Assert.Single(history.ReceivedCalls());
    }

    [Fact]
    public async Task AFailedSave_LeavesThePlayerAlone_AndIsMadeUpForByTheNextReport()
    {
        history.RecordAsync(Arg.Any<int?>(), Arg.Any<PlaybackTarget>(), Arg.Any<double>())
            .Returns(Task.FromException<int?>(new InvalidOperationException("boom")), Task.FromResult<int?>(9));
        var recorder = RenderRecorder().Instance;

        await recorder.RecordAsync(Key, 15);
        await recorder.RecordAsync(Key, 30);

        await history.Received(1).RecordAsync(null, new PlaybackTarget(7), 15);
        await history.Received(1).RecordAsync(null, new PlaybackTarget(7), 30);
    }
}
