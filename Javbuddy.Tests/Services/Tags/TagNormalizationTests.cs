using Javbuddy.Models;
using Javbuddy.Services.Tags;
using Javbuddy.Tests.TestSupport;
using Microsoft.EntityFrameworkCore;

namespace Javbuddy.Tests.Services.Tags;

public class TagNormalizationTests
{
    [Fact]
    public async Task ApplyToMovieAsync_CreatesNewTagsAndSetsNeedsReview()
    {
        using var factory = new TestDbContextFactory();
        var movie = new Movie { Code = "ABC-001", MetaGenres = "VR, Solowork" };
        await factory.AddAsync(movie);

        await using (var db = await factory.CreateDbContextAsync())
        {
            var tracked = await db.Movies.FindAsync(movie.Id);
            await TagNormalization.ApplyToMovieAsync(db, tracked!);
            await db.SaveChangesAsync();
        }

        await using var verifyDb = await factory.CreateDbContextAsync();
        var tags = await verifyDb.Tags.OrderBy(t => t.Name).ToListAsync();
        Assert.Equal(["Solowork", "VR"], tags.Select(t => t.Name).ToArray());
        Assert.All(tags, t => Assert.True(t.NeedsReview));

        var reloaded = await verifyDb.Movies.FindAsync(movie.Id);
        Assert.Equal("Solowork, VR", reloaded!.MetaGenres);

        var links = await verifyDb.MovieTags.Where(mt => mt.MovieId == movie.Id).ToListAsync();
        Assert.Equal(2, links.Count);
    }

    [Fact]
    public async Task ApplyToMovieAsync_WithRawGenreList_KeepsGenreNameContainingCommaAsOneTag()
    {
        using var factory = new TestDbContextFactory();
        Movie movie;
        // MetaGenres already holds the comma-joined display text a mapper would have written
        // (MovieMetadataMapper.FormatGenres) — indistinguishable, once joined, from three plain
        // genres. The raw list passed alongside it is what still knows "Nasty, hardcore" was one
        // genre's own name.
        movie = new Movie { Code = "ABC-011", MetaGenres = "Nasty, hardcore, VR" };
        await factory.AddAsync(movie);

        await using (var db = await factory.CreateDbContextAsync())
        {
            var tracked = await db.Movies.FindAsync(movie.Id);
            await TagNormalization.ApplyToMovieAsync(db, tracked!, ["Nasty, hardcore", "VR"]);
            await db.SaveChangesAsync();
        }

        await using var verifyDb = await factory.CreateDbContextAsync();
        var tags = await verifyDb.Tags.OrderBy(t => t.Name).ToListAsync();
        Assert.Equal(["Nasty, hardcore", "VR"], tags.Select(t => t.Name).ToArray());

        var links = await verifyDb.MovieTags.Where(mt => mt.MovieId == movie.Id).ToListAsync();
        Assert.Equal(2, links.Count);
    }

    [Fact]
    public async Task ApplyToMovieAsync_ConcurrentImportsDiscoveringSameNewGenre_DoNotRaceOnUniqueIndex()
    {
        using var factory = new TestDbContextFactory();
        var movie1 = new Movie { Code = "ABC-009", MetaGenres = "BrandNewGenre" };
        var movie2 = new Movie { Code = "ABC-010", MetaGenres = "BrandNewGenre" };
        await factory.AddRangeAsync(movie1, movie2);
        var movie1Id = movie1.Id;
        var movie2Id = movie2.Id;

        // Simulates LibraryRescanTask.ImportNewMoviesAsync running several ImportOneAsync calls
        // concurrently (each on its own AppDbContext) and discovering the same never-seen-before
        // genre value at the same time — this used to race on the Tags.Name unique index.
        async Task ApplyAsync(int movieId)
        {
            await using var db = await factory.CreateDbContextAsync();
            var movie = await db.Movies.FindAsync(movieId);
            await TagNormalization.ApplyToMovieAsync(db, movie!);
        }

        await Task.WhenAll(ApplyAsync(movie1Id), ApplyAsync(movie2Id));

        await using var verifyDb = await factory.CreateDbContextAsync();
        var tags = await verifyDb.Tags.Where(t => t.Name == "BrandNewGenre").ToListAsync();
        Assert.Single(tags);

        var links = await verifyDb.MovieTags.Where(mt => mt.TagId == tags[0].Id).ToListAsync();
        Assert.Equal(2, links.Count);
    }

