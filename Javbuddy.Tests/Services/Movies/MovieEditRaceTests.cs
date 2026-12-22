using Javbuddy.Models;
using Javbuddy.Services.Actors;
using Javbuddy.Services.Movies;
using Javbuddy.Services.Nfo;
using Javbuddy.Services.Tags;
using Javbuddy.Tests.TestSupport;
using Microsoft.EntityFrameworkCore;
using NSubstitute;

namespace Javbuddy.Tests.Services.Movies;

/// <summary>Another writer saving between what an edit read and its own save: neither change may be lost, and a name
/// both add is one row.</summary>
public sealed class MovieEditRaceTests : IDisposable
{
    private readonly BeforeNextSave before = new();
    private readonly TestDbContextFactory factory;

    public MovieEditRaceTests() => factory = new TestDbContextFactory(before);

    public void Dispose() => factory.Dispose();

    private async Task<T> SeedAsync<T>(T entity) where T : class
    {
        await using var db = await factory.CreateDbContextAsync();
        db.Add(entity);
        await db.SaveChangesAsync();
        return entity;
    }

    private async Task<Movie> ReadAsync(int id)
    {
        await using var db = await factory.CreateDbContextAsync();
        return await db.Movies.AsNoTracking().Include(m => m.MovieActors).Include(m => m.MovieTags).SingleAsync(m => m.Id == id);
    }

    private async Task EditAsync(int id, Action<Movie> edit)
    {
        await using var db = await factory.CreateDbContextAsync();
        edit(await db.Movies.SingleAsync(m => m.Id == id));
        await db.SaveChangesAsync();
    }

    private static MovieMetadataUpdate Form(string? title = null, string? studio = null) => new(null, title, null, null, studio, null, null, null, null);

    [Fact]
    public async Task TwoActorsAddedAtOnce_AreBothInTheCast()
    {
        var movie = await SeedAsync(new Movie { Code = "RACE-001" });
        var aika = await SeedAsync(new Actor { FirstName = "Aika" });
        var rin = await SeedAsync(new Actor { FirstName = "Rin" });
        var service = TestServices.MovieService(factory);
        before.Do(() => service.AddActorToMovieAsync(movie.Id, rin.Id));

        Assert.True((await service.AddActorToMovieAsync(movie.Id, aika.Id)).Success);

        Assert.True(before.Ran);
        var stored = await ReadAsync(movie.Id);
        Assert.Equal(["Aika", "Rin"], ActorMatching.SplitNames(stored.MetaActresses).Order());
        Assert.Equal(new[] { aika.Id, rin.Id }.Order(), stored.MovieActors.Select(ma => ma.ActorId).Order());
    }

    [Fact]
    public async Task ANewActor_IsLinkedToACastChangedWhileItsMoviesWereResolved()
    {
        var movie = await SeedAsync(new Movie { Code = "RACE-001", MetaActresses = "Aika" });
        before.Do(() => EditAsync(movie.Id, m => m.MetaActresses = "Aika, Rin"), db => db.ChangeTracker.Entries<MovieActor>().Any());

        var created = await TestServices.ActorService(factory).CreateAsync("Aika", null);

        Assert.True(before.Ran);
        var stored = await ReadAsync(movie.Id);
        Assert.Equal("Aika, Rin", stored.MetaActresses);
        Assert.Equal([created.Actor!.Id], stored.MovieActors.Select(ma => ma.ActorId));
        Assert.Equal("Rin", stored.UnmatchedActorNames);
    }

    [Fact]
    public async Task RenamingAnActor_KeepsACastChangeMadeMeanwhile()
    {
        var actor = await SeedAsync(new Actor { FirstName = "Aika" });
        var movie = await SeedAsync(new Movie { Code = "RACE-001", MetaActresses = "Aika", MovieActors = { new MovieActor { ActorId = actor.Id } } });
        before.Do(() => EditAsync(movie.Id, m => m.MetaActresses = "Aika, Rin"));

        var result = await TestServices.ActorService(factory).UpdateAsync(new ActorUpdateModel { Id = actor.Id, FirstName = "Yuria" });

        Assert.True(result.Success);
        Assert.True(before.Ran);
        Assert.Equal(["Rin", "Yuria"], ActorMatching.SplitNames((await ReadAsync(movie.Id)).MetaActresses).Order());
    }

    [Fact]
    public async Task SavingTheMetadataForm_KeepsWhatChangedSinceItWasOpened()
    {
        var movie = await SeedAsync(new Movie { Code = "RACE-001", MetaTitle = "Old", MetaStudio = "Old" });
        await EditAsync(movie.Id, m => m.MetaStudio = "Rescanned");

        var result = await TestServices.MovieService(factory).UpdateMetadataAsync(movie.Id, Form("Mine", "Old"), loaded: Form("Old", "Old"));

        Assert.True(result.Success);
        var stored = await ReadAsync(movie.Id);
        Assert.Equal(("Mine", "Rescanned"), (stored.MetaTitle, stored.MetaStudio));
    }

