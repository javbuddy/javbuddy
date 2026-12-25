using Javbuddy.Data;
using Javbuddy.Models;
using Javbuddy.Tests.TestSupport;

namespace Javbuddy.Tests.Services.Actors;

/// <summary>An actor's page must not get slower as the rest of the library grows: SQLite finds their movies through the
/// cast links' actor index instead of checking every movie.</summary>
public sealed class ActorDetailQueryPlanTests : IDisposable
{
    private readonly SqliteSelectRecorder recorder = new();
    private readonly TestDbContextFactory factory;

    // Always SQLite: the plans are SQLite's, so the tests are skipped when the suite runs on Postgres.
    public ActorDetailQueryPlanTests() => factory = TestDbContextFactory.ForComponents(recorder);

    public void Dispose() => factory.Dispose();

    [SqliteFact]
    public async Task Window_ReadsNoWholeTable()
    {
        await using var db = await factory.CreateDbContextAsync();
        var actorId = await SeedAsync(db);

        var window = await TestServices.ActorDetailQueryService(factory).GetWindowAsync(actorId, 0, 60);

        Assert.Equal(["PLAN-001"], window.Movies.Select(m => m.Code));
        await recorder.AssertNoWholeTableReadAsync(db, "Movies", "MovieActors");
    }

    [SqliteFact]
    public async Task WholeFilmography_ReadsNoWholeTable()
    {
        await using var db = await factory.CreateDbContextAsync();
        var actorId = await SeedAsync(db);

        var movies = await TestServices.ActorDetailQueryService(factory).GetMoviesAsync(actorId);

        Assert.Equal(["PLAN-001"], movies.Select(m => m.Code));
        await recorder.AssertNoWholeTableReadAsync(db, "Movies", "MovieActors", "MovieTags", "Scenes");
    }

    /// <summary>A movie of the actor's and one that isn't. Returns the actor's id.</summary>
    private async Task<int> SeedAsync(AppDbContext db)
    {
        var actor = new Actor { FirstName = "Yua" };
        db.Movies.Add(new Movie { Code = "PLAN-001", MovieActors = { new MovieActor { Actor = actor } } });
        db.Movies.Add(new Movie { Code = "PLAN-002" });
        await db.SaveChangesAsync();
        recorder.Selects.Clear();
        return actor.Id;
    }
}