    [Fact]
    public async Task ApplyToMovieAsync_ReusesExistingTag_CaseInsensitively()
    {
        using var factory = new TestDbContextFactory();
        Movie movie;
        await using (var db = await factory.CreateDbContextAsync())
        {
            db.Tags.Add(new Tag { Name = "Solo" });
            movie = new Movie { Code = "ABC-002", MetaGenres = "solo" };
            db.Movies.Add(movie);
            await db.SaveChangesAsync();
        }

        await using (var db = await factory.CreateDbContextAsync())
        {
            var tracked = await db.Movies.FindAsync(movie.Id);
            await TagNormalization.ApplyToMovieAsync(db, tracked!);
            await db.SaveChangesAsync();
        }

        await using var verifyDb = await factory.CreateDbContextAsync();
        Assert.Equal(1, await verifyDb.Tags.CountAsync());
    }

    [Fact]
    public async Task ApplyToMovieAsync_StripsIgnoredValues_WithoutCreatingATag()
    {
        using var factory = new TestDbContextFactory();
        Movie movie;
        await using (var db = await factory.CreateDbContextAsync())
        {
            db.IgnoredTags.Add(new IgnoredTag { Value = "Sample", MatchMode = TagMatchMode.CaseInsensitive });
            movie = new Movie { Code = "ABC-003", MetaGenres = "sample, VR" };
            db.Movies.Add(movie);
            await db.SaveChangesAsync();
        }

        await using (var db = await factory.CreateDbContextAsync())
        {
            var tracked = await db.Movies.FindAsync(movie.Id);
            await TagNormalization.ApplyToMovieAsync(db, tracked!);
            await db.SaveChangesAsync();
        }

        await using var verifyDb = await factory.CreateDbContextAsync();
        var tags = await verifyDb.Tags.ToListAsync();
        Assert.Single(tags);
        Assert.Equal("VR", tags[0].Name);

        var reloaded = await verifyDb.Movies.FindAsync(movie.Id);
        Assert.Equal("VR", reloaded!.MetaGenres);
    }

    [Fact]
    public async Task ApplyToMovieAsync_ResolvesReplacementRule_InsteadOfCreatingSourceTag()
    {
        using var factory = new TestDbContextFactory();
        Movie movie;
        await using (var db = await factory.CreateDbContextAsync())
        {
            var target = new Tag { Name = "Solo" };
            db.Tags.Add(target);
            await db.SaveChangesAsync();
            db.TagReplacementRules.Add(new TagReplacementRule { SourceValue = "Solowork", MatchMode = TagMatchMode.CaseInsensitive, TargetTagId = target.Id });
            movie = new Movie { Code = "ABC-004", MetaGenres = "Solowork" };
            db.Movies.Add(movie);
            await db.SaveChangesAsync();
        }

        await using (var db = await factory.CreateDbContextAsync())
        {
            var tracked = await db.Movies.FindAsync(movie.Id);
            await TagNormalization.ApplyToMovieAsync(db, tracked!);
            await db.SaveChangesAsync();
        }

        await using var verifyDb = await factory.CreateDbContextAsync();
        var tags = await verifyDb.Tags.ToListAsync();
        Assert.Single(tags);
        Assert.Equal("Solo", tags[0].Name);

        var reloaded = await verifyDb.Movies.FindAsync(movie.Id);
        Assert.Equal("Solo", reloaded!.MetaGenres);
    }

