using Javbuddy.Models;
using Javbuddy.Services.Statistics.Wrapped;
using Javbuddy.Tests.TestSupport;
using static Javbuddy.Tests.TestSupport.WrappedSamples;

namespace Javbuddy.Tests.Services.Statistics.Wrapped;

public class WrappedFavoritesTests
{
    private static string Plain(string text) => text.Replace('\u00a0', ' ');

    [Fact]
    public void Covers_AreOfTheMoviesStillThere_LongestWatchedFirst()
    {
        var input = Input([Play("AAA-001", At(1, 1), 100), Play("GONE-01", At(1, 2), 900) with { MovieId = null }, Play("aaa-002", At(1, 3), 300), Play("AAA-002", At(1, 4), 300)]);

        Assert.Equal(["aaa-002", "AAA-001"], WrappedFavorites.Covers(input, 5).Select(m => m.Code));
    }

    [Fact]
    public void Months_NeedFour_AndAnEmptyOneHasNoMovie()
    {
        Assert.Null(WrappedFavorites.Months(Input([Play("AAA-001", At(1, 1)), Play("AAA-001", At(2, 1)), Play("AAA-001", At(3, 1))])));

        var months = WrappedFavorites.Months(Input([
            Play("AAA-001", At(1, 1), 100, [1]), Play("AAA-002", At(1, 2), 200, [2]), Play("AAA-001", At(2, 1)), Play("AAA-001", At(3, 1)), Play("AAA-001", At(5, 1))]))!;

        Assert.Equal(12, months.Count);
        Assert.Equal(("AAA-002", "Actor 2", 300.0), (months[0].Movie!.Code, months[0].Actor!.Name, months[0].Seconds));
        Assert.Equal((null, null, 0.0), (months[3].Movie, months[3].Actor, months[3].Seconds));
    }

    [Fact]
    public void Movies_GoByPlays_AndNeedFive()
    {
        Assert.Null(WrappedFavorites.Movies(Input(Daily(4))));

        var movies = WrappedFavorites.Movies(Input([.. Daily(6), Play("AAA-003", At(3, 1)), Play("AAA-003", At(3, 1, 22))]))!;

        Assert.Equal(5, movies.Top.Count);
        Assert.Equal(("AAA-003", 3), (movies.Top[0].Movie.Code, movies.Top[0].Movie.Plays));
        Assert.Equal([At(1, 4, 0), At(3, 1, 0)], movies.Top[0].PlayedOn);
    }

    [Fact]
    public void Movies_TellTheOneThatTookManyDays()
    {
        var parts = Enumerable.Range(1, 4).Select(day => Play("LONG-01", At(2, day), 1700));

        Assert.Equal(("4 days", "to reach the running time of LONG-01"), WrappedFavorites.Movies(Input([.. Daily(5), .. parts]))!.Extras.Select(e => (Plain(e.Value), e.Text)).Single());
    }

    [Fact]
    public void Actors_GoByTime_WithTheirMoviesAndTheBestPair()
    {
        var input = Input(Daily(6, i => Play($"AAA-{i}", At(1, 1).AddDays(i), actors: i < 4 ? [1, 2] : [3])));

        var actors = WrappedFavorites.Actors(input)!;

        Assert.Equal([("Actor 1", 4), ("Actor 2", 4), ("Actor 3", 2)], actors.Top.Select(a => (a.Actor.Name, a.Together.MovieCount)));
        var pair = Assert.Single(actors.Extras);
        Assert.Equal(("4 movies", "with both Actor 1 and Actor 2", 4), (Plain(pair.Value), pair.Text, pair.Together!.MovieCount));
    }

    [Fact]
    public void ACompilation_MakesNoPair()
    {
        var cast = Enumerable.Range(1, 9).ToArray();

        Assert.DoesNotContain(WrappedFavorites.Actors(Input(Daily(6, i => Play($"AAA-{i}", At(1, 1).AddDays(i), actors: cast))))!.Extras, e => e.Text.StartsWith("with both", StringComparison.Ordinal));
    }

    private static WrappedInput Born(DateTime born, params WrappedPlayback[] playbacks) =>
        Input(playbacks) with { Birthdays = new Dictionary<int, DateTime> { [1] = born } };

    [Fact]
    public void ABirthday_CountsWhenTheActorWasWatchedOnIt()
    {
        var born = new DateTime(1995, 9, 6);

        var birthday = Assert.Single(WrappedFavorites.Birthdays(Born(born, Play("AAA-001", At(9, 6, 22), actors: [1]), Play("AAA-002", At(9, 6, 20), 7200, [1]), Play("AAA-003", At(9, 6), actors: [2])))!.Watched);

        Assert.Equal((30, 2, 10_800.0), (birthday.Age, birthday.MovieCount, birthday.Seconds));
        Assert.Equal(["AAA-002", "AAA-001"], birthday.Movies.Select(m => m.Movie.Code));
        Assert.Null(WrappedFavorites.Birthdays(Born(born, Play("AAA-001", At(9, 7), actors: [1]))));
        Assert.Null(WrappedFavorites.Birthdays(Born(born, Play("AAA-001", At(9, 6), 10, [1]) with { IsPlay = false })));
    }

