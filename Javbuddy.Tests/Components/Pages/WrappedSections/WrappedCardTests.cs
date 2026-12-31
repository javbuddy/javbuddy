using Bunit;
using Javbuddy.Components.Pages.WrappedSections;
using Javbuddy.Models;
using Javbuddy.Services.SceneMedia;
using Javbuddy.Services.Statistics;
using Javbuddy.Services.Statistics.Wrapped;
using Javbuddy.Tests.TestSupport;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;

namespace Javbuddy.Tests.Components.Pages.WrappedSections;

public class WrappedCardTests : InteractiveBunitContext
{
    private static readonly PointerEventArgs Mouse = new() { PointerType = "mouse" };
    private static readonly PointerEventArgs Finger = new() { PointerType = "touch" };

    public WrappedCardTests() => JSInterop.Mode = JSRuntimeMode.Loose;

    private IRenderedComponent<TCard> Card<TCard>(WrappedYear recap, bool tall = false) where TCard : WrappedCard =>
        Render<TCard>(p => p.Add(c => c.Recap, recap).Add(c => c.Tall, tall));

    private static string Plain(string text) => string.Join(' ', text.Replace('\u2011', '-').Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    private static WrappedYear WithLibrary(int added, bool watchedKnown = true) => WrappedSamples.Recap() with
    {
        Library = new WrappedLibrary(
            [.. Enumerable.Range(1, added).Select(i => new WrappedAdded(i, $"AAA-{i:000}", WrappedSamples.At(1, 1).AddDays(i % 300), i == 1 ? WrappedSamples.At(1, 5) : null))],
            null, [new WrappedFact("1", "new favorite movie", Added: new HashSet<int> { 2 })], [], watchedKnown),
    };

    [Theory]
    [InlineData(40, false, 40)]
    [InlineData(700, false, 80)]
    [InlineData(700, true, 60)]
    [InlineData(5000, true, 60)]
    public void Library_NeverDrawsMoreThanAFewCovers(int added, bool tall, int most) =>
        Assert.InRange(Card<LibraryCard>(WithLibrary(added), tall).FindAll(".wr-tile img").Count, 1, most);

    [Fact]
    public void Library_SaysNothingAboutWatching_WhenTheHistoryCantKnow()
    {
        Assert.Equal("You added 12 movies and watched 1", Plain(Card<LibraryCard>(WithLibrary(12)).Find("h2").TextContent));

        var cut = Card<LibraryCard>(WithLibrary(12, watchedKnown: false));

        Assert.Equal("You added 12 movies", Plain(cut.Find("h2").TextContent));
        Assert.Empty(cut.FindAll(".wr-tile-new"));
        Assert.DoesNotContain("watched", cut.Markup, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Library_TellsAboutTheTilePointedAt_ButAFingerOnlyPicksWithItsTap()
    {
        var cut = Card<LibraryCard>(WithLibrary(12));

        cut.FindAll(".wr-tile")[0].PointerEnter(Finger);
        Assert.StartsWith("You added", cut.Find("h2").TextContent);
        cut.FindAll(".wr-tile")[0].PointerEnter(Mouse);
        Assert.Equal("AAA-001 arrived 2 Jan, watched 3 days later", Plain(cut.Find("h2").TextContent));
        cut.Find(".wr-added").PointerLeave();
        Assert.StartsWith("You added", cut.Find("h2").TextContent);
    }

    /// <summary>Safari never takes the focus off a cover that was tapped.</summary>
    [Fact]
    public void Library_AFactTakesOverFromATappedCover()
    {
        var cut = Card<LibraryCard>(WithLibrary(12));
        cut.FindAll(".wr-tile")[0].Click();

        cut.Find("button.wr-fact").Click();

        Assert.Single(cut.FindAll(".wr-tile-lit"));
        Assert.Equal(11, cut.FindAll(".wr-tile-off").Count);
    }

    [Fact]
    public void Clock_TellsEveryHourAndWeekday_WithoutAMouse()
    {
        var clock = new WrappedClock([.. Enumerable.Range(0, 24).Select(h => h == 21 ? 7200.0 : 0)], [0, 3600, 0, 0, 0, 0, 3600], 0, []);

        var cut = Card<ClockCard>(WrappedSamples.Recap() with { Clock = clock });

        Assert.Equal("21:00 to 22:00: 2 h", Plain(cut.Find("ul.visually-hidden[data-not-saved] li").TextContent));
        Assert.Equal(8, cut.FindAll("ul.visually-hidden li").Count);
        cut.Find(".wr-weekdays > div").Click();
        Assert.Equal("Mon", cut.Find(".wr-weekday-on span").TextContent);
    }

    [Theory]
    [InlineData(1, "Beats 2 plays from 2024")]
    [InlineData(0, "The same as in 2024")]
    [InlineData(-1, "2024 had 2 plays")]
    public void Records_SayHowTheYearBeforeDid(int compared, string expected)
    {
        var recap = WrappedSamples.Recap() with
        {
            Records =
            [
                new WrappedRecord("3 plays", "of one movie in a week", "On 1 May", [new WrappedMovie("AAA-001", false)], 1, new WrappedRecordBefore("2 plays", compared)),
                new WrappedRecord("9 movies", "in one day", "On 2 May", [.. Enumerable.Range(2, 6).Select(i => new WrappedMovie($"AAA-00{i}", false))], 9, null),
            ],
        };

        var cut = Card<RecordsCard>(recap);

        Assert.Equal(expected, Plain(cut.Find(".wr-feature:not(.wr-together-off) .wr-dim").TextContent));
        cut.FindAll(".wr-record-pick")[1].Click();
        Assert.Contains("9 movies", cut.Find(".wr-feature:not(.wr-together-off)").TextContent);
        Assert.Contains("+3", cut.Find(".wr-feature:not(.wr-together-off)").TextContent);
    }

    [Theory]
    [InlineData(ViewerType.NightOwl, "In 2024 you were a night owl.")]
    [InlineData(ViewerType.AllRounder, "In 2024 you were an all-rounder.")]
    [InlineData(ViewerType.Rewatcher, "The same as in 2024.")]
    public void Viewer_NamesTheTypeOfTheYearBefore(ViewerType before, string expected)
    {
        var cut = Card<ViewerCard>(WrappedSamples.Recap() with
        {
            Viewer = new WrappedViewer(new WrappedViewerType(ViewerType.Rewatcher, 0.8), [], [new WrappedViewerType(ViewerType.Explorer, 0.5)], before),
        });

        Assert.Equal(expected, cut.Find(".wr-viewer-why .wr-dim").TextContent);
        Assert.Equal("You are also a bit of an explorer", Plain(cut.Find(".wr-viewer-others").TextContent));
        Assert.StartsWith("80% of your plays", cut.Find(".wr-viewer-why p").TextContent);
        cut.Find(".wr-viewer-others button").PointerEnter(Mouse);
        Assert.StartsWith("Explorer: 50% of your plays", cut.Find(".wr-viewer-why p").TextContent);
    }

    [Theory]
    [InlineData(30, 1, "Actor 1 turned 30", "You watched one of their movies, for 1 h.")]
    [InlineData(null, 3, "Actor 1's birthday", "You watched 3 of their movies, for 1 h.")]
    public void Birthday_LeavesOutAnAgeItCantTrust(int? age, int movies, string title, string text)
    {
        var birthday = new WrappedBirthday(new ActorStat(1, "Actor 1", null, 0), WrappedSamples.At(9, 6, 0), age, 3600, movies, [new WrappedBirthdayMovie(new WrappedMovie("AAA-001", false), WrappedSamples.At(9, 6, 22))]);

        var cut = Card<BirthdayCard>(WrappedSamples.Recap() with { Birthdays = new WrappedBirthdays([birthday]) });

        Assert.Equal((title, text), (Plain(cut.Find("h2").TextContent), Plain(cut.Find(".wr-party-text p").TextContent)));
        Assert.Empty(cut.FindAll(".wr-candles"));
        cut.Find(".wr-candle").Click();
        Assert.Equal("Light the candle", cut.Find(".wr-candle").GetAttribute("aria-label"));
    }

    [Theory]
    [InlineData(1, 2, "You played one scene 2 times")]
    [InlineData(2, 1, "The clips you played")]
    public void Clips_WorkWithASingleKindAndFewClips(int clips, int plays, string title)
    {
        Services.AddSingleton(StandIns.SceneMedia());
        Services.AddSingleton(StandIns.HighlightMedia());
        Services.AddSingleton(Substitute.For<IApexMediaService>());
        Services.AddSingleton(TestServices.SceneMediaQueue(Substitute.For<IServiceScopeFactory>(), Microsoft.Extensions.Logging.Abstractions.NullLogger<SceneMediaQueue>.Instance));
        var recap = WrappedSamples.Recap() with
        {
            Clips = new WrappedClips(
                [new WrappedClipPart(PlaybackKind.Scene, 12, [.. Enumerable.Range(1, clips).Select(i => new WrappedClip(PlaybackKind.Scene, i, 1, "AAA-001", $"Scene {i}", 0, 60, null, null, plays, false, null, null, 7200))])], []),
        };

        var cut = Card<ClipsCard>(recap);

        Assert.Equal(title, cut.Find("h2").TextContent);
        Assert.Equal(clips, cut.FindAll(".wr-still").Count);
        Assert.Single(cut.FindAll(".wr-clip-part"));
    }

    [Fact]
    public void Summary_OpensTheCardOfATile()
    {
        string? shown = null;
        var recap = WithLibrary(12) with { Viewer = new WrappedViewer(new WrappedViewerType(ViewerType.Rewatcher, 0.8), [], [], null) };

        var cut = Render<SummaryCard>(p => p.Add(c => c.Recap, recap).Add(c => c.OnShow, (string card) => shown = card));

        Assert.Equal(3, cut.FindAll(".wr-sum-tile").Count);
        cut.Find("[title='Go to Library']").Click();
        Assert.Equal("library", shown);
        cut.Find("[aria-label='Watch again']").Click();
        Assert.Equal("opening", shown);
    }

    [Fact]
    public void Summary_OfABarelyStartedYear_SaysToComeBack()
    {
        var recap = WrappedSamples.Recap() with { Since = WrappedSamples.At(12, 1), Until = WrappedSamples.At(12, 20) };

        Assert.Equal("Recording started on 1 December. Come back when there is more to tell.", Plain(Card<SummaryCard>(recap).Find(".wr-summary-early").TextContent));
    }

    [Fact]
    public void ADeletedMovie_HasNoLinkAndNoPicture()
    {
        var cut = Render<WrappedCover>(p => p.Add(c => c.Movie, new WrappedMovie("GONE-001", true)));

        Assert.Empty(cut.FindAll("a, img"));
        Assert.Equal("GONE-001", cut.Find(".wr-cover-code").TextContent);
    }
}