    [Fact]
    public async Task ApplyToMovieAsync_RemovesStaleLinks_WhenReapplied()
    {
        using var factory = new TestDbContextFactory();
        Movie movie;
        await using (var db = await factory.CreateDbContextAsync())
        {
            movie = new Movie { Code = "ABC-005", MetaGenres = "VR, Solo" };
            db.Movies.Add(movie);
            await db.SaveChangesAsync();
            await TagNormalization.ApplyToMovieAsync(db, movie);
            await db.SaveChangesAsync();
        }

        await using (var db = await factory.CreateDbContextAsync())
        {
            var tracked = await db.Movies.FindAsync(movie.Id);
            tracked!.MetaGenres = "VR";
            await TagNormalization.ApplyToMovieAsync(db, tracked, ["VR"]);
            await db.SaveChangesAsync();
        }

        await using var verifyDb = await factory.CreateDbContextAsync();
        var links = await verifyDb.MovieTags.Where(mt => mt.MovieId == movie.Id).ToListAsync();
        Assert.Single(links);
    }

    [Fact]
    public async Task NormalizeRawValuesAsync_DoesNotCreateAnyTagRows()
    {
        using var factory = new TestDbContextFactory();
        await using var db = await factory.CreateDbContextAsync();
        var solo = new Tag { Name = "Solo" };
        db.Tags.Add(solo);
        await db.SaveChangesAsync();
        db.TagReplacementRules.Add(new TagReplacementRule { SourceValue = "Solowork", MatchMode = TagMatchMode.CaseInsensitive, TargetTagId = solo.Id });
        await db.SaveChangesAsync();

        var normalized = await TagNormalization.NormalizeRawValuesAsync(db, ["Solowork", "BrandNewGenre"]);

        Assert.Equal(["Solo", "BrandNewGenre"], normalized);
        Assert.Equal(1, await db.Tags.CountAsync());
    }

    [Fact]
    public async Task ApplyToLibraryAsync_DeletesOrphanedTagsMatchingIgnoreList()
    {
        using var factory = new TestDbContextFactory();
        Movie movie;
        await using (var db = await factory.CreateDbContextAsync())
        {
            movie = new Movie { Code = "ABC-006", MetaGenres = "Sample" };
            db.Movies.Add(movie);
            await db.SaveChangesAsync();
            await TagNormalization.ApplyToMovieAsync(db, movie);
            await db.SaveChangesAsync();
        }

        await using (var db = await factory.CreateDbContextAsync())
        {
            Assert.Equal(1, await db.Tags.CountAsync());
            db.IgnoredTags.Add(new IgnoredTag { Value = "Sample", MatchMode = TagMatchMode.CaseInsensitive });
            await db.SaveChangesAsync();

            await TagNormalization.ApplyToLibraryAsync(db);
            await db.SaveChangesAsync();
        }

        await using var verifyDb = await factory.CreateDbContextAsync();
        Assert.Equal(0, await verifyDb.Tags.CountAsync());
        var reloaded = await verifyDb.Movies.FindAsync(movie.Id);
        Assert.Null(reloaded!.MetaGenres);
    }

    [Fact]
    public async Task ApplyToLibraryAsync_AcrossSeveralChunks_CreatesEachTagOnceAndLinksEveryMovie()
    {
        using var factory = new TestDbContextFactory();
        const int movieCount = 1100; // More than two chunks.
        await factory.AddRangeAsync(Enumerable.Range(0, movieCount).Select(i => new Movie { Code = $"BIG-{i:0000}", MetaGenres = "Solo, Brand New" }));

        await using (var db = await factory.CreateDbContextAsync())
        {
            Assert.Equal(movieCount, await TagNormalization.ApplyToLibraryAsync(db));
        }

        await using var verifyDb = await factory.CreateDbContextAsync();
        Assert.Equal(["Brand New", "Solo"], (await verifyDb.Tags.OrderBy(t => t.Name).Select(t => t.Name).ToListAsync()).ToArray());
        Assert.Equal(movieCount * 2, await verifyDb.MovieTags.CountAsync());
        Assert.All(await verifyDb.Movies.Select(m => m.MetaGenres).ToListAsync(), g => Assert.Equal("Brand New, Solo", g));
    }

