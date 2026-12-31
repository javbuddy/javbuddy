using Javbuddy.Models;
using Javbuddy.Services.Statistics;
using Javbuddy.Tests.TestSupport;
using Microsoft.Extensions.Time.Testing;
using NSubstitute;

namespace Javbuddy.Tests.Services.Statistics.Wrapped;

/// <summary>What the recap reads from the database. The rules that need no database are in the tests next to this one.</summary>
public sealed class WrappedServiceTests : IDisposable
{
    private readonly TestDbContextFactory factory = new();
    private readonly FakeTimeProvider time = new(new DateTimeOffset(2025, 12, 20, 12, 0, 0, TimeSpan.Zero));
    private readonly LibraryStatisticsService service;

    public WrappedServiceTests() => service = TestServices.LibraryStatisticsService(factory, Substitute.For<ITestLocalLibrary>(), time);

    public void Dispose() => factory.Dispose();

    private static string Plain(string text) => text.Replace('\u00a0', ' ');

    private static DateTime At(int month, int day, int hour = 20, int year = 2025) => new(year, month, day, hour, 0, 0, DateTimeKind.Utc);

    private static MoviePlayback Play(Movie movie, DateTime at) =>
        new() { Movie = movie, MovieCode = movie.Code, MovieSeconds = 7200, StartedAt = at, SecondsPlayed = 3600 };

    private static Movie Local(string code, DateTime? added = null) =>
        new() { Code = code, Status = MovieStatus.Got, LocalFileSizeBytes = 1000, FileAddedAt = added };

    [Fact]
    public async Task Years_AreThoseWithSomethingWatched_InTheServersTimeZone()
    {
        time.SetLocalTimeZone(TimeZoneInfo.CreateCustomTimeZone("test", TimeSpan.FromHours(1), "test", "test"));
        var movie = Local("AAA-001");
        await factory.AddRangeAsync(Play(movie, new DateTime(2022, 12, 31, 23, 30, 0, DateTimeKind.Utc)), Play(movie, At(5, 1)));

        Assert.Equal([2025, 2023], await service.GetWrappedYearsAsync());
        Assert.Null(await service.GetWrappedAsync(2022));
        Assert.Null(await service.GetWrappedAsync(2024));
        Assert.Null(await service.GetWrappedAsync(123456));
        Assert.Equal(new DateTime(2023, 1, 1, 0, 30, 0), (await service.GetWrappedAsync(2023))!.Since);
    }

    [Fact]
    public async Task OneMovie_IsEnoughForARecap_WithOnlyTheCardsItHasDataFor()
    {
        await factory.AddAsync(Play(Local("AAA-001"), At(5, 1)));

        var recap = (await service.GetWrappedAsync(2025))!;

        Assert.Equal((new DateTime(2025, 12, 20), 3600.0, 1), (recap.Until, recap.Time.Seconds, recap.Time.Plays));
        Assert.Equal("AAA-001", Assert.Single(recap.Covers).Code);
        Assert.All(new object?[] { recap.Calendar, recap.Clock, recap.Months, recap.Movies, recap.Actors, recap.Birthdays, recap.Clips, recap.Taste, recap.Discoveries, recap.Library, recap.Records, recap.Viewer }, Assert.Null);
    }

    [Fact]
    public async Task AFinishedYear_HasNoLastDay()
    {
        await factory.AddAsync(Play(Local("AAA-001"), At(5, 1, year: 2024)));

        Assert.Null((await service.GetWrappedAsync(2024))!.Until);
    }

