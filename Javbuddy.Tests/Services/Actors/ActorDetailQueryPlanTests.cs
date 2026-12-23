using Javbuddy.Models;
using Javbuddy.Tests.TestSupport;

namespace Javbuddy.Tests.Services.Actors;

/// <summary>An actor's page must not get slower as the rest of the library grows: SQLite finds their movies through the
/// cast links' actor index instead of checking every movie.</summary>
public sealed class ActorDetailQueryPlanTests : IDisposable
{
    private readonly SqliteSelectRecorder recorder = new();
    private readonly TestDbContextFactory factory;

    // SQLite also when the tests run on Postgres: the plans are SQLite's.
    public ActorDetailQueryPlanTests() => factory = TestDbContextFactory.ForComponents(recorder);

    public void Dispose() => factory.Dispose();

    [Fact]
    public async Task Window_ReadsNoWholeTable()
    {
        await using var db = await factory.CreateDbContextAsync();
        var actor = new Actor { FirstName = "Yua" };
        db.Movies.Add(new Movie { Code = "PLAN-001", MovieActors = { new MovieActor { Actor = actor } } });
        db.Movies.Add(new Movie { Code = "PLAN-002" });
        await db.SaveChangesAsync();
        recorder.Selects.Clear();

        var window = await TestServices.ActorDetailQueryService(factory).GetWindowAsync(actor.Id, 0, 60);

        Assert.Equal(["PLAN-001"], window.Movies.Select(m => m.Code));
        await recorder.AssertNoWholeTableReadAsync(db, "Movies", "MovieActors");
    }
}