    [Fact]
    public async Task ApplyToMovieAsync_AutoIgnoresNonLatinScript_WhenSettingEnabled()
    {
        using var factory = new TestDbContextFactory();
        Movie movie;
        await using (var db = await factory.CreateDbContextAsync())
        {
            db.TagSettings.Add(new TagSettings { AutoIgnoreNonLatinTags = true });
            movie = new Movie { Code = "ABC-007", MetaGenres = "単体作品, VR" };
            db.Movies.Add(movie);
            await db.SaveChangesAsync();
        }

        await using (var db = await factory.CreateDbContextAsync())
        {
            var tracked = await db.Movies.FindAsync(movie.Id);
            await TagNormalization.ApplyToMovieAsync(db, tracked!);
            await db.SaveChangesAsync();
        }

        await using var verifyDb = await factory.CreateDbContextAsync();
        var tags = await verifyDb.Tags.ToListAsync();
        Assert.Single(tags);
        Assert.Equal("VR", tags[0].Name);
    }

    [Fact]
    public async Task SyncMetaGenresAsync_RebuildsTextFromCurrentLinks()
    {
        using var factory = new TestDbContextFactory();
        Movie movie;
        Tag tag;
        await using (var db = await factory.CreateDbContextAsync())
        {
            tag = new Tag { Name = "Solo" };
            db.Tags.Add(tag);
            movie = new Movie { Code = "ABC-008", MetaGenres = "stale text" };
            db.Movies.Add(movie);
            await db.SaveChangesAsync();
            db.MovieTags.Add(new MovieTag { MovieId = movie.Id, TagId = tag.Id });
            await db.SaveChangesAsync();
        }

        await using (var db = await factory.CreateDbContextAsync())
        {
            await TagNormalization.SyncMetaGenresAsync(db, [movie.Id]);
            await db.SaveChangesAsync();
        }

        await using var verifyDb = await factory.CreateDbContextAsync();
        var reloaded = await verifyDb.Movies.FindAsync(movie.Id);
        Assert.Equal("Solo", reloaded!.MetaGenres);
    }

    [Fact]
    public async Task SyncMetaGenresAsync_ChangesOnlyTheMoviesWhoseTextIsWrong_AndLeavesNoneTracked()
    {
        using var factory = new TestDbContextFactory();
        Movie stale, current, untagged;
        await using (var db = await factory.CreateDbContextAsync())
        {
            var parent = new Tag { Name = "Cosplay" };
            var child = new Tag { Name = "Maid", ParentTag = parent };
            var solo = new Tag { Name = "Solo" };
            stale = new Movie { Code = "ABC-001", MetaGenres = "stale text" };
            current = new Movie { Code = "ABC-002", MetaGenres = "Solo" };
            untagged = new Movie { Code = "ABC-003", MetaGenres = "left over" };
            db.AddRange(parent, child, solo, stale, current, untagged);
            await db.SaveChangesAsync();
            db.MovieTags.AddRange(
                new MovieTag { MovieId = stale.Id, TagId = child.Id },
                new MovieTag { MovieId = stale.Id, TagId = solo.Id },
                new MovieTag { MovieId = current.Id, TagId = solo.Id });
            await db.SaveChangesAsync();
        }
        int staleVersion, currentVersion;
        await using (var db = await factory.CreateDbContextAsync())
        {
            staleVersion = (await db.Movies.AsNoTracking().SingleAsync(m => m.Id == stale.Id)).Version;
            currentVersion = (await db.Movies.AsNoTracking().SingleAsync(m => m.Id == current.Id)).Version;

            await TagNormalization.SyncMetaGenresAsync(db, [stale.Id, current.Id, untagged.Id, 999_999]);

            // The placeholders it saved through aren't left for the caller's next query to find.
            Assert.Empty(db.ChangeTracker.Entries<Movie>());
            Assert.Empty(db.ChangeTracker.Entries<MovieTag>());
            Assert.Equal("ABC-001", (await db.Movies.SingleAsync(m => m.Id == stale.Id)).Code);
        }

        await using var verifyDb = await factory.CreateDbContextAsync();
        var movies = await verifyDb.Movies.ToDictionaryAsync(m => m.Id);
        Assert.Equal($"Cosplay{Tag.HierarchyDelimiter}Maid, Solo", movies[stale.Id].MetaGenres);
        Assert.True(movies[stale.Id].Version > staleVersion);
        Assert.Null(movies[untagged.Id].MetaGenres);
        Assert.Equal("Solo", movies[current.Id].MetaGenres);
        Assert.Equal(currentVersion, movies[current.Id].Version);
    }