    /// <summary>A movie counts for its cast, a clip for the actors in it, and a deleted movie for those saved with its
    /// playbacks. A performer nobody has identified yet isn't an actor.</summary>
    [Fact]
    public async Task TheTime_CountsForThoseInWhatWasWatched()
    {
        var (lead, second, gone) = (new Actor { FirstName = "Lead" }, new Actor { FirstName = "Second" }, new Actor { FirstName = "Gone" });
        var movie = Local("AAA-001");
        movie.MetaStudio = "Studio North";
        await factory.AddRangeAsync(lead, second, gone, movie);
        var unidentified = new Actor { FirstName = "Unidentified", PlaceholderMovieId = movie.Id };
        await factory.AddAsync(unidentified);
        await factory.AddRangeAsync([.. new[] { lead, second, unidentified }.Select(a => new MovieActor { MovieId = movie.Id, ActorId = a.Id })]);
        var scene = await factory.AddAsync(new Scene { MovieId = movie.Id, StartSeconds = 0, EndSeconds = 600 });
        await factory.AddAsync(new SceneEffectiveActor { SceneId = scene.Id, MovieId = movie.Id, ActorId = second.Id });
        MoviePlayback Of(DateTime at) => new() { MovieId = movie.Id, MovieCode = movie.Code, MovieSeconds = 7200, StartedAt = at, SecondsPlayed = 3600 };
        var deleted = new MoviePlayback { MovieCode = "GONE-001", MovieStudio = "Studio South", MovieSeconds = 7200, StartedAt = At(1, 3), SecondsPlayed = 1000 };
        deleted.Actors.Add(new MoviePlaybackActor { ActorId = gone.Id });
        var clip = Of(At(1, 2));
        (clip.Kind, clip.SceneId, clip.ClipSeconds, clip.SecondsPlayed) = (PlaybackKind.Scene, scene.Id, 600, 600);
        await factory.AddRangeAsync([Of(At(1, 1)), clip, deleted, .. Enumerable.Range(2, 4).Select(i => Play(Local($"AAA-00{i}"), At(1, 3 + i)))]);

        var recap = (await service.GetWrappedAsync(2025))!;

        Assert.Equal([("Second", 4200.0), ("Lead", 3600.0), ("Gone", 1000.0)], recap.Actors!.Top.Select(a => (a.Actor.Name, a.Actor.Value)));
        Assert.Equal([false, true], new[] { "Lead", "Gone" }.Select(name => recap.Actors.Top.Single(a => a.Actor.Name == name).Together.Movies.Single().Deleted));
    }

    [Fact]
    public async Task Taste_FallsBackOnWhatWasSavedWithADeletedMovie()
    {
        var tag = new Tag { Name = "Drama" };
        var movies = Enumerable.Range(1, 5).Select(i => Local($"AAA-00{i}")).ToList();
        foreach (var movie in movies) (movie.MetaStudio, movie.MetaReleaseDate) = ("Studio North", new DateTime(2020, 1, 1));
        await factory.AddRangeAsync([tag, .. movies]);
        await factory.AddRangeAsync([.. movies.Select(m => new MovieTag { MovieId = m.Id, TagId = tag.Id })]);
        await factory.AddRangeAsync([
            .. movies.Select((m, i) => new MoviePlayback { MovieId = m.Id, MovieCode = m.Code, MovieSeconds = 7200, StartedAt = At(1, 1 + i), SecondsPlayed = 1000 }),
            new MoviePlayback { MovieCode = "GONE-001", MovieStudio = "Studio South", MovieReleaseYear = 1998, MovieIsVr = true, MovieSeconds = 7200, StartedAt = At(2, 1), SecondsPlayed = 5000 }]);

        var taste = (await service.GetWrappedAsync(2025))!.Taste!;

        Assert.Equal(("Drama", 0.5), (taste.Tags.Single().Name, taste.Tags.Single().Share));
        Assert.Equal([("From the bar of", "Studio North"), ("Served in VR", "50%")], taste.Facts.Select(f => (f.Label!, f.Value)));
        Assert.Contains(taste.Extras, e => (e.Label, e.Value) == ("Oldest bottle", "1998"));
    }

    [Fact]
    public async Task Clips_LeaveOutAKindNothingWasPlayedOf_AndCountGroupedApexesOnce()
    {
        var movie = await factory.AddAsync(Local("AAA-001"));
        var scene = await factory.AddAsync(new Scene { MovieId = movie.Id, StartSeconds = 0, EndSeconds = 100, Title = "First" });
        var leader = await factory.AddAsync(new MovieApex { MovieId = movie.Id, Seconds = 50 });
        var follower = await factory.AddAsync(new MovieApex { MovieId = movie.Id, Seconds = 55, GroupLeaderId = leader.Id });
        MoviePlayback Clip(int day, PlaybackKind kind) => new() { MovieId = movie.Id, MovieCode = movie.Code, Kind = kind, ClipSeconds = 20, SecondsPlayed = 20, StartedAt = At(1, day) };
        var playbacks = new List<MoviePlayback>();
        for (var day = 1; day <= 6; day++)
        {
            var ofScene = Clip(day, PlaybackKind.Scene);
            ofScene.SceneId = scene.Id;
            var ofApexes = Clip(day, PlaybackKind.Apex);
            ofApexes.Apexes.Add(new MoviePlaybackApex { ApexId = follower.Id });
            ofApexes.Apexes.Add(new MoviePlaybackApex { ApexId = leader.Id });
            playbacks.AddRange([ofScene, ofApexes]);
        }
        await factory.AddRangeAsync(playbacks);

        var clips = (await service.GetWrappedAsync(2025))!.Clips!;

        Assert.Equal([(PlaybackKind.Scene, 6), (PlaybackKind.Apex, 6)], clips.Parts.Select(p => (p.Kind, p.Plays)));
        Assert.Equal((scene.Id, "First", 6, true), clips.Parts[0].Top.Select(c => (c.Id, c.Title, c.Plays, c.HasLocalVideo)).Single());
        Assert.Equal(leader.Id, Assert.Single(clips.Parts[1].Top).Id);
    }

