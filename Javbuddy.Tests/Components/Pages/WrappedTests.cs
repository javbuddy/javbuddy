using Bunit;
using Javbuddy.Components.Pages.SystemStatisticsSections;
using Javbuddy.Components.Shared;
using Javbuddy.Services.Playback;
using Javbuddy.Services.Statistics;
using Javbuddy.Services.Statistics.Wrapped;
using Javbuddy.Tests.TestSupport;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using NSubstitute;
using NSubstitute.ExceptionExtensions;

namespace Javbuddy.Tests.Components.Pages;

/// <summary>The recap's page: which of the recap, the crystal ball, the desert and the notes it shows, and going from card to
/// card. What only a browser can show is in the E2E tests.</summary>
public class WrappedTests : InteractiveBunitContext
{
    private readonly ILibraryStatisticsService statistics = Substitute.For<ILibraryStatisticsService>();
    private readonly IWatchHistorySettingsService history = Substitute.For<IWatchHistorySettingsService>();
    private readonly FakeTimeProvider time = new(new DateTimeOffset(2026, 12, 20, 12, 0, 0, TimeSpan.Zero));

    public WrappedTests()
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        Services.AddSingleton(statistics);
        Services.AddSingleton(history);
        Services.AddSingleton<TimeProvider>(time);
        history.IsEnabledAsync(Arg.Any<CancellationToken>()).Returns(true);
        statistics.GetWrappedYearsAsync(Arg.Any<CancellationToken>()).Returns([2026, 2025]);
        statistics.GetWrappedAsync(Arg.Any<int>(), Arg.Any<CancellationToken>()).Returns(call => WrappedSamples.Recap(call.Arg<int>()));
        AddBunitPersistentComponentState();
        ComponentFactories.AddStub<ClipPlayerModal>();
    }

    private async Task<IRenderedComponent<Javbuddy.Components.Pages.Wrapped>> OpenAsync(int year, bool tall = false)
    {
        var cut = Render<Javbuddy.Components.Pages.Wrapped>(p => p.Add(w => w.Year, year));
        await cut.InvokeAsync(() => cut.Instance.SetTall(tall));
        return cut;
    }

    private static string Announced(IRenderedComponent<Javbuddy.Components.Pages.Wrapped> cut) => cut.Find("p.visually-hidden[aria-live]").TextContent;

    [Fact]
    public async Task AYear_OpensAtItsFirstCard_AndTheArrowKeysTurnTheCards()
    {
        var cut = await OpenAsync(2025);

        Assert.Equal("Card 1 of 3: Opening", Announced(cut));
        await cut.InvokeAsync(() => cut.Instance.HandleBoundKey("ArrowLeft"));
        Assert.Equal("Card 1 of 3: Opening", Announced(cut));
        await cut.InvokeAsync(() => cut.Instance.HandleBoundKey("ArrowRight"));
        Assert.Equal("Card 2 of 3: Time", Announced(cut));
        cut.Find("[aria-label='Next card']").Click();
        Assert.Equal("Card 3 of 3: Summary", Announced(cut));
        Assert.True(cut.Find("[aria-label='Next card']").HasAttribute("disabled"));
        cut.Find("[aria-label='Go to card 1 of 3: Opening']").Click();
        Assert.Equal("Card 1 of 3: Opening", Announced(cut));
    }

    [Theory]
    [InlineData("time", "Card 2 of 3: Time")]
    // Not enough data for that one.
    [InlineData("calendar", "Card 1 of 3: Opening")]
    [InlineData("nonsense", "Card 1 of 3: Opening")]
    public async Task TheAddress_SaysWhichCardToOpenAt(string card, string expected)
    {
        Services.GetRequiredService<NavigationManager>().NavigateTo($"/system/wrapped/2025?card={card}");

        Assert.Equal(expected, Announced(await OpenAsync(2025)));
    }

    [Theory]
    [InlineData(false, "wr-wide")]
    [InlineData(true, "wr-tall")]
    public async Task TheCard_IsDrawnForTheWindowsShape(bool tall, string expected) =>
        Assert.Contains(expected, (await OpenAsync(2025, tall)).Find("article").ClassList);

    [Fact]
    public async Task Escape_ClosesIt()
    {
        var cut = await OpenAsync(2025);

        await cut.InvokeAsync(() => cut.Instance.HandleBoundKey("Escape"));

        Assert.EndsWith("/system/statistics?view=watched", Services.GetRequiredService<NavigationManager>().Uri);
    }

    [Fact]
    public async Task TheLogo_IsOnEveryCardButTheFirst_WhichHasItItself()
    {
        var cut = await OpenAsync(2025);

        Assert.Empty(cut.FindAll(".wr-saved-logo"));
        Assert.Single(cut.FindAll("article .wr-logo"));
        await cut.InvokeAsync(() => cut.Instance.HandleBoundKey("ArrowRight"));
        Assert.Single(cut.FindAll(".wr-saved-logo"));
    }

    [Fact]
    public async Task AYearWithoutPlays_IsADesert_AndOffersTheLatestRecap()
    {
        var cut = await OpenAsync(2024);

        Assert.Equal("Nothing was watched in 2024", cut.Find("article h2").TextContent);
        Assert.Equal("/system/wrapped/2026", cut.Find("article .wr-other-year").GetAttribute("href"));
        Assert.Empty(cut.FindAll("[aria-label='Save as image']"));
        await statistics.DidNotReceiveWithAnyArgs().GetWrappedAsync(default, default);
    }

    [Fact]
    public async Task ThisYearWithoutPlays_IsEmptySoFar()
    {
        statistics.GetWrappedYearsAsync(Arg.Any<CancellationToken>()).Returns([]);

        var cut = await OpenAsync(2026);

        Assert.Equal("Nothing watched yet", cut.Find("article h2").TextContent);
        Assert.Equal("/", cut.Find("article .wr-other-year").GetAttribute("href"));
    }

    [Fact]
    public async Task AFutureYear_AsksTheCrystalBall()
    {
        var recap = WrappedSamples.Recap(2026) with { Movies = new WrappedMovies([new WrappedTopMovie(new WrappedMovie("AAA-001", false, 3), 3600, [])], []) };
        statistics.GetWrappedAsync(2026, Arg.Any<CancellationToken>()).Returns(recap);

        var cut = await OpenAsync(2027);

        Assert.Equal("2027 hasn't happened yet", cut.Find("article h2").TextContent);
        Assert.Contains("It starts in 12\u00a0days.", cut.Find("article").TextContent);
        Assert.Equal("Hmm, it is all a bit foggy", cut.Find(".wr-vision").TextContent);
        cut.Find(".wr-ball").Click();
        Assert.Equal("I see you watching AAA\u2011001 again", cut.Find(".wr-vision").TextContent);
    }

    [Theory]
    [InlineData(2027)]
    [InlineData(int.MaxValue)]
    public async Task TheCrystalBall_WorksWithoutAnyHistory(int year)
    {
        statistics.GetWrappedYearsAsync(Arg.Any<CancellationToken>()).Returns([]);

        var cut = await OpenAsync(year);

        Assert.Empty(cut.FindAll(".wr-other-year"));
        cut.Find(".wr-ball").Click();
        Assert.Equal($"Ask me again in {year}", cut.Find(".wr-vision").TextContent);
    }

    [Fact]
    public async Task AnotherYear_OpensOnTheSamePage()
    {
        var cut = await OpenAsync(2024);

        cut.Render(p => p.Add(w => w.Year, 2025));

        cut.WaitForAssertion(() => Assert.Equal("Card 1 of 3: Opening", Announced(cut)));
        Assert.Contains("Wrapped 2025", cut.Find(".wr-brand").TextContent);
    }

    [Fact]
    public async Task AnotherYear_StartsItsCardAnew()
    {
        statistics.GetWrappedAsync(Arg.Any<int>(), Arg.Any<CancellationToken>()).Returns(call => WrappedSamples.Recap(call.Arg<int>()) with
        {
            Records = [.. Enumerable.Range(1, 2).Select(i => new WrappedRecord($"{i} plays", $"record {i}", "On 1 May", [new WrappedMovie($"{call.Arg<int>()}-{i}", false)], 1, null))],
        });
        Services.GetRequiredService<NavigationManager>().NavigateTo("/system/wrapped/2025?card=records");
        var cut = await OpenAsync(2025);

        cut.Render(p => p.Add(w => w.Year, 2026));

        cut.WaitForAssertion(() => Assert.Contains("Wrapped 2026", cut.Find(".wr-brand").TextContent));
        Assert.Single(cut.FindAll(".wr-feature:not(.wr-together-off)"));
    }

    /// <summary>The story is gone by then, and can't take the focus.</summary>
    [Fact]
    public async Task LeavingWhileAnotherYearLoads_IsNoFailure()
    {
        var loading = new TaskCompletionSource<WrappedYear?>();
        statistics.GetWrappedAsync(2025, Arg.Any<CancellationToken>()).Returns(loading.Task);
        var cut = await OpenAsync(2024);
        cut.Render(p => p.Add(w => w.Year, 2025));
        cut.WaitForAssertion(() => statistics.Received().GetWrappedAsync(2025, Arg.Any<CancellationToken>()));

        await DisposeComponentsAsync();
        loading.SetResult(WrappedSamples.Recap(2025));
        // What waited for it goes on behind this.
        for (var i = 0; i < 5; i++) await Renderer.Dispatcher.InvokeAsync(async () => await Task.Delay(20));

        Assert.DoesNotContain(JSInterop.Invocations, i => i.Identifier.EndsWith("domWrapper.focus", StringComparison.Ordinal));
    }

    [Fact]
    public async Task AHistoryClearedWhileItLoads_LeavesTheYearEmpty()
    {
        statistics.GetWrappedAsync(2025, Arg.Any<CancellationToken>()).Returns((WrappedYear?)null);

        Assert.Equal("Nothing was watched in 2025", (await OpenAsync(2025)).Find("article h2").TextContent);
    }

    /// <summary>Looked at in June, a year is still pointed out in December.</summary>
    [Theory]
    [InlineData(6, 2026, false)]
    [InlineData(12, 2026, true)]
    [InlineData(12, 2025, false)]
    public async Task TheBadge_IsOverOnceTheYearThatIsDueWasOpened(int month, int year, bool marked)
    {
        Services.AddSingleton<TimeProvider>(new FakeTimeProvider(new DateTimeOffset(2026, month, 20, 12, 0, 0, TimeSpan.Zero)));
        var module = JSInterop.SetupModule("./Components/Pages/Wrapped.razor.js");
        module.Mode = JSRuntimeMode.Loose;

        await OpenAsync(year);

        Assert.Equal(marked ? 1 : 0, module.Invocations["markOpened"].Count);
    }

    [Fact]
    public async Task WithoutAWatchHistory_ItSaysWhereToTurnItOn()
    {
        history.IsEnabledAsync(Arg.Any<CancellationToken>()).Returns(false);

        Assert.Equal("/settings/ui", (await OpenAsync(2025)).Find(".wr-message a").GetAttribute("href"));
    }

    [Fact]
    public async Task AYearThatFailsToLoad_SaysSo()
    {
        statistics.GetWrappedAsync(2025, Arg.Any<CancellationToken>()).ThrowsAsync(new InvalidOperationException("no"));

        Assert.Contains("Couldn't load your year", (await OpenAsync(2025)).Find("[role=alert]").TextContent);
    }

    /// <summary>The address decides before the page is sent, or a recap that loads would show for a moment.</summary>
    [Theory]
    [InlineData(2024, "Nothing was watched in 2024")]
    [InlineData(2025, "2025")]
    public void ThePrerender_AlreadyKnowsWhetherThereIsARecap(int year, string expected)
    {
        Interactive = false;

        var cut = Render<Javbuddy.Components.Pages.Wrapped>(p => p.Add(w => w.Year, year));

        Assert.Equal(2, cut.FindAll(".wr-waiting").Count);
        Assert.All(cut.FindAll(".wr-waiting h2"), h => Assert.Contains(expected, h.TextContent));
    }

    [Fact]
    public void WhatThePrerenderFound_SurvivesTheWayToTheCircuit() => HandoverJson.RoundTrip(new Javbuddy.Components.Pages.Wrapped.WrappedStart(2024, false, false, 2026));

    [Fact]
    public void TheBox_OffersTheYearThatIsDue_AndTheOthersBesideIt()
    {
        time.SetUtcNow(new DateTimeOffset(2027, 1, 5, 12, 0, 0, TimeSpan.Zero));

        var cut = Render<WrappedBanner>(p => p.Add(b => b.Years, [2027, 2026, 2025]));

        Assert.Equal("/system/wrapped/2026", cut.Find(".wrapped-banner-open").GetAttribute("href"));
        Assert.Equal(["2027", "2025"], cut.FindAll(".wrapped-banner-other").Select(a => a.TextContent));
        Assert.Contains("Your year, as a story.", cut.Markup);
    }

    [Fact]
    public void TheBox_IsNotThereWithoutARecap() => Assert.Empty(Render<WrappedBanner>(p => p.Add(b => b.Years, [])).FindAll("section"));
}
