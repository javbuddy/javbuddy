using Javbuddy.Data;
using Javbuddy.Models;
using Javbuddy.Services.Mcp;
using Javbuddy.Services.Nfo;
using Javbuddy.Services.Tags;
using Javbuddy.Tests.TestSupport;
using Microsoft.EntityFrameworkCore;
using NSubstitute;

namespace Javbuddy.Tests.Services.Tags;

/// <summary>What merging or ignoring one tag and several at once have in common, and where they differ on purpose: the
/// messages, and what several leave out without a word.</summary>
public sealed class TagSingleAndBulkEditTests : IDisposable
{
    private const int Missing = 999_999;
    private readonly TestDbContextFactory factory = new();
    private readonly INfoDriftCheckQueue driftChecks = Substitute.For<INfoDriftCheckQueue>();
    private readonly TagService service;

    public TagSingleAndBulkEditTests() => service = TestServices.TagService(factory, Substitute.For<INfoSyncService>(), driftChecks);

    public void Dispose() => factory.Dispose();

    [Fact]
    public async Task AMergeOfAMissingTag_SaysWhich_TheSourceFirstForOne_AndTheTargetFirstForSeveral()
    {
        var tag = await AddTagAsync("Solo");

        Assert.Equal("Source tag not found.", (await service.MergeAsync(Missing, tag)).ErrorMessage);
        Assert.Equal("Target tag not found.", (await service.MergeAsync(tag, Missing)).ErrorMessage);
        Assert.Equal("Source tag not found.", (await service.MergeAsync(Missing, Missing + 1)).ErrorMessage);

        Assert.Equal("Source tags not found.", (await service.MergeManyAsync([Missing], tag)).ErrorMessage);
        Assert.Equal("Target tag not found.", (await service.MergeManyAsync([tag], Missing)).ErrorMessage);
        Assert.Equal("Target tag not found.", (await service.MergeManyAsync([Missing], Missing + 1)).ErrorMessage);
        Assert.Equal("Select at least one tag to merge, other than the target.", (await service.MergeManyAsync([], Missing)).ErrorMessage);
        Assert.Equal(["Solo"], await TagNamesAsync());
    }

    [Fact]
    public async Task ABulkMerge_LeavesOutTheTarget_RepeatedIds_AndMissingTags()
    {
        var (source, target) = (await AddTagAsync("Solowork"), await AddTagAsync("Solo"));

        var result = await service.MergeManyAsync([target, source, source, Missing], target);

        Assert.True(result.Success);
        Assert.Null(result.ErrorMessage);
        Assert.Equal(["Solo"], await TagNamesAsync());
    }

