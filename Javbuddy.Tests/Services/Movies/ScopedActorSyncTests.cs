using Javbuddy.Data;
using Javbuddy.Models;
using Javbuddy.Services.ActorEnrichment;
using Javbuddy.Services.Actors;
using Javbuddy.Services.Movies;
using Javbuddy.Tests.TestSupport;
using Microsoft.EntityFrameworkCore;
using NSubstitute;

namespace Javbuddy.Tests.Services.Movies;

/// <summary>An actor edit now re-syncs only the movies it can reach. Each test runs the edit through the real
/// service, then a full library sync, and expects the full sync to find nothing left to change: the scoped
/// result is exactly what <see cref="MovieActorAssociation.SynchronizeAllAsync"/> produces.</summary>
public class ScopedActorSyncTests
{
    private static async Task<(int Id, string Cast)[]> SnapshotAsync(IDbContextFactory<AppDbContext> factory)
    {
        await using var db = await factory.CreateDbContextAsync();
        var movies = await db.Movies.AsNoTracking().OrderBy(m => m.Id).ToListAsync();
        var links = await db.MovieActors.AsNoTracking().ToListAsync();
        return movies.Select(m => (m.Id, string.Join('|',
            m.MetaActresses, m.HasUnmatchedActors, m.UnmatchedActorNames,
            string.Join(',', links.Where(l => l.MovieId == m.Id).Select(l => l.ActorId).Order())))).ToArray();
    }

    private static async Task SyncFullAsync(IDbContextFactory<AppDbContext> factory)
    {
        await using var db = await factory.CreateDbContextAsync();
        await MovieActorAssociation.SynchronizeAllAsync(db);
        await db.SaveChangesAsync();
    }

    private static async Task AssertScopedMatchesFullAsync(IDbContextFactory<AppDbContext> factory)
    {
        var scoped = await SnapshotAsync(factory);
        await SyncFullAsync(factory);
        Assert.Equal(await SnapshotAsync(factory), scoped);
    }

    /// <summary>A synced library: <c>actors</c> are by first name, <c>casts</c> are the movies' cast text.</summary>
    private static async Task<(TestDbContextFactory Factory, Dictionary<string, int> ActorIds)> SeedAsync(
        IEnumerable<Actor> actors, params string?[] casts)
    {
        var factory = new TestDbContextFactory();
        await using var db = await factory.CreateDbContextAsync();
        var actorList = actors.ToList();
        db.Actors.AddRange(actorList);
        db.Movies.AddRange(casts.Select((cast, i) => new Movie { Code = $"ABC-{i + 1:000}", MetaActresses = cast }));
        await db.SaveChangesAsync();
        await MovieActorAssociation.SynchronizeAllAsync(db);
        await db.SaveChangesAsync();
        return (factory, actorList.ToDictionary(a => a.FirstName!, a => a.Id));
    }

    private static ActorUpdateModel Model(Actor actor, Action<ActorUpdateModel> edit)
    {
        var model = new ActorUpdateModel
        {
            Id = actor.Id,
            FirstName = actor.FirstName!,
            LastName = actor.LastName,
            JapaneseNameKanji = actor.JapaneseNameKanji,
            JapaneseNameKana = actor.JapaneseNameKana,
            R18DevName = actor.R18DevName
        };
        edit(model);
        return model;
    }

    [Fact]
    public async Task Rename_MatchesAFullSync()
    {
        var (factory, ids) = await SeedAsync(
            [new Actor { FirstName = "Yui", LastName = "Hatano" }, new Actor { FirstName = "Noa", LastName = "Araki" }],
            "Hatano Yui", "Hatano Yui, Araki Noa", "Araki Noa", "Someone Else", null);
        using var _ = factory;
        await using (var db = await factory.CreateDbContextAsync())
        {
            var actor = await db.Actors.AsNoTracking().SingleAsync(a => a.Id == ids["Yui"]);
            var result = await TestServices.ActorService(factory).UpdateAsync(Model(actor, m => m.FirstName = "Yuu"));
            Assert.True(result.Success);
        }

        await AssertScopedMatchesFullAsync(factory);
        await using var verify = await factory.CreateDbContextAsync();
        Assert.Equal(2, await verify.MovieActors.CountAsync(l => l.ActorId == ids["Yui"]));
        Assert.Equal("Hatano Yuu", (await verify.Movies.SingleAsync(m => m.Code == "ABC-001")).MetaActresses);
    }

