using System.Data.Common;
using Javbuddy.Models;
using Javbuddy.Services.Tags;
using Javbuddy.Tests.TestSupport;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace Javbuddy.Tests.Services.Tags;

/// <summary>The whole-library and batch paths of <see cref="TagNormalization"/> give what the per-movie call gives,
/// without loading the whole library's links at once.</summary>
[Collection(TagCatalogIsolatedCollection.Name)]
[Trait(SerialTests.Trait, SerialTests.Value)]
public class TagNormalizationBatchTests
{
    private const int MovieCount = 600; // More than one library chunk (500).
    private const int SceneMovieCount = 520;

    /// <summary>Movies carrying raw genres, a replacement rule ("Old" → "New"), an ignored genre ("Junk"), and links
    /// left over from before the rule existed (every other one passing down).</summary>
    private static async Task SeedAsync(TestDbContextFactory factory, bool withScenes = false)
    {
        await using var db = await factory.CreateDbContextAsync();
        var newTag = new Tag { Name = "New" };
        var oldTag = new Tag { Name = "Old" };
        db.Tags.AddRange(newTag, oldTag);
        db.Movies.AddRange(Enumerable.Range(0, MovieCount).Select(i => new Movie
        {
            Code = $"PAR-{i:0000}",
            MetaGenres = i % 3 == 0 ? "Old, Junk, Solo" : i % 3 == 1 ? "New, Brand New" : "Solo, Old",
        }));
        await db.SaveChangesAsync();

        db.TagReplacementRules.Add(new TagReplacementRule { SourceValue = "Old", MatchMode = TagMatchMode.CaseInsensitive, TargetTagId = newTag.Id });
        db.IgnoredTags.Add(new IgnoredTag { Value = "Junk", MatchMode = TagMatchMode.CaseInsensitive });
        var movies = await db.Movies.OrderBy(m => m.Id).ToListAsync();
        foreach (var (movie, index) in movies.Select((m, i) => (m, i)))
        {
            db.MovieTags.Add(new MovieTag { MovieId = movie.Id, TagId = oldTag.Id, PropagatesDown = index % 2 == 0 });
        }
        await db.SaveChangesAsync();

        if (!withScenes) return;

        // Scenes in more than one chunk, each tagged with the repointed and the ignored tag.
        var junk = new Tag { Name = "Junk" };
        db.Tags.Add(junk);
        await db.SaveChangesAsync();
        var scenes = movies.Take(SceneMovieCount).Select(movie => new Scene { MovieId = movie.Id, StartSeconds = 0 }).ToList();
        db.Scenes.AddRange(scenes);
        await db.SaveChangesAsync();
        foreach (var scene in scenes)
        {
            db.SceneTags.Add(new SceneTag { SceneId = scene.Id, TagId = oldTag.Id, PropagatesDown = scene.MovieId % 2 == 0 });
            db.SceneTags.Add(new SceneTag { SceneId = scene.Id, TagId = junk.Id });
            if (scene.MovieId % 4 == 0) db.SceneTags.Add(new SceneTag { SceneId = scene.Id, TagId = newTag.Id });
        }
        await db.SaveChangesAsync();
    }

