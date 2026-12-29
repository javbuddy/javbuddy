using Javbuddy.Data;
using Javbuddy.Models;
using Javbuddy.Services.Scenes;
using Javbuddy.Tests.TestSupport;
using Microsoft.EntityFrameworkCore;

namespace Javbuddy.Tests.Services.Scenes;

/// <summary>A page of the wall must not cost more the more clips there are: for the date sorts the
/// database walks the movies by an index and stops after the page, instead of sorting every clip of the library. Checked on
/// each provider's query plans.</summary>
public sealed class SceneWallQueryPlanTests : IDisposable
{
    private const string ReleaseDateIndex = "IX_Movies_MetaReleaseDate_Id";
    private const string DateAddedIndex = "IX_Movies_DateAdded_Id";

    private readonly SqliteSelectRecorder recorder = new();
    private readonly TestDbContextFactory factory;

    public SceneWallQueryPlanTests() => factory = new TestDbContextFactory(recorder);

    public void Dispose() => factory.Dispose();

    [SqliteTheory]
    [InlineData(SceneWallSort.ReleaseDate, ReleaseDateIndex)]
    [InlineData(SceneWallSort.DateAdded, DateAddedIndex)]
    public async Task DateSorts_OnSqlite_WalkTheMoviesByDate_WithoutAnySort(SceneWallSort sort, string index)
    {
        await using var db = await factory.CreateDbContextAsync();
        await SeedAsync(db);

        foreach (var (sql, parameters) in await WindowQueriesAsync(sort))
        {
            var plan = await SqliteSelectRecorder.PlanAsync(db, sql, parameters);
            Assert.Contains(plan, step => step.StartsWith("SCAN", StringComparison.Ordinal) && step.EndsWith(index, StringComparison.Ordinal));
            Assert.DoesNotContain(plan, step => step.StartsWith("USE TEMP", StringComparison.Ordinal));
        }
    }

    [PostgresTheory]
    [InlineData(SceneWallSort.ReleaseDate, ReleaseDateIndex)]
    [InlineData(SceneWallSort.DateAdded, DateAddedIndex)]
    public async Task DateSorts_OnPostgres_WalkTheMoviesByDate(SceneWallSort sort, string index)
    {
        await using var db = await factory.CreateDbContextAsync();
        await SeedAsync(db);

        foreach (var (sql, parameters) in await WindowQueriesAsync(sort))
        {
            AssertPostgresWalks(await PostgresPlanAsync(db, sql, parameters), index);
        }
    }

    // Oldest first is no sort of the walls, but the Movies grid, the Missing page and the statistics have it.
    [Theory]
    [InlineData(ReleaseDateIndex, true)]
    [InlineData(ReleaseDateIndex, false)]
    [InlineData(DateAddedIndex, true)]
    [InlineData(DateAddedIndex, false)]
    public async Task DateOrder_WalksTheIndex_InBothDirections(string index, bool descending)
    {
        await using var db = await factory.CreateDbContextAsync();
        await SeedAsync(db);
        recorder.Selects.Clear();

        var ordered = (index == DateAddedIndex, descending) switch
        {
            (true, true) => db.Movies.OrderByDescending(m => EF.Property<DateTime>(m, Movie.DateAddedColumn)),
            (true, false) => db.Movies.OrderBy(m => EF.Property<DateTime>(m, Movie.DateAddedColumn)),
            (false, true) => db.Movies.OrderByDescending(m => m.MetaReleaseDate),
            (false, false) => db.Movies.OrderBy(m => m.MetaReleaseDate),
        };
        await ordered.ThenBy(m => m.Id).Select(m => m.Id).Take(60).ToListAsync();

        var (sql, parameters) = Assert.Single(recorder.Selects);
        if (db.Database.IsNpgsql())
        {
            AssertPostgresWalks(await PostgresPlanAsync(db, sql, parameters), index);
            return;
        }
        var plan = await SqliteSelectRecorder.PlanAsync(db, sql, parameters);
        Assert.Contains(plan, step => step.EndsWith(index, StringComparison.Ordinal));
        // Backward, the index has the ids of a date in reverse, so those are sorted, but only those.
        Assert.Equal(descending ? [] : ["USE TEMP B-TREE FOR LAST TERM OF ORDER BY"], plan.Where(step => step.StartsWith("USE TEMP", StringComparison.Ordinal)));
    }