    [Fact]
    public async Task Clips_CountThePlaysOfADeletedOne()
    {
        var movie = await factory.AddAsync(Local("AAA-001"));
        var scene = await factory.AddAsync(new Scene { MovieId = movie.Id, StartSeconds = 0, EndSeconds = 100 });
        await factory.AddRangeAsync([.. Enumerable.Range(1, 10).Select(day => new MoviePlayback
        {
            MovieId = movie.Id,
            MovieCode = movie.Code,
            Kind = PlaybackKind.Scene,
            SceneId = day > 6 ? scene.Id : null,
            ClipSeconds = 20,
            SecondsPlayed = 20,
            StartedAt = At(1, day),
        })]);

        var recap = (await service.GetWrappedAsync(2025))!;

        Assert.Equal((10, 10, 4), (recap.Time.ClipPlays, recap.Clips!.Parts.Single().Plays, recap.Clips.Parts.Single().Top.Single().Plays));
    }

    /// <summary>In the night to 30 March 2025 the clocks went from 02:00 to 03:00.</summary>
    [Fact]
    public async Task ASession_IsOneAcrossAChangeOfTheClocks()
    {
        time.SetLocalTimeZone(TimeZoneInfo.FindSystemTimeZoneById("Europe/Berlin"));
        static MoviePlayback Of(int hour, int minute) => new() { MovieCode = "AAA-001", MovieSeconds = 3600, SecondsPlayed = 3600, StartedAt = new DateTime(2025, 3, 30, hour, minute, 0, DateTimeKind.Utc) };
        await factory.AddRangeAsync(Of(0, 10), Of(1, 20));

        Assert.Equal(7200, (await service.GetWrappedAsync(2025))!.Time.LongestSessionSeconds);
    }

    [Theory]
    [InlineData(1, true)]
    [InlineData(6, false)]
    public async Task Library_SaysWhatIsUnwatched_OnlyIfTheHistoryCoversTheYear(int firstMonth, bool known)
    {
        var movies = Enumerable.Range(1, 10).Select(i => Local($"AAA-{i:000}", At(firstMonth, 1, 10))).ToList();
        movies[0].IsFavorite = true;
        movies[0].FavoritedAt = At(8, 1);
        await factory.AddRangeAsync([.. movies, Local("OLD-001", At(1, 1, year: 2020)), Play(movies[1], At(firstMonth, 2)), new MovieFileDeletion { Code = "GONE-001", FreedBytes = 5L << 30, DeletedAt = At(9, 1) }, new MovieFileDeletion { Code = "GONE-002", FreedBytes = 3L << 30, DeletedAt = At(9, 1, year: 2024) }]);

        var library = (await service.GetWrappedAsync(2025))!.Library!;

        Assert.Equal((10, known), (library.Added.Count, library.WatchedKnown));
        Assert.Equal(movies[1].Code, Assert.Single(library.Added, a => a.FirstWatched is not null).Code);
        Assert.Equal(known, library.Facts.Any(f => (f.Value, f.Text) == ("9", "not watched yet")));
        Assert.Contains(library.Facts, f => f.Text == "new favorite movie" && f.Added!.Single() == movies[0].Id);
        Assert.Contains(library.Facts, f => (Plain(f.Value), f.Text) == ("5 GB", "freed by deleting and trimming"));
    }

    /// <summary>A deletion doesn't say when its movie was added: before the year, or in it.</summary>
    [Theory]
    [InlineData(2024, true)]
    [InlineData(2025, false)]
    public async Task Library_TellsHowItGrew_UnlessMoviesWereDeletedSince(int deleted, bool known)
    {
        var old = Enumerable.Range(1, 50).Select(i => Local($"OLD-{i:000}", At(1, 1, year: 2020))).ToList();
        await factory.AddRangeAsync([
            .. old, .. Enumerable.Range(1, 10).Select(i => Local($"AAA-{i:000}", At(3, i))), Play(old[0], At(4, 1)),
            new MovieFileDeletion { Code = "GONE-001", FreedBytes = 1, DeletedAt = At(6, 1, year: deleted) }]);

        Assert.Equal(known ? (50, 60) : null, (await service.GetWrappedAsync(2025))!.Library!.Growth);
    }