    private static async Task<string> SnapshotAsync(TestDbContextFactory factory)
    {
        await using var db = await factory.CreateDbContextAsync();
        var movieLinks = await db.MovieTags
            .Select(l => new { Code = l.Movie.Code, Tag = l.Tag.Name, l.IsExplicit, l.FromClips, l.PropagatesDown })
            .ToListAsync();
        var genres = await db.Movies.OrderBy(m => m.Code).Select(m => m.Code + "=" + m.MetaGenres).ToListAsync();
        var sceneLinks = await db.SceneTags
            .Select(l => new { Code = l.Scene.Movie.Code, Tag = l.Tag.Name, l.PropagatesDown })
            .ToListAsync();
        var tags = await db.Tags.OrderBy(t => t.Name).Select(t => t.Name).ToListAsync();
        return string.Join('\n', tags)
            + "\n--\n" + string.Join('\n', genres)
            + "\n--\n" + string.Join('\n', movieLinks.Select(l => $"{l.Code}|{l.Tag}|{l.IsExplicit}|{l.FromClips}|{l.PropagatesDown}").Order(StringComparer.Ordinal))
            + "\n--\n" + string.Join('\n', sceneLinks.Select(l => $"{l.Code}|{l.Tag}|{l.PropagatesDown}").Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task ApplyToLibraryAsync_SkipsAMovieDeletedWhileItRuns()
    {
        var deletion = new BeforeNextTransaction();
        using var factory = new TestDbContextFactory(deletion);
        await using (var db = await factory.CreateDbContextAsync())
        {
            // A genre with no tag yet, so the pass has a link to add and a changed genre text to save for each.
            db.Tags.Add(new Tag { Name = "New" });
            await db.SaveChangesAsync();
            db.TagReplacementRules.Add(new TagReplacementRule { SourceValue = "Old", TargetTagId = db.Tags.Single().Id });
            db.Movies.AddRange(new Movie { Code = "KEEP-001", MetaGenres = "Old" }, new Movie { Code = "GONE-001", MetaGenres = "Old" });
            await db.SaveChangesAsync();
        }

        // The pass has listed the movies by the time it opens its first transaction.
        deletion.Run = async () =>
        {
            await using var other = await factory.CreateDbContextAsync();
            Assert.Equal(1, await other.Movies.Where(m => m.Code == "GONE-001").ExecuteDeleteAsync());
        };
        await using (var db = await factory.CreateDbContextAsync())
        {
            await TagNormalization.ApplyToLibraryAsync(db);
            await db.SaveChangesAsync();
        }

        Assert.Null(deletion.Run);
        await using var check = await factory.CreateDbContextAsync();
        Assert.Equal("KEEP-001=New", await check.Movies.Select(m => m.Code + "=" + m.MetaGenres).SingleAsync());
        Assert.Equal("KEEP-001", await check.MovieTags.Select(l => l.Movie.Code).SingleAsync());
    }

    /// <summary>Runs something once, just before the next transaction opens.</summary>
    private sealed class BeforeNextTransaction : DbTransactionInterceptor
    {
        public Func<Task>? Run { get; set; }

        public override async ValueTask<InterceptionResult<DbTransaction>> TransactionStartingAsync(
            DbConnection connection, TransactionStartingEventData eventData, InterceptionResult<DbTransaction> result, CancellationToken cancellationToken = default)
        {
            if (Run is { } run)
            {
                Run = null;
                await run();
            }
            return result;
        }
    }

    [Fact]
    public async Task ApplyToLibraryAsync_GivesWhatApplyingEachMovieGives()
    {
        using var viaLibrary = new TestDbContextFactory();
        using var viaMovies = new TestDbContextFactory();
        await SeedAsync(viaLibrary);
        await SeedAsync(viaMovies);

        await using (var db = await viaLibrary.CreateDbContextAsync())
        {
            Assert.Equal(MovieCount, await TagNormalization.ApplyToLibraryAsync(db));
            await db.SaveChangesAsync();
        }

        // The reference: the per-movie call on every movie. Each on a context of its own, as in the app: one that tracks
        // the whole library looks through all of it at every save, which took this test half a minute.
        List<int> movieIds;
        await using (var db = await viaMovies.CreateDbContextAsync())
        {
            movieIds = await db.Movies.OrderBy(m => m.Id).Select(m => m.Id).ToListAsync();
        }
        Assert.Equal(MovieCount, movieIds.Count);
        foreach (var id in movieIds)
        {
            await using var db = await viaMovies.CreateDbContextAsync();
            await TagNormalization.ApplyToMovieAsync(db, await db.Movies.SingleAsync(m => m.Id == id));
        }

        var library = await SnapshotAsync(viaLibrary);
        var perMovie = await SnapshotAsync(viaMovies);
        // Same genres and links. Only the library pass also prunes the tag no movie carries any more ("Old").
        static string WithoutCatalog(string snapshot) => snapshot[snapshot.IndexOf("\n--\n", StringComparison.Ordinal)..];
        Assert.Equal(WithoutCatalog(perMovie), WithoutCatalog(library));
        Assert.StartsWith("Brand New\nNew\nSolo\n--", library);
    }

    [Fact]
    public async Task ApplyToLibraryAsync_RepointsAndDropsSceneTagsAcrossChunks()
    {
        using var factory = new TestDbContextFactory();
        await SeedAsync(factory, withScenes: true);

        await using (var db = await factory.CreateDbContextAsync())
        {
            await TagNormalization.ApplyToLibraryAsync(db);
            await db.SaveChangesAsync();
        }

        await using var verifyDb = await factory.CreateDbContextAsync();
        // "Old" is repointed away and "Junk" ignored, on movies and on scenes.
        Assert.DoesNotContain(await verifyDb.SceneTags.Select(l => l.Tag.Name).Distinct().ToListAsync(), n => n is "Old" or "Junk");
        Assert.Equal(SceneMovieCount, await verifyDb.SceneTags.Where(l => l.Tag.Name == "New").Select(l => l.SceneId).Distinct().CountAsync());
        // A repointed link keeps its toggle: scene of an even movie id passed "Old" down, so "New" does too.
        Assert.All(await verifyDb.SceneTags.Where(l => l.Tag.Name == "New" && l.Scene.MovieId % 2 == 0).ToListAsync(), l => Assert.True(l.PropagatesDown));
    }

    [Fact]
    public async Task ApplyToLibraryAsync_DoesNotLeaveTheLibrarysLinksTracked()
    {
        using var factory = new TestDbContextFactory();
        await using (var db = await factory.CreateDbContextAsync())
        {
            var solo = new Tag { Name = "Solo" };
            db.Tags.Add(solo);
            db.Movies.AddRange(Enumerable.Range(0, MovieCount).Select(i => new Movie { Code = $"MEM-{i:0000}", MetaGenres = "Solo" }));
            await db.SaveChangesAsync();
            db.MovieTags.AddRange(await db.Movies.Select(m => new MovieTag { MovieId = m.Id, TagId = solo.Id }).ToListAsync());
            await db.SaveChangesAsync();
        }

        await using var applyDb = await factory.CreateDbContextAsync();
        await TagNormalization.ApplyToLibraryAsync(applyDb);

        // Memory is bounded by a chunk of links, not by the table: none are tracked once the pass has saved them.
        Assert.Empty(applyDb.ChangeTracker.Entries<MovieTag>());
        Assert.Empty(applyDb.ChangeTracker.Entries<SceneTag>());
    }

    [Fact]
    public async Task Session_AppliesManyMoviesLikeTheSingleMovieCall_AndSharesNewTagsBetweenThem()
    {
        using var viaSession = new TestDbContextFactory();
        using var viaSingle = new TestDbContextFactory();
        var raw = new[] { "Brand New, Solo", "Solo", "Brand New", "Parent##Child", "Old, Junk" };

        foreach (var factory in new[] { viaSession, viaSingle })
        {
            await using var db = await factory.CreateDbContextAsync();
            var target = new Tag { Name = "New" };
            db.Tags.Add(target);
            db.Movies.AddRange(Enumerable.Range(0, 50).Select(i => new Movie { Code = $"SES-{i:000}" }));
            await db.SaveChangesAsync();
            db.TagReplacementRules.Add(new TagReplacementRule { SourceValue = "Old", MatchMode = TagMatchMode.CaseInsensitive, TargetTagId = target.Id });
            db.IgnoredTags.Add(new IgnoredTag { Value = "Junk", MatchMode = TagMatchMode.CaseInsensitive });
            await db.SaveChangesAsync();
        }

        await using (var db = await viaSession.CreateDbContextAsync())
        {
            var movies = await db.Movies.OrderBy(m => m.Code).ToListAsync();
            using var session = await TagNormalization.TagNormalizationSession.StartAsync(db);
            foreach (var (movie, i) in movies.Select((m, i) => (m, i)))
            {
                await session.ApplyAsync(movie, raw[i % raw.Length].Split(", "));
            }
            await db.SaveChangesAsync();
        }

        foreach (var id in Enumerable.Range(0, 50))
        {
            await using var db = await viaSingle.CreateDbContextAsync();
            var movie = await db.Movies.SingleAsync(m => m.Code == $"SES-{id:000}");
            await TagNormalization.ApplyToMovieAsync(db, movie, raw[id % raw.Length].Split(", "));
        }

        Assert.Equal(await SnapshotAsync(viaSingle), await SnapshotAsync(viaSession));
        await using var verifyDb = await viaSession.CreateDbContextAsync();
        // One row per name, however many movies of the batch named it first.
        Assert.Equal(verifyDb.Tags.Count(), verifyDb.Tags.Select(t => t.Name.ToLower()).Distinct().Count());
        Assert.Equal(["Brand New", "Child", "New", "Parent", "Solo"], await verifyDb.Tags.OrderBy(t => t.Name).Select(t => t.Name).ToListAsync());
    }

    [Fact]
    public async Task Session_ParentAndSubtagCreatedByAnEarlierMovie_AreDedupedLikeTheSingleMovieCall()
    {
        using var viaSession = new TestDbContextFactory();
        using var viaSingle = new TestDbContextFactory();
        // The first movie creates "Parent" and its subtag; the next lists both, and a parent is dropped for its subtag
        // only once it has an id, which the single-movie call has given it by then.
        var raw = new[] { "Parent##Child", "Parent, Parent##Child" };

        foreach (var factory in new[] { viaSession, viaSingle })
        {
            await using var db = await factory.CreateDbContextAsync();
            db.Movies.AddRange(raw.Select((_, i) => new Movie { Code = $"DED-{i}" }));
            await db.SaveChangesAsync();
        }

        await using (var db = await viaSession.CreateDbContextAsync())
        {
            var movies = await db.Movies.OrderBy(m => m.Code).ToListAsync();
            using var session = await TagNormalization.TagNormalizationSession.StartAsync(db);
            foreach (var (movie, i) in movies.Select((m, i) => (m, i)))
            {
                await session.ApplyAsync(movie, raw[i].Split(", "));
            }
            await db.SaveChangesAsync();
        }

        foreach (var i in Enumerable.Range(0, raw.Length))
        {
            await using var db = await viaSingle.CreateDbContextAsync();
            var movie = await db.Movies.SingleAsync(m => m.Code == $"DED-{i}");
            await TagNormalization.ApplyToMovieAsync(db, movie, raw[i].Split(", "));
        }

        Assert.Equal(await SnapshotAsync(viaSingle), await SnapshotAsync(viaSession));
        await using var verifyDb = await viaSession.CreateDbContextAsync();
        Assert.Equal("Parent##Child", await verifyDb.Movies.Where(m => m.Code == "DED-1").Select(m => m.MetaGenres).SingleAsync());
    }

    [Fact]
    public async Task Session_ReleasesTheNewTagLockWhenDisposed()
    {
        using var factory = new TestDbContextFactory();
        await using var db = await factory.CreateDbContextAsync();
        using (await TagNormalization.TagNormalizationSession.StartAsync(db))
        {
            // A second writer waits while the first holds it.
            await using var other = await factory.CreateDbContextAsync();
            var waiting = TagNormalization.TagNormalizationSession.StartAsync(other);
            await Task.Delay(100);
            Assert.False(waiting.IsCompleted);
        }

        await using var again = await factory.CreateDbContextAsync();
        using var second = await TagNormalization.TagNormalizationSession.StartAsync(again).WaitAsync(TimeSpan.FromSeconds(10));
    }

    [Fact]
    public async Task SyncMetaGenresAsync_WithMoreIdsThanSqliteCanBind_RebuildsEveryMovie()
    {
        using var factory = new TestDbContextFactory();
        await using var db = await factory.CreateDbContextAsync();
        var tag = new Tag { Name = "Solo" };
        db.Tags.Add(tag);
        db.Movies.AddRange(Enumerable.Range(0, 3).Select(i => new Movie { Code = $"BIG-{i}", MetaGenres = "stale" }));
        await db.SaveChangesAsync();
        db.MovieTags.AddRange(await db.Movies.Select(m => new MovieTag { MovieId = m.Id, TagId = tag.Id }).ToListAsync());
        await db.SaveChangesAsync();

        // Every id a library-sized tag could carry (SQLite binds at most 32,766 variables): the query shape is
        // what's tested, so the ids that match nothing are generated.
        var ids = Enumerable.Range(1, 40_000).ToList();
        await TagNormalization.SyncMetaGenresAsync(db, ids);
        await db.SaveChangesAsync();

        Assert.All(await db.Movies.Select(m => m.MetaGenres).ToListAsync(), g => Assert.Equal("Solo", g));
    }
}