    [Fact]
    public async Task EditingAKanjiName_LinksMoviesCreditedWithOrWithoutTheSpace()
    {
        var (factory, ids) = await SeedAsync(
            [new Actor { FirstName = "Yui", LastName = "Hatano" }, new Actor { FirstName = "Noa", LastName = "Araki" }],
            "波多野 結衣", "波多野\u3000結衣, Araki Noa", "波多野結衣", "Noise");
        using var _ = factory;
        await using (var db = await factory.CreateDbContextAsync())
        {
            var actor = await db.Actors.AsNoTracking().SingleAsync(a => a.Id == ids["Yui"]);
            Assert.True((await TestServices.ActorService(factory).UpdateAsync(Model(actor, m => m.JapaneseNameKanji = "波多野結衣"))).Success);
        }

        await AssertScopedMatchesFullAsync(factory);
        await using var verify = await factory.CreateDbContextAsync();
        Assert.Equal(3, await verify.MovieActors.CountAsync(l => l.ActorId == ids["Yui"]));
    }

    [Fact]
    public async Task AddingAnAlias_LinksMoviesCreditedUnderItIgnoringCase()
    {
        var (factory, ids) = await SeedAsync(
            [new Actor { FirstName = "Yui", LastName = "Hatano" }, new Actor { FirstName = "Noa", LastName = "Araki" }],
            "KAORU Mori", "Noise", "kaoru mori, Araki Noa", "Hatano Yui");
        using var _ = factory;

        var result = await TestServices.ActorService(factory).AddAliasAsync(ids["Yui"], "Kaoru Mori");

        Assert.True(result.Success);
        await AssertScopedMatchesFullAsync(factory);
        await using var verify = await factory.CreateDbContextAsync();
        Assert.Equal(3, await verify.MovieActors.CountAsync(l => l.ActorId == ids["Yui"]));
    }

    [Fact]
    public async Task RemovingAnAlias_UnlinksMoviesCreditedOnlyUnderIt()
    {
        var yui = new Actor { FirstName = "Yui", LastName = "Hatano" };
        var alias = new ActorAlias { Name = "Kaoru Mori" };
        yui.Aliases.Add(alias);
        var (factory, ids) = await SeedAsync([yui, new Actor { FirstName = "Noa", LastName = "Araki" }],
            "Kaoru Mori", "Kaoru Mori, Araki Noa", "Noise", "Hatano Yui, Araki Noa");
        using var _ = factory;
        // The sync tidied the alias credits to the main name; put one back so removing the alias has a movie to unlink.
        await using (var db = await factory.CreateDbContextAsync())
        {
            await db.Movies.Where(m => m.Code == "ABC-003").ExecuteUpdateAsync(s => s.SetProperty(m => m.MetaActresses, "Hatano Yui"));
        }

        var result = await TestServices.ActorService(factory).RemoveAliasAsync(ids["Yui"], alias.Id);

        Assert.True(result.Success);
        await AssertScopedMatchesFullAsync(factory);
    }

    [Fact]
    public async Task Delete_MatchesAFullSync()
    {
        var (factory, ids) = await SeedAsync(
            [new Actor { FirstName = "Yui", LastName = "Hatano" }, new Actor { FirstName = "Noa", LastName = "Araki" }],
            "Hatano Yui", "Hatano Yui, Araki Noa", "Araki Noa", "Noise");
        using var _ = factory;

        await TestServices.ActorService(factory).DeleteAsync(ids["Yui"]);

        await AssertScopedMatchesFullAsync(factory);
        await using var verify = await factory.CreateDbContextAsync();
        var movie = await verify.Movies.SingleAsync(m => m.Code == "ABC-001");
        Assert.True(movie.HasUnmatchedActors);
        Assert.Equal("Hatano Yui", movie.UnmatchedActorNames);
    }

    [Fact]
    public async Task Merge_MatchesAFullSync()
    {
        var (factory, ids) = await SeedAsync(
            [new Actor { FirstName = "Yui", LastName = "Hatano" },
             new Actor { FirstName = "Kaoru", LastName = "Mori", JapaneseNameKanji = "森 薫" },
             new Actor { FirstName = "Noa", LastName = "Araki" }],
            "Hatano Yui", "Mori Kaoru, Araki Noa", "森薫", "Hatano Yui, Mori Kaoru", "Noise");
        using var _ = factory;

        var result = await TestServices.ActorMergeService(factory).MergeAsync(ids["Kaoru"], ids["Yui"]);

        Assert.True(result.Success);
        await AssertScopedMatchesFullAsync(factory);
        await using var verify = await factory.CreateDbContextAsync();
        Assert.Equal(4, await verify.MovieActors.CountAsync(l => l.ActorId == ids["Yui"]));
    }

