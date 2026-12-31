using Javbuddy.Models;
using Javbuddy.Services.Prowlarr;
using Javbuddy.Tests.TestSupport;
using Microsoft.EntityFrameworkCore;

namespace Javbuddy.Tests.Services.Prowlarr;

public class WantedReleaseServiceTests
{
    private static ReleaseResourceDto Release(string title, int seeders = 5) => new() { Title = title, Seeders = seeders };

    private static async Task<MovieReleaseCheck?> CheckAsync(TestDbContextFactory factory, int movieId)
    {
        await using var db = await factory.CreateDbContextAsync();
        return await db.MovieReleaseChecks.AsNoTracking().SingleOrDefaultAsync(c => c.MovieId == movieId);
    }

    private static TorrentDownload Download(Movie movie, TorrentDownloadStatus status = TorrentDownloadStatus.Downloading) =>
        new() { MovieId = movie.Id, MovieCode = movie.Code, Status = status };

    [Fact]
    public async Task RecordSearch_KeepsWhatWasFound_NewUntilSeen()
    {
        using var factory = new TestDbContextFactory();
        var movie = new Movie { Code = "ABC-123" };
        factory.Add(movie);
        var notifier = TestServices.WantedReleaseNotifier();
        var raised = 0;
        notifier.Changed += () => raised++;
        var service = TestServices.WantedReleaseService(factory, notifier: notifier);

        await service.RecordSearchAsync("abc-123", [Release("ABC-123", 3), Release("ABC-123 4K", 40), Release("ABC-999", 99)]);

        var state = await service.GetAvailableAsync(movie.Id);
        Assert.Equal((2, 40, true), (state!.ReleaseCount, state.BestSeeders, state.IsNew));
        Assert.Equal((1, 1), (await service.CountNewAsync(), raised));

        await service.MarkSeenAsync(movie.Id);

        Assert.Equal((0, 2), (await service.CountNewAsync(), raised));
        Assert.False((await service.GetAvailableAsync(movie.Id))!.IsNew);
    }

    [Fact]
    public async Task RecordSearch_ARelease_ThatGoesAndComesBack_IsNotNewAgain()
    {
        using var factory = new TestDbContextFactory();
        var movie = new Movie { Code = "ABC-123" };
        factory.Add(movie);
        var service = TestServices.WantedReleaseService(factory);
        await service.RecordSearchAsync("ABC-123", [Release("ABC-123")]);
        await service.MarkSeenAsync(movie.Id);

        await service.RecordSearchAsync("ABC-123", []);
        Assert.Null(await service.GetAvailableAsync(movie.Id));
        Assert.NotNull((await CheckAsync(factory, movie.Id))!.NothingFoundSince);

        await service.RecordSearchAsync("ABC-123", [Release("ABC-123")]);
        Assert.False((await service.GetAvailableAsync(movie.Id))!.IsNew);
        Assert.Null((await CheckAsync(factory, movie.Id))!.NothingFoundSince);
    }

    [Fact]
    public async Task OnlyReleasesOfTheChosenIndexersWithEnoughSeedersCount_WhoeverSearched()
    {
        using var factory = new TestDbContextFactory();
        var (searched, newest) = (new Movie { Code = "ABC-123" }, new Movie { Code = "NEW-001" });
        factory.AddRange(searched, newest);
        var service = TestServices.WantedReleaseService(factory,
            options: TestServices.WantedReleaseOptionsCache(factory, settings: [("MinimumSeeders", "3"), ("SearchIndexers", "Alpha")]));
        static ReleaseResourceDto At(string title, string indexer, int seeders) => new() { Title = title, Indexer = indexer, Seeders = seeders };

        await service.RecordSearchAsync("ABC-123", [At("ABC-123", "alpha", 3), At("ABC-123", "Alpha", 2), At("ABC-123", "Beta", 50)]);
        await service.RecordNewestAsync([At("NEW-001", "Beta", 50), At("NEW-001", "Alpha", 2)]);

        Assert.Equal((1, 3), ((await CheckAsync(factory, searched.Id))!.ReleaseCount, (await CheckAsync(factory, searched.Id))!.BestSeeders));
        Assert.Null(await CheckAsync(factory, newest.Id));
    }

    [Fact]
    public async Task CountSearchAll_CountsTheMoviesItWouldSearch()
    {
        using var factory = new TestDbContextFactory();
        factory.AddRange(new Movie { Code = "AAA-001" }, new Movie { Code = "AAA-002" }, new Movie { Code = "FUT-001", MetaReleaseDate = new DateTime(2999, 1, 1) });

        Assert.Equal(2, await TestServices.WantedReleaseService(factory).CountSearchAllAsync());
        Assert.Null(await TestServices.WantedReleaseService(factory, enabled: false).CountSearchAllAsync());
    }

