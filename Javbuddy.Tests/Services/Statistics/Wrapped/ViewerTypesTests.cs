using Javbuddy.Services.Statistics.Wrapped;
using static Javbuddy.Tests.TestSupport.WrappedSamples;

namespace Javbuddy.Tests.Services.Statistics.Wrapped;

public class ViewerTypesTests
{
    // Weekday afternoons, each another movie and actor: nothing stands out.
    private static IEnumerable<WrappedPlayback> Mixed(int count = 20, int year = Year) => Weekdays(year).Take(count)
        .Select((day, i) => Play($"MIX-{year}-{i % 15}", day.AddHours(14), actors: [i % 20 + 1]));

    private static IEnumerable<DateTime> Weekdays(int year) => Enumerable.Range(0, 300).Select(i => new DateTime(year, 1, 1).AddDays(i))
        .Where(d => d.DayOfWeek is not (DayOfWeek.Saturday or DayOfWeek.Sunday));

    private static WrappedViewer? Of(IEnumerable<WrappedPlayback> playbacks)
    {
        var input = Input(playbacks);
        return ViewerTypes.Of(input, WrappedRhythm.Sessions(input.Playbacks));
    }

    [Fact]
    public void TooFewPlays_MakeNoType() => Assert.Null(Of(Mixed(19)));

    [Fact]
    public void WithoutAHabit_ItIsAnAllRounder() => Assert.Equal(ViewerType.AllRounder, Of(Mixed())!.Main.Type);

    [Fact]
    public void EachHabit_MakesItsType()
    {
        Assert.Equal(ViewerType.NightOwl, Of(Mixed().Select(p => p with { StartedAt = p.StartedAt.Date.AddHours(23) }))!.Main.Type);
        // Most of it can be after 22:00 when it began before.
        var early = Of(Mixed().Select(p => p with { StartedAt = p.StartedAt.Date.AddHours(21.5), Seconds = 9000 }))!;
        Assert.Equal((ViewerType.NightOwl, true), (early.Main.Type, early.Movies.Count > 0));
        Assert.Equal(ViewerType.Rewatcher, Of(Mixed().Select((p, i) => p with { Code = $"AAA-{i % 4}" }))!.Main.Type);
        Assert.Equal(ViewerType.Marathoner, Of(Mixed().Select(p => p with { Seconds = 5 * 3600 }))!.Main.Type);
        Assert.Equal(ViewerType.ClipLooper, Of(Mixed().Select((p, i) => Clip(p.Code, p.StartedAt, i, 600, actors: [i + 1])))!.Main.Type);
        var fan = Of(Mixed().Select(p => p with { Actors = new HashSet<int> { 7 } }))!.Main;
        Assert.Equal((ViewerType.LoyalFan, "Actor 7", 1.0), (fan.Type, fan.Actor, fan.Share));
        var weekends = Enumerable.Range(0, 20).Select(i => Play($"AAA-{i % 15}", At(1, 4, 14).AddDays(7 * i), actors: [i + 1]));
        Assert.Equal(ViewerType.Weekender, Of(weekends)!.Main.Type);
    }

    [Fact]
    public void AnExplorer_NeedsAHistoryToKnowWhatIsNew()
    {
        var fresh = Mixed().Select((p, i) => p with { Code = $"NEW-{i}" }).ToList();

        Assert.Equal(ViewerType.AllRounder, Of(fresh)!.Main.Type);
        Assert.Equal(ViewerType.Explorer, Of([Play("OLD-001", At(6, 1, year: 2024)), .. fresh])!.Main.Type);
    }

    [Fact]
    public void TheYearBefore_IsNamedOnceItWasRecordedAndHadEnoughPlays()
    {
        var owl = Mixed(year: 2024).Select(p => p with { StartedAt = p.StartedAt.Date.AddHours(23) }).ToList();

        Assert.Equal(ViewerType.NightOwl, Of([.. owl, .. Mixed()])!.Before);
        Assert.Null(Of([.. owl.Take(10), .. Mixed()])!.Before);
        Assert.Null(Of(Mixed())!.Before);
    }
}
