using Javbuddy.Models;
using Javbuddy.Services.Movies;
using Javbuddy.Tests.TestSupport;
using Microsoft.EntityFrameworkCore;

namespace Javbuddy.Tests.Services.Movies;

public class MovieActorAssociationTests
{
    [Fact]
    public async Task SynchronizeAsync_LinksOnlyTrackedActorsNamedInTheMovieCast()
    {
        using var factory = new TestDbContextFactory();
        await using var db = await factory.CreateDbContextAsync();
        var linkedActor = new Actor { FirstName = "Yui", LastName = "Hatano" };
        var unlinkedActor = new Actor { FirstName = "Noa", LastName = "Araki" };
        var movie = new Movie { Code = "ABC-123", MetaActresses = "Hatano Yui, Untracked Actor" };
        db.AddRange(linkedActor, unlinkedActor, movie);
        await db.SaveChangesAsync();

        await MovieActorAssociation.SynchronizeAsync(db, movie);
        await db.SaveChangesAsync();

        var link = await db.MovieActors.SingleAsync();
        Assert.Equal(movie.Id, link.MovieId);
        Assert.Equal(linkedActor.Id, link.ActorId);
    }

    [Fact]
    public async Task SynchronizeAsync_ReplacesLinksWhenTheMovieCastChanges()
    {
        using var factory = new TestDbContextFactory();
        await using var db = await factory.CreateDbContextAsync();
        var previousActor = new Actor { FirstName = "Yui", LastName = "Hatano" };
        var currentActor = new Actor { FirstName = "Noa", LastName = "Araki" };
        var movie = new Movie { Code = "ABC-123", MetaActresses = "Hatano Yui" };
        db.AddRange(previousActor, currentActor, movie);
        await db.SaveChangesAsync();
        await MovieActorAssociation.SynchronizeAsync(db, movie);
        await db.SaveChangesAsync();

        movie.MetaActresses = "Araki Noa";
        await MovieActorAssociation.SynchronizeAsync(db, movie);
        await db.SaveChangesAsync();

        var link = await db.MovieActors.SingleAsync();
        Assert.Equal(currentActor.Id, link.ActorId);
    }

    [Fact]
    public async Task DeletingActor_CascadesToMovieAssociation()
    {
        using var factory = new TestDbContextFactory();
        await using var db = await factory.CreateDbContextAsync();
        var actor = new Actor { FirstName = "Yui", LastName = "Hatano" };
        var movie = new Movie { Code = "ABC-123" };
        db.AddRange(actor, movie);
        await db.SaveChangesAsync();
        db.MovieActors.Add(new MovieActor { MovieId = movie.Id, ActorId = actor.Id });
        await db.SaveChangesAsync();

        db.Actors.Remove(actor);
        await db.SaveChangesAsync();

        Assert.False(await db.MovieActors.AnyAsync());
    }

    [Fact]
    public async Task DeletingMovie_CascadesToMovieAssociation()
    {
        using var factory = new TestDbContextFactory();
        await using var db = await factory.CreateDbContextAsync();
        var actor = new Actor { FirstName = "Yui", LastName = "Hatano" };
        var movie = new Movie { Code = "ABC-123" };
        db.AddRange(actor, movie);
        await db.SaveChangesAsync();
        db.MovieActors.Add(new MovieActor { MovieId = movie.Id, ActorId = actor.Id });
        await db.SaveChangesAsync();

        db.Movies.Remove(movie);
        await db.SaveChangesAsync();

        Assert.False(await db.MovieActors.AnyAsync());
    }

