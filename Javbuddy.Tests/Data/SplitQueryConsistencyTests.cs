using System.Data.Common;
using Javbuddy.Data;
using Javbuddy.Models;
using Javbuddy.Services.Actors;
using Javbuddy.Services.Images;
using Javbuddy.Services.Scenes;
using Javbuddy.Services.Trickplay;
using Javbuddy.Tests.TestSupport;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using NSubstitute;

namespace Javbuddy.Tests.Data;

/// <summary>A split query reads its rows and each of their collections in separate statements. On Postgres a write that lands
/// between two of them makes EF Core throw a DbQueryConcurrencyException, unless the query runs as one statement
/// (AsSingleQuery) or in one snapshot (<see cref="ReadSnapshot"/>). Each test writes just before every read of a child table.</summary>
public sealed class SplitQueryConsistencyTests : IDisposable
{
    private readonly WriteBeforeRead between = new();
    private readonly TestDbContextFactory factory;

    public SplitQueryConsistencyTests() => factory = new TestDbContextFactory(between);

    public void Dispose() => factory.Dispose();

    [PostgresFact]
    public async Task ActorMovies_WhileAMovieIsAdded()
    {
        var (movieId, actorId, tagId) = await SeedAsync();
        between.Arm("MovieTags", () => WriteAsync(db => db.Movies.Add(new Movie
        {
            Code = NextCode(),
            CreatedAt = DateTime.UtcNow.AddDays(1),
            MovieActors = { new MovieActor { ActorId = actorId } },
            MovieTags = { new MovieTag { TagId = tagId } },
            Scenes = { new Scene { StartSeconds = 1 } },
        })));

        var movies = await new ActorDetailQueryService(factory).GetMoviesAsync(actorId);

        between.AssertRan();
        var movie = Assert.Single(movies, m => m.Id == movieId);
        Assert.Single(movie.MovieTags);
        Assert.Single(movie.Scenes);
    }

    [PostgresFact]
    public async Task Scenes_WhileOneIsAdded()
    {
        var (movieId, actorId, tagId) = await SeedAsync();
        between.Arm("SceneActors", () => WriteAsync(db => db.Scenes.Add(new Scene
        {
            MovieId = movieId,
            StartSeconds = 100,
            SceneActors = { new SceneActor { MovieId = movieId, ActorId = actorId } },
            SceneTags = { new SceneTag { TagId = tagId } },
        })));

        var scenes = await new MovieSceneService(factory).GetScenesAsync(movieId);

        between.AssertRan();
        Assert.All(scenes, s => { Assert.Single(s.Actors); Assert.Single(s.Tags); });
    }

    [PostgresFact]
    public async Task Highlights_WhileOneIsAdded()
    {
        var (movieId, actorId, tagId) = await SeedAsync();
        between.Arm("HighlightActors", () => WriteAsync(db => db.MovieHighlights.Add(new MovieHighlight
        {
            MovieId = movieId,
            StartSeconds = 100,
            EndSeconds = 110,
            HighlightActors = { new HighlightActor { MovieId = movieId, ActorId = actorId } },
            HighlightTags = { new HighlightTag { TagId = tagId } },
        })));

        var highlights = await new MovieHighlightService(factory).GetHighlightsAsync(movieId);

        between.AssertRan();
        Assert.All(highlights, h => { Assert.Single(h.Actors); Assert.Single(h.Tags); });
    }

    [PostgresFact]
    public async Task Apexes_WhileOneIsAdded()
    {
        var (movieId, actorId, tagId) = await SeedAsync();
        between.Arm("ApexActors", () => WriteAsync(db => db.MovieApexes.Add(new MovieApex
        {
            MovieId = movieId,
            Seconds = 5,
            ApexActors = { new ApexActor { MovieId = movieId, ActorId = actorId } },
            ApexTags = { new ApexTag { TagId = tagId } },
        })));

        var apexes = await new MovieApexService(factory).GetApexesAsync(movieId);

        between.AssertRan();
        Assert.All(apexes, a => { Assert.Single(a.Actors); Assert.Single(a.Tags); });
    }

    [PostgresFact]
    public async Task ActorByAlias_WhileTheMatchIsDeleted()
    {
        int first;
        await using (var db = await factory.CreateDbContextAsync())
        {
            Actor[] actors = [.. new[] { "Aoi", "Rin" }.Select(name => new Actor
            {
                FirstName = name,
                Aliases = { new ActorAlias { Name = "Shared" } },
                CupSizePeriods = { new ActorCupSizePeriod { CupSize = "D" } },
            })];
            db.Actors.AddRange(actors);
            await db.SaveChangesAsync();
            first = actors.Min(a => a.Id);
        }
        between.Arm("ActorCupSizePeriods", async () =>
        {
            await using var db = await factory.CreateDbContextAsync();
            await db.Actors.Where(a => a.Id == first).ExecuteDeleteAsync();
        });

        var actor = await new ActorService(factory).GetByRouteNameAsync("Shared");

        between.AssertRan();
        Assert.NotNull(actor);
        Assert.Single(actor.Aliases);
        Assert.Single(actor.CupSizePeriods);
    }

