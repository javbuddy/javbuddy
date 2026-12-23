using Javbuddy.Models;
using Javbuddy.Services.Movies;
using Javbuddy.Tests.TestSupport;

namespace Javbuddy.Tests.Services.Movies;

public sealed class ActorAttributeOptionsQueryTests : IDisposable
{
    private static readonly DateOnly Today = new(2026, 6, 15);

    private readonly TestDbContextFactory factory = new();

    public void Dispose() => factory.Dispose();

    private async Task<ActorAttributeOptions> LoadAsync()
    {
        await using var db = await factory.CreateDbContextAsync();
        return await ActorAttributeOptionsQuery.LoadAsync(db, ActorAttributeOptionsQuery.ForMovies(db), Today, default);
    }

    [Fact]
    public async Task ReadsCupsAndRanges_FromLinkedActorsOnly()
    {
        await using (var db = await factory.CreateDbContextAsync())
        {
            var movie = new Movie { Code = "OPT-001", MetaReleaseDate = new DateTime(2021, 6, 15) };
            movie.MovieActors.Add(new MovieActor { Actor = new Actor { FirstName = "A", CupSize = " e ", HeightCm = 150, Bust = 80, Waist = 55, Hips = 82, BirthDate = new DateTime(2000, 6, 16) } }); // 20 on release
            movie.MovieActors.Add(new MovieActor { Actor = new Actor { FirstName = "B", CupSize = "DD", HeightCm = 172, Bust = 96, Waist = 66, Hips = 95, BirthDate = new DateTime(1985, 1, 1) } }); // 36
            db.Movies.Add(movie);
            db.Actors.Add(new Actor { FirstName = "Unlinked", CupSize = "K", HeightCm = 199, Bust = 120, BirthDate = new DateTime(1960, 1, 1) });
            await db.SaveChangesAsync();
        }

        var options = await LoadAsync();

        Assert.Equal(["E", "DD"], options.CupSizes);
        Assert.Equal(new RangeBounds(150, 172), options.Height);
        Assert.Equal(new RangeBounds(80, 96), options.Bust);
        Assert.Equal(new RangeBounds(55, 66), options.Waist);
        Assert.Equal(new RangeBounds(82, 95), options.Hips);
        Assert.Equal(new RangeBounds(20, 36), options.Age);
    }

    [Fact]
    public async Task CupSizes_AreTheOnesInEffectOnEachReleaseDate()
    {
        // B regularly, F from 2022-01-01; only the 2023 movie is after it.
        await using (var db = await factory.CreateDbContextAsync())
        {
            var actor = new Actor { FirstName = "P", CupSize = "B" };
            actor.CupSizePeriods.Add(new ActorCupSizePeriod { EffectiveFrom = new DateTime(2022, 1, 1), CupSize = "F" });
            actor.CupSizePeriods.Add(new ActorCupSizePeriod { EffectiveFrom = new DateTime(2030, 1, 1), CupSize = "K" }); // after every release
            var after = new Movie { Code = "OPT-003", MetaReleaseDate = new DateTime(2023, 1, 1) };
            after.MovieActors.Add(new MovieActor { Actor = actor });
            var undated = new Movie { Code = "OPT-004" };
            undated.MovieActors.Add(new MovieActor { Actor = actor });
            db.Movies.AddRange(after, undated);
            await db.SaveChangesAsync();
        }

        Assert.Equal(["B", "F"], (await LoadAsync()).CupSizes);
    }

    [Fact]
    public async Task CupSizes_SkipMissingOnes_AndOfferEachOnce_WithAndWithoutPeriods()
    {
        static Actor Cup(string name, string? cup, params (int Year, string Cup)[] periods)
        {
            var actor = new Actor { FirstName = name, CupSize = cup };
            foreach (var (year, size) in periods) actor.CupSizePeriods.Add(new ActorCupSizePeriod { EffectiveFrom = new DateTime(year, 1, 1), CupSize = size });
            return actor;
        }

        await using (var db = await factory.CreateDbContextAsync())
        {
            var placeholder = Cup("Placeholder", "H");
            Actor[] cast =
            [
                Cup("Lower", " c "), Cup("Upper", "C"), Cup("None", null), Cup("Empty", ""), Cup("Blank", "  "),
                Cup("Two", "A", (2015, "e"), (2020, " DD ")), // DD in 2021, A undated
                Cup("BlankLater", "X", (2020, " ")), // unknown in 2021, not X; X undated
                Cup("OnlyPeriod", null, (2020, "G")), // nothing undated
                Cup("NotYet", "B", (2022, "Z")), // B on both
                Cup("BlankOnly", "Y", (2010, "")), // on the dated movie only
                placeholder,
            ];
            var dated = new Movie { Code = "OPT-010", MetaReleaseDate = new DateTime(2021, 1, 1) };
            var undated = new Movie { Code = "OPT-011" };
            foreach (var actor in cast)
            {
                dated.MovieActors.Add(new MovieActor { Actor = actor });
                if (actor.FirstName != "BlankOnly") undated.MovieActors.Add(new MovieActor { Actor = actor });
            }
            db.Movies.AddRange(dated, undated, new Movie { Code = "OPT-012", MetaReleaseDate = new DateTime(2021, 1, 1) });
            db.Actors.AddRange(Cup("Unlinked", "K"), Cup("UnlinkedPeriod", "L", (2010, "M")));
            await db.SaveChangesAsync();
            placeholder.PlaceholderMovieId = dated.Id;
            await db.SaveChangesAsync();
        }

        Assert.Equal(["A", "B", "C", "G", "H", "X", "DD"], (await LoadAsync()).CupSizes);
    }