    [Fact]
    public async Task RecordSearch_IgnoresACodeThatIsNotWanted()
    {
        using var factory = new TestDbContextFactory();
        var got = new Movie { Code = "GOT-001", Status = MovieStatus.Got };
        factory.Add(got);
        var service = TestServices.WantedReleaseService(factory);

        await service.RecordSearchAsync("GOT-001", [Release("GOT-001")]);
        await service.RecordSearchAsync("UNK-001", [Release("UNK-001")]);

        Assert.Null(await CheckAsync(factory, got.Id));
    }

    [Fact]
    public async Task RecordNewest_FindsTheWantedMoviesInTheList_AndLeavesTheOthersAlone()
    {
        using var factory = new TestDbContextFactory();
        var movies = new[]
        {
            new Movie { Code = "NEW-001", MetaReleaseDate = new DateTime(2999, 1, 1) },
            new Movie { Code = "HAS-001" },
            new Movie { Code = "NOT-001" },
            new Movie { Code = "GOT-001", Status = MovieStatus.Got },
            new Movie { Code = "DWN-001" },
        };
        factory.AddRange(movies);
        factory.Add(Download(movies[4]));
        var service = TestServices.WantedReleaseService(factory);
        await service.RecordSearchAsync("HAS-001", [Release("HAS-001"), Release("HAS-001 4K")]);

        var found = await service.RecordNewestAsync([Release("NEW-001"), Release("HAS-001"), Release("GOT-001"), Release("DWN-001")]);

        Assert.Equal(1, found);
        Assert.Equal(1, (await service.GetAvailableAsync(movies[0].Id))!.ReleaseCount);
        Assert.Null((await CheckAsync(factory, movies[0].Id))!.LastSearchedAt);
        Assert.Equal(2, (await service.GetAvailableAsync(movies[1].Id))!.ReleaseCount);
        foreach (var other in movies[2..]) Assert.Null(await CheckAsync(factory, other.Id));
    }

    [Fact]
    public async Task AMatch_DisappearsOnceTheMovieIsDownloadingOrGot()
    {
        using var factory = new TestDbContextFactory();
        var movies = new[] { new Movie { Code = "AAA-001" }, new Movie { Code = "AAA-002" }, new Movie { Code = "AAA-003" }, new Movie { Code = "AAA-004" } };
        factory.AddRange(movies);
        var service = TestServices.WantedReleaseService(factory);
        foreach (var movie in movies[..3]) await service.RecordSearchAsync(movie.Code, [Release(movie.Code)]);
        factory.Add(Download(movies[0]));
        await using (var db = await factory.CreateDbContextAsync())
        {
            (await db.Movies.SingleAsync(m => m.Code == "AAA-002")).Status = MovieStatus.Got;
            await db.SaveChangesAsync();
        }

        Assert.Null(await service.GetAvailableAsync(movies[0].Id));
        Assert.Null(await service.GetAvailableAsync(movies[1].Id));
        Assert.NotNull(await service.GetAvailableAsync(movies[2].Id));
        Assert.Equal(1, await service.CountNewAsync());
        var overview = (await service.GetOverviewAsync([.. movies.Select(m => m.Id)]))!;
        Assert.Equal((3, 1), (overview.WantedCount, overview.AvailableCount));
        Assert.True(overview.States[movies[0].Id].Downloading);
        Assert.False(overview.States.ContainsKey(movies[3].Id));

        var page = await TestServices.MovieGridQueryService(factory).GetMissingPageAsync(true, 0, 10, availableOnly: true);
        Assert.Equal(["AAA-003"], page.Movies.Select(m => m.Code));
        Assert.Equal(1, page.TotalCount);
    }

    [Fact]
    public async Task WhileOff_NothingIsStoredOrShown()
    {
        using var factory = new TestDbContextFactory();
        var movie = new Movie { Code = "ABC-123" };
        factory.Add(movie);
        await TestServices.WantedReleaseService(factory).RecordSearchAsync("ABC-123", [Release("ABC-123")]);
        var off = TestServices.WantedReleaseService(factory, enabled: false);

        Assert.False(await off.IsEnabledAsync());
        Assert.Equal(0, await off.CountNewAsync());
        Assert.Null(await off.GetAvailableAsync(movie.Id));
        Assert.Null(await off.GetOverviewAsync([movie.Id]));
        Assert.Equal(0, await off.RecordNewestAsync([Release("ABC-123")]));
        await off.RecordSearchAsync("ABC-123", []);
        Assert.Equal(1, (await CheckAsync(factory, movie.Id))!.ReleaseCount);
    }

    [Fact]
    public async Task DeletingTheMovie_DeletesWhatWasFound()
    {
        using var factory = new TestDbContextFactory();
        var movie = new Movie { Code = "ABC-123" };
        factory.Add(movie);
        await TestServices.WantedReleaseService(factory).RecordSearchAsync("ABC-123", [Release("ABC-123")]);

        await using (var db = await factory.CreateDbContextAsync()) await db.Movies.Where(m => m.Id == movie.Id).ExecuteDeleteAsync();

        Assert.Null(await CheckAsync(factory, movie.Id));
    }
}
