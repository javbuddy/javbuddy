using Javbuddy.Data;
using Javbuddy.Models;
using Javbuddy.Tests.TestSupport;
using Microsoft.EntityFrameworkCore;

namespace Javbuddy.Tests.Data;

/// <summary>What <see cref="AppDbContext"/> does when two saves edit the same movie, on both providers.</summary>
public sealed class MovieConcurrencyTests : IDisposable
{
    private readonly TestDbContextFactory factory = new();

    public void Dispose() => factory.Dispose();

    private async Task<int> SeedAsync(Movie movie)
    {
        await using var db = await factory.CreateDbContextAsync();
        db.Movies.Add(movie);
        await db.SaveChangesAsync();
        return movie.Id;
    }

    private async Task<Movie> ReadAsync(int id)
    {
        await using var db = await factory.CreateDbContextAsync();
        return await db.Movies.AsNoTracking().Include(m => m.MovieActors).SingleAsync(m => m.Id == id);
    }

    private async Task EditAsync(int id, Action<Movie> edit)
    {
        await using var db = await factory.CreateDbContextAsync();
        edit(await db.Movies.SingleAsync(m => m.Id == id));
        await db.SaveChangesAsync();
    }

    [Fact]
    public async Task AnEditOrACastChange_RaisesTheVersion_BookkeepingDoesNot()
    {
        var id = await SeedAsync(new Movie { Code = "VER-001" });
        var before = (await ReadAsync(id)).Version;

        await EditAsync(id, m => m.MediaScannedAt = DateTime.UtcNow);
        await EditAsync(id, m => m.JellyfinItemId = "item");
        Assert.Equal(before, (await ReadAsync(id)).Version);

        await EditAsync(id, m => m.MetaTitle = "Title");
        Assert.Equal(before + 1, (await ReadAsync(id)).Version);

        await using (var db = await factory.CreateDbContextAsync())
        {
            var movie = await db.Movies.SingleAsync(m => m.Id == id);
            movie.MovieActors.Add(new MovieActor { Actor = new Actor { FirstName = "Aika" } });
            await db.SaveChangesAsync();
        }
        Assert.Equal(before + 2, (await ReadAsync(id)).Version);
    }

    [Fact]
    public async Task EditsOfDifferentFields_AreBothKept()
    {
        var id = await SeedAsync(new Movie { Code = "VER-001", MetaStudio = "Old" });
        await using var db = await factory.CreateDbContextAsync();
        var movie = await db.Movies.SingleAsync(m => m.Id == id);

        await EditAsync(id, m => m.MetaStudio = "New");
        movie.MetaTitle = "Title";
        await db.SaveChangesAsync();

        var stored = await ReadAsync(id);
        Assert.Equal(("Title", "New"), (stored.MetaTitle, stored.MetaStudio));
        // The context has both as well, so it can go on editing.
        Assert.Equal("New", movie.MetaStudio);
        movie.MetaLabel = "Label";
        await db.SaveChangesAsync();
        Assert.Equal("Label", (await ReadAsync(id)).MetaLabel);
    }

    [Fact]
    public async Task EditsOfTheSameField_Conflict_UnlessTheyAgree()
    {
        var id = await SeedAsync(new Movie { Code = "VER-001", MetaActresses = "A" });
        await using var losing = await factory.CreateDbContextAsync();
        await using var agreeing = await factory.CreateDbContextAsync();
        (await losing.Movies.SingleAsync(m => m.Id == id)).MetaActresses = "A, C";
        (await agreeing.Movies.SingleAsync(m => m.Id == id)).MetaActresses = "A, B";

        await EditAsync(id, m => m.MetaActresses = "A, B");

        var conflict = await Assert.ThrowsAsync<MovieConflictException>(() => losing.SaveChangesAsync());
        Assert.Equal([id], conflict.MovieIds);
        await agreeing.SaveChangesAsync();
        Assert.Equal("A, B", (await ReadAsync(id)).MetaActresses);
    }