    [Fact]
    public async Task AnActorTag_RefusesTheWholeMerge()
    {
        var (plain, target) = (await AddTagAsync("Solowork"), await AddTagAsync("Solo"));
        var actorTag = (await factory.AddAsync(new Tag { Name = "Blonde", IsActorTag = true })).Id;
        const string refusal = "Actor tags can't be merged.";

        Assert.Equal(refusal, (await service.MergeAsync(actorTag, target)).ErrorMessage);
        Assert.Equal(refusal, (await service.MergeAsync(plain, actorTag)).ErrorMessage);
        Assert.Equal(refusal, (await service.MergeManyAsync([plain, actorTag], target)).ErrorMessage);
        Assert.Equal(refusal, (await service.MergeManyAsync([plain], actorTag)).ErrorMessage);
        Assert.Equal(["Blonde", "Solo", "Solowork"], await TagNamesAsync());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AMerge_ApprovesTheTarget_ChecksTheNfosOfBothTagsMovies_AndMakesNoSecondRuleForTheName(bool bulk)
    {
        var source = await AddTagAsync("Solowork");
        var target = (await factory.AddAsync(new Tag { Name = "Solo", NeedsReview = true })).Id;
        var other = await AddTagAsync("Other");
        var ofSource = (await factory.AddAsync(new Movie { Code = "ABC-001", MovieTags = { new MovieTag { TagId = source } } })).Id;
        var ofTarget = (await factory.AddAsync(new Movie { Code = "ABC-002", MovieTags = { new MovieTag { TagId = target } } })).Id;
        // In another case and for another tag: still a rule for this name.
        await factory.AddAsync(new TagReplacementRule { SourceValue = "SOLOWORK", MatchMode = TagMatchMode.CaseInsensitive, TargetTagId = other });

        Assert.True((await MergeOneAsync(service, bulk, source, target)).Success);

        await using var db = await factory.CreateDbContextAsync();
        Assert.False((await db.Tags.SingleAsync(t => t.Id == target)).NeedsReview);
        Assert.Equal(("SOLOWORK", other), await db.TagReplacementRules.Select(r => new ValueTuple<string, int>(r.SourceValue, r.TargetTagId)).SingleAsync());
        driftChecks.Received(1).Enqueue(Arg.Is<IReadOnlyCollection<int>>(ids => ids.Order().SequenceEqual(new[] { ofSource, ofTarget })));
    }

    /// <summary>Which rules differ only in case is the database's call: SQLite folds ASCII letters only, PostgreSQL all.</summary>
    [Fact]
    public async Task ABulkMerge_LeavesTheSameRulesAsASingleOne()
    {
        var single = await RulesLeftAsync(bulk: false);
        var bulk = await RulesLeftAsync(bulk: true);

        Assert.Equal(single, bulk);
        if (factory.Provider == DatabaseProvider.Sqlite)
        {
            Assert.Equal(["Exact É", "Exact ä", "Exact é", "CaseInsensitive alias", "CaseInsensitive Ä", "CaseInsensitive Ō", "CaseInsensitive ō"], bulk);
        }

        static async Task<List<string>> RulesLeftAsync(bool bulk)
        {
            using var factory = new TestDbContextFactory();
            var source = (await factory.AddAsync(new Tag { Name = "Ä" })).Id;
            var target = (await factory.AddAsync(new Tag { Name = "Solo" })).Id;
            await factory.AddRangeAsync(
                Rule("alias", TagMatchMode.CaseInsensitive, target), Rule("ALIAS", TagMatchMode.CaseInsensitive, source),
                Rule("ō", TagMatchMode.CaseInsensitive, target), Rule("Ō", TagMatchMode.CaseInsensitive, source),
                Rule("é", TagMatchMode.Exact, target), Rule("É", TagMatchMode.Exact, source),
                Rule("ä", TagMatchMode.Exact, target));

            Assert.True((await MergeOneAsync(TestServices.TagService(factory, Substitute.For<INfoSyncService>()), bulk, source, target)).Success);

            await using var db = await factory.CreateDbContextAsync();
            var rules = await db.TagReplacementRules.ToListAsync();
            Assert.All(rules, r => Assert.Equal(target, r.TargetTagId));
            return [.. rules.OrderByDescending(r => r.MatchMode == TagMatchMode.Exact).ThenBy(r => r.SourceValue, StringComparer.Ordinal).Select(r => $"{r.MatchMode} {r.SourceValue}")];
        }
    }

    [Fact]
    public async Task ABulkMerge_KeepsTheExactRulesOfTwoSources_ThatDifferInTheCaseOfANonAsciiLetter()
    {
        var (first, second, target) = (await AddTagAsync("First"), await AddTagAsync("Second"), await AddTagAsync("Solo"));
        await factory.AddRangeAsync(Rule("É", TagMatchMode.Exact, first), Rule("é", TagMatchMode.Exact, second));

        Assert.True((await service.MergeManyAsync([first, second], target)).Success);

        Assert.Equal(["É", "é"], await RuleValuesAsync());
    }

    [Fact]
    public async Task ABulkMerge_KeepsTheOldestRule_WhenSeveralSourcesHaveIt()
    {
        var (first, second, third, target) = (await AddTagAsync("First"), await AddTagAsync("Second"), await AddTagAsync("Third"), await AddTagAsync("Solo"));
        await factory.AddRangeAsync(
            Rule("ALIAS", TagMatchMode.CaseInsensitive, third), Rule("Alias", TagMatchMode.CaseInsensitive, second),
            Rule("alias", TagMatchMode.CaseInsensitive, first), Rule("aLIAS", TagMatchMode.Exact, third));

        Assert.True((await service.MergeManyAsync([third, second, first], target)).Success);

        Assert.Equal(["ALIAS", "aLIAS"], await RuleValuesAsync());
    }

    [Fact]
    public async Task IgnoringOneTag_SaysWhyItCant_AndSeveral_SkipsThoseItCant()
    {
        var (parent, plain) = (await AddTagAsync("Play"), await AddTagAsync("Junk"));
        await factory.AddAsync(new Tag { Name = "Subtag", ParentTagId = parent });
        var movie = (await factory.AddAsync(new Movie { Code = "ABC-001", MovieTags = { new MovieTag { TagId = plain } } })).Id;

        Assert.Equal("Tag not found.", (await service.IgnoreAsync(Missing)).ErrorMessage);
        Assert.Equal("Cannot ignore a category that has subtags. Reparent or delete the subtags first.", (await service.IgnoreAsync(parent)).ErrorMessage);
        Assert.Equal("Cannot delete a tag that has subtags. Reparent or delete the subtags first.", (await service.DeleteAsync(parent)).ErrorMessage);
        Assert.Equal(0, (await service.IgnoreManyAsync([])).Ignored);
        Assert.Equal(0, (await service.IgnoreManyAsync([parent, Missing])).Ignored);
        driftChecks.DidNotReceiveWithAnyArgs().Enqueue(default!);

        var several = await service.IgnoreManyAsync([parent, plain, plain, Missing]);
        Assert.Equal(1, several.Ignored);
        Assert.Equal([new SkippedTag(parent, TagService.SkippedForSubtags), new SkippedTag(Missing, TagService.SkippedAsGone)], several.Skipped);

        Assert.Equal(["Play", "Subtag"], await TagNamesAsync());
        Assert.Equal(["Junk"], await IgnoredAsync());
        driftChecks.Received(1).Enqueue(Arg.Is<IReadOnlyCollection<int>>(ids => ids.SequenceEqual(new[] { movie })));
    }

    /// <summary>The counts are those of the tag list. A tag's subtags and its parent don't count, and a movie that only had it
    /// through a clip isn't among the ids: putting the tag back would make it the movie's own.</summary>
    [Theory]
    [InlineData("ignore")]
    [InlineData("ignore many")]
    [InlineData("delete")]
    public async Task ATagThatGoes_SaysWhatItCameOff(string how)
    {
        var parent = await AddTagAsync("Places");
        var tag = (await factory.AddAsync(new Tag { Name = "Beach 2024", ParentTagId = parent })).Id;
        var (both, own) = (await AddMovieAsync("ABC-001", [tag, parent], scenes: [[tag], [tag, parent], []]), await AddMovieAsync("ABC-002", [tag]));
        var clipOnly = await AddMovieAsync("ABC-003", [], scenes: [[tag]], fromClips: [tag]);
        await AddMovieAsync("ABC-004", [parent]);
        var listed = (await service.GetTagItemAsync(tag))!;

        var takenOff = how switch
        {
            "ignore" => (await service.IgnoreAsync(tag)).TakenOff!,
            "ignore many" => (await service.IgnoreManyAsync([tag])).TakenOff,
            _ => (await service.DeleteAsync(tag)).TakenOff!,
        };

        var only = Assert.Single(takenOff.Tags);
        Assert.Equal((tag, "Beach 2024", 3, 3), (only.Id, only.Name, only.MovieCount, only.SceneCount));
        Assert.Equal((listed.MovieCount, listed.SceneCount), (only.MovieCount, only.SceneCount));
        Assert.Equal([both, own], only.OwnMovieIds);
        Assert.DoesNotContain(clipOnly, only.OwnMovieIds);
        Assert.Equal((3, 3), (takenOff.Movies, takenOff.Scenes));
    }

    [Fact]
    public async Task SeveralIgnoredTags_EachSayWhatTheyCameOff_AndTheTotalsCountAMovieOrSceneOnce()
    {
        var (first, second, unused, parent) = (await AddTagAsync("First"), await AddTagAsync("Second"), await AddTagAsync("Unused"), await AddTagAsync("Places"));
        await factory.AddAsync(new Tag { Name = "Subtag", ParentTagId = parent });
        var shared = await AddMovieAsync("ABC-001", [first, second, parent], scenes: [[first, second], [second], [parent]]);
        var other = await AddMovieAsync("ABC-002", [second]);

        var result = await service.IgnoreManyAsync([unused, second, parent, first]);

        Assert.Equal((3, parent), (result.Ignored, Assert.Single(result.Skipped).Id));
        Assert.Equal(
            [(first, "First", 1, 1, $"{shared}"), (second, "Second", 2, 2, $"{shared},{other}"), (unused, "Unused", 0, 0, "")],
            result.TakenOff.Tags.Select(t => (t.Id, t.Name, t.MovieCount, t.SceneCount, string.Join(',', t.OwnMovieIds))));
        Assert.Equal((2, 2), (result.TakenOff.Movies, result.TakenOff.Scenes));
    }

    [Fact]
    public async Task ATagOnMoreMoviesThanItNames_CountsThemAll_AndNamesTheLowestIds()
    {
        var (tag, second) = (await AddTagAsync("Beach 2024"), await AddTagAsync("Hair"));
        var movies = Enumerable.Range(1, TagService.MaxOwnMovieIds + 5).Select(i => new Movie { Code = $"ABC-{i:000}" }).ToList();
        await factory.AddRangeAsync([.. movies]);
        var ids = movies.Select(m => m.Id).Order().ToList();
        // The highest ids first, so the order they were added in isn't the one asked for.
        await factory.AddRangeAsync([.. ids.AsEnumerable().Reverse().Select(id => new MovieTag { MovieId = id, TagId = tag })]);
        await factory.AddAsync(new MovieTag { MovieId = ids[^1], TagId = second });

        var takenOff = (await service.IgnoreManyAsync([tag, second])).TakenOff;

        Assert.Equal([ids.Count, 1], takenOff.Tags.Select(t => t.MovieCount));
        Assert.Equal(ids.Take(TagService.MaxOwnMovieIds), takenOff.Tags[0].OwnMovieIds);
        Assert.Equal([ids[^1]], takenOff.Tags[1].OwnMovieIds);
        Assert.Equal((ids.Count, 0), (takenOff.Movies, takenOff.Scenes));
        Assert.Equal(McpMovieWriteTools.MaxBulkMovies, TagService.MaxOwnMovieIds);
    }

    [Fact]
    public async Task AMergedTag_CountsWhatHadIt_AlsoWhatAlreadyHadTheTarget()
    {
        var (first, second, target) = (await AddTagAsync("First"), await AddTagAsync("Second"), await AddTagAsync("Target"));
        await AddMovieAsync("ABC-001", [first, second, target], scenes: [[first, target], [first, second]]);
        await AddMovieAsync("ABC-002", [second], scenes: [[target]]);
        await AddMovieAsync("ABC-003", [target]);
        var single = await AddTagAsync("Single");
        await AddMovieAsync("ABC-004", [single, target], scenes: [[single]]);

        var several = (await service.MergeManyAsync([second, first], target)).TakenOff!;
        var one = (await service.MergeAsync(single, target)).TakenOff!;

        Assert.Equal([(first, "First", 1, 2), (second, "Second", 2, 1)], several.Tags.Select(t => (t.Id, t.Name, t.MovieCount, t.SceneCount)));
        Assert.Equal((2, 2), (several.Movies, several.Scenes));
        Assert.Equal([(single, "Single", 1, 1)], one.Tags.Select(t => (t.Id, t.Name, t.MovieCount, t.SceneCount)));
        Assert.Equal((1, 1), (one.Movies, one.Scenes));
        Assert.All([.. several.Tags, .. one.Tags], t => Assert.Empty(t.OwnMovieIds));
    }

    /// <summary>[SqliteFact]: on PostgreSQL two such tags can't exist, and both ways find the entry.</summary>
    [SqliteFact]
    public async Task ANameIgnoredInAnotherCaseOfANonAsciiLetter_IsAddedForOneTag_ButNotForSeveral()
    {
        await factory.AddAsync(new IgnoredTag { Value = "é", MatchMode = TagMatchMode.CaseInsensitive });

        var ignored = await service.IgnoreManyAsync([await AddTagAsync("É")]);
        Assert.Equal(1, ignored.Ignored);
        Assert.Empty(ignored.Skipped);
        Assert.Equal(["é"], await IgnoredAsync());
        Assert.Equal(2, (await service.IgnoreManyAsync([await AddTagAsync("Ō"), await AddTagAsync("ō")])).Ignored);
        Assert.Equal(["é", "Ō"], await IgnoredAsync());

        Assert.True((await service.IgnoreAsync(await AddTagAsync("É"))).Success);
        Assert.Equal(["É", "é", "Ō"], await IgnoredAsync());
    }

    private static Task<TagOperationResult> MergeOneAsync(TagService service, bool bulk, int source, int target) => bulk
        ? service.MergeManyAsync([source], target, createReplacementRule: true)
        : service.MergeAsync(source, target, createReplacementRule: true);

    private static TagReplacementRule Rule(string value, TagMatchMode mode, int target) => new() { SourceValue = value, MatchMode = mode, TargetTagId = target };

    /// <summary>A movie with its own tags, the tags of each of its scenes, and the tags it only has through those.</summary>
    private async Task<int> AddMovieAsync(string code, int[] own, int[][]? scenes = null, int[]? fromClips = null)
    {
        var movie = new Movie { Code = code };
        foreach (var id in own) movie.MovieTags.Add(new MovieTag { TagId = id });
        foreach (var id in fromClips ?? []) movie.MovieTags.Add(new MovieTag { TagId = id, IsExplicit = false, FromClips = true });
        await factory.AddAsync(movie);
        foreach (var (i, tags) in (scenes ?? []).Index())
        {
            var scene = new Scene { MovieId = movie.Id, StartSeconds = i * 60 };
            foreach (var id in tags) scene.SceneTags.Add(new SceneTag { TagId = id });
            await factory.AddAsync(scene);
        }
        return movie.Id;
    }

    private async Task<int> AddTagAsync(string name) => (await factory.AddAsync(new Tag { Name = name })).Id;

    private Task<List<string>> TagNamesAsync() => SortedAsync(db => db.Tags.Select(t => t.Name));

    private Task<List<string>> RuleValuesAsync() => SortedAsync(db => db.TagReplacementRules.Select(r => r.SourceValue));

    private Task<List<string>> IgnoredAsync() => SortedAsync(db => db.IgnoredTags.Select(i => i.Value));

    private async Task<List<string>> SortedAsync(Func<AppDbContext, IQueryable<string>> query)
    {
        await using var db = await factory.CreateDbContextAsync();
        return [.. (await query(db).ToListAsync()).Order(StringComparer.Ordinal)];
    }
}
