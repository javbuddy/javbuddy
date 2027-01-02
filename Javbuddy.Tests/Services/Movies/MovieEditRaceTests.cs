using Javbuddy.Data;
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
        Assert.Equal(1, created.LinkedMovies);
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
    public async Task SavingTheMetadataForm_SetsAndEndsTheBlacklistAndSnooze()
    {
        var movie = await SeedAsync(new Movie { Code = "RACE-001" });
        var service = TestServices.MovieService(factory);
        var off = Form() with { CleanupBlacklisted = false, CleanupSnoozed = false };
        var on = Form() with { CleanupBlacklisted = true, CleanupSnoozed = true };

        Assert.True((await service.UpdateMetadataAsync(movie.Id, on, loaded: off)).Success);
        var stored = await ReadAsync(movie.Id);
        Assert.True(stored.CleanupBlacklisted);
        Assert.InRange(stored.CleanupSnoozedUntil!.Value, DateTime.UtcNow.AddDays(89), DateTime.UtcNow.AddDays(90));

        Assert.True((await service.UpdateMetadataAsync(movie.Id, off, loaded: on)).Success);
        stored = await ReadAsync(movie.Id);
        Assert.Equal((false, null), (stored.CleanupBlacklisted, stored.CleanupSnoozedUntil));
    }

    [Fact]
    public async Task SavingTheMetadataForm_LeavesAnUntouchedBlacklistAndARunningSnoozeAlone()
    {
        var until = new DateTime(2099, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        var movie = await SeedAsync(new Movie { Code = "RACE-001", CleanupBlacklisted = true, CleanupSnoozedUntil = until });
        var service = TestServices.MovieService(factory);
        async Task AssertUntouchedAsync()
        {
            var stored = await ReadAsync(movie.Id);
            Assert.Equal((true, until), (stored.CleanupBlacklisted, stored.CleanupSnoozedUntil!.Value));
        }

        // Without the choices (the API, a wanted movie), unedited, and ticked in a form opened before Cleanup snoozed it.
        Assert.True((await service.UpdateMetadataAsync(movie.Id, Form("A"))).Success);
        await AssertUntouchedAsync();
        var off = Form("A") with { CleanupBlacklisted = false, CleanupSnoozed = false };
        Assert.True((await service.UpdateMetadataAsync(movie.Id, off with { MetaTitle = "B" }, loaded: off)).Success);
        await AssertUntouchedAsync();
        Assert.True((await service.UpdateMetadataAsync(movie.Id, off with { MetaTitle = "B", CleanupSnoozed = true }, loaded: off with { MetaTitle = "B" })).Success);
        await AssertUntouchedAsync();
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

    private async Task<(int MovieId, int FirstId, int SecondId)> SeedVersionsAsync()
    {
        var movie = await SeedAsync(new Movie
        {
            Code = "RACE-001",
            MetaTitle = "Old",
            MovieFiles = { new MovieFile { FileName = "RACE-001.mp4", IsPrimary = true }, new MovieFile { FileName = "RACE-001-2D.mp4", VersionTag = "2D" } },
        });
        return (movie.Id, movie.MovieFiles.Single(f => f.IsPrimary).Id, movie.MovieFiles.Single(f => !f.IsPrimary).Id);
    }

    private async Task<Dictionary<int, MovieFile>> ReadFilesAsync(int movieId)
    {
        await using var db = await factory.CreateDbContextAsync();
        return await db.MovieFiles.AsNoTracking().Where(f => f.MovieId == movieId).ToDictionaryAsync(f => f.Id);
    }

    private async Task EditFileAsync(int fileId, Action<MovieFile, AppDbContext> edit)
    {
        await using var db = await factory.CreateDbContextAsync();
        var file = await db.MovieFiles.SingleAsync(f => f.Id == fileId);
        await db.Movies.SingleAsync(m => m.Id == file.MovieId);
        edit(file, db);
        await db.SaveChangesAsync();
    }

    private static MovieVersionPick Auto(int fileId, MovieContentType type = MovieContentType.Censored) => new(fileId, $"Version {fileId}", type, false, null);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SavingTheMetadataForm_OverAVersionPickerChangedElsewhere_SavesNothingAndNamesIt(bool duringTheSave)
    {
        var (movieId, first, second) = await SeedVersionsAsync();
        Task Elsewhere() => EditFileAsync(second, (f, _) => (f.ContentType, f.VrTypePinned, f.VrType) = (MovieContentType.Uncensored, true, VrFormat.Vr180Sbs));
        if (duringTheSave) before.Do(Elsewhere);
        else await Elsewhere();

        var result = await TestServices.MovieService(factory).UpdateMetadataAsync(
            movieId,
            Form("Mine") with { Versions = [Auto(first, MovieContentType.Decensored), new(second, "2D", MovieContentType.Decensored, true, null)] },
            loaded: Form("Old") with { Versions = [Auto(first), Auto(second)] });

        Assert.Equal((false, true), (result.Success, result.IsConflict));
        Assert.Contains("content type of version \"2D\", VR format of version \"2D\"", result.ErrorMessage);
        Assert.Equal("Old", (await ReadAsync(movieId)).MetaTitle);
        var files = await ReadFilesAsync(movieId);
        Assert.Equal(MovieContentType.Censored, files[first].ContentType);
        Assert.Equal((MovieContentType.Uncensored, VrFormat.Vr180Sbs), (files[second].ContentType, files[second].VrType));
    }

    [Fact]
    public async Task SavingTheMetadataForm_OverNewerVersionPickers_ReplacesOnlyTheOnesAgreedTo()
    {
        var (movieId, first, second) = await SeedVersionsAsync();
        foreach (var id in new[] { first, second }) await EditFileAsync(id, (f, _) => f.ContentType = MovieContentType.Uncensored);
        var service = TestServices.MovieService(factory);
        var update = Form("Old") with { Versions = [Auto(first, MovieContentType.Decensored), Auto(second, MovieContentType.Decensored)] };
        var loaded = Form("Old") with { Versions = [Auto(first), Auto(second)] };
        var newer = Assert.IsType<MovieMetadataConflict>(await service.UpdateMetadataAsync(movieId, update, loaded: loaded)).Fields;
        Assert.Equal([(first, "Uncensored"), (second, "Uncensored")], newer.Select(f => (f.FileId!.Value, f.Value!)).Order());

        var one = await service.UpdateMetadataAsync(movieId, update with { Replaces = [.. newer.Where(f => f.FileId == first)] }, loaded: loaded);
        Assert.Equal(second, Assert.Single(Assert.IsType<MovieMetadataConflict>(one).Fields).FileId);
        Assert.All((await ReadFilesAsync(movieId)).Values, f => Assert.Equal(MovieContentType.Uncensored, f.ContentType));

        Assert.True((await service.UpdateMetadataAsync(movieId, update with { Replaces = newer }, loaded: loaded)).Success);
        Assert.All((await ReadFilesAsync(movieId)).Values, f => Assert.Equal(MovieContentType.Decensored, f.ContentType));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SavingTheMetadataForm_IgnoresAnotherVersionChangedElsewhere(bool duringTheSave)
    {
        var (movieId, first, second) = await SeedVersionsAsync();
        Task Elsewhere() => EditFileAsync(second, (f, _) => f.ContentType = MovieContentType.Uncensored);
        if (duringTheSave) before.Do(Elsewhere);
        else await Elsewhere();

        var result = await TestServices.MovieService(factory).UpdateMetadataAsync(
            movieId,
            Form("Mine") with { Versions = [new(first, "Original", MovieContentType.Decensored, true, VrFormat.Vr180Sbs), Auto(second)] },
            loaded: Form("Old") with { Versions = [Auto(first), Auto(second)] });

        Assert.True(result.Success);
        var stored = await ReadAsync(movieId);
        Assert.Equal(("Mine", MovieContentType.Decensored, VrFormat.Vr180Sbs), (stored.MetaTitle, stored.ContentType, stored.VrType));
        var files = await ReadFilesAsync(movieId);
        Assert.Equal((MovieContentType.Decensored, true), (files[first].ContentType, files[first].VrTypePinned));
        Assert.Equal((MovieContentType.Uncensored, false), (files[second].ContentType, files[second].VrTypePinned));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SavingTheMetadataForm_WithAVersionDeletedMeanwhile_IsRefusedOnlyWhenItsPickerWasChanged(bool pickerChanged)
    {
        var (movieId, first, second) = await SeedVersionsAsync();
        before.Do(() => EditFileAsync(second, (f, db) => db.Remove(f)));

        var result = await TestServices.MovieService(factory).UpdateMetadataAsync(
            movieId,
            Form("Mine") with { Versions = [Auto(first), Auto(second, pickerChanged ? MovieContentType.Decensored : MovieContentType.Censored)] },
            loaded: Form("Old") with { Versions = [Auto(first), Auto(second)] });

        Assert.True(before.Ran);
        Assert.Equal((!pickerChanged, pickerChanged), (result.Success, result.IsConflict));
        if (pickerChanged) Assert.Contains($"\"Version {second}\"", result.ErrorMessage);
        Assert.Equal(pickerChanged ? "Old" : "Mine", (await ReadAsync(movieId)).MetaTitle);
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

        var tall = new Tag { Name = "Tall" };
        before.Do(() => SeedAsync(tall));
        var result = await TestServices.ActorTagService(factory).CreateActorTagAsync("Tall");
        Assert.True(before.Ran);
        Assert.Equal((false, tall.Id, "A tag named \"Tall\" already exists."), (result.Success, result.DuplicateOfId, result.ErrorMessage));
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

    [Fact]
    public async Task AnUnidentifiedPerformerForAMovieDeletedMeanwhile_FailsBecauseTheMovieIsGone()
    {
        var movie = await SeedAsync(new Movie { Code = "RACE-001" });
        before.Do(async () =>
        {
            await using var db = await factory.CreateDbContextAsync();
            await db.Movies.Where(m => m.Id == movie.Id).ExecuteDeleteAsync();
        });

        var result = await TestServices.ActorService(factory).CreatePlaceholderAsync(movie.Id);

        Assert.True(before.Ran);
        Assert.Equal((false, "Movie not found."), (result.Success, result.ErrorMessage));
    }
}