    [Fact]
    public async Task EditingAnActorWhoseNameCollidesWithAnother_MatchesAFullSync()
    {
        // Noa also answers to "Julia", which makes that name ambiguous, so the movie credited "Kyoko" (Julia's alias)
        // keeps that wording. Dropping Noa's "Julia" makes it unambiguous again and tidies the movie to "Julia", though
        // the movie names nothing of Noa's: only its link to Julia reaches it.
        var julia = new Actor { FirstName = "Julia" };
        julia.Aliases.Add(new ActorAlias { Name = "Kyoko" });
        var (factory, ids) = await SeedAsync(
            [julia, new Actor { FirstName = "Noa", LastName = "Araki", JapaneseNameKanji = "Julia" }],
            "Kyoko", "Araki Noa", "Noise");
        using var _ = factory;
        await using (var seeded = await factory.CreateDbContextAsync())
        {
            Assert.Equal("Kyoko", (await seeded.Movies.SingleAsync(m => m.Code == "ABC-001")).MetaActresses);
        }
        await using (var db = await factory.CreateDbContextAsync())
        {
            var noa = await db.Actors.AsNoTracking().SingleAsync(a => a.Id == ids["Noa"]);
            Assert.True((await TestServices.ActorService(factory).UpdateAsync(Model(noa, m => m.JapaneseNameKanji = null))).Success);
        }

        await AssertScopedMatchesFullAsync(factory);
        await using var verify = await factory.CreateDbContextAsync();
        Assert.Equal("Julia", (await verify.Movies.SingleAsync(m => m.Code == "ABC-001")).MetaActresses);
    }

    /// <summary>Noa's alias "HatanoYui" is Yui's main name without its space, which makes that name ambiguous, so the
    /// movie credited "Y-chan" (Yui's alias) keeps that wording and is linked to Yui only.</summary>
    private static Task<(TestDbContextFactory Factory, Dictionary<string, int> ActorIds)> SeedSpacelessCollisionAsync(Actor noa)
    {
        var yui = new Actor { FirstName = "Yui", LastName = "Hatano" };
        yui.Aliases.Add(new ActorAlias { Name = "Y-chan" });
        return SeedAsync([yui, noa], "Y-chan", "Noise");
    }

    [Fact]
    public async Task RemovingAnAliasThatMadeAnotherActorsNameAmbiguous_MatchesAFullSync()
    {
        var noa = new Actor { FirstName = "Noa", LastName = "Araki" };
        var alias = new ActorAlias { Name = "HatanoYui" };
        noa.Aliases.Add(alias);
        var (factory, ids) = await SeedSpacelessCollisionAsync(noa);
        using var _ = factory;
        await using (var seeded = await factory.CreateDbContextAsync())
        {
            Assert.Equal("Y-chan", (await seeded.Movies.SingleAsync(m => m.Code == "ABC-001")).MetaActresses);
        }

        Assert.True((await TestServices.ActorService(factory).RemoveAliasAsync(ids["Noa"], alias.Id)).Success);

        await AssertScopedMatchesFullAsync(factory);
        await using var verify = await factory.CreateDbContextAsync();
        Assert.Equal("Hatano Yui", (await verify.Movies.SingleAsync(m => m.Code == "ABC-001")).MetaActresses);
    }

    [Fact]
    public async Task DeletingAnActorWhoseNameMadeAnotherActorsNameAmbiguous_MatchesAFullSync()
    {
        var (factory, ids) = await SeedSpacelessCollisionAsync(new Actor { FirstName = "Noa", JapaneseNameKanji = "HatanoYui" });
        using var _ = factory;

        await TestServices.ActorService(factory).DeleteAsync(ids["Noa"]);

        await AssertScopedMatchesFullAsync(factory);
        await using var verify = await factory.CreateDbContextAsync();
        Assert.Equal("Hatano Yui", (await verify.Movies.SingleAsync(m => m.Code == "ABC-001")).MetaActresses);
    }

