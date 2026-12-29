using Javbuddy.Models;
using Javbuddy.Services.Tags;
using Javbuddy.Tests.TestSupport;
using Microsoft.EntityFrameworkCore;

namespace Javbuddy.Tests.Services.Tags;

public class TagRuleServiceTests
{
    [Fact]
    public async Task AddReplacementRuleAsync_RejectsCaseInsensitiveDuplicate()
    {
        using var factory = new TestDbContextFactory();
        var targetId = (await factory.AddAsync(new Tag { Name = "Solo" })).Id;

        var service = TestServices.TagRuleService(factory);
        var first = await service.AddReplacementRuleAsync("Solowork", TagMatchMode.CaseInsensitive, targetId);
        Assert.True(first.Success);

        var duplicate = await service.AddReplacementRuleAsync("solowork", TagMatchMode.CaseInsensitive, targetId);
        Assert.False(duplicate.Success);
    }

    [Fact]
    public async Task ApplyReplacementRulesToLibraryAsync_MergesExistingTagMatchingRule()
    {
        using var factory = new TestDbContextFactory();
        int movieId;
        await using (var db = await factory.CreateDbContextAsync())
        {
            var movie = new Movie { Code = "ABC-104", MetaGenres = "Solowork" };
            db.Movies.Add(movie);
            await db.SaveChangesAsync();
            await TagNormalization.ApplyToMovieAsync(db, movie);
            await db.SaveChangesAsync();
            movieId = movie.Id;
        }

        var service = TestServices.TagRuleService(factory);
        await using (var db = await factory.CreateDbContextAsync())
        {
            var target = new Tag { Name = "Solo" };
            db.Tags.Add(target);
            await db.SaveChangesAsync();
            db.TagReplacementRules.Add(new TagReplacementRule { SourceValue = "Solowork", MatchMode = TagMatchMode.CaseInsensitive, TargetTagId = target.Id });
            await db.SaveChangesAsync();
        }

        await service.ApplyReplacementRulesToLibraryAsync();

        await using var verifyDb = await factory.CreateDbContextAsync();
        var reloadedMovie = await verifyDb.Movies.FindAsync(movieId);
        Assert.Equal("Solo", reloadedMovie!.MetaGenres);
        Assert.False(await verifyDb.Tags.AnyAsync(t => t.Name == "Solowork"));
    }

    /// <summary>Tags a movie as the app does: the links, and the genre text made from them.</summary>
    private static async Task<int> AddTaggedMovieAsync(TestDbContextFactory factory, params MovieTag[] links)
    {
        await using var db = await factory.CreateDbContextAsync();
        var movie = new Movie { Code = "ABC-636" };
        foreach (var link in links) movie.MovieTags.Add(link);
        db.Movies.Add(movie);
        await db.SaveChangesAsync();
        await TagNormalization.SyncMetaGenresAsync(db, [movie.Id]);
        return movie.Id;
    }

    private static async Task<(string? Genres, List<(string Name, bool IsExplicit, bool FromClips)> Links, List<string> Tags)> ReadTagsAsync(TestDbContextFactory factory, int movieId)
    {
        await using var db = await factory.CreateDbContextAsync();
        var links = await db.MovieTags.Where(t => t.MovieId == movieId).Select(t => new { t.Tag.Name, t.IsExplicit, t.FromClips }).ToListAsync();
        return ((await db.Movies.SingleAsync(m => m.Id == movieId)).MetaGenres,
            [.. links.Select(t => (t.Name, t.IsExplicit, t.FromClips)).OrderBy(t => t.Name, StringComparer.Ordinal)],
            [.. (await db.Tags.Select(t => t.Name).ToListAsync()).Order(StringComparer.Ordinal)]);
    }