    [Fact]
    public async Task SynchronizeAllAsync_SynchronizesMultipleMoviesAcrossTrackedActors()
    {
        using var factory = new TestDbContextFactory();
        await using var db = await factory.CreateDbContextAsync();
        var actor1 = new Actor { FirstName = "Yui", LastName = "Hatano" };
        var actor2 = new Actor { FirstName = "Noa", LastName = "Araki" };
        var movie1 = new Movie { Code = "ABC-123", MetaActresses = "Hatano Yui" };
        var movie2 = new Movie { Code = "DEF-456", MetaActresses = "Hatano Yui, Araki Noa" };
        var movie3 = new Movie { Code = "GHI-789", MetaActresses = "Untracked Person" };
        db.AddRange(actor1, actor2, movie1, movie2, movie3);
        await db.SaveChangesAsync();

        await MovieActorAssociation.SynchronizeAllAsync(db);
        await db.SaveChangesAsync();

        var links = await db.MovieActors.ToListAsync();
        Assert.Equal(3, links.Count);
        Assert.Contains(links, l => l.MovieId == movie1.Id && l.ActorId == actor1.Id);
        Assert.Contains(links, l => l.MovieId == movie2.Id && l.ActorId == actor1.Id);
        Assert.Contains(links, l => l.MovieId == movie2.Id && l.ActorId == actor2.Id);
    }

    [Fact]
    public async Task SynchronizeAllAsync_TracksOnlyTheLinksItChanges()
    {
        using var factory = new TestDbContextFactory();
        int staleMovieId, otherActorId;
        await using (var seed = await factory.CreateDbContextAsync())
        {
            var yui = new Actor { FirstName = "Yui", LastName = "Hatano" };
            var noa = new Actor { FirstName = "Noa", LastName = "Araki" };
            var right = new Movie { Code = "ABC-123", MetaActresses = "Hatano Yui" };
            var alsoRight = new Movie { Code = "DEF-456", MetaActresses = "Hatano Yui, Araki Noa" };
            var stale = new Movie { Code = "GHI-789", MetaActresses = "Hatano Yui" };
            seed.AddRange(yui, noa, right, alsoRight, stale);
            await seed.SaveChangesAsync();
            seed.MovieActors.AddRange(
                new MovieActor { MovieId = right.Id, ActorId = yui.Id },
                new MovieActor { MovieId = alsoRight.Id, ActorId = yui.Id },
                new MovieActor { MovieId = alsoRight.Id, ActorId = noa.Id },
                new MovieActor { MovieId = stale.Id, ActorId = yui.Id },
                // No longer in its cast text.
                new MovieActor { MovieId = stale.Id, ActorId = noa.Id });
            await seed.SaveChangesAsync();
            (staleMovieId, otherActorId) = (stale.Id, noa.Id);
        }

        await using (var db = await factory.CreateDbContextAsync())
        {
            await MovieActorAssociation.SynchronizeAllAsync(db);

            // Not every link of the library: only the links of the actor one was removed for are looked at again.
            Assert.All(db.ChangeTracker.Entries<MovieActor>(), entry => Assert.Equal(otherActorId, entry.Entity.ActorId));
            Assert.Equal([staleMovieId], db.ChangeTracker.Entries<Movie>().Select(entry => entry.Entity.Id));
        }

        await using var verify = await factory.CreateDbContextAsync();
        Assert.Equal(4, await verify.MovieActors.CountAsync());
        Assert.False(await verify.MovieActors.AnyAsync(link => link.MovieId == staleMovieId && link.ActorId == otherActorId));
    }

    [Fact]
    public async Task SynchronizeAllAsync_UpdatesUnmatchedFlagsOnMoviesTheContextDoesNotTrack()
    {
        using var factory = new TestDbContextFactory();
        var partlyMatched = new Movie { Code = "ABC-123", MetaActresses = "Hatano Yui, Untracked Person" };
        var nowMatched = new Movie { Code = "DEF-456", MetaActresses = "Hatano Yui", HasUnmatchedActors = true, UnmatchedActorNames = "Hatano Yui" };
        var unchanged = new Movie { Code = "GHI-789", MetaActresses = "Other Person", HasUnmatchedActors = true, UnmatchedActorNames = "Other Person" };
        await factory.AddRangeAsync(new Actor { FirstName = "Yui", LastName = "Hatano" }, partlyMatched, nowMatched, unchanged);
        var (partlyMatchedId, nowMatchedId, unchangedId) = (partlyMatched.Id, nowMatched.Id, unchanged.Id);

        await using (var db = await factory.CreateDbContextAsync())
        {
            await MovieActorAssociation.SynchronizeAllAsync(db);
            // Only the movies whose flags change get loaded as tracked entities.
            Assert.Equal(
                new[] { partlyMatchedId, nowMatchedId }.Order(),
                db.ChangeTracker.Entries<Movie>().Select(entry => entry.Entity.Id).Order());
            await db.SaveChangesAsync();
        }

        await using var verify = await factory.CreateDbContextAsync();
        var movies = await verify.Movies.ToDictionaryAsync(movie => movie.Id);
        Assert.True(movies[partlyMatchedId].HasUnmatchedActors);
        Assert.Equal("Untracked Person", movies[partlyMatchedId].UnmatchedActorNames);
        Assert.False(movies[nowMatchedId].HasUnmatchedActors);
        Assert.Null(movies[nowMatchedId].UnmatchedActorNames);
        Assert.True(movies[unchangedId].HasUnmatchedActors);
        Assert.Equal("Other Person", movies[unchangedId].UnmatchedActorNames);
        Assert.Equal(2, await verify.MovieActors.CountAsync());
    }

