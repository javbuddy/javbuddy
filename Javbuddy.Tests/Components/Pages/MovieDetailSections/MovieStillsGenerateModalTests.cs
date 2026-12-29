using Bunit;
using Javbuddy.Components.Pages.MovieDetailSections;
using Javbuddy.Services.Movies;
using Javbuddy.Tests.TestSupport;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;
using NSubstitute.ExceptionExtensions;

namespace Javbuddy.Tests.Components.Pages.MovieDetailSections;

public class MovieStillsGenerateModalTests : BunitContext
{
    private readonly IMovieExtraFanartStillsService service = Substitute.For<IMovieExtraFanartStillsService>();
    private readonly SignalingFakeTimeProvider time = new();
    private int savedCount;
    private int closedCount;

    public MovieStillsGenerateModalTests()
    {
        JSInterop.AllowModalShell();
        Services.AddSingleton(service);
        Services.AddSingleton<TimeProvider>(time);
    }

    private IRenderedComponent<MovieStillsGenerateModal> RenderModal(bool show = true, bool isVr = false) =>
        Render<MovieStillsGenerateModal>(p => p
            .Add(m => m.Show, show)
            .Add(m => m.MovieId, 7)
            .Add(m => m.Code, "IPX-535")
            .Add(m => m.IsVr, isVr)
            .Add(m => m.MinSavingMilliseconds, 0)
            .Add(m => m.OnSaved, () => savedCount++)
            .Add(m => m.OnClose, () => closedCount++));