    [Fact]
    public async Task SyncMetaGenresAsync_AMovieTheCallerAlreadyTracks_IsSetOnThatInstance()
    {
        using var factory = new TestDbContextFactory();
        Movie movie;
        await using (var db = await factory.CreateDbContextAsync())
        {
            var tag = new Tag { Name = "Solo" };
            movie = new Movie { Code = "ABC-008", MetaGenres = "stale text" };
            db.AddRange(tag, movie);
            await db.SaveChangesAsync();
            db.MovieTags.Add(new MovieTag { MovieId = movie.Id, TagId = tag.Id });
            await db.SaveChangesAsync();
        }

        await using (var db = await factory.CreateDbContextAsync())
        {
            var tracked = await db.Movies.SingleAsync(m => m.Id == movie.Id);

            await TagNormalization.SyncMetaGenresAsync(db, [movie.Id]);

            Assert.Equal("Solo", tracked.MetaGenres);
            Assert.Same(tracked, Assert.Single(db.ChangeTracker.Entries<Movie>()).Entity);
        }

        await using var verifyDb = await factory.CreateDbContextAsync();
        Assert.Equal("Solo", (await verifyDb.Movies.SingleAsync(m => m.Id == movie.Id)).MetaGenres);
    }

    [Fact]
    public async Task ApplyToMovieAsync_HierarchicalString_CreatesParentAndChildTags()
    {
        using var factory = new TestDbContextFactory();
        var movie = new Movie { Code = "ABC-009", MetaGenres = "Cosplay##ram" };
        await factory.AddAsync(movie);

        await using (var db = await factory.CreateDbContextAsync())
        {
            var tracked = await db.Movies.FindAsync(movie.Id);
            await TagNormalization.ApplyToMovieAsync(db, tracked!);
            await db.SaveChangesAsync();
        }

        await using var verifyDb = await factory.CreateDbContextAsync();
        var parentTag = await verifyDb.Tags.FirstOrDefaultAsync(t => t.Name == "Cosplay");
        var childTag = await verifyDb.Tags.Include(t => t.ParentTag).FirstOrDefaultAsync(t => t.Name == "ram");

        Assert.NotNull(parentTag);
        Assert.NotNull(childTag);
        Assert.Equal(parentTag.Id, childTag.ParentTagId);
        Assert.True(parentTag.NeedsReview);
        Assert.True(childTag.NeedsReview);

        var reloaded = await verifyDb.Movies.FindAsync(movie.Id);
        Assert.Equal("Cosplay##ram", reloaded!.MetaGenres);
    }

    [Fact]
    public async Task ApplyToMovieAsync_HierarchicalString_ChildNamedLikeATagElsewhere_ReusesThatTag()
    {
        // Tag names are unique across all parents ignoring case, so inserting a second "big tits" would fail the save.
        using var factory = new TestDbContextFactory();
        var movie = new Movie { Code = "ABC-011", MetaGenres = "Body##big tits" };
        var existing = new Tag { Name = "Big Tits" };
        await factory.AddRangeAsync(existing, movie);
        var existingId = existing.Id;

        await using (var db = await factory.CreateDbContextAsync())
        {
            var tracked = await db.Movies.FindAsync(movie.Id);
            await TagNormalization.ApplyToMovieAsync(db, tracked!);
            await db.SaveChangesAsync();
        }

        await using var verifyDb = await factory.CreateDbContextAsync();
        Assert.Equal(1, await verifyDb.Tags.CountAsync(t => t.Name == "big tits"));
        Assert.False(await verifyDb.Tags.AnyAsync(t => t.Name == "Body"), "no parent is needed when the child already exists");
        Assert.Equal([existingId], await verifyDb.MovieTags.Where(mt => mt.MovieId == movie.Id).Select(mt => mt.TagId).ToListAsync());
    }