    [Fact]
    public async Task SynchronousSaves_BehaveTheSame()
    {
        var id = await SeedAsync(new Movie { Code = "VER-001", MetaTitle = "Old" });
        await using var merging = await factory.CreateDbContextAsync();
        await using var losing = await factory.CreateDbContextAsync();
        merging.Movies.Single(m => m.Id == id).MetaStudio = "Studio";
        losing.Movies.Single(m => m.Id == id).MetaTitle = "Mine";

        await EditAsync(id, m => m.MetaTitle = "Theirs");

        merging.SaveChanges();
        Assert.Throws<MovieConflictException>(() => losing.SaveChanges());
        var stored = await ReadAsync(id);
        Assert.Equal(("Theirs", "Studio"), (stored.MetaTitle, stored.MetaStudio));
    }

    [Fact]
    public async Task TwoChangesToTheMoviesFiles_Conflict_EvenInDifferentFields()
    {
        var id = await SeedAsync(new Movie { Code = "VER-001", Status = MovieStatus.Missing, MediaVideoFileName = "a.mkv", FileCount = 1 });
        await using var db = await factory.CreateDbContextAsync();
        // Owned because of the file it read about, which another save just found gone.
        (await db.Movies.SingleAsync(m => m.Id == id)).Status = MovieStatus.Got;

        await EditAsync(id, m =>
        {
            m.MediaVideoFileName = null;
            m.FileCount = 0;
        });

        await Assert.ThrowsAsync<MovieConflictException>(() => db.SaveChangesAsync());
        Assert.Equal(MovieStatus.Missing, (await ReadAsync(id)).Status);
    }

    [Fact]
    public async Task MediaDetails_AndAnEditedTitle_AreBothKept()
    {
        var id = await SeedAsync(new Movie { Code = "VER-001" });
        await using var db = await factory.CreateDbContextAsync();
        var movie = await db.Movies.SingleAsync(m => m.Id == id);
        movie.MediaVideoFileName = "a.mkv";
        movie.MovieFiles.Add(new MovieFile { FileName = "a.mkv" });

        await EditAsync(id, m => m.MetaTitle = "Title");
        await db.SaveChangesAsync();

        var stored = await ReadAsync(id);
        Assert.Equal(("Title", "a.mkv"), (stored.MetaTitle, stored.MediaVideoFileName));
    }

    [Fact]
    public async Task TwoSavesRemovingTheSameFileRow_AreAConflictABatchSkips()
    {
        var id = await SeedAsync(new Movie { Code = "VER-001", MovieFiles = { new MovieFile { FileName = "a.mkv" } } });
        await using var first = await factory.CreateDbContextAsync();
        await using var second = await factory.CreateDbContextAsync();
        foreach (var db in new[] { first, second })
        {
            db.MovieFiles.RemoveRange((await db.Movies.Include(m => m.MovieFiles).SingleAsync(m => m.Id == id)).MovieFiles);
        }

        await first.SaveChangesAsync();

        Assert.Equal([id], await second.SaveSkippingConflictsAsync());
    }

    [Fact]
    public async Task SaveDerivedAsync_ALinkRemovedElsewhereWithoutTheMovieChanging_IsWorkedOutAgain()
    {
        var id = await SeedAsync(new Movie { Code = "VER-001", MovieActors = { new MovieActor { Actor = new Actor { FirstName = "Aika" } } } });
        await using var db = await factory.CreateDbContextAsync();
        var passes = 0;

        await db.SaveDerivedAsync(async _ =>
        {
            var movie = await db.Movies.Include(m => m.MovieActors).SingleAsync(m => m.Id == id);
            db.MovieActors.RemoveRange(movie.MovieActors);
            movie.UnmatchedActorNames = "Aika";
            if (++passes > 1) return;
            await using var other = await factory.CreateDbContextAsync();
            await other.MovieActors.Where(ma => ma.MovieId == id).ExecuteDeleteAsync();
        }, CancellationToken.None);

        Assert.Equal(2, passes);
        Assert.Equal("Aika", (await ReadAsync(id)).UnmatchedActorNames);
    }

    [Fact]
    public async Task CastLinksWorkedOutFromAnOlderMovie_Conflict()
    {
        var id = await SeedAsync(new Movie { Code = "VER-001" });
        await using var db = await factory.CreateDbContextAsync();
        var movie = await db.Movies.SingleAsync(m => m.Id == id);
        movie.MovieActors.Add(new MovieActor { Actor = new Actor { FirstName = "Aika" } });

        await EditAsync(id, m => m.MetaTitle = "Unrelated");

        await Assert.ThrowsAsync<MovieConflictException>(() => db.SaveChangesAsync());
        Assert.Empty((await ReadAsync(id)).MovieActors);
    }

