using System.Data.Common;
using Javbuddy.Data;
using Javbuddy.Models;
using Javbuddy.Services.Scenes;
using Javbuddy.Tests.TestSupport;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace Javbuddy.Tests.Services.Scenes;

/// <summary>Loading a few movies' clips must cost the same in a large library as in a small one: SQLite finds every row
/// through an index, and never reads a whole table or builds a join for all of it. Checked on SQLite's query plans.</summary>
public sealed class ClipQueryPlanTests : IDisposable
{
    private readonly SelectRecorder recorder = new();
    private readonly TestDbContextFactory factory;

    // SQLite also when the tests run on Postgres: the plans are SQLite's.
    public ClipQueryPlanTests() => factory = TestDbContextFactory.ForComponents(recorder);

    public void Dispose() => factory.Dispose();

    [Fact]
    public async Task EffectiveActorsAndTags_ReadNoWholeTable()
    {
        var movieIds = await SeedAsync();

        await using var db = await factory.CreateDbContextAsync();
        recorder.Selects.Clear();
        var loaded = await ClipAssignments.LoadEffectiveActorsAndTagsAsync(db, movieIds, default);

        Assert.All(movieIds, id => Assert.NotEmpty(loaded[id].Actors.Scenes));
        await AssertNoWholeTableReadAsync(db, "SceneActors", "HighlightActors", "ApexActors");
    }

    [Fact]
    public async Task MovieClips_ReadNoWholeTable()
    {
        var movieId = (await SeedAsync())[0];
        var clips = new MovieClipService(factory, TestServices.MovieSceneService(factory), TestServices.MovieHighlightService(factory), TestServices.MovieApexService(factory));

        recorder.Selects.Clear();
        var loaded = await clips.GetClipsAsync(movieId);

        Assert.Single(Assert.Single(loaded.Scenes).Actors);
        await using var db = await factory.CreateDbContextAsync();
        await AssertNoWholeTableReadAsync(db, "SceneActors", "HighlightActors", "ApexActors", "SceneTags", "HighlightTags", "ApexTags");
    }

    private async Task AssertNoWholeTableReadAsync(AppDbContext db, params string[] expectedTables)
    {
        var selects = recorder.Selects.ToList();
        Assert.All(expectedTables, table => Assert.Contains(selects, s => s.Sql.Contains($"\"{table}\"", StringComparison.Ordinal)));

        var connection = (SqliteConnection)db.Database.GetDbConnection();
        foreach (var (sql, parameters) in selects)
        {
            await using var explain = connection.CreateCommand();
            explain.CommandText = "EXPLAIN QUERY PLAN " + sql;
            foreach (var (name, value) in parameters) explain.Parameters.AddWithValue(name, value);
            var plan = new List<string>();
            await using (var reader = await explain.ExecuteReaderAsync())
            {
                while (await reader.ReadAsync()) plan.Add(reader.GetString(3));
            }
            // A "virtual table" is json_each over the ids asked for. An automatic index is built from the whole table for one query.
            var wholeTables = plan.Where(step => step.StartsWith("MATERIALIZE", StringComparison.Ordinal)
                || step.Contains(" AUTOMATIC ", StringComparison.Ordinal)
                || (step.StartsWith("SCAN", StringComparison.Ordinal) && !step.Contains("VIRTUAL TABLE", StringComparison.Ordinal)));
            Assert.True(!wholeTables.Any(), $"SQLite reads a whole table:\n{string.Join('\n', plan)}\n\n{sql}");
        }
    }

    /// <summary>Two movies with a cast of two, and a scene, highlight and apex that each have one of them and a tag.</summary>
    private async Task<List<int>> SeedAsync()
    {
        await using var db = await factory.CreateDbContextAsync();
        var tag = new Tag { Name = "Drama" };
        Actor[] cast = [new() { FirstName = "Yua" }, new() { FirstName = "Rin" }];
        Movie[] movies = [.. new[] { "SEED-001", "SEED-002" }.Select(code => new Movie
        {
            Code = code,
            MovieActors = { new MovieActor { Actor = cast[0] }, new MovieActor { Actor = cast[1] } },
        })];
        db.Tags.Add(tag);
        db.Movies.AddRange(movies);
        await db.SaveChangesAsync();
        foreach (var movie in movies)
        {
            var (movieId, actorId) = (movie.Id, cast[0].Id);
            db.Scenes.Add(new Scene
            {
                MovieId = movieId,
                StartSeconds = 0,
                SceneActors = { new SceneActor { MovieId = movieId, ActorId = actorId } },
                SceneTags = { new SceneTag { TagId = tag.Id } },
            });
            db.MovieHighlights.Add(new MovieHighlight
            {
                MovieId = movieId,
                StartSeconds = 0,
                EndSeconds = 10,
                HighlightActors = { new HighlightActor { MovieId = movieId, ActorId = actorId } },
                HighlightTags = { new HighlightTag { TagId = tag.Id } },
            });
            db.MovieApexes.Add(new MovieApex
            {
                MovieId = movieId,
                Seconds = 10,
                ApexActors = { new ApexActor { MovieId = movieId, ActorId = actorId } },
                ApexTags = { new ApexTag { TagId = tag.Id } },
            });
        }
        await db.SaveChangesAsync();
        return [.. movies.Select(m => m.Id)];
    }

    private sealed class SelectRecorder : DbCommandInterceptor
    {
        public List<(string Sql, List<(string Name, object? Value)> Parameters)> Selects { get; } = [];

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            if (command.CommandText.StartsWith("SELECT", StringComparison.Ordinal))
            {
                Selects.Add((command.CommandText, [.. command.Parameters.Cast<DbParameter>().Select(p => (p.ParameterName, p.Value))]));
            }
            return ValueTask.FromResult(result);
        }
    }
}