    [Fact]
    public async Task ApplyToMovieAsync_HierarchicalString_ChildNamedLikeItsNewParent_CreatesOneTag()
    {
        using var factory = new TestDbContextFactory();
        var movie = new Movie { Code = "ABC-012", MetaGenres = "Foo##foo" };
        await factory.AddAsync(movie);

        await using (var db = await factory.CreateDbContextAsync())
        {
            var tracked = await db.Movies.FindAsync(movie.Id);
            await TagNormalization.ApplyToMovieAsync(db, tracked!);
            await db.SaveChangesAsync();
        }

        await using var verifyDb = await factory.CreateDbContextAsync();
        var tag = Assert.Single(await verifyDb.Tags.ToListAsync());
        Assert.Equal("Foo", tag.Name);
        Assert.Equal([tag.Id], await verifyDb.MovieTags.Where(mt => mt.MovieId == movie.Id).Select(mt => mt.TagId).ToListAsync());
    }

    [Fact]
    public async Task ApplyToMovieAsync_HierarchicalString_UnderAnActorTag_CreatesNoPlainSubtag()
    {
        using var factory = new TestDbContextFactory();
        var movie = new Movie { Code = "ABC-010", MetaGenres = "Hair##Long" };
        await factory.AddRangeAsync(new Tag { Name = "Hair", IsActorTag = true }, movie);

        await using (var db = await factory.CreateDbContextAsync())
        {
            var tracked = await db.Movies.FindAsync(movie.Id);
            await TagNormalization.ApplyToMovieAsync(db, tracked!);
            await db.SaveChangesAsync();
        }

        await using var verifyDb = await factory.CreateDbContextAsync();
        Assert.False(await verifyDb.Tags.AnyAsync(t => t.Name == "Long"));
        Assert.False(await verifyDb.MovieTags.AnyAsync(mt => mt.MovieId == movie.Id));
    }

    [Fact]
    public async Task ApplyToMovieAsync_DeduplicatesParent_WhenSubtagIsPresent()
    {
        using var factory = new TestDbContextFactory();
        var movie = new Movie { Code = "ABC-010" };
        var parent = new Tag { Name = "Cosplay" };
        var child = new Tag { Name = "ram", ParentTag = parent };
        await factory.AddRangeAsync(parent, child, movie);

        await using (var db = await factory.CreateDbContextAsync())
        {
            var tracked = await db.Movies.FindAsync(movie.Id);
            await TagNormalization.ApplyToMovieAsync(db, tracked!, ["Cosplay", "ram"]);
            await db.SaveChangesAsync();
        }

        await using var verifyDb = await factory.CreateDbContextAsync();
        var links = await verifyDb.MovieTags.Include(mt => mt.Tag).Where(mt => mt.MovieId == movie.Id).ToListAsync();
        Assert.Single(links);
        Assert.Equal("ram", links[0].Tag.Name);

        var reloaded = await verifyDb.Movies.FindAsync(movie.Id);
        Assert.Equal("Cosplay##ram", reloaded!.MetaGenres);
    }