    private static ExtraFanartStillsPreview Preview()
    {
        var dir = Path.Combine(Path.GetTempPath(), "javbuddy-stills-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return new ExtraFanartStillsPreview(dir, [new(1, 90, [1, 2, 3]), new(2, 400, [1, 2, 3])]);
    }

    [Fact]
    public void RendersNothing_WhenShowIsFalse() => Assert.Empty(RenderModal(show: false).FindAll(".modal-shell-backdrop"));

    [Fact]
    public async Task Generate_ShowsAllStillsTicked_AndSaveSendsTheSelection()
    {
        service.PreviewAsync(7, 10, ExtraFanartStillsMode.Append, false, Arg.Any<Action<ExtraFanartStill>?>(), Arg.Any<CancellationToken>()).Returns(new ExtraFanartStillsPreviewResult(Preview()));
        service.SaveAsync(7, Arg.Any<ExtraFanartStillsPreview>(), Arg.Any<IReadOnlyCollection<int>>(), 92, ExtraFanartStillsMode.Append, Arg.Any<CancellationToken>())
            .Returns(ExtraFanartResult.Ok(1));
        var cut = RenderModal();

        cut.FindAll("button").First(b => b.TextContent.Contains("Generate previews")).Click();
        Assert.Equal(2, cut.FindAll(".stills-tile").Count);
        cut.FindAll(".stills-tile input")[1].Change(false);
        cut.FindAll("button").First(b => b.TextContent.Contains("Save 1 selected")).Click();

        // The save runs off the circuit thread, so its outcome arrives a moment after the click.
        await cut.WaitForAssertionAsync(() =>
        {
            service.Received(1).SaveAsync(7, Arg.Any<ExtraFanartStillsPreview>(),
                Arg.Is<IReadOnlyCollection<int>>(ids => ids.Count == 1 && ids.Contains(1)), 92, ExtraFanartStillsMode.Append, Arg.Any<CancellationToken>());
            Assert.Equal(1, savedCount);
            Assert.Equal(1, closedCount);
        });
    }

    [Fact]
    public async Task Save_ThatBlocksBeforeItsFirstAwait_DoesNotHoldBackTheSavingState()
    {
        // The real service re-encodes every frame synchronously before its first await; run on the circuit, that kept
        // the saving state from rendering until the encoding was done.
        service.PreviewAsync(7, 10, ExtraFanartStillsMode.Append, false, Arg.Any<Action<ExtraFanartStill>?>(), Arg.Any<CancellationToken>()).Returns(new ExtraFanartStillsPreviewResult(Preview()));
        using var gate = new ManualResetEventSlim();
        service.SaveAsync(7, Arg.Any<ExtraFanartStillsPreview>(), Arg.Any<IReadOnlyCollection<int>>(), 92, ExtraFanartStillsMode.Append, Arg.Any<CancellationToken>())
            .Returns(_ =>
            {
                gate.Wait(TimeSpan.FromSeconds(10));
                return Task.FromResult(ExtraFanartResult.Ok(2));
            });
        var cut = RenderModal();
        cut.FindAll("button").First(b => b.TextContent.Contains("Generate previews")).Click();

        cut.FindAll("button").First(b => b.TextContent.Contains("Save 2 selected")).Click();

        try
        {
            Assert.NotEmpty(cut.FindAll(".stills-saving"));
        }
        finally
        {
            gate.Set();
        }
        await cut.WaitForAssertionAsync(() => Assert.Equal(1, closedCount));
    }

    [Fact]
    public async Task ANegativeMinimum_DoesNotWaitForever()
    {
        service.PreviewAsync(7, 10, ExtraFanartStillsMode.Append, false, Arg.Any<Action<ExtraFanartStill>?>(), Arg.Any<CancellationToken>()).Returns(new ExtraFanartStillsPreviewResult(Preview()));
        service.SaveAsync(7, Arg.Any<ExtraFanartStillsPreview>(), Arg.Any<IReadOnlyCollection<int>>(), 92, ExtraFanartStillsMode.Append, Arg.Any<CancellationToken>())
            .Returns(ExtraFanartResult.Ok(2));
        var cut = Render<MovieStillsGenerateModal>(p => p
            .Add(m => m.Show, true).Add(m => m.MovieId, 7).Add(m => m.Code, "IPX-535").Add(m => m.MinSavingMilliseconds, -1).Add(m => m.OnClose, () => closedCount++));
        cut.FindAll("button").First(b => b.TextContent.Contains("Generate previews")).Click();

        cut.FindAll("button").First(b => b.TextContent.Contains("Save 2 selected")).Click();

        await cut.WaitForAssertionAsync(() => Assert.Equal(1, closedCount));
    }

    [Fact]
    public async Task Save_ShowsASpinnerAndTheCount_WhileSaving_ThenTheResult()
    {
        service.PreviewAsync(7, 10, ExtraFanartStillsMode.Append, false, Arg.Any<Action<ExtraFanartStill>?>(), Arg.Any<CancellationToken>()).Returns(new ExtraFanartStillsPreviewResult(Preview()));
        var saving = new TaskCompletionSource<ExtraFanartResult>();
        service.SaveAsync(7, Arg.Any<ExtraFanartStillsPreview>(), Arg.Any<IReadOnlyCollection<int>>(), 92, ExtraFanartStillsMode.Append, Arg.Any<CancellationToken>())
            .Returns(saving.Task);
        var cut = RenderModal();
        Assert.Empty(cut.FindAll(".stills-saving"));
        cut.FindAll("button").First(b => b.TextContent.Contains("Generate previews")).Click();

        cut.FindAll("button").First(b => b.TextContent.Contains("Save 2 selected")).Click();

        var status = cut.Find(".stills-saving");
        Assert.Equal("status", status.GetAttribute("role"));
        Assert.Contains("Saving 2 images", status.TextContent);
        Assert.NotNull(status.QuerySelector(".spinner-border"));
        var saveButton = cut.FindAll("button").First(b => b.TextContent.Contains("Saving…"));
        Assert.NotNull(saveButton.QuerySelector(".spinner-border"));
        Assert.True(saveButton.HasAttribute("disabled"));

        saving.SetResult(ExtraFanartResult.Ok(2));
        await cut.WaitForAssertionAsync(() =>
        {
            Assert.Empty(cut.FindAll(".stills-saving"));
            Assert.Equal(1, closedCount);
        });
    }

    [Fact]
    public async Task Save_KeepsTheSavingStateVisible_ForAtLeastTheMinimumTime()
    {
        service.PreviewAsync(7, 10, ExtraFanartStillsMode.Append, false, Arg.Any<Action<ExtraFanartStill>?>(), Arg.Any<CancellationToken>()).Returns(new ExtraFanartStillsPreviewResult(Preview()));
        service.SaveAsync(7, Arg.Any<ExtraFanartStillsPreview>(), Arg.Any<IReadOnlyCollection<int>>(), 92, ExtraFanartStillsMode.Append, Arg.Any<CancellationToken>())
            .Returns(ExtraFanartResult.Ok(2));
        var cut = Render<MovieStillsGenerateModal>(p => p
            .Add(m => m.Show, true).Add(m => m.MovieId, 7).Add(m => m.Code, "IPX-535").Add(m => m.MinSavingMilliseconds, 1000).Add(m => m.OnClose, () => closedCount++));
        cut.FindAll("button").First(b => b.TextContent.Contains("Generate previews")).Click();

        cut.FindAll("button").First(b => b.TextContent.Contains("Save 2 selected")).Click();

        // The save itself is instant, yet the state is still showing just before the minimum has passed...
        await time.AdvanceWhenWaitingAsync(TimeSpan.FromMilliseconds(999));
        Assert.NotEmpty(cut.FindAll(".stills-saving"));
        Assert.Equal(0, closedCount);
        // ...and gives way to the result once the minimum has passed.
        time.Advance(TimeSpan.FromMilliseconds(1));
        // The saving flag is cleared (and rendered) just after OnClose is raised, so wait for it rather than read it at once.
        await cut.WaitForAssertionAsync(() =>
        {
            Assert.Equal(1, closedCount);
            Assert.Empty(cut.FindAll(".stills-saving"));
        });
    }

    [Fact]
    public async Task Save_Failure_KeepsTheDialogOpen_WithTheError()
    {
        service.PreviewAsync(7, 10, ExtraFanartStillsMode.Append, false, Arg.Any<Action<ExtraFanartStill>?>(), Arg.Any<CancellationToken>()).Returns(new ExtraFanartStillsPreviewResult(Preview()));
        service.SaveAsync(7, Arg.Any<ExtraFanartStillsPreview>(), Arg.Any<IReadOnlyCollection<int>>(), 92, ExtraFanartStillsMode.Append, Arg.Any<CancellationToken>())
            .Returns(ExtraFanartResult.Fail("Disk full."));
        var cut = RenderModal();
        cut.FindAll("button").First(b => b.TextContent.Contains("Generate previews")).Click();

        cut.FindAll("button").First(b => b.TextContent.Contains("Save 2 selected")).Click();

        await cut.WaitForAssertionAsync(() => Assert.Contains("Disk full.", cut.Markup));
        Assert.Equal(0, closedCount);
        Assert.Equal(0, savedCount);
        Assert.Contains(cut.FindAll("button"), b => b.TextContent.Contains("Save 2 selected"));
    }

    [Fact]
    public async Task Stop_CancelsTheRunningGeneration_AndReturnsTheDialogToIdle()
    {
        CancellationToken seen = default;
        service.PreviewAsync(7, 10, ExtraFanartStillsMode.Append, false, Arg.Any<Action<ExtraFanartStill>?>(), Arg.Any<CancellationToken>())
            .Returns(async call =>
            {
                seen = call.Arg<CancellationToken>();
                call.Arg<Action<ExtraFanartStill>?>()?.Invoke(new ExtraFanartStill(1, 90, [1, 2, 3]));
                await Task.Delay(Timeout.Infinite, seen);
                return new ExtraFanartStillsPreviewResult(null);
            });
        var cut = RenderModal();
        cut.FindAll("button").First(b => b.TextContent.Contains("Generate previews")).Click();
        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll(".stills-tile img")));
        Assert.DoesNotContain(cut.FindAll("button"), b => b.TextContent.Trim() == "Cancel");