    [Fact]
    public async Task SynchronizeAllAsync_UsesUnsavedCastOfAMovieTheContextAlreadyTracks()
    {
        using var factory = new TestDbContextFactory();
        await using var db = await factory.CreateDbContextAsync();
        var actor = new Actor { FirstName = "Yui", LastName = "Hatano" };
        var movie = new Movie { Code = "ABC-123", MetaActresses = "Untracked Person" };
        db.AddRange(actor, movie);
        await db.SaveChangesAsync();

        movie.MetaActresses = "Hatano Yui";
        await MovieActorAssociation.SynchronizeAllAsync(db);
        await db.SaveChangesAsync();

        var link = await db.MovieActors.SingleAsync();
        Assert.Equal(actor.Id, link.ActorId);
        Assert.False(movie.HasUnmatchedActors);
        Assert.Null(movie.UnmatchedActorNames);
    }

    [Fact]
    public async Task SynchronizeAllAsync_UsesUnsavedClearedCastOfAMovieTheContextAlreadyTracks()
    {
        using var factory = new TestDbContextFactory();
        await using var db = await factory.CreateDbContextAsync();
        var movie = new Movie { Code = "ABC-123", MetaActresses = "Untracked Person" };
        db.AddRange(new Actor { FirstName = "Yui", LastName = "Hatano" }, movie);
        await db.SaveChangesAsync();
        await MovieActorAssociation.SynchronizeAllAsync(db);
        Assert.True(movie.HasUnmatchedActors);

        movie.MetaActresses = null;
        await MovieActorAssociation.SynchronizeAllAsync(db);

        Assert.False(movie.HasUnmatchedActors);
        Assert.Null(movie.UnmatchedActorNames);
    }

    [Fact]
    public async Task SynchronizeAsync_ClearsLinksWhenCastBecomesNullOrEmpty()
    {
        using var factory = new TestDbContextFactory();
        await using var db = await factory.CreateDbContextAsync();
        var actor = new Actor { FirstName = "Yui", LastName = "Hatano" };
        var movie = new Movie { Code = "ABC-123", MetaActresses = "Hatano Yui" };
        db.AddRange(actor, movie);
        await db.SaveChangesAsync();

        await MovieActorAssociation.SynchronizeAsync(db, movie);
        await db.SaveChangesAsync();
        Assert.True(await db.MovieActors.AnyAsync());

        movie.MetaActresses = null;
        await MovieActorAssociation.SynchronizeAsync(db, movie);
        await db.SaveChangesAsync();

        Assert.False(await db.MovieActors.AnyAsync());
    }

    [Fact]
    public async Task SynchronizeAsync_MatchesActorByJapaneseNameKanji()
    {
        using var factory = new TestDbContextFactory();
        await using var db = await factory.CreateDbContextAsync();
        var actor = new Actor { FirstName = "Yui", LastName = "Hatano", JapaneseNameKanji = "波多野結衣" };
        var movie = new Movie { Code = "ABC-123", MetaActresses = "波多野結衣" };
        db.AddRange(actor, movie);
        await db.SaveChangesAsync();

        await MovieActorAssociation.SynchronizeAsync(db, movie);
        await db.SaveChangesAsync();

        var link = await db.MovieActors.SingleAsync();
        Assert.Equal(actor.Id, link.ActorId);
    }