    [Fact]
    public async Task RunDiscoveryAsync_KeepsTagsWithACommaInTheirName()
    {
        using var factory = new TestDbContextFactory();
        var movieId = await AddTaggedMovieAsync(factory,
            new MovieTag { Tag = new Tag { Name = "Nasty, hardcore" } },
            new MovieTag { Tag = new Tag { Name = "Rope, tied", ParentTag = new Tag { Name = "Play" } } },
            new MovieTag { Tag = new Tag { Name = "hardcore" } },
            new MovieTag { Tag = new Tag { Name = "Slow, close" }, IsExplicit = false, FromClips = true });
        await using (var db = await factory.CreateDbContextAsync())
        {
            // What puts the last tag on the movie.
            db.Scenes.Add(new Scene { MovieId = movieId, SceneTags = { new SceneTag { TagId = (await db.Tags.SingleAsync(t => t.Name == "Slow, close")).Id } } });
            await db.SaveChangesAsync();
        }
        var before = await ReadTagsAsync(factory, movieId);

        await TestServices.TagRuleService(factory).RunDiscoveryAsync();

        var after = await ReadTagsAsync(factory, movieId);
        Assert.Equal("hardcore, Nasty, hardcore, Play##Rope, tied, Slow, close", after.Genres);
        Assert.Equal(before.Links, after.Links);
        Assert.Contains(("Slow, close", false, true), after.Links);
        Assert.Equal(before.Tags, after.Tags);
    }

    [Fact]
    public async Task ApplyReplacementRulesToLibraryAsync_ReplacesATagWithACommaInItsName()
    {
        using var factory = new TestDbContextFactory();
        var movieId = await AddTaggedMovieAsync(factory, new MovieTag { Tag = new Tag { Name = "Nasty, hardcore" } });
        var targetId = (await factory.AddAsync(new Tag { Name = "Rough" })).Id;
        var service = TestServices.TagRuleService(factory);
        // The second one is about a genre of that name, not about half of another.
        Assert.True((await service.AddReplacementRuleAsync("Nasty, hardcore", TagMatchMode.CaseInsensitive, targetId)).Success);
        Assert.True((await service.AddIgnoredTagAsync("hardcore", TagMatchMode.CaseInsensitive)).Success);

        await service.ApplyReplacementRulesToLibraryAsync();

        var after = await ReadTagsAsync(factory, movieId);
        Assert.Equal("Rough", after.Genres);
        Assert.Equal([("Rough", true, false)], after.Links);
        Assert.Equal(["Rough"], after.Tags);
    }

    [Fact]
    public async Task RunDiscoveryAsync_GenreTextWithoutALink_StillBecomesATag_NextToATagWithAComma()
    {
        using var factory = new TestDbContextFactory();
        var movieId = await AddTaggedMovieAsync(factory, new MovieTag { Tag = new Tag { Name = "Nasty, hardcore" } });
        await using (var db = await factory.CreateDbContextAsync())
        {
            (await db.Movies.SingleAsync()).MetaGenres = "Drama, nasty, hardcore, VR";
            await db.SaveChangesAsync();
        }

        await TestServices.TagRuleService(factory).RunDiscoveryAsync();

        var after = await ReadTagsAsync(factory, movieId);
        Assert.Equal("Drama, Nasty, hardcore, VR", after.Genres);
        Assert.Equal(["Drama", "Nasty, hardcore", "VR"], after.Tags);
    }

    [Fact]
    public async Task AutoIgnoreNonLatin_RoundTrips()
    {
        using var factory = new TestDbContextFactory();
        var service = TestServices.TagRuleService(factory);

        Assert.False(await service.GetAutoIgnoreNonLatinAsync());

        await service.SetAutoIgnoreNonLatinAsync(true);
        Assert.True(await service.GetAutoIgnoreNonLatinAsync());

        await service.SetAutoIgnoreNonLatinAsync(false);
        Assert.False(await service.GetAutoIgnoreNonLatinAsync());
    }