        cut.FindAll("button").First(b => b.TextContent.Trim() is "Stop").Click();

        await cut.WaitForAssertionAsync(() =>
        {
            Assert.True(seen.IsCancellationRequested);
            Assert.Contains(cut.FindAll("button"), b => b.TextContent.Contains("Generate previews"));
            Assert.Empty(cut.FindAll(".stills-tile"));
            Assert.Empty(cut.FindAll(".alert-danger"));
        });
        Assert.Equal(0, closedCount);
    }

    [Fact]
    public void Generate_Failure_ShowsTheError()
    {
        service.PreviewAsync(7, 10, ExtraFanartStillsMode.Append, false, Arg.Any<Action<ExtraFanartStill>?>(), Arg.Any<CancellationToken>()).Returns(new ExtraFanartStillsPreviewResult(null, "No local video."));
        var cut = RenderModal();

        cut.FindAll("button").First(b => b.TextContent.Contains("Generate previews")).Click();

        Assert.Contains("No local video.", cut.Find(".alert-danger").TextContent);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void LeftEyeCrop_StartsTickedOnlyForVrMovies(bool isVr)
    {
        var cut = RenderModal(isVr: isVr);

        Assert.Equal(isVr, cut.Find("#stills-left-eye").HasAttribute("checked"));
    }

    [Fact]
    public void DefaultsToTenStills() => Assert.Equal("10", RenderModal().Find("input[type=number]").GetAttribute("value"));

    [Fact]
    public async Task Stills_appear_as_they_arrive_with_shimmer_placeholders_for_the_rest()
    {
        var release = new TaskCompletionSource<ExtraFanartStillsPreviewResult>();
        service.PreviewAsync(7, 10, ExtraFanartStillsMode.Append, false, Arg.Any<Action<ExtraFanartStill>?>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                call.ArgAt<Action<ExtraFanartStill>?>(4)!(new ExtraFanartStill(1, 90, [1, 2, 3]));
                return release.Task;
            });
        var cut = RenderModal();

        cut.FindAll("button").First(b => b.TextContent.Contains("Generate previews")).Click();

        cut.WaitForAssertion(() =>
        {
            Assert.Single(cut.FindAll("img"));
            Assert.Equal(9, cut.FindAll(".stills-shimmer").Count);
        });
        release.SetResult(new ExtraFanartStillsPreviewResult(Preview()));
        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll(".stills-shimmer")));
    }

    [Fact]
    public void PreviewImages_AreDataUrls_StableAcrossRenders_AndRefreshedByRegenerating()
    {
        static ExtraFanartStillsPreview PreviewOf(byte[] bytes)
        {
            var dir = Path.Combine(Path.GetTempPath(), "javbuddy-stills-test-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            return new ExtraFanartStillsPreview(dir, [new(1, 90, bytes)]);
        }
        service.PreviewAsync(7, 10, ExtraFanartStillsMode.Append, false, Arg.Any<Action<ExtraFanartStill>?>(), Arg.Any<CancellationToken>())
            .Returns(new ExtraFanartStillsPreviewResult(PreviewOf([1, 2, 3])), new ExtraFanartStillsPreviewResult(PreviewOf([4, 5, 6])));
        var cut = RenderModal();

        cut.FindAll("button").First(b => b.TextContent.Contains("Generate previews")).Click();
        Assert.Equal("data:image/webp;base64,AQID", cut.Find(".stills-tile img").GetAttribute("src"));

        // A re-render (ticking the box) leaves the image as it was.
        cut.Find(".stills-tile input").Change(false);
        Assert.Equal("data:image/webp;base64,AQID", cut.Find(".stills-tile img").GetAttribute("src"));

        // Ids restart with every generation, so a stale cached URL must not survive a regenerate.
        cut.FindAll("button").First(b => b.TextContent.Contains("Regenerate")).Click();
        Assert.Equal("data:image/webp;base64,BAUG", cut.Find(".stills-tile img").GetAttribute("src"));
    }

    private static AngleSharp.Dom.IElement Button(IRenderedComponent<MovieStillsGenerateModal> cut, string text) =>
        cut.FindAll("button").First(b => b.TextContent.Contains(text));

    [Fact]
    public async Task GeneratingThatThrows_ShowsTheError_AndDropsTheStillsThatHadArrived()
    {
        service.PreviewAsync(7, 10, ExtraFanartStillsMode.Append, false, Arg.Any<Action<ExtraFanartStill>?>(), Arg.Any<CancellationToken>())
            .Returns<ExtraFanartStillsPreviewResult>(ci =>
            {
                ci.Arg<Action<ExtraFanartStill>?>()!(new ExtraFanartStill(1, 90, [1, 2, 3]));
                throw new InvalidOperationException("database is locked");
            });
        var cut = RenderModal();

        await Button(cut, "Generate previews").ClickAsync();

        Assert.Equal("Could not generate the stills: database is locked", cut.Find(".alert-danger").TextContent);
        Assert.Empty(cut.FindAll(".stills-tile"));
        Assert.False(Button(cut, "Generate previews").HasAttribute("disabled"));
    }

    [Fact]
    public async Task SavingThatThrows_ShowsTheError_AndKeepsTheSelection()
    {
        service.PreviewAsync(7, 10, ExtraFanartStillsMode.Append, false, Arg.Any<Action<ExtraFanartStill>?>(), Arg.Any<CancellationToken>()).Returns(new ExtraFanartStillsPreviewResult(Preview()));
        service.SaveAsync(7, Arg.Any<ExtraFanartStillsPreview>(), Arg.Any<IReadOnlyCollection<int>>(), 92, ExtraFanartStillsMode.Append, Arg.Any<CancellationToken>())
            .ThrowsAsync(new InvalidOperationException("database is locked"));
        var cut = RenderModal();
        await Button(cut, "Generate previews").ClickAsync();

        await Button(cut, "Save 2 selected").ClickAsync();

        Assert.Equal("Could not save the stills: database is locked", cut.Find(".alert-danger").TextContent);
        Assert.False(Button(cut, "Save 2 selected").HasAttribute("disabled"));
        Assert.Equal(0, closedCount);
    }

    private IRenderedComponent<MovieStillsGenerateModal> RenderWithAHostThatFailsToReload() =>
        Render<MovieStillsGenerateModal>(p => p
            .Add(m => m.Show, true).Add(m => m.MovieId, 7).Add(m => m.MinSavingMilliseconds, 0)
            .Add(m => m.OnSaved, () => throw new InvalidOperationException("database is locked"))
            .Add(m => m.OnClose, () => closedCount++));

    [Fact]
    public async Task HostThatFailsToReload_ShowsThatError_NotThatTheSaveFailed_AndLeavesNothingToSaveAgain()
    {
        service.PreviewAsync(7, 10, ExtraFanartStillsMode.Append, false, Arg.Any<Action<ExtraFanartStill>?>(), Arg.Any<CancellationToken>()).Returns(new ExtraFanartStillsPreviewResult(Preview()));
        service.SaveAsync(7, Arg.Any<ExtraFanartStillsPreview>(), Arg.Any<IReadOnlyCollection<int>>(), 92, ExtraFanartStillsMode.Append, Arg.Any<CancellationToken>()).Returns(ExtraFanartResult.Ok(2));
        var cut = RenderWithAHostThatFailsToReload();
        await Button(cut, "Generate previews").ClickAsync();

        await Button(cut, "Save 2 selected").ClickAsync();

        Assert.Equal("The stills were saved, but the gallery could not be reloaded: database is locked", cut.Find(".alert-danger").TextContent);
        Assert.Empty(cut.FindAll(".stills-tile"));
        Assert.DoesNotContain(cut.FindAll("button"), b => b.TextContent.Contains("Save"));
        Assert.Equal(0, closedCount);
    }

    [Fact]
    public async Task FailedReplaceAll_KeepsItsReason_WhenTheHostFailsToReloadToo()
    {
        service.PreviewAsync(7, 10, ExtraFanartStillsMode.ReplaceAll, false, Arg.Any<Action<ExtraFanartStill>?>(), Arg.Any<CancellationToken>()).Returns(new ExtraFanartStillsPreviewResult(Preview()));
        service.SaveAsync(7, Arg.Any<ExtraFanartStillsPreview>(), Arg.Any<IReadOnlyCollection<int>>(), 92, ExtraFanartStillsMode.ReplaceAll, Arg.Any<CancellationToken>()).Returns(ExtraFanartResult.Fail("The disk is full."));
        var cut = RenderWithAHostThatFailsToReload();
        cut.Find("select").Change(nameof(ExtraFanartStillsMode.ReplaceAll));
        await Button(cut, "Generate previews").ClickAsync();

        await Button(cut, "Save 2 selected").ClickAsync();

        Assert.Equal("The disk is full.", cut.Find(".alert-danger").TextContent);
    }
}