    [Fact]
    public async Task SynchronizeAsync_MatchesActorByReversedNameOrder()
    {
        using var factory = new TestDbContextFactory();
        await using var db = await factory.CreateDbContextAsync();
        var actor = new Actor { FirstName = "Yui", LastName = "Hatano" };
        var movie = new Movie { Code = "ABC-123", MetaActresses = "Yui Hatano" };
        db.AddRange(actor, movie);
        await db.SaveChangesAsync();

        await MovieActorAssociation.SynchronizeAsync(db, movie);
        await db.SaveChangesAsync();

        var link = await db.MovieActors.SingleAsync();
        Assert.Equal(actor.Id, link.ActorId);
    }

    [Fact]
    public async Task SynchronizeAsync_MatchesActorByJapaneseKanjiIgnoringInternalSpaces()
    {
        using var factory = new TestDbContextFactory();
        await using var db = await factory.CreateDbContextAsync();
        var actor = new Actor { FirstName = "Noa", LastName = "Araki", JapaneseNameKanji = "新木希空" };
        var movie = new Movie { Code = "ABC-123", MetaActresses = "新木 希空" };
        db.AddRange(actor, movie);
        await db.SaveChangesAsync();

        await MovieActorAssociation.SynchronizeAsync(db, movie);
        await db.SaveChangesAsync();

        var link = await db.MovieActors.SingleAsync();
        Assert.Equal(actor.Id, link.ActorId);
    }

    [Fact]
    public async Task SynchronizeAsync_FlagsUnmatchedActorNames()
    {
        using var factory = new TestDbContextFactory();
        await using var db = await factory.CreateDbContextAsync();
        var linkedActor = new Actor { FirstName = "Yui", LastName = "Hatano" };
        var movie = new Movie { Code = "ABC-123", MetaActresses = "Hatano Yui, Untracked Actor" };
        db.AddRange(linkedActor, movie);
        await db.SaveChangesAsync();

        await MovieActorAssociation.SynchronizeAsync(db, movie);
        await db.SaveChangesAsync();

        Assert.True(movie.HasUnmatchedActors);
        Assert.Equal("Untracked Actor", movie.UnmatchedActorNames);
    }

    [Fact]
    public async Task SynchronizeAsync_ClearsUnmatchedActorsWhenCastFullyMatches()
    {
        using var factory = new TestDbContextFactory();
        await using var db = await factory.CreateDbContextAsync();
        var actor = new Actor { FirstName = "Yui", LastName = "Hatano" };
        var movie = new Movie { Code = "ABC-123", MetaActresses = "Untracked Actor", HasUnmatchedActors = true, UnmatchedActorNames = "Untracked Actor" };
        db.AddRange(actor, movie);
        await db.SaveChangesAsync();

        movie.MetaActresses = "Hatano Yui";
        await MovieActorAssociation.SynchronizeAsync(db, movie);
        await db.SaveChangesAsync();

        Assert.False(movie.HasUnmatchedActors);
        Assert.Null(movie.UnmatchedActorNames);
    }

    [Fact]
    public async Task SynchronizeAsync_LeavesUnmatchedActorsFalseWhenCastIsEmpty()
    {
        using var factory = new TestDbContextFactory();
        await using var db = await factory.CreateDbContextAsync();
        var movie = new Movie { Code = "ABC-123", MetaActresses = null };
        db.Add(movie);
        await db.SaveChangesAsync();

        await MovieActorAssociation.SynchronizeAsync(db, movie);
        await db.SaveChangesAsync();

        Assert.False(movie.HasUnmatchedActors);
        Assert.Null(movie.UnmatchedActorNames);
    }