    [Fact]
    public async Task EnrichmentOverwritingANameThatMadeAnotherActorsNameAmbiguous_MatchesAFullSync()
    {
        var (factory, ids) = await SeedSpacelessCollisionAsync(new Actor { FirstName = "Noa", JapaneseNameKanji = "HatanoYui" });
        using var _ = factory;
        var source = Substitute.For<IActorMetadataSource>();
        source.SourceName.Returns("Local");
        source.CanAutoEnrich.Returns(true);
        source.IsAvailableAsync(Arg.Any<CancellationToken>()).Returns(true);
        source.LookupAsync(Arg.Any<ActorEnrichmentContext>(), Arg.Any<CancellationToken>())
            .Returns(new ActorMetadataResult { SourceName = "Local", JapaneseNameKanji = "新井乃亜" });

        var result = await TestServices.ActorEnrichmentService([source], factory)
            .EnrichActorAsync(ids["Noa"], new ActorEnrichmentOptions { OverwriteExisting = true });

        Assert.True(result.Success);
        await AssertScopedMatchesFullAsync(factory);
        await using var verify = await factory.CreateDbContextAsync();
        Assert.Equal("Hatano Yui", (await verify.Movies.SingleAsync(m => m.Code == "ABC-001")).MetaActresses);
    }

    [Theory]
    [InlineData("émilie noir", "Émilie Noir")]
    [InlineData("ｙｕｉ", "ＹＵＩ")]
    [InlineData("σοφία", "ΣΟΦΊΑ")]
    public async Task AddingAnAlias_LinksMoviesCreditedUnderItInAnotherCaseOfANonAsciiLetter(string alias, string credit)
    {
        // The matcher ignores case for every letter; SQLite's LIKE only for ASCII ones.
        var (factory, ids) = await SeedAsync(
            [new Actor { FirstName = "Yui", LastName = "Hatano" }],
            credit, "Noise");
        using var _ = factory;

        Assert.True((await TestServices.ActorService(factory).AddAliasAsync(ids["Yui"], alias)).Success);

        await AssertScopedMatchesFullAsync(factory);
        await using var verify = await factory.CreateDbContextAsync();
        Assert.Equal(1, await verify.MovieActors.CountAsync(l => l.ActorId == ids["Yui"]));
    }

    [Theory]
    [InlineData("100%_Real")]
    [InlineData("A_B")]
    [InlineData("Back\\slash")]
    public async Task WildcardCharactersInANameAreMatchedLiterally(string name)
    {
        // "AxB"/"100x" would match an unescaped _ or %, and must stay out of the edited actor's reach.
        var (factory, ids) = await SeedAsync(
            [new Actor { FirstName = "Yui", LastName = "Hatano" }],
            name, "A.B", "AxB", "100 Anything Real", "Noise");
        using var _ = factory;

        var result = await TestServices.ActorService(factory).AddAliasAsync(ids["Yui"], name);

        Assert.True(result.Success);
        await AssertScopedMatchesFullAsync(factory);
        await using var verify = await factory.CreateDbContextAsync();
        var linked = await verify.MovieActors.Where(l => l.ActorId == ids["Yui"]).Select(l => l.MovieId).ToListAsync();
        Assert.Equal([(await verify.Movies.SingleAsync(m => m.Code == "ABC-001")).Id], linked);
    }

    [Fact]
    public async Task SynchronizeActorsAsync_ReachesOnlyTheMoviesTheActorCanChange()
    {
        var (factory, ids) = await SeedAsync([new Actor { FirstName = "Yui", LastName = "Hatano" }], "Hatano Yui", "Noise");
        using var _ = factory;
        await using var db = await factory.CreateDbContextAsync();
        // A stale flag on a movie that has nothing to do with the actor: only a library-wide sync would repair it.
        await db.Movies.Where(m => m.Code == "ABC-002").ExecuteUpdateAsync(s => s.SetProperty(m => m.UnmatchedActorNames, "stale"));
        await db.Movies.Where(m => m.Code == "ABC-001").ExecuteUpdateAsync(s => s.SetProperty(m => m.UnmatchedActorNames, "stale"));

        await MovieActorAssociation.SynchronizeActorsAsync(db, [ids["Yui"]]);
        await db.SaveChangesAsync();

        Assert.Equal("stale", (await db.Movies.AsNoTracking().SingleAsync(m => m.Code == "ABC-002")).UnmatchedActorNames);
        Assert.Null((await db.Movies.AsNoTracking().SingleAsync(m => m.Code == "ABC-001")).UnmatchedActorNames);
    }
}