    [Fact]
    public void ABirthdayOnALeapDay_IsADayEarlierInOtherYears_AndAnImpossibleAgeIsLeftOut()
    {
        Assert.Equal(At(2, 28, 0), WrappedBirthdays.In(Year, new DateTime(1996, 2, 29)));
        Assert.Null(Assert.Single(WrappedFavorites.Birthdays(Born(new DateTime(2020, 2, 29), Play("AAA-001", At(2, 28), actors: [1])))!.Watched).Age);
    }

    [Fact]
    public void Taste_SharesTheTimeBetweenTheTags_AndNamesTheMakers()
    {
        var input = Input(Daily(10, i => Play($"AAA-{i}", At(1, 1).AddDays(i), tags: i < 5 ? [1, 2] : [1]) with
        {
            Studio = i < 6 ? "Studio North" : "Studio South",
            Director = "  ",
            IsVr = i < 2,
            ReleaseYear = i == 0 ? 1998 : 2024,
        }));

        var taste = WrappedFavorites.Taste(input)!;

        Assert.Equal([("Tag 1", 1.0), ("Tag 2", 0.5)], taste.Tags.Select(t => (t.Name, t.Share)));
        Assert.Equal([("From the bar of", "Studio North", "60% of the time"), ("Served in VR", "20%", "of the time")], taste.Facts.Select(f => (f.Label, f.Value, f.Text)));
        Assert.Contains(taste.Extras, e => (e.Label, e.Value, e.Text) == ("Oldest bottle", "1998", "AAA-0"));
    }

    [Fact]
    public void Taste_TellsATagThatGrewStronger()
    {
        var input = Input([.. Daily(12), .. Enumerable.Range(0, 12).Select(i => Play($"BBB-{i}", At(12, 1).AddDays(i), tags: [4]))]);

        Assert.Contains(WrappedFavorites.Taste(input)!.Extras, e => (e.Label, e.Value, e.Text) == ("Stronger by the end", "Tag 4", "0% to 100%"));
    }

    [Fact]
    public void TopClips_GoByPlays_WithoutThoseOfADeletedMovie()
    {
        var input = Input([
            Clip("AAA-001", At(1, 1), 5), Clip("AAA-001", At(1, 2), 6), Clip("AAA-001", At(1, 3), 6),
            Clip("GONE-01", At(1, 4), 7) with { MovieId = null }, Clip("AAA-001", At(1, 5), 6, kind: PlaybackKind.Apex)]);

        Assert.Equal([(6, 2), (5, 1)], WrappedFavorites.TopClips(input, PlaybackKind.Scene).Select(c => (c.Playback.Clip!.Id, c.Plays)));
    }

    [Fact]
    public void NewActors_NeedAHistoryThatCouldKnowThem()
    {
        var watched = Daily(5, i => Play($"AAA-{i}", At(1, 1).AddDays(i), actors: [i + 1])).ToList();

        Assert.Null(WrappedFavorites.NewActors(Input(watched)));
        var added = WrappedFavorites.NewActors(Input([Play("OLD-001", At(6, 1, year: 2024), actors: [1]), .. watched]))!.Value;
        Assert.Equal(4, added.Count);
        Assert.DoesNotContain(added.Top, a => a.Actor.Id == 1);
        Assert.Null(WrappedFavorites.NewActors(Input([Play("OLD-001", At(6, 1, year: 2024), actors: [1, 2, 3]), .. watched])));
    }

    [Fact]
    public void TheComeback_IsTheLongestPauseBetweenTwoPlays()
    {
        var input = Input([
            Play("AAA-001", At(1, 1, year: 2023)), Play("AAA-002", At(1, 1, year: 2024)), Play("AAA-001", At(12, 1, year: 2024)),
            Play("AAA-002", At(6, 1)), Play("AAA-001", At(7, 1))]);

        Assert.Equal("AAA-002 returned after 17 months", Plain(WrappedFavorites.Returned(input)!.Text));
        Assert.Null(WrappedFavorites.Returned(Input([Play("AAA-001", At(1, 1)), Play("AAA-001", At(3, 1))])));
    }

    [Fact]
    public void Best_KeepsTheFourThatStandOutMost()
    {
        static WrappedExtra Extra(double score) => new($"{score}", "", score);

        Assert.Equal(["9", "5", "3", "2"], WrappedInput.Best(Extra(3), null, Extra(0.9), Extra(9), Extra(1), Extra(2), Extra(5)).Select(f => f.Value));
    }

    [Theory]
    [InlineData("2025-01-07", true, false, false)]
    [InlineData("2025-01-08", false, false, false)]
    [InlineData("2024-10-03", true, true, false)]
    [InlineData("2024-01-07", true, true, true)]
    public void WhatTheHistoryCanKnow_DependsOnWhenItBegan(string since, bool coversYear, bool hasHistory, bool hasPreviousYear)
    {
        var input = Input([Play("AAA-001", DateTime.Parse(since, System.Globalization.CultureInfo.InvariantCulture)), Play("AAA-002", At(3, 1))]);

        Assert.Equal((coversYear, hasHistory, hasPreviousYear), (input.CoversYear, input.HasHistory, input.HasPreviousYear));
    }
}