    [Fact]
    public async Task SynchronizeAsync_MatchesActorByAlias()
    {
        using var factory = new TestDbContextFactory();
        await using var db = await factory.CreateDbContextAsync();
        var actor = new Actor { FirstName = "Yua", LastName = "Mikami" };
        actor.Aliases.Add(new ActorAlias { Name = "Alternate Stage Name" });
        var movie = new Movie { Code = "ABC-123", MetaActresses = "Alternate Stage Name" };
        db.AddRange(actor, movie);
        await db.SaveChangesAsync();

        await MovieActorAssociation.SynchronizeAsync(db, movie);
        await db.SaveChangesAsync();

        var link = await db.MovieActors.SingleAsync();
        Assert.Equal(actor.Id, link.ActorId);
    }

    [Fact]
    public async Task SynchronizeAsync_CollapsesAnAliasNextToTheMainNameOntoTheMainName()
    {
        using var factory = new TestDbContextFactory();
        await using var db = await factory.CreateDbContextAsync();
        var actor = new Actor { FirstName = "Yua", LastName = "Mikami", JapaneseNameKanji = "三上悠亜" };
        actor.Aliases.Add(new ActorAlias { Name = "Riona Minami" });
        var movie = new Movie { Code = "ABC-123", MetaActresses = "Mikami Yua, Riona Minami, 三上 悠亜, Untracked Actor" };
        db.AddRange(actor, movie);
        await db.SaveChangesAsync();

        await MovieActorAssociation.SynchronizeAsync(db, movie);
        await db.SaveChangesAsync();

        Assert.Equal("Mikami Yua, Untracked Actor", movie.MetaActresses);
        Assert.Equal(actor.Id, (await db.MovieActors.SingleAsync()).ActorId);
        Assert.Equal("Untracked Actor", movie.UnmatchedActorNames);
    }

    [Fact]
    public async Task SynchronizeAsync_RenamesALoneAliasOrOtherIdentityToTheMainName()
    {
        using var factory = new TestDbContextFactory();
        await using var db = await factory.CreateDbContextAsync();
        var yua = new Actor { FirstName = "Yua", LastName = "Mikami" };
        yua.Aliases.Add(new ActorAlias { Name = "Riona Minami" });
        var yui = new Actor { FirstName = "Yui", LastName = "Hatano" };
        var movie = new Movie { Code = "ABC-123", MetaActresses = "Riona Minami, Yui Hatano" };
        db.AddRange(yua, yui, movie);
        await db.SaveChangesAsync();

        await MovieActorAssociation.SynchronizeAsync(db, movie);

        Assert.Equal("Mikami Yua, Hatano Yui", movie.MetaActresses);
    }

    [Fact]
    public async Task SynchronizeAsync_KeepsANameMatchingSeveralActorsAsWritten()
    {
        using var factory = new TestDbContextFactory();
        await using var db = await factory.CreateDbContextAsync();
        var first = new Actor { FirstName = "Yua", LastName = "Mikami" };
        first.Aliases.Add(new ActorAlias { Name = "Shared Name" });
        var second = new Actor { FirstName = "Yui", LastName = "Hatano" };
        second.Aliases.Add(new ActorAlias { Name = "Shared Name" });
        var movie = new Movie { Code = "ABC-123", MetaActresses = "Shared Name" };
        db.AddRange(first, second, movie);
        await db.SaveChangesAsync();

        await MovieActorAssociation.SynchronizeAsync(db, movie);
        await db.SaveChangesAsync();

        Assert.Equal("Shared Name", movie.MetaActresses);
        Assert.Equal(2, await db.MovieActors.CountAsync());
    }

    [Fact]
    public async Task SynchronizeAsync_KeepsANameWhoseMainNameIsAlsoAnotherActorsAlias()
    {
        using var factory = new TestDbContextFactory();
        await using var db = await factory.CreateDbContextAsync();
        var yua = new Actor { FirstName = "Yua", LastName = "Mikami" };
        yua.Aliases.Add(new ActorAlias { Name = "Riona Minami" });
        var other = new Actor { FirstName = "Yui", LastName = "Hatano" };
        other.Aliases.Add(new ActorAlias { Name = "MikamiYua" });
        var movie = new Movie { Code = "ABC-123", MetaActresses = "Riona Minami" };
        db.AddRange(yua, other, movie);
        await db.SaveChangesAsync();

        await MovieActorAssociation.SynchronizeAsync(db, movie);
        await db.SaveChangesAsync();
        await MovieActorAssociation.SynchronizeAsync(db, movie);
        await db.SaveChangesAsync();

        // Rewriting to "Mikami Yua" would make the second sync link Hatano Yui as well.
        Assert.Equal("Riona Minami", movie.MetaActresses);
        Assert.Equal(yua.Id, (await db.MovieActors.SingleAsync()).ActorId);
    }