    [Fact]
    public async Task AutoIgnoreNonLatin_TwoFirstChangesAtOnce_ShareOneRow_AndTheLaterOneCounts()
    {
        var before = new BeforeNextSave();
        using var factory = TestDbContextFactory.WithConnectionPerContext(before);
        Task? second = null;
        before.Do(async () =>
        {
            second = TestServices.TagRuleService(factory).SetAutoIgnoreNonLatinAsync(false);
            await Task.WhenAny(second, Task.Delay(TimeSpan.FromSeconds(1)));
        });

        await TestServices.TagRuleService(factory).SetAutoIgnoreNonLatinAsync(true);
        await second!;

        await using var db = await factory.CreateDbContextAsync();
        Assert.False((await db.TagSettings.SingleAsync()).AutoIgnoreNonLatinTags);
    }

    [Fact]
    public async Task IgnoredTags_AddDuplicateRejected_AndRemoveDeletesIt()
    {
        using var factory = new TestDbContextFactory();
        var service = TestServices.TagRuleService(factory);

        Assert.True((await service.AddIgnoredTagAsync("Sample", TagMatchMode.CaseInsensitive)).Success);
        Assert.False((await service.AddIgnoredTagAsync("sample", TagMatchMode.CaseInsensitive)).Success);

        var ignored = Assert.Single(await service.GetIgnoredTagsAsync());
        await service.RemoveIgnoredTagAsync(ignored.Id);
        Assert.Empty(await service.GetIgnoredTagsAsync());
    }

    [Fact]
    public async Task ARule_IsRefusedAsADuplicate_IgnoringCaseOnlyWhenTheRuleItselfDoes()
    {
        using var factory = new TestDbContextFactory();
        var targetId = (await factory.AddAsync(new Tag { Name = "Alone" })).Id;
        var service = TestServices.TagRuleService(factory);

        await AssertDuplicatesAsync(AddAsync, "A rule for \"solo\" already exists.", "A rule for \"Solo\" already exists.");
        Assert.Equal(3, (await service.GetReplacementRulesAsync()).Count);

        async Task<string?> AddAsync(string value, TagMatchMode mode) => (await service.AddReplacementRuleAsync(value, mode, targetId)).ErrorMessage;
    }

    [Fact]
    public async Task AnIgnoredName_IsRefusedAsADuplicate_IgnoringCaseOnlyWhenTheEntryItselfDoes()
    {
        using var factory = new TestDbContextFactory();
        var service = TestServices.TagRuleService(factory);

        await AssertDuplicatesAsync(async (value, mode) => (await service.AddIgnoredTagAsync(value, mode)).ErrorMessage,
            "\"solo\" is already on the ignore list.", "\"Solo\" is already on the ignore list.");
        Assert.Equal(3, (await service.GetIgnoredTagsAsync()).Count);
    }

    /// <summary><paramref name="add"/> returns the refusal, or null when it added the entry.</summary>
    private static async Task AssertDuplicatesAsync(Func<string, TagMatchMode, Task<string?>> add, string soloExists, string capitalSoloExists)
    {
        Assert.Null(await add("solo", TagMatchMode.Exact));
        Assert.Null(await add("SOLO", TagMatchMode.Exact));
        Assert.Equal(soloExists, await add(" solo ", TagMatchMode.Exact));
        // An exact entry and a case-insensitive one don't exclude each other.
        Assert.Null(await add("solo", TagMatchMode.CaseInsensitive));
        Assert.Equal(capitalSoloExists, await add("Solo", TagMatchMode.CaseInsensitive));
        Assert.Equal(soloExists, await add("solo", TagMatchMode.CaseInsensitive));
    }

    [Fact]
    public async Task GetReplacementRulesAsync_ReturnsRulesWithTargetNamesOrderedBySource()
    {
        using var factory = new TestDbContextFactory();
        var targetId = (await factory.AddAsync(new Tag { Name = "Solo" })).Id;
        var service = TestServices.TagRuleService(factory);
        await service.AddReplacementRuleAsync("Zeta", TagMatchMode.CaseInsensitive, targetId);
        await service.AddReplacementRuleAsync("Alpha", TagMatchMode.CaseInsensitive, targetId);

        var rules = await service.GetReplacementRulesAsync();

        Assert.Equal(["Alpha", "Zeta"], rules.Select(r => r.SourceValue));
        Assert.All(rules, r => Assert.Equal("Solo", r.TargetTagName));
    }
}