    /// <summary>The queries that pick the first page of scenes, highlights and apexes.</summary>
    private async Task<List<(string Sql, List<(string Name, object? Value)> Parameters)>> WindowQueriesAsync(SceneWallSort sort)
    {
        recorder.Selects.Clear();
        await TestServices.SceneWallQueryService(factory, TestServices.MovieSceneService(factory)).GetFirstPagesAsync(new SceneWallFilter(), sort, randomSeed: 1, take: 60);
        var windows = recorder.Selects.Where(s => s.Sql.Contains("ORDER BY", StringComparison.Ordinal)
            && s.Sql.Contains("LIMIT", StringComparison.Ordinal) && s.Sql.Contains("\"Movies\"", StringComparison.Ordinal)).ToList();
        Assert.Equal(3, windows.Count);
        return windows;
    }

    // An incremental sort only sorts the rows of one date; a plain one sorts them all.
    private static void AssertPostgresWalks(List<string> plan, string index)
    {
        var text = string.Join('\n', plan);
        Assert.True(plan.Any(step => step.Contains($"using \"{index}\"", StringComparison.Ordinal)), text);
        Assert.DoesNotContain(plan, step => step.TrimStart(' ', '-', '>') == "Sort");
    }

    private static async Task<List<string>> PostgresPlanAsync(AppDbContext db, string sql, List<(string Name, object? Value)> parameters)
    {
        await db.Database.OpenConnectionAsync();
        var connection = db.Database.GetDbConnection();
        await using var explain = connection.CreateCommand();
        // The test's few rows are read faster whole, so that choice is taken away: can the index serve the order?
        explain.CommandText = "SET enable_seqscan = off; SET enable_bitmapscan = off";
        await explain.ExecuteNonQueryAsync();
        explain.CommandText = "EXPLAIN (COSTS OFF) " + sql;
        foreach (var (name, value) in parameters)
        {
            var parameter = explain.CreateParameter();
            (parameter.ParameterName, parameter.Value) = (name, value);
            explain.Parameters.Add(parameter);
        }
        var plan = new List<string>();
        await using var reader = await explain.ExecuteReaderAsync();
        while (await reader.ReadAsync()) plan.Add(reader.GetString(0));
        return plan;
    }

    private static async Task SeedAsync(AppDbContext db)
    {
        List<Movie> movies = [.. Enumerable.Range(1, 100).Select(i => new Movie { Code = $"TEST-{i:000}", MetaReleaseDate = i % 10 == 0 ? null : new DateTime(2024, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddDays(i / 2) })];
        db.Movies.AddRange(movies);
        await db.SaveChangesAsync();
        foreach (var movie in movies)
        {
            for (var start = 0; start < 400; start += 100)
            {
                db.Scenes.Add(new Scene { MovieId = movie.Id, StartSeconds = start });
                db.MovieHighlights.Add(new MovieHighlight { MovieId = movie.Id, StartSeconds = start, EndSeconds = start + 10 });
                db.MovieApexes.Add(new MovieApex { MovieId = movie.Id, Seconds = start });
            }
        }
        await db.SaveChangesAsync();
        // The statistics the maintenance task keeps: without any, SQLite doesn't know a movie has only a few clips.
        await (db.Database.IsNpgsql()
            ? PostgresMaintenance.VacuumAnalyzeAsync(db.Database, CancellationToken.None)
            : SqliteMaintenance.OptimizeAsync(db.Database, CancellationToken.None));
    }
}