    [Fact]
    public async Task ResolveRawValuesAsync_ReportsRenameIgnoreKnownAndNewPerValue()
    {
        using var factory = new TestDbContextFactory();
        await using var db = await factory.CreateDbContextAsync();
        var solo = new Tag { Name = "Solo" };
        var vr = new Tag { Name = "VR" };
        db.Tags.AddRange(solo, vr);
        await db.SaveChangesAsync();
        db.TagReplacementRules.Add(new TagReplacementRule { SourceValue = "Solowork", MatchMode = TagMatchMode.CaseInsensitive, TargetTagId = solo.Id });
        db.IgnoredTags.Add(new IgnoredTag { Value = "Sample", MatchMode = TagMatchMode.CaseInsensitive });
        await db.SaveChangesAsync();

        var resolved = await TagNormalization.ResolveRawValuesAsync(db, ["Solowork", "Sample", "vr", "BrandNew", "  "]);

        Assert.Equal(4, resolved.Count);
        Assert.Equal(new GenreResolution("Solowork", "Solo", true), resolved[0]);
        Assert.True(resolved[0].IsRenamed);
        Assert.True(resolved[1].IsIgnored);
        Assert.Equal(new GenreResolution("vr", "vr", true), resolved[2]);
        Assert.False(resolved[2].IsRenamed);
        Assert.Equal(new GenreResolution("BrandNew", "BrandNew", false), resolved[3]);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AnImportedName_HasItsLineBreaksAndControlCharactersTurnedIntoSpaces(bool inASession)
    {
        using var factory = new TestDbContextFactory();
        await factory.AddAsync(new Tag { Name = "Big Hats" });
        await factory.AddAsync(new IgnoredTag { Value = "On Sale", MatchMode = TagMatchMode.CaseInsensitive });
        string[] genres = ["Big\r\n      Hats", "On\nSale", "Slow\u0007Motion", "Play\n##\tRadio\nSilk", "Out › Doors", "\u0001"];
        await using var db = await factory.CreateDbContextAsync();
        var movie = new Movie { Code = "ABC-814", MetaGenres = string.Join(", ", genres) };
        db.Movies.Add(movie);
        await db.SaveChangesAsync();

        if (inASession)
        {
            using var session = await TagNormalization.TagNormalizationSession.StartAsync(db);
            await session.ApplyAsync(movie, genres);
            await session.SaveAsync();
        }
        else
        {
            await TagNormalization.ApplyToMovieAsync(db, movie, genres);
        }

        await using var verifyDb = await factory.CreateDbContextAsync();
        Assert.Equal("Big Hats, Out › Doors, Play##Radio Silk, Slow Motion", (await verifyDb.Movies.SingleAsync()).MetaGenres);
        Assert.Equal(["Big Hats", "Out › Doors", "Play", "Radio Silk", "Slow Motion"],
            (await verifyDb.Tags.Select(t => t.Name).ToListAsync()).Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task AnImportedNameThatATagOrRuleHasAsItIs_IsLeftAlone()
    {
        using var factory = new TestDbContextFactory();
        var target = new Tag { Name = "Solo" };
        await factory.AddRangeAsync(target, new Tag { Name = "Slow\nMotion" }, new Tag { Name = "Radio\nSilk", ParentTag = new Tag { Name = "Play" } });
        await factory.AddRangeAsync(
            new TagReplacementRule { SourceValue = "Solo\nWork", MatchMode = TagMatchMode.CaseInsensitive, TargetTagId = target.Id },
            new IgnoredTag { Value = "On\nSale", MatchMode = TagMatchMode.CaseInsensitive });
        await using var db = await factory.CreateDbContextAsync();
        var movie = new Movie { Code = "ABC-814" };
        db.Movies.Add(movie);
        await db.SaveChangesAsync();

        // The second time from the stored genres, as the library pass does.
        await TagNormalization.ApplyToMovieAsync(db, movie, ["Slow\nMotion", "Play##Radio\nSilk", "Solo\nWork", "On\nSale"]);
        await TagNormalization.ApplyToMovieAsync(db, movie);

        Assert.Equal("Play##Radio\nSilk, Slow\nMotion, Solo", movie.MetaGenres);
        Assert.Equal(4, await db.Tags.CountAsync());
    }

    [Fact]
    public async Task ResolveRawValuesAsync_KeepsTheRawValue_OfANameItCleans()
    {
        using var factory = new TestDbContextFactory();
        await using var db = await factory.CreateDbContextAsync();

        var resolved = await TagNormalization.ResolveRawValuesAsync(db, ["Big\nHats", "\u0001"]);

        var genre = Assert.Single(resolved);
        Assert.Equal(new GenreResolution("Big\nHats", "Big Hats", false), genre);
        Assert.True(genre.IsRenamed);
    }
}
