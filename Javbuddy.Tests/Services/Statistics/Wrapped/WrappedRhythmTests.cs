using Javbuddy.Services.Statistics;
using Javbuddy.Services.Statistics.Wrapped;
using static Javbuddy.Tests.TestSupport.WrappedSamples;

namespace Javbuddy.Tests.Services.Statistics.Wrapped;

public class WrappedRhythmTests
{
    private static string Plain(string text) => text.Replace('\u00a0', ' ').Replace('\u2011', '-');

    [Fact]
    public void ASession_GoesOnUntilAPauseOfHalfAnHour()
    {
        var sessions = WrappedRhythm.Sessions([
            Play("AAA-001", At(1, 1, 20), 3600), Play("AAA-002", At(1, 1, 21, 29), 600),
            Play("AAA-003", At(1, 1, 22, 9), 60)]);

        Assert.Equal([(At(1, 1, 20), 4200.0), (At(1, 1, 22, 9), 60.0)], sessions.Select(s => (s.StartedAt, s.Seconds)));
        Assert.Equal(At(1, 1, 21, 39), sessions[0].EndedAt);
    }

    [Fact]
    public void ASession_WithTwoPlayersAtOnce_IsNoLongerThanItTook()
    {
        var session = Assert.Single(WrappedRhythm.Sessions([Play("AAA-001", At(1, 1, 20), 7200), Play("AAA-002", At(1, 1, 21), 7200)]));

        Assert.Equal((At(1, 1, 23), 10800.0), (session.EndedAt, session.Seconds));
    }

    [Fact]
    public void Time_IsHeldAgainstTheSameDaysOfTheYearBefore()
    {
        var input = Input(
            [Play("AAA-001", At(1, 2, year: 2024), 1000), Play("AAA-002", At(12, 1, year: 2024), 50_000), Play("AAA-003", At(2, 1), 1500)],
            end: At(3, 1, 0));

        Assert.Equal(50, WrappedRhythm.Time(input, WrappedRhythm.Sessions(input.Playbacks)).ChangePercent);
    }

    [Fact]
    public void Time_ComparesThe28thOfFebruary_InALeapYear()
    {
        var input = new WrappedInput(
            2028, new DateTime(2028, 2, 29), [Play("AAA-001", At(2, 28, year: 2028), 1500)],
            [Play("AAA-002", At(1, 2, year: 2027), 500), Play("AAA-003", At(2, 28, year: 2027), 500)], new Dictionary<int, ActorStat>(), new Dictionary<int, string>());

        Assert.Equal(50, WrappedRhythm.Time(input, WrappedRhythm.Sessions(input.Playbacks)).ChangePercent);
    }

    [Fact]
    public void Time_IsNotComparedWithAYearRecordedInPart()
    {
        var input = Input([Play("AAA-001", At(3, 1, year: 2024)), Play("AAA-002", At(2, 1))]);

        Assert.Null(WrappedRhythm.Time(input, WrappedRhythm.Sessions(input.Playbacks)).ChangePercent);
    }

    [Fact]
    public void Calendar_FindsTheStreakTheBreakAndTheBusiestDay()
    {
        var input = Input([.. Daily(5), Play("BBB-001", At(1, 20), 9000), Play("BBB-002", At(1, 22)), Play("BBB-003", At(12, 31))]);

        var calendar = WrappedRhythm.Calendar(input)!;

        Assert.Equal((365, 8, 2, 1), (calendar.Days.Count, calendar.ActiveDays, calendar.ActiveMonths, calendar.BestMonth));
        Assert.Equal((5, At(1, 1, 0)), (calendar.StreakDays, calendar.StreakStart));
        Assert.Equal((At(1, 20, 0), 9000.0), (calendar.BusiestDay, calendar.BusiestDaySeconds));
        var pause = Assert.Single(calendar.Extras, e => e.Text == "longest break");
        Assert.Equal(new WrappedDays(At(1, 23, 0), At(12, 30, 0)), pause.Days);
    }

    [Fact]
    public void Calendar_CountsABreakThatStillGoesOn()
    {
        var calendar = WrappedRhythm.Calendar(Input(Daily(7), end: At(3, 1, 0)) with { IsRunning = true })!;

        var pause = Assert.Single(calendar.Extras, e => e.Text == "longest break");
        Assert.Equal(new WrappedDays(At(1, 8, 0), At(2, 27, 0)), pause.Days);
    }