    /// <summary>One taken out of Javbuddy leaves only a line in the history of deleted movies.</summary>
    [Theory]
    [InlineData(MovieStatus.Got, false)]
    [InlineData(MovieStatus.Missing, true)]
    public async Task Library_DoesntTellHowItGrew_WhenAMovieWasTakenOut(MovieStatus status, bool known)
    {
        var old = Enumerable.Range(1, 50).Select(i => Local($"OLD-{i:000}", At(1, 1, year: 2020))).ToList();
        await factory.AddRangeAsync([
            .. old, .. Enumerable.Range(1, 10).Select(i => Local($"AAA-{i:000}", At(3, i))), Play(old[0], At(4, 1)),
            new DeletedMovie { Code = "GONE-001", NormalizedCode = "GONE-001", CanonicalKey = "GONE-1", PreviousStatus = status, DeletedAt = At(6, 1) }]);

        Assert.Equal(known, (await service.GetWrappedAsync(2025))!.Library!.Growth is not null);
    }

    /// <summary>In January the recap of the year before is the one pointed out.</summary>
    [Fact]
    public async Task Library_KnowsWhatWasWatchedSince()
    {
        var movies = Enumerable.Range(1, 10).Select(i => Local($"AAA-{i:000}", At(12, 1, 10, year: 2024))).ToList();
        await factory.AddRangeAsync([.. movies, Play(movies[0], At(1, 2, year: 2024)), Play(movies[1], At(1, 5)), Play(movies[1], At(1, 9))]);

        var library = (await service.GetWrappedAsync(2024))!.Library!;

        Assert.Equal(At(1, 5), library.Added.Single(a => a.Code == "AAA-002").FirstWatched);
        Assert.Contains(library.Facts, f => (f.Value, f.Text) == ("8", "not watched yet"));
    }

    [Fact]
    public async Task Library_NeedsTenNewMovies()
    {
        var movies = Enumerable.Range(1, 9).Select(i => Local($"AAA-{i:000}", At(1, 1))).ToList();
        await factory.AddRangeAsync([.. movies, Play(movies[0], At(1, 2))]);

        Assert.Null((await service.GetWrappedAsync(2025))!.Library);
    }

    [Fact]
    public async Task Discoveries_TellTheMovieThatWaited_AndTheOnePlayedRightAway()
    {
        var actors = Enumerable.Range(1, 4).Select(i => new Actor { FirstName = $"New{i}" }).ToList();
        var (waited, fast) = (Local("WAIT-001", At(11, 1, year: 2024)), Local("FAST-001", At(3, 1)));
        await factory.AddRangeAsync([.. actors, waited, fast]);
        await factory.AddRangeAsync([.. actors.Select(a => new MovieActor { MovieId = waited.Id, ActorId = a.Id })]);
        await factory.AddAsync(new TorrentDownload { MovieId = fast.Id, MovieCode = fast.Code, GrabbedAt = At(3, 1, 18) });
        // Only a better version of one that was there.
        var upgraded = Local("BETTER-001", At(2, 1));
        await factory.AddRangeAsync(upgraded, Play(upgraded, At(4, 1)));
        await factory.AddAsync(new TorrentDownload { MovieId = upgraded.Id, MovieCode = upgraded.Code, GrabbedAt = At(4, 1, 19) });
        // Taken over: when it was grabbed isn't known.
        var takenOver = Local("TAKEN-001", At(5, 1));
        await factory.AddRangeAsync(takenOver, Play(takenOver, At(5, 1)));
        await factory.AddAsync(new TorrentDownload { MovieId = takenOver.Id, MovieCode = takenOver.Code, GrabbedAt = At(5, 1, 19), AddedOutsideJavbuddy = true });
        static MoviePlayback Of(Movie movie, DateTime at) => new() { MovieId = movie.Id, MovieCode = movie.Code, MovieSeconds = 7200, StartedAt = at, SecondsPlayed = 3600 };
        await factory.AddRangeAsync(Play(Local("OLD-001"), At(6, 1, year: 2024)), Of(waited, At(6, 1)), Of(fast, At(3, 1)));

        var found = (await service.GetWrappedAsync(2025))!.Discoveries!;

        Assert.Equal(4, found.Count);
        Assert.Equal(["WAIT-001 spent 7 months on the shelf", "FAST-001, played 2 h 00 after the grab"], found.Movies.Select(m => Plain(m.Text)));
    }
}