    [Fact]
    public async Task BookkeepingOverAnEdit_IsSavedWithoutAConflict()
    {
        var id = await SeedAsync(new Movie { Code = "VER-001" });
        await using var db = await factory.CreateDbContextAsync();
        (await db.Movies.SingleAsync(m => m.Id == id)).JellyfinItemId = "mine";

        await EditAsync(id, m =>
        {
            m.MetaTitle = "Title";
            m.JellyfinItemId = "theirs";
        });
        await db.SaveChangesAsync();

        var stored = await ReadAsync(id);
        Assert.Equal(("Title", "mine"), (stored.MetaTitle, stored.JellyfinItemId));
    }

    [Fact]
    public async Task AMovieDeletedMeanwhile_ConflictsWithAnEdit_AndADeleteWinsOverOne()
    {
        var gone = await SeedAsync(new Movie { Code = "VER-001" });
        var edited = await SeedAsync(new Movie { Code = "VER-002" });
        await using var editing = await factory.CreateDbContextAsync();
        await using var deleting = await factory.CreateDbContextAsync();
        (await editing.Movies.SingleAsync(m => m.Id == gone)).MetaTitle = "Title";
        deleting.Movies.Remove(await deleting.Movies.SingleAsync(m => m.Id == edited));

        await using (var db = await factory.CreateDbContextAsync()) await db.Movies.Where(m => m.Id == gone).ExecuteDeleteAsync();
        await EditAsync(edited, m => m.MetaTitle = "Title");

        await Assert.ThrowsAsync<MovieConflictException>(() => editing.SaveChangesAsync());
        await deleting.SaveChangesAsync();
        await using var check = await factory.CreateDbContextAsync();
        Assert.Empty(await check.Movies.ToListAsync());
    }

    [Fact]
    public async Task ABatchSave_LeavesOutOnlyTheConflictingMovies()
    {
        var lost = await SeedAsync(new Movie { Code = "VER-001", MetaTitle = "Old" });
        var kept = await SeedAsync(new Movie { Code = "VER-002", MetaTitle = "Old" });
        await using var db = await factory.CreateDbContextAsync();
        foreach (var movie in await db.Movies.ToListAsync()) movie.MetaTitle = "Batch";

        await EditAsync(lost, m => m.MetaTitle = "User");

        Assert.Equal([lost], await db.SaveSkippingConflictsAsync());
        Assert.Equal("User", (await ReadAsync(lost)).MetaTitle);
        Assert.Equal("Batch", (await ReadAsync(kept)).MetaTitle);
        Assert.DoesNotContain(db.ChangeTracker.Entries<Movie>(), e => e.Entity.Id == lost);
    }

    [Fact]
    public async Task InsideATransaction_AConflictLeavesItUsable()
    {
        var id = await SeedAsync(new Movie { Code = "VER-001", MetaTitle = "Old" });
        await using var db = await factory.CreateDbContextAsync();
        var movie = await db.Movies.SingleAsync(m => m.Id == id);
        await EditAsync(id, m => m.MetaStudio = "Studio");

        await using (var transaction = await db.Database.BeginTransactionAsync())
        {
            movie.MetaTitle = "Title";
            await db.SaveChangesAsync();
            await transaction.CommitAsync();
        }

        var stored = await ReadAsync(id);
        Assert.Equal(("Title", "Studio"), (stored.MetaTitle, stored.MetaStudio));
    }

    [Fact]
    public async Task RunAsync_RedoesTheWork_AndSaysSoWhenItKeepsLosing()
    {
        var tries = 0;
        var redone = await MovieConcurrency.RunAsync(() =>
            ++tries < 3 ? throw new MovieConflictException([1]) : Task.FromResult(Javbuddy.Services.Common.OperationResult.Ok()));
        Assert.True(redone.Success);
        Assert.Equal(3, tries);

        tries = 0;
        var refused = await MovieConcurrency.RunAsync(() =>
        {
            tries++;
            throw new MovieConflictException([1]);
        });
        Assert.Equal((false, true), (refused.Success, refused.IsConflict));
        Assert.Equal(MovieConcurrency.MaxAttempts, tries);
    }
}