    [Fact]
    public async Task UsesTodayWhenTheMovieHasNoReleaseDate_AndNullBoundsWhenNothingIsKnown()
    {
        await using (var db = await factory.CreateDbContextAsync())
        {
            var movie = new Movie { Code = "OPT-002" };
            movie.MovieActors.Add(new MovieActor { Actor = new Actor { FirstName = "C", BirthDate = new DateTime(2000, 1, 1) } }); // 26 today
            movie.MovieActors.Add(new MovieActor { Actor = new Actor { FirstName = "D" } });
            db.Movies.Add(movie);
            await db.SaveChangesAsync();
        }

        var options = await LoadAsync();

        Assert.Equal(new RangeBounds(26, 26), options.Age);
        Assert.Empty(options.CupSizes);
        Assert.Null(options.Height);
        Assert.Null(options.Bust);
        Assert.Null(options.Waist);
        Assert.Null(options.Hips);
    }

    [Fact]
    public async Task AgeBounds_AreTheTrueAges_NotWidenedBelowTheYoungestActor()
    {
        // An actress who is 18 on release used to come out as a 17 low end.
        await using (var db = await factory.CreateDbContextAsync())
        {
            var movie = new Movie { Code = "OPT-004", MetaReleaseDate = new DateTime(2018, 6, 15) };
            movie.MovieActors.Add(new MovieActor { Actor = new Actor { FirstName = "E", BirthDate = new DateTime(2000, 1, 1) } }); // 18 on release
            movie.MovieActors.Add(new MovieActor { Actor = new Actor { FirstName = "F", BirthDate = new DateTime(1990, 6, 15) } }); // 28 on release (birthday)
            db.Movies.Add(movie);
            await db.SaveChangesAsync();
        }

        Assert.Equal(new RangeBounds(18, 28), (await LoadAsync()).Age);
    }

    [Fact]
    public async Task Ranges_CoverEveryMovieOfEachActor_AndSkipWhatIsNotKnown()
    {
        await using (var db = await factory.CreateDbContextAsync())
        {
            var early = new Movie { Code = "OPT-020", MetaReleaseDate = new DateTime(2015, 3, 1) };
            var birthday = new Movie { Code = "OPT-021", MetaReleaseDate = new DateTime(2020, 3, 2) };
            var undated = new Movie { Code = "OPT-022" }; // counts as today, 2026-06-15
            static void Cast(Actor actor, params Movie[] movies)
            {
                foreach (var movie in movies) movie.MovieActors.Add(new MovieActor { Actor = actor });
            }
            Cast(new Actor { FirstName = "Young", BirthDate = new DateTime(1995, 3, 2) }, early, birthday); // 19 the day before her birthday, 25 on it
            Cast(new Actor { FirstName = "Old", BirthDate = new DateTime(1980, 6, 16), HeightCm = 170 }, early, birthday, undated); // 34, 39 and 45 today
            Cast(new Actor { FirstName = "NoBirthday", HeightCm = 150, Waist = 60 }, early, undated);
            Cast(new Actor { FirstName = "NoHeight", BirthDate = new DateTime(1990, 1, 1), Hips = 90 }, birthday); // 30
            Cast(new Actor { FirstName = "Nothing" }, early);
            db.Movies.AddRange(early, birthday, undated);
            db.Actors.Add(new Actor { FirstName = "Unlinked", HeightCm = 100, BirthDate = new DateTime(1940, 1, 1) });
            await db.SaveChangesAsync();
        }

        var options = await LoadAsync();

        Assert.Equal(new RangeBounds(19, 45), options.Age);
        Assert.Equal(new RangeBounds(150, 170), options.Height);
        Assert.Null(options.Bust);
        Assert.Equal(new RangeBounds(60, 60), options.Waist);
        Assert.Equal(new RangeBounds(90, 90), options.Hips);
    }

    [Fact]
    public async Task EmptyLibrary_OffersNothing()
    {
        var options = await LoadAsync();

        Assert.Empty(options.CupSizes);
        Assert.Null(options.Age);
        Assert.Null(options.Height);
    }

    [Fact]
    public async Task AgeBounds_NeverComeOutInverted_EvenForABirthYearAfterTheReleaseYear()
    {
        await using (var db = await factory.CreateDbContextAsync())
        {
            var movie = new Movie { Code = "OPT-003", MetaReleaseDate = new DateTime(2021, 6, 15) };
            movie.MovieActors.Add(new MovieActor { Actor = new Actor { FirstName = "Bad", BirthDate = new DateTime(2022, 1, 1) } }); // bad data: born after release
            db.Movies.Add(movie);
            await db.SaveChangesAsync();
        }

        var age = (await LoadAsync()).Age;

        Assert.NotNull(age);
        Assert.True(age!.Min <= age.Max);
    }
}