    [Fact]
    public async Task SynchronizeAsync_CollapsesRepeatsIgnoringCaseAndKeepsAnAmbiguousNameBesideThem()
    {
        using var factory = new TestDbContextFactory();
        await using var db = await factory.CreateDbContextAsync();
        var yua = new Actor { FirstName = "Yua", LastName = "Mikami" };
        yua.Aliases.Add(new ActorAlias { Name = "Shared Name" });
        var yui = new Actor { FirstName = "Yui", LastName = "Hatano" };
        yui.Aliases.Add(new ActorAlias { Name = "Shared Name" });
        var movie = new Movie { Code = "ABC-123", MetaActresses = "mikami yua, Mikami Yua, Shared Name, Untracked, UNTRACKED" };
        db.AddRange(yua, yui, movie);
        await db.SaveChangesAsync();

        await MovieActorAssociation.SynchronizeAsync(db, movie);

        Assert.Equal("Mikami Yua, Shared Name, Untracked", movie.MetaActresses);
        Assert.Equal("Untracked", movie.UnmatchedActorNames);
    }

    [Fact]
    public async Task SynchronizeAllAsync_NormalizesTheUnsavedCastOfAMovieTheContextAlreadyTracks()
    {
        using var factory = new TestDbContextFactory();
        await using var db = await factory.CreateDbContextAsync();
        var actor = new Actor { FirstName = "Yua", LastName = "Mikami" };
        actor.Aliases.Add(new ActorAlias { Name = "Riona Minami" });
        var movie = new Movie { Code = "ABC-123", MetaActresses = "Untracked Person" };
        db.AddRange(actor, movie);
        await db.SaveChangesAsync();

        movie.MetaActresses = "Mikami Yua, Riona Minami";
        await MovieActorAssociation.SynchronizeAllAsync(db);
        await db.SaveChangesAsync();

        Assert.Equal("Mikami Yua", movie.MetaActresses);
        Assert.Equal(actor.Id, (await db.MovieActors.SingleAsync()).ActorId);
    }

    [Fact]
    public async Task NormalizeCastAsync_ReturnsTheCastAsASyncWouldStoreItWithoutChangingAnything()
    {
        using var factory = new TestDbContextFactory();
        await using var db = await factory.CreateDbContextAsync();
        var actor = new Actor { FirstName = "Yua", LastName = "Mikami" };
        actor.Aliases.Add(new ActorAlias { Name = "Riona Minami" });
        db.Add(actor);
        await db.SaveChangesAsync();

        Assert.Equal("Mikami Yua, Untracked", await MovieActorAssociation.NormalizeCastAsync(db, "Riona Minami, Mikami Yua, Untracked"));
        Assert.Null(await MovieActorAssociation.NormalizeCastAsync(db, null));
        Assert.False(db.ChangeTracker.HasChanges());
    }

    [Fact]
    public async Task SynchronizeAsync_LeavesAnAlreadyNormalizedCastStringUntouched()
    {
        using var factory = new TestDbContextFactory();
        await using var db = await factory.CreateDbContextAsync();
        var movie = new Movie { Code = "ABC-123", MetaActresses = "Hatano Yui、Untracked Actor" };
        db.AddRange(new Actor { FirstName = "Yui", LastName = "Hatano" }, movie);
        await db.SaveChangesAsync();

        await MovieActorAssociation.SynchronizeAsync(db, movie);

        Assert.Equal("Hatano Yui、Untracked Actor", movie.MetaActresses);
    }