    [Fact]
    public void Calendar_CountsABreakUntilTheEndOfAFinishedYear()
    {
        var calendar = WrappedRhythm.Calendar(Input(Daily(300)))!;

        var pause = Assert.Single(calendar.Extras, e => e.Text == "longest break");
        Assert.Equal(("65 days", new WrappedDays(At(10, 28, 0), At(12, 31, 0))), (Plain(pause.Value), pause.Days));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Calendar_CountsABreakAtTheStart_OnlyIfTheHistoryIsOlder(bool older)
    {
        var plays = Enumerable.Range(0, 275).Select(i => Play("AAA-001", At(4, 1).AddDays(i)));

        var calendar = WrappedRhythm.Calendar(Input(older ? [Play("OLD-001", At(12, 1, year: 2024)), .. plays] : plays))!;

        Assert.Equal(older ? [new WrappedDays(At(1, 1, 0), At(3, 31, 0))] : [], calendar.Extras.Where(e => e.Text == "longest break").Select(e => e.Days!));
    }

    [Fact]
    public void CalendarAndClock_NeedSevenDays()
    {
        Assert.Null(WrappedRhythm.Calendar(Input(Daily(6))));
        Assert.Null(WrappedRhythm.Clock(Input(Daily(6))));
        Assert.NotNull(WrappedRhythm.Calendar(Input(Daily(7))));
        Assert.NotNull(WrappedRhythm.Clock(Input(Daily(7))));
    }

    [Fact]
    public void Hours_RunOnIntoTheNextOnesAndPastMidnight()
    {
        var hours = WrappedRhythm.Hours([Play("AAA-001", At(1, 1, 23, 30), 5400)]);

        Assert.Equal((1800.0, 3600.0, 5400.0), (hours[23], hours[0], hours.Sum()));
        Assert.Equal(5400, WrappedRhythm.Night(hours));
    }

    [Fact]
    public void Clock_TellsTheLatestNight_NotAMorning()
    {
        var clock = WrappedRhythm.Clock(Input([.. Daily(7), Play("BBB-001", At(2, 1, 1), 3 * 3600), Play("BBB-002", At(2, 3, 9))]))!;

        Assert.Contains(clock.Extras, e => (e.Value, Plain(e.Text)) == ("04:00", "latest night, 1 Feb"));
    }

    [Fact]
    public void Clock_LeavesOutANightThatWentOnIntoTheMorning_AndNamesTheDayItBeganOn()
    {
        var clock = WrappedRhythm.Clock(Input([
            .. Daily(7), Play("BBB-001", At(2, 1, 4), 3600), Play("BBB-002", At(2, 1, 5, 5), 3 * 3600), Play("BBB-003", At(12, 31, 23), 4 * 3600)]))!;

        Assert.Contains(clock.Extras, e => (e.Value, Plain(e.Text)) == ("03:00", "latest night, 31 Dec"));
    }

    [Fact]
    public void WhatBeganInTheYearBefore_IsNamedByNewYear()
    {
        var input = Input([.. Enumerable.Range(0, 12).Select(i => Clip("AAA-001", At(1, 1, 1).AddMinutes(i * 3), i)), .. Daily(7, i => Play("BBB-001", At(1, 2).AddDays(i / 2), 9000))]);

        Assert.Equal("On 1 Jan, from 1 movie", Plain(WrappedRhythm.Records(input, WrappedRhythm.Sessions(input.Playbacks))!.Single(r => r.Text == "in one evening").Story));
        var week = Input(Daily(7, i => Play("AAA-001", At(1, 1).AddDays(i), i < 5 ? 9000 : 60)));
        Assert.Contains(WrappedRhythm.Calendar(week)!.Extras, e => Plain(e.Text) == "busiest week, from 1 Jan" && e.Days!.From == At(1, 1, 0));
    }

    [Fact]
    public void AMorning_IsNoEvening()
    {
        var input = Input([.. Enumerable.Range(0, 12).Select(i => Clip("AAA-001", At(5, 1, 9).AddMinutes(i * 5), i)), Play("AAA-002", At(6, 1), 5000)]);

        Assert.DoesNotContain(WrappedRhythm.Records(input, WrappedRhythm.Sessions(input.Playbacks)) ?? [], r => r.Text == "in one evening");
    }

    [Fact]
    public void Records_NeedTwo()
    {
        var input = Input([Play("AAA-001", At(1, 1), 7000)]);

        Assert.Null(WrappedRhythm.Records(input, WrappedRhythm.Sessions(input.Playbacks)));
    }

    [Fact]
    public void Records_AreHeldAgainstTheYearBefore_AndEachHasAnotherLargeMovie()
    {
        var input = Input([
            Play("OLD-001", At(1, 1, year: 2024), 7200),
            // The longest session, and the most movies in a day.
            Play("AAA-001", At(3, 1, 18), 4000), Play("AAA-002", At(3, 1, 19, 10), 3000), Play("AAA-003", At(3, 1, 20, 5), 2000),
            // The movie played most in a week.
            .. Enumerable.Range(3, 3).Select(day => Play("AAA-001", At(3, day), 400))]);

        var records = WrappedRhythm.Records(input, WrappedRhythm.Sessions(input.Playbacks))!;

        Assert.Equal(["longest session", "of one movie in a week", "in one day"], records.Select(r => r.Text));
        Assert.Equal(["2 h 30", "3 plays", "3 movies"], records.Select(r => Plain(r.Value)));
        Assert.Equal("On 1 Mar, from 18:00 until 20:38", Plain(records[0].Story));
        Assert.Equal("AAA-001, from 3 Mar to 5 Mar", Plain(records[1].Story));
        Assert.Equal("On Saturday, 1 Mar", Plain(records[2].Story));
        Assert.Equal(("2 h 00", 1), (Plain(records[0].Before!.Value), records[0].Before!.Compared));
        Assert.Equal(("AAA-001", "AAA-002"), (records[0].Movies[0].Code, records[2].Movies[0].Code));
    }

    [Fact]
    public void AnEvening_GoesOnAfterMidnight()
    {
        var clips = Enumerable.Range(0, 12).Select(i => Clip("AAA-001", At(5, 1, 23).AddMinutes(i * 10), i));
        var input = Input([.. clips, Play("AAA-002", At(6, 1), 5000)]);

        var records = WrappedRhythm.Records(input, WrappedRhythm.Sessions(input.Playbacks))!;

        Assert.Equal(("12 clip plays", "On 1 May, from 1 movie"), (Plain(records[1].Value), Plain(records[1].Story)));
    }
}
