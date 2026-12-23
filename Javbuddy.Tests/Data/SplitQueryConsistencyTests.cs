using System.Data.Common;
using Javbuddy.Data;
using Javbuddy.Models;
using Javbuddy.Services.Actors;
using Javbuddy.Services.Images;
using Javbuddy.Services.Infrastructure;
using Javbuddy.Services.Nfo;
using Javbuddy.Services.Scenes;
using Javbuddy.Services.Trickplay;
using Javbuddy.Tests.TestSupport;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Logging.Abstractions;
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

        var movies = await TestServices.ActorDetailQueryService(factory).GetMoviesAsync(actorId);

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

        var scenes = await TestServices.MovieSceneService(factory).GetScenesAsync(movieId);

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

        var highlights = await TestServices.MovieHighlightService(factory).GetHighlightsAsync(movieId);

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

        var apexes = await TestServices.MovieApexService(factory).GetApexesAsync(movieId);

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

        var actor = await TestServices.ActorService(factory).GetByRouteNameAsync("Shared");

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

        await TestServices.ActorDiscoveryService(factory, library, library, Substitute.For<IActorImageCacheService>()).ScanFromMoviesAsync();

        between.AssertRan();
    }

    [PostgresFact]
    public async Task ActorLookups_WhileAnActorIsAdded()
    {
        await SeedAsync();
        between.Arm("ActorAliases", () => WriteAsync(db => db.Actors.Add(NewActor())));

        await using var db = await factory.CreateDbContextAsync();
        var actors = await ActorMatching.LoadActorLookupsAsync(db);

        between.AssertRan();
        Assert.Equal(["Yuu"], Assert.Single(actors, a => a.DisplayName == "Yua").Aliases);
    }

    [PostgresFact]
    public async Task MovieCast_WhileAnActorIsLinked()
    {
        var (movieId, _, _) = await SeedAsync();
        between.Arm("ActorAliases", () => LinkNewActorAsync(movieId));

        var detail = await TestServices.MovieDetailQueryService(factory).GetCastAsync(new Movie { Id = movieId, MetaActresses = "Yuu" });
        var cleanup = await TestServices.MovieCleanupService(factory, Substitute.For<ITestLocalLibrary>()).GetMovieActorsAsync(movieId, "Yuu");

        between.AssertRan();
        Assert.NotNull(Assert.Single(detail).ActorId);
        Assert.NotEmpty(cleanup);
    }

    /// <summary>A lookup by id, but with a collection inside a collection: the cast, and each actor's aliases.</summary>
    [PostgresFact]
    public async Task NfoMovieById_WhileAnActorIsLinked()
    {
        var (movieId, _, _) = await SeedAsync();
        between.Arm("ActorAliases", () => LinkNewActorAsync(movieId));

        await Nfo().GenerateProposedNfoAsync(movieId);
        await Nfo().CheckMovieNfoDriftAsync(movieId, record: false);

        between.AssertRan();
    }

    [PostgresFact]
    public async Task NfoConflictScan_WhileAnActorIsLinked()
    {
        var (movieId, _, _) = await SeedAsync();
        between.Arm("ActorAliases", () => LinkNewActorAsync(movieId));

        await Nfo().DetectAllMovieConflictsAsync();

        between.AssertRan();
    }

    [PostgresFact]
    public async Task ActorNfoSync_WhileAnActorIsLinked()
    {
        var (movieId, actorId, _) = await SeedAsync();
        // Before the actor's own aliases, and again before those of the movies' cast.
        between.Arm("ActorAliases", () => LinkNewActorAsync(movieId));

        await Nfo().SyncActorAsync(actorId);

        between.AssertRan();
    }

    /// <summary>SQLite needs no such care: EF Core reads each collection while the statement for the rows is still open, and an
    /// open statement keeps its connection on one snapshot. On a WAL file, as in the app, where another connection can
    /// write meanwhile.</summary>
    [Fact]
    public Task Sqlite_KeepsASplitQueryOnOneSnapshot() => OnSqliteWalFileAsync(async create =>
    {
        await using (var seed = create())
        {
            seed.Movies.AddRange(NewMovieWithCast(), NewMovieWithCast());
            await seed.SaveChangesAsync();
        }
        between.Arm("ActorAliases", async () =>
        {
            await using var other = create();
            foreach (var id in await other.Movies.Select(m => m.Id).ToListAsync())
            {
                other.MovieActors.Add(new MovieActor { MovieId = id, Actor = NewActor() });
            }
            other.Movies.Add(NewMovieWithCast());
            await other.SaveChangesAsync();
        });

        await using var db = create();
        var movies = await db.Movies.AsNoTracking().AsSplitQuery()
            .Include(m => m.MovieActors).ThenInclude(ma => ma.Actor).ThenInclude(a => a.Aliases)
            .OrderBy(m => m.Id)
            .ToListAsync();

        between.AssertRan();
        Assert.Equal(2, movies.Count);
        Assert.All(movies, m => Assert.Single(Assert.Single(m.MovieActors).Actor.Aliases));
        Assert.Equal(3, await db.Movies.CountAsync());
    });

    /// <summary>The same for the clip casts, which <see cref="ReadSnapshot.AsSingleQueryOnPostgres"/> splits on SQLite. One clip of
    /// each kind, so its row is also the last one when its cast is read.</summary>
    [Theory]
    [InlineData("SceneActors")]
    [InlineData("HighlightActors")]
    [InlineData("ApexActors")]
    public Task Sqlite_KeepsClipCastsOnOneSnapshot(string table) => OnSqliteWalFileAsync(async create =>
    {
        int movieId;
        await using (var seed = create()) (movieId, _, _) = await SeedAsync(seed);
        between.Arm(table, async () =>
        {
            await using var other = create();
            var deleted = table switch
            {
                "SceneActors" => await other.SceneActors.ExecuteDeleteAsync(),
                "HighlightActors" => await other.HighlightActors.ExecuteDeleteAsync(),
                _ => await other.ApexActors.ExecuteDeleteAsync(),
            };
            Assert.Equal(1, deleted);
        });

        await using var db = create();
        var during = Source(await ClipAssignments.LoadEffectiveActorsAsync(db, movieId, default));
        between.AssertRan();
        between.Disarm();
        var after = Source(await ClipAssignments.LoadEffectiveActorsAsync(db, movieId, default));

        Assert.Equal(ActorSource.Explicit, during);
        Assert.NotEqual(ActorSource.Explicit, after);

        ActorSource Source(ClipActorsResult actors) => Assert.Single(table switch
        {
            "SceneActors" => actors.Scenes,
            "HighlightActors" => actors.Highlights,
            _ => actors.Apexes,
        }).Value.Source;
    });

    private async Task OnSqliteWalFileAsync(Func<Func<AppDbContext>, Task> test)
    {
        var folder = Directory.CreateTempSubdirectory("javbuddy-split-");
        try
        {
            var options = new DbContextOptionsBuilder<AppDbContext>();
            JavbuddyDatabase.Configure(options, DatabaseProvider.Sqlite, $"Data Source={Path.Combine(folder.FullName, "test.db")};Pooling=False");
            options.AddInterceptors(between);
            await using (var db = new AppDbContext(options.Options))
            {
                await db.Database.EnsureCreatedAsync();
                SqlitePragmaInterceptor.EnableWal(db.Database, NullLogger.Instance);
            }
            await test(() => new AppDbContext(options.Options));
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    private NfoSyncService Nfo()
    {
        var library = Substitute.For<ITestLocalLibrary>();
        library.ResolveNfoFilePathAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns((string?)null);
        return new NfoSyncService(factory, library, NullLogger<NfoSyncService>.Instance, new DatabaseMaintenanceGate());
    }

    private Movie NewMovieWithCast() => new() { Code = NextCode(), MovieActors = { new MovieActor { Actor = NewActor() } } };

    private Task LinkNewActorAsync(int movieId) =>
        WriteAsync(db => db.MovieActors.Add(new MovieActor { MovieId = movieId, Actor = NewActor() }));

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
        return await SeedAsync(db);
    }

    private static async Task<(int MovieId, int ActorId, int TagId)> SeedAsync(AppDbContext db)
    {
        var actor = new Actor { FirstName = "Yua", Aliases = { new ActorAlias { Name = "Yuu" } } };
        var tag = new Tag { Name = "Drama" };
        var movie = new Movie
        {
            Code = "SEED-001",
            Status = MovieStatus.Got,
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

        public void Disarm() => write = null;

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