    [Fact]
    public async Task SynchronizeAllAsync_NormalizesTheCastOfMoviesTheContextDoesNotTrack()
    {
        using var factory = new TestDbContextFactory();
        var actor = new Actor { FirstName = "Yua", LastName = "Mikami" };
        actor.Aliases.Add(new ActorAlias { Name = "Riona Minami" });
        var duplicated = new Movie { Code = "ABC-123", MetaActresses = "Mikami Yua, Riona Minami" };
        var clean = new Movie { Code = "DEF-456", MetaActresses = "Mikami Yua" };
        clean.MovieActors.Add(new MovieActor { Actor = actor });
        await factory.AddRangeAsync(actor, duplicated, clean);
        var (duplicatedId, cleanId) = (duplicated.Id, clean.Id);

        await using (var db = await factory.CreateDbContextAsync())
        {
            await MovieActorAssociation.SynchronizeAllAsync(db);
            Assert.Equal([duplicatedId], db.ChangeTracker.Entries<Movie>().Select(entry => entry.Entity.Id));
            await db.SaveChangesAsync();
        }

        await using var verify = await factory.CreateDbContextAsync();
        Assert.Equal("Mikami Yua", (await verify.Movies.SingleAsync(movie => movie.Id == duplicatedId)).MetaActresses);
        Assert.Equal("Mikami Yua", (await verify.Movies.SingleAsync(movie => movie.Id == cleanId)).MetaActresses);
    }

    [Fact]
    public async Task SynchronizeActorsAsync_ReadCount_DoesNotGrowWithTheActorsNames()
    {
        var selects = new SelectCommandCounter();
        using var factory = new TestDbContextFactory(selects);
        var one = new Actor { FirstName = "Aika", Aliases = { new ActorAlias { Name = "Aika 1" } } };
        var many = new Actor { FirstName = "Rin" };
        foreach (var i in Enumerable.Range(1, 12)) many.Aliases.Add(new ActorAlias { Name = $"Rin {i}" });
        await factory.AddRangeAsync(one, many, new Movie { Code = "ABC-001", MetaActresses = "Aika 1" }, new Movie { Code = "ABC-002", MetaActresses = "Rin 12" });

        async Task<int> CountAsync(int actorId)
        {
            await using var db = await factory.CreateDbContextAsync();
            selects.Reset();
            await MovieActorAssociation.SynchronizeActorsAsync(db, [actorId]);
            return selects.Count;
        }

        Assert.Equal(await CountAsync(one.Id), await CountAsync(many.Id));
        await using var check = await factory.CreateDbContextAsync();
        Assert.Equal(["Aika", "Rin"], await check.Movies.OrderBy(m => m.Id).Select(m => m.MetaActresses!).ToListAsync());
        Assert.Equal(2, await check.MovieActors.CountAsync());
    }

    /// <summary>An alias matches whatever its case and spaces, also where the database itself only folds ASCII letters.</summary>
    [Theory]
    [InlineData("Zoé Élan", "zoÉ élan")]
    [InlineData("ＹＵＩ", "ｙｕｉ")]
    [InlineData("山田 花子", "山田\u3000花子")]
    [InlineData("山田\u3000花子", "山田花子")]
    [InlineData("100% Yui_", "100%YUI_")]
    public async Task SynchronizeActorsAsync_FindsAnUnlinkedMovie_ByAnAliasInAnotherCaseOrSpacing(string alias, string credited)
    {
        using var factory = new TestDbContextFactory();
        var actor = new Actor { FirstName = "Noa", LastName = "Araki", Aliases = { new ActorAlias { Name = alias } } };
        await factory.AddRangeAsync(actor,
            new Movie { Code = "ABC-001", MetaActresses = $"Someone Else, {credited}" },
            new Movie { Code = "ABC-002", MetaActresses = "Someone Else" },
            new Movie { Code = "ABC-003" });

        await using (var db = await factory.CreateDbContextAsync())
        {
            await MovieActorAssociation.SynchronizeActorsAsync(db, [actor.Id]);
        }

        await using var check = await factory.CreateDbContextAsync();
        Assert.Equal("ABC-001", Assert.Single(await check.MovieActors.Select(l => l.Movie.Code).ToListAsync()));
        Assert.Equal("Someone Else, Araki Noa", await check.Movies.Where(m => m.Code == "ABC-001").Select(m => m.MetaActresses).SingleAsync());
    }
}
