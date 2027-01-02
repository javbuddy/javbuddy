using Javbuddy.Data;
using Javbuddy.Models;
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
