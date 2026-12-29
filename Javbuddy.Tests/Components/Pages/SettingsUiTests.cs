using System.Globalization;
using Bunit;
using Javbuddy.Components.Pages;
using Javbuddy.Services.Playback;
using Javbuddy.Services.Scenes;
using Javbuddy.Tests.TestSupport;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;

namespace Javbuddy.Tests.Components.Pages;

public class SettingsUiTests : BunitContext
{
    private readonly AfterNextSave afterSave = new();
    private readonly TestDbContextFactory dbFactory;
    private readonly Dictionary<string, string?> env = [];
    private readonly IPlaybackHistoryService history = Substitute.For<IPlaybackHistoryService>();

    public SettingsUiTests()
    {
        dbFactory = TestDbContextFactory.ForComponents(afterSave);
        JSInterop.Mode = JSRuntimeMode.Loose;
        JSInterop.Setup<string?>("lsTheme.get").SetResult("auto");
        JSInterop.Setup<bool>("lsMovieBackdrop.get").SetResult(false);
        Services.AddSingleton<IApexPlaybackSettingsService>(_ =>
            new ApexPlaybackSettingsService(dbFactory, TestConfig.Of(env)));
        Services.AddSingleton<IWatchHistorySettingsService>(_ =>
            new WatchHistorySettingsService(dbFactory, TestConfig.Of(env), new WatchHistoryEnabledCache()));
        Services.AddSingleton(history);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) dbFactory.Dispose();
        base.Dispose(disposing);
    }

    [Fact]
    public void WatchHistory_IsOnUntilTurnedOff_AndCanBeCleared()
    {
        var cut = Render<SettingsUi>();
        Assert.True(cut.Find("#watch-history-check").HasAttribute("checked"));
        Assert.Equal("Theme", cut.Find("label[for=uiTheme]").TextContent);
        Assert.NotNull(cut.Find("select#uiTheme"));

        cut.Find("#watch-history-check").Change(false);
        cut.WaitForAssertion(() =>
        {
            using var db = dbFactory.CreateDbContext();
            Assert.False(Assert.Single(db.WatchHistorySettings).Enabled);
        });

        cut.FindAll("button").Single(b => b.TextContent == "Clear watch history").Click();
        cut.Find(".delete-confirm-cancel-btn").Click();
        history.DidNotReceive().ClearAsync(Arg.Any<CancellationToken>());
        cut.FindAll("button").Single(b => b.TextContent == "Clear watch history").Click();
        cut.Find(".delete-confirm-confirm-btn").Click();
        cut.WaitForAssertion(() => Assert.Equal("Cleared.", cut.Find("[role=status]").TextContent));
        history.Received(1).ClearAsync(Arg.Any<CancellationToken>());
    }

    [Fact]
    public void WatchHistory_AFailedClear_SaysSo_AndCanBeRetried()
    {
        history.ClearAsync(Arg.Any<CancellationToken>()).Returns(Task.FromException(new InvalidOperationException("boom")), Task.CompletedTask);
        var cut = Render<SettingsUi>();
        cut.FindAll("button").Single(b => b.TextContent == "Clear watch history").Click();

        cut.Find(".delete-confirm-confirm-btn").Click();
        cut.WaitForAssertion(() => Assert.Contains("Couldn't clear the watch history", cut.Find(".delete-confirm-message").TextContent));

        cut.Find(".delete-confirm-confirm-btn").Click();
        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll(".delete-confirm-backdrop")));
    }

    [Fact]
    public void WatchHistory_SetByTheEnvironment_IsReadOnly()
    {
        env["WatchHistory:Enabled"] = "false";

        var check = Render<SettingsUi>().Find("#watch-history-check");

        Assert.Equal((false, true), (check.HasAttribute("checked"), check.HasAttribute("disabled")));
    }

    [Fact]
    public async Task ApexPlayback_ShowsTheStoredWindow_AndSavesEachSide()
    {
        var cut = Render<SettingsUi>();
        Assert.Equal(("5", "5"), (cut.Find("#apex-lead-in-seconds").GetAttribute("value"), cut.Find("#apex-tail-seconds").GetAttribute("value")));

        cut.Find("#apex-lead-in-seconds").Change("3");
        cut.Find("#apex-tail-seconds").Change("12.5");

        cut.WaitForAssertion(() => AssertStoredAndShown(cut, 3, 12.5));
    }

    [Fact]
    public void ApexPlayback_ASideChangedWhileTheOtherIsStillSaving_KeepsBoth()
    {
        var cut = Render<SettingsUi>();
        var release = new TaskCompletionSource();
        afterSave.Gate = release.Task;

        cut.Find("#apex-lead-in-seconds").Change("3");
        cut.Find("#apex-tail-seconds").Change("12.5");
        release.SetResult();

        cut.WaitForAssertion(() => AssertStoredAndShown(cut, 3, 12.5));
    }

    [Fact]
    public void ApexPlayback_AnErrorStaysWithItsSide_WhenTheOtherIsSaved()
    {
        var cut = Render<SettingsUi>();

        cut.Find("#apex-lead-in-seconds").Change("-1");
        cut.Find("#apex-tail-seconds").Change("12");

        cut.WaitForAssertion(() =>
        {
            var error = Assert.Single(cut.FindAll(".text-danger"));
            Assert.Contains("lead-in must be between 0 and 300", error.TextContent);
            Assert.NotNull(error.ParentElement!.QuerySelector("#apex-lead-in-seconds"));
        });
    }

    [Fact]
    public void ApexPlayback_ASaveFinishingAfterTheSameSideWasChangedAgain_LeavesTheNewerEntryAndItsError()
    {
        var cut = Render<SettingsUi>();
        var release = new TaskCompletionSource();
        afterSave.Gate = release.Task;

        cut.Find("#apex-lead-in-seconds").Change("3");
        cut.Find("#apex-lead-in-seconds").Change("-1");
        // Queued behind the first save, so once it is stored that one is done too.
        cut.Find("#apex-tail-seconds").Change("12");
        release.SetResult();

        cut.WaitForAssertion(() =>
        {
            AssertStored(3, 12);
            Assert.Equal("-1", cut.Find("#apex-lead-in-seconds").GetAttribute("value"));
            Assert.Contains("lead-in must be between 0 and 300", cut.Find(".text-danger").TextContent);
        });
    }

    private void AssertStored(double leadIn, double tail)
    {
        using var db = dbFactory.CreateDbContext();
        var row = Assert.Single(db.ApexPlaybackSettings);
        Assert.Equal((leadIn, tail), (row.LeadInSeconds, row.TailSeconds));
    }

    private void AssertStoredAndShown(IRenderedComponent<SettingsUi> cut, double leadIn, double tail)
    {
        AssertStored(leadIn, tail);
        Assert.Equal(leadIn.ToString(CultureInfo.InvariantCulture), cut.Find("#apex-lead-in-seconds").GetAttribute("value"));
        Assert.Equal(tail.ToString(CultureInfo.InvariantCulture), cut.Find("#apex-tail-seconds").GetAttribute("value"));
    }

    /// <summary>Holds the next save back once it is written, until <see cref="Gate"/> completes.</summary>
    private sealed class AfterNextSave : SaveChangesInterceptor
    {
        public Task? Gate { get; set; }

        public override async ValueTask<int> SavedChangesAsync(SaveChangesCompletedEventData eventData, int result, CancellationToken cancellationToken = default)
        {
            if (Gate is { } gate)
            {
                Gate = null;
                await gate;
            }
            return result;
        }
    }

    [Fact]
    public async Task ApexPlayback_AnInvalidSide_ShowsAnErrorWithoutSaving()
    {
        var cut = Render<SettingsUi>();

        cut.Find("#apex-tail-seconds").Change("0");

        Assert.Contains("tail must be between 1 and 300", cut.Find(".text-danger").TextContent);
        await using var db = await dbFactory.CreateDbContextAsync();
        Assert.Empty(db.ApexPlaybackSettings);
    }

    [Fact]
    public void ApexPlayback_ASideSetByTheEnvironment_IsReadOnly()
    {
        env["ApexPlayback:LeadInSeconds"] = "8";

        var cut = Render<SettingsUi>();

        var leadIn = cut.Find("#apex-lead-in-seconds");
        Assert.True(leadIn.HasAttribute("disabled"));
        Assert.Equal("8", leadIn.GetAttribute("value"));
        Assert.Contains("ApexPlayback__LeadInSeconds", cut.Markup);
        Assert.False(cut.Find("#apex-tail-seconds").HasAttribute("disabled"));
    }

    [Fact]
    public void ApexCountdown_ShowsTheStoredLength_AndIsOffWhenZero()
    {
        JSInterop.Setup<int>("lsApexCountdown.get").SetResult(25);
        var on = Render<SettingsUi>();
        on.WaitForAssertion(() => Assert.Equal("25", on.Find("#apex-countdown-seconds").GetAttribute("value")));
        Assert.True(on.Find("#apex-countdown-check").HasAttribute("checked"));

        JSInterop.Setup<int>("lsApexCountdown.get").SetResult(0);
        var off = Render<SettingsUi>();
        off.WaitForAssertion(() => Assert.True(off.Find("#apex-countdown-seconds").HasAttribute("disabled")));
        Assert.False(off.Find("#apex-countdown-check").HasAttribute("checked"));
        Assert.Equal("10", off.Find("#apex-countdown-seconds").GetAttribute("value"));
    }

    [Theory]
    [InlineData("")]
    [InlineData("1.5")]
    public void ApexCountdown_ALengthThatIsNoNumber_KeepsTheOldOne_AndSavesNothing(string typed)
    {
        JSInterop.Setup<int>("lsApexCountdown.get").SetResult(10);
        var cut = Render<SettingsUi>();
        cut.WaitForAssertion(() => Assert.Equal("10", cut.Find("#apex-countdown-seconds").GetAttribute("value")));

        cut.Find("#apex-countdown-seconds").Change(typed);

        Assert.Equal("10", cut.Find("#apex-countdown-seconds").GetAttribute("value"));
        Assert.DoesNotContain(JSInterop.Invocations, i => i.Identifier == "lsApexCountdown.set");
    }

    [Fact]
    public void ApexCountdown_TogglingAndChangingTheLength_WritesTheCookieHelper()
    {
        JSInterop.Setup<int>("lsApexCountdown.get").SetResult(10);
        var cut = Render<SettingsUi>();
        cut.WaitForAssertion(() => Assert.True(cut.Find("#apex-countdown-check").HasAttribute("checked")));

        cut.Find("#apex-countdown-seconds").Change("500");
        Assert.Equal(60, JSInterop.Invocations.Last(i => i.Identifier == "lsApexCountdown.set").Arguments[0]);

        cut.Find("#apex-countdown-check").Change(false);
        Assert.Equal(0, JSInterop.Invocations.Last(i => i.Identifier == "lsApexCountdown.set").Arguments[0]);

        cut.Find("#apex-countdown-check").Change(true);
        Assert.Equal(60, JSInterop.Invocations.Last(i => i.Identifier == "lsApexCountdown.set").Arguments[0]);
    }

    [Fact]
    public void ActorDetailSections_ShowTheStoredOrder_AndMovingOneWritesTheCookieHelper()
    {
        JSInterop.Setup<string?>("lsActorDetailSections.get").SetResult("Movies,Photos");
        var cut = Render<SettingsUi>();
        cut.WaitForAssertion(() => Assert.Equal(
            ["Movies", "Photos", "Scenes", "Highlights", "Apexes"],
            cut.FindAll(".actor-detail-section-item").Select(li => li.GetAttribute("data-section"))));
        Assert.True(cut.FindAll(".actor-detail-section-item")[0].QuerySelector("button[title='Move up']")!.HasAttribute("disabled"));

        cut.Find("button[aria-label='Move Apexes up']").Click();
        Assert.Equal("Movies,Photos,Scenes,Apexes,Highlights", JSInterop.Invocations.Last(i => i.Identifier == "lsActorDetailSections.set").Arguments[0]);

        cut.FindAll("button").First(b => b.TextContent == "Reset to default").Click();
        Assert.Equal("Photos,Movies,Scenes,Highlights,Apexes", JSInterop.Invocations.Last(i => i.Identifier == "lsActorDetailSections.set").Arguments[0]);
        Assert.Equal("Photos", cut.FindAll(".actor-detail-section-item")[0].GetAttribute("data-section"));
    }
}
