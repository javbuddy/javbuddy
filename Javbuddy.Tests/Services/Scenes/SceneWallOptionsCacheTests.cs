using System.Reflection;
using System.Text.RegularExpressions;
using Javbuddy.Data;
using Javbuddy.Models;
using Javbuddy.Services.Movies;
using Javbuddy.Services.Scenes;
using Javbuddy.Tests.TestSupport;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Time.Testing;

namespace Javbuddy.Tests.Services.Scenes;

/// <summary>The Scenes page's filter options are kept between calls (<see cref="SceneWallOptionsCache"/>) and dropped by a
/// write to anything they read, so a new tag or actor is offered at once.</summary>
public sealed partial class SceneWallOptionsCacheTests : IDisposable
{
    private readonly MovieChangeNotifier notifier = TestServices.MovieChangeNotifier();
    private readonly FakeTimeProvider time = new(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
    private readonly MovieLibraryOptionsCache movieOptions;
    private readonly SceneWallOptionsCache cache;
    private readonly SqliteSelectRecorder recorder = new();
    private readonly TestDbContextFactory factory;
    private readonly SceneWallQueryService wall;

    public SceneWallOptionsCacheTests()
    {
        movieOptions = new MovieLibraryOptionsCache(time, notifier);
        cache = new SceneWallOptionsCache(time, notifier);
        factory = new TestDbContextFactory(new LibraryFacetsInvalidationInterceptor(movieOptions, cache), recorder);
        wall = TestServices.SceneWallQueryService(factory, TestServices.MovieSceneService(factory), optionsCache: cache);
    }

    public void Dispose()
    {
        cache.Dispose();
        movieOptions.Dispose();
        factory.Dispose();
    }

    /// <summary>One row in every table the options read.</summary>
    private async Task SeedAsync()
    {
        await using var db = await factory.CreateDbContextAsync();
        var movie = new Movie { Code = "AAA-001", MetaStudio = "Studio One", MetaReleaseDate = new DateTime(2024, 1, 1) };
        var actor = new Actor { FirstName = "Yua", CupSize = "C" };
        var tag = new Tag { Name = "Bath" };
        db.AddRange(movie, actor, tag);
        await db.SaveChangesAsync();
        db.Add(new MovieActor { MovieId = movie.Id, ActorId = actor.Id });
        db.Add(new ActorCupSizePeriod { ActorId = actor.Id, EffectiveFrom = new DateTime(2020, 1, 1), CupSize = "D" });
        var scene = new Scene { MovieId = movie.Id, StartSeconds = 0 };
        var highlight = new MovieHighlight { MovieId = movie.Id, StartSeconds = 10, EndSeconds = 20 };
        var apex = new MovieApex { MovieId = movie.Id, Seconds = 15 };
        db.AddRange(scene, highlight, apex);
        await db.SaveChangesAsync();
        db.AddRange(
            new SceneTag { SceneId = scene.Id, TagId = tag.Id },
            new HighlightTag { HighlightId = highlight.Id, TagId = tag.Id },
            new ApexTag { ApexId = apex.Id, TagId = tag.Id },
            new SceneInheritedTag { SceneId = scene.Id, MovieId = movie.Id, TagId = tag.Id },
            new HighlightInheritedTag { HighlightId = highlight.Id, MovieId = movie.Id, TagId = tag.Id },
            new ApexInheritedTag { ApexId = apex.Id, MovieId = movie.Id, TagId = tag.Id },
            new SceneEffectiveActor { SceneId = scene.Id, MovieId = movie.Id, ActorId = actor.Id },
            new HighlightEffectiveActor { HighlightId = highlight.Id, MovieId = movie.Id, ActorId = actor.Id },
            new ApexEffectiveActor { ApexId = apex.Id, MovieId = movie.Id, ActorId = actor.Id },
            new SceneEffectiveActorTag { SceneId = scene.Id, MovieId = movie.Id, ActorId = actor.Id, TagId = tag.Id },
            new HighlightEffectiveActorTag { HighlightId = highlight.Id, MovieId = movie.Id, ActorId = actor.Id, TagId = tag.Id },
            new ApexEffectiveActorTag { ApexId = apex.Id, MovieId = movie.Id, ActorId = actor.Id, TagId = tag.Id });
        await db.SaveChangesAsync();
    }

    private async Task<SceneWallOptions[]> AllAsync() =>
        [await wall.GetOptionsAsync(), await wall.GetOptionsAsync(includeHidden: true), await wall.GetHighlightOptionsAsync(), await wall.GetApexOptionsAsync()];

    [Fact]
    public async Task EachView_KeepsItsOwnOptions_AndAsksTheDatabaseOnce()
    {
        await SeedAsync();
        await using (var db = await factory.CreateDbContextAsync())
        {
            db.Scenes.Single().IsHiddenFromOverview = true;
            await db.SaveChangesAsync();
        }
        var first = await AllAsync();
        recorder.Selects.Clear();

        var second = await AllAsync();

        Assert.Empty(recorder.Selects);
        Assert.All(first.Zip(second), pair => Assert.Same(pair.First, pair.Second));
        Assert.Empty(first[0].Tags);
        Assert.Equal("Bath", Assert.Single(first[1].Tags).Name);
        Assert.Equal("Bath", Assert.Single(first[2].Tags).Name);
        Assert.Empty(first[3].Tags);
        Assert.Equal("Bath", Assert.Single(first[3].ApexTags).Name);
    }

    [Fact]
    public async Task TheLifetime_AndTheNotifier_EndThem()
    {
        await SeedAsync();
        var first = await AllAsync();

        time.Advance(SceneWallOptionsCache.Lifetime);
        var second = await AllAsync();
        notifier.NotifyChanged();
        var third = await AllAsync();

        Assert.All(first.Zip(second), pair => Assert.NotSame(pair.First, pair.Second));
        Assert.All(second.Zip(third), pair => Assert.NotSame(pair.First, pair.Second));
    }

    [Fact]
    public async Task EveryTableTheOptionsRead_IsASource()
    {
        await SeedAsync();
        recorder.Selects.Clear();
        await AllAsync();
        var read = recorder.Selects.SelectMany(s => TablePattern().Matches(s.Sql)).Select(m => m.Groups["table"].Value).ToHashSet();

        await using var db = await factory.CreateDbContextAsync();
        var sources = LibraryFacetsInvalidationInterceptor.ClipSources.Select(t => db.Model.FindEntityType(t)!.GetTableName()!);
        // The Watched bounds may run behind what is playing.
        string[] playbacks = [db.Model.FindEntityType(typeof(MoviePlayback))!.GetTableName()!, db.Model.FindEntityType(typeof(MoviePlaybackApex))!.GetTableName()!];
        Assert.Equal(sources.Concat(playbacks).Order(), read.Order());
    }

    public static TheoryData<Type, bool> Sources
    {
        get
        {
            var sources = new TheoryData<Type, bool>();
            foreach (var type in LibraryFacetsInvalidationInterceptor.ClipSources)
            {
                sources.Add(type, false);
                sources.Add(type, true);
            }
            return sources;
        }
    }

    [Theory]
    [MemberData(nameof(Sources))]
    public async Task AWriteToASource_DropsEveryViewsOptions(Type source, bool bulk)
    {
        await SeedAsync();
        var before = await AllAsync();
        await DeleteAsync(source, bulk);
        var saved = await AllAsync();
        Assert.All(before.Zip(saved), pair => Assert.NotSame(pair.First, pair.Second));
    }

    private Task DeleteAsync(Type source, bool bulk) =>
        (Task)typeof(SceneWallOptionsCacheTests).GetMethods(BindingFlags.NonPublic | BindingFlags.Static)
            .Single(m => m.Name == nameof(DeleteAsync)).MakeGenericMethod(source).Invoke(null, [factory, bulk])!;

    private static async Task DeleteAsync<T>(IDbContextFactory<AppDbContext> factory, bool bulk) where T : class
    {
        await using var db = await factory.CreateDbContextAsync();
        if (bulk)
        {
            Assert.Equal(1, await db.Set<T>().ExecuteDeleteAsync());
            return;
        }
        db.Remove(await db.Set<T>().SingleAsync());
        await db.SaveChangesAsync();
    }

    [Fact]
    public async Task ATagPutOnAScene_IsOfferedAtOnce_AndTheMoviesPagesOptionsStay()
    {
        await SeedAsync();
        await AllAsync();
        var movies = await movieOptions.GetAsync(LoadMovieOptions);
        int sceneId, tagId;
        await using (var db = await factory.CreateDbContextAsync())
        {
            sceneId = db.Scenes.Single().Id;
            var tag = new Tag { Name = "Outdoor" };
            db.Add(tag);
            await db.SaveChangesAsync();
            tagId = tag.Id;
        }
        Assert.NotSame(movies, movies = await movieOptions.GetAsync(LoadMovieOptions)); // a new tag is theirs too
        await AllAsync();

        await factory.AddAsync(new SceneTag { SceneId = sceneId, TagId = tagId });

        Assert.Equal(["Bath", "Outdoor"], (await wall.GetOptionsAsync()).Tags.Select(t => t.Name));
        Assert.Same(movies, await movieOptions.GetAsync(LoadMovieOptions));
    }

    [Fact]
    public async Task AMovieFile_ConcernsOnlyTheMoviesPage()
    {
        await SeedAsync();
        var clips = await wall.GetOptionsAsync();
        var movies = await movieOptions.GetAsync(LoadMovieOptions);
        int movieId;
        await using (var db = await factory.CreateDbContextAsync()) movieId = db.Movies.Single().Id;

        await factory.AddAsync(new MovieFile { MovieId = movieId, FileName = "AAA-001.mp4" });

        Assert.Same(clips, await wall.GetOptionsAsync());
        Assert.NotSame(movies, await movieOptions.GetAsync(LoadMovieOptions));
    }

    [Fact]
    public async Task ATransaction_DropsAgainOnCommit_WhatEachOfItsWritesConcerned()
    {
        await SeedAsync();
        SceneWallOptions clips;
        MovieLibraryOptions movies;
        await using (var db = await factory.CreateDbContextAsync())
        {
            await using var transaction = await db.Database.BeginTransactionAsync();
            await db.SceneTags.ExecuteDeleteAsync(); // the clips' only
            db.Add(new MovieFile { MovieId = db.Movies.Single().Id, FileName = "AAA-001.mp4" }); // the movies' only
            await db.SaveChangesAsync();
            // Loaded before the commit, so from the old rows.
            clips = await cache.Scenes.GetAsync(() => Task.FromResult(new SceneWallOptions([], [], [], ActorAttributeOptions.None)));
            movies = await movieOptions.GetAsync(LoadMovieOptions);
            await transaction.CommitAsync();
        }

        Assert.NotSame(clips, await wall.GetOptionsAsync());
        Assert.NotSame(movies, await movieOptions.GetAsync(LoadMovieOptions));
    }

    private static Task<MovieLibraryOptions> LoadMovieOptions() => Task.FromResult(new MovieLibraryOptions(0, 0, [], [], [], [], ActorAttributeOptions.None));

    [GeneratedRegex("""(?:FROM|JOIN) "(?<table>[^"]+)" AS""")]
    private static partial Regex TablePattern();
}