    [PostgresFact]
    public async Task TrickplayFiles_WhileAMovieIsAdded()
    {
        var (movieId, _, _) = await SeedAsync();
        between.Arm("MovieFiles", () => WriteAsync(db => db.Movies.Add(new Movie
        {
            Code = NextCode(),
            LocalFileSizeBytes = 1,
            MovieFiles = { new MovieFile { FileName = "added.mp4", IsPrimary = true } },
        })));

        await using var db = await factory.CreateDbContextAsync();
        var files = await TrickplayMainFiles.LoadAllWithLocalVideoAsync(db);

        between.AssertRan();
        Assert.Equal("seed.mp4", Assert.Single(files, f => f.MovieId == movieId).FileName);
    }

    [PostgresFact]
    public async Task ActorDiscovery_WhileAnActorIsAdded()
    {
        await SeedAsync();
        var library = Substitute.For<ITestLocalLibrary>();
        library.GetMovieActorsAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns([]);
        between.Arm("ActorAliases", () => WriteAsync(db => db.Actors.Add(NewActor())));

        await new ActorDiscoveryService(factory, library, library, Substitute.For<IActorImageCacheService>()).ScanFromMoviesAsync();

        between.AssertRan();
    }

    private int added;

    private string NextCode() => $"ADD-{++added:000}";

    private Actor NewActor() => new() { FirstName = $"Added{++added}", Aliases = { new ActorAlias { Name = $"Alias{added}" } } };

    private async Task WriteAsync(Action<AppDbContext> write)
    {
        await using var db = await factory.CreateDbContextAsync();
        write(db);
        await db.SaveChangesAsync();
    }

    /// <summary>One movie with a file, a cast member, a tag, and a scene, highlight and apex that carry both.</summary>
    private async Task<(int MovieId, int ActorId, int TagId)> SeedAsync()
    {
        await using var db = await factory.CreateDbContextAsync();
        var actor = new Actor { FirstName = "Yua", Aliases = { new ActorAlias { Name = "Yuu" } } };
        var tag = new Tag { Name = "Drama" };
        var movie = new Movie
        {
            Code = "SEED-001",
            LocalFileSizeBytes = 1,
            MovieFiles = { new MovieFile { FileName = "seed.mp4", IsPrimary = true } },
            MovieActors = { new MovieActor { Actor = actor } },
            MovieTags = { new MovieTag { Tag = tag } },
        };
        db.Movies.Add(movie);
        await db.SaveChangesAsync();
        db.Scenes.Add(new Scene
        {
            MovieId = movie.Id,
            StartSeconds = 0,
            SceneActors = { new SceneActor { MovieId = movie.Id, ActorId = actor.Id } },
            SceneTags = { new SceneTag { TagId = tag.Id } },
        });
        db.MovieHighlights.Add(new MovieHighlight
        {
            MovieId = movie.Id,
            StartSeconds = 0,
            EndSeconds = 10,
            HighlightActors = { new HighlightActor { MovieId = movie.Id, ActorId = actor.Id } },
            HighlightTags = { new HighlightTag { TagId = tag.Id } },
        });
        db.MovieApexes.Add(new MovieApex
        {
            MovieId = movie.Id,
            Seconds = 10,
            ApexActors = { new ApexActor { MovieId = movie.Id, ActorId = actor.Id } },
            ApexTags = { new ApexTag { TagId = tag.Id } },
        });
        await db.SaveChangesAsync();
        return (movie.Id, actor.Id, tag.Id);
    }

    /// <summary>Runs a write on another connection before every SELECT that reads <c>table</c>.</summary>
    private sealed class WriteBeforeRead : DbCommandInterceptor
    {
        private string? table;
        private Func<Task>? write;
        private bool writing;
        private int runs;

        public void Arm(string childTable, Func<Task> action) => (table, write) = ($"\"{childTable}\"", action);

        public void AssertRan() => Assert.True(runs > 0, $"Nothing read {table}, so nothing was tested.");

        public override async ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            if (write is not null && !writing && command.CommandText.StartsWith("SELECT", StringComparison.Ordinal)
                && command.CommandText.Contains(table!, StringComparison.Ordinal))
            {
                writing = true;
                try { await write(); }
                finally { writing = false; }
                runs++;
            }
            return result;
        }
    }
}