    [Fact]
    public async Task SavingTheMetadataForm_OverAFieldChangedElsewhere_IsRefusedAndNamesIt()
    {
        var movie = await SeedAsync(new Movie { Code = "RACE-001", MetaTitle = "Old" });
        await EditAsync(movie.Id, m => m.MetaTitle = "Rescanned");

        var result = await TestServices.MovieService(factory).UpdateMetadataAsync(movie.Id, Form("Mine", "Studio"), loaded: Form("Old"));

        Assert.Equal((false, true), (result.Success, result.IsConflict));
        var stored = await ReadAsync(movie.Id);
        Assert.Equal(("Rescanned", null), (stored.MetaTitle, stored.MetaStudio));
    }

    [Fact]
    public async Task SavingTheMetadataForm_OverAFieldChangedDuringTheSave_IsRefused()
    {
        var movie = await SeedAsync(new Movie { Code = "RACE-001", MetaTitle = "Old" });
        before.Do(() => EditAsync(movie.Id, m => m.MetaTitle = "Rescanned"));

        var result = await TestServices.MovieService(factory).UpdateMetadataAsync(movie.Id, Form("Mine"), loaded: Form("Old"));

        Assert.True(before.Ran);
        Assert.True(result.IsConflict);
        Assert.Equal("Rescanned", (await ReadAsync(movie.Id)).MetaTitle);
    }

    [Fact]
    public async Task ApplyingRulesToTheLibrary_RedoesAMovieChangedMeanwhile()
    {
        var target = await SeedAsync(new Tag { Name = "Target" });
        var old = await SeedAsync(new Tag { Name = "Old" });
        await SeedAsync(new TagReplacementRule { SourceValue = "Old", TargetTagId = target.Id });
        var changed = await SeedAsync(new Movie { Code = "RACE-001", MetaGenres = "Old", MovieTags = { new MovieTag { TagId = old.Id } } });
        var other = await SeedAsync(new Movie { Code = "RACE-002", MetaGenres = "Old", MovieTags = { new MovieTag { TagId = old.Id } } });
        before.Do(() => EditAsync(changed.Id, m => m.MetaTitle = "Mine"), db => db.ChangeTracker.Entries<MovieTag>().Any(e => e.State != EntityState.Unchanged));

        await using (var db = await factory.CreateDbContextAsync()) await TagNormalization.ApplyToLibraryAsync(db);

        Assert.True(before.Ran);
        foreach (var id in new[] { changed.Id, other.Id })
        {
            var stored = await ReadAsync(id);
            Assert.Equal("Target", stored.MetaGenres);
            Assert.Equal([target.Id], stored.MovieTags.Select(mt => mt.TagId));
        }
        Assert.Equal("Mine", (await ReadAsync(changed.Id)).MetaTitle);
    }

    [Fact]
    public async Task ATagAddedElsewhereMeanwhile_IsRefusedAsADuplicate()
    {
        var tags = TestServices.TagService(factory, Substitute.For<INfoSyncService>());
        var existing = new Tag { Name = "Drama" };
        before.Do(() => SeedAsync(existing));
        var plain = await tags.CreateTagAsync("Drama");
        Assert.True(before.Ran);
        Assert.Equal((false, existing.Id), (plain.Success, plain.DuplicateOfId));

        before.Do(() => SeedAsync(new Tag { Name = "Tall" }));
        var result = await TestServices.ActorTagService(factory).CreateActorTagAsync("Tall");
        Assert.True(before.Ran);
        Assert.Equal((false, "A tag named \"Tall\" already exists."), (result.Success, result.ErrorMessage));
    }

    [Fact]
    public async Task AnActorAddedElsewhereMeanwhile_IsReportedAsTheDuplicate()
    {
        var actors = TestServices.ActorService(factory);
        var existing = new Actor { FirstName = "Yua", LastName = "Mikami" };
        before.Do(() => SeedAsync(existing));

        var created = await actors.CreateAsync("Yua", "Mikami");

        Assert.True(before.Ran);
        Assert.Equal((false, existing.Id), (created.Success, created.DuplicateOfId));

        var other = await SeedAsync(new Actor { FirstName = "Rin" });
        var taken = new Actor { FirstName = "Aika" };
        before.Do(() => SeedAsync(taken));
        var renamed = await actors.UpdateAsync(new ActorUpdateModel { Id = other.Id, FirstName = "Aika" });
        Assert.True(before.Ran);
        Assert.Equal((false, taken.Id), (renamed.Success, renamed.DuplicateOfId));
    }

    [Fact]
    public async Task TwoUnidentifiedPerformersAddedAtOnce_GetTheirOwnNumbers()
    {
        var movie = await SeedAsync(new Movie { Code = "RACE-001" });
        var actors = TestServices.ActorService(factory);
        ActorOperationResult? first = null;
        before.Do(async () => first = await actors.CreatePlaceholderAsync(movie.Id));

        var second = await actors.CreatePlaceholderAsync(movie.Id);

        Assert.Equal(("Unidentified 1", "Unidentified 2"), (first!.Actor!.FirstName, second.Actor!.FirstName));
        Assert.Equal(2, (await ReadAsync(movie.Id)).MovieActors.Count);
    }
}
