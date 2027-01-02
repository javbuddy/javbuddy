using Javbuddy.Models;
using Javbuddy.Services.Nfo;
using Javbuddy.Services.Tags;
using Javbuddy.Tests.TestSupport;
using Microsoft.EntityFrameworkCore;
using NSubstitute;

namespace Javbuddy.Tests.Services.Tags;

/// <summary>Several rules or ignore entries for one name: an exact rule beats a case-insensitive one, then the older wins.
/// An exact one never stands in for a case-insensitive one, or for an exact one in another case.</summary>
public sealed class TagRulePrecedenceTests : IDisposable
{
    private readonly TestDbContextFactory factory = new();
    private readonly TagService service;

    public TagRulePrecedenceTests() => service = TestServices.TagService(factory, Substitute.For<INfoSyncService>());

    public void Dispose() => factory.Dispose();

    [Fact]
    public async Task AnExactRule_BeatsAnOlderCaseInsensitiveOne_InImportPreviewAndLibraryPass()
    {
        var (any, exact) = (await AddTagAsync("Any"), await AddTagAsync("Exact"));
        await AddRuleAsync("SOLO", TagMatchMode.CaseInsensitive, any);
        await AddRuleAsync("Solo", TagMatchMode.Exact, exact);

        Assert.Equal("Exact", await ImportAsync("Solo"));
        Assert.Equal("Any", await ImportAsync("solo"));
        await using (var db = await factory.CreateDbContextAsync())
        {
            Assert.Equal(["Exact", "Any"], (await TagNormalization.ResolveRawValuesAsync(db, ["Solo", "solo"])).Select(r => r.Resolved));
        }

        var solo = await AddTagAsync("Solo");
        var movie = (await factory.AddAsync(new Movie { Code = "LIB-001", MetaGenres = "Solo", MovieTags = { new MovieTag { TagId = solo } } })).Id;
        var scene = (await factory.AddAsync(new Scene { MovieId = movie, StartSeconds = 0, EndSeconds = 5, SceneTags = { new SceneTag { TagId = solo } } })).Id;
        await ApplyToLibraryAsync();

        await using var after = await factory.CreateDbContextAsync();
        Assert.Equal("Exact", (await after.Movies.SingleAsync(m => m.Id == movie)).MetaGenres);
        Assert.Equal(exact, (await after.SceneTags.SingleAsync(t => t.SceneId == scene)).TagId);
    }

    [Fact]
    public async Task OfTwoCaseInsensitiveRules_TheOlderOneWins()
    {
        var (older, newer) = (await AddTagAsync("Older"), await AddTagAsync("Newer"));
        var first = await AddRuleAsync("Solo", TagMatchMode.CaseInsensitive, older);
        await AddRuleAsync("SOLO", TagMatchMode.CaseInsensitive, newer);
        // PostgreSQL stores a changed row behind the others, and without an order reads it last.
        await using (var db = await factory.CreateDbContextAsync())
        {
            (await db.TagReplacementRules.SingleAsync(r => r.Id == first)).CreatedAt = new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc);
            await db.SaveChangesAsync();
        }

        Assert.Equal("Older", await ImportAsync("solo"));
    }

    [Fact]
    public async Task TheLibraryPass_KeepsAnUnusedTag_ThatAnExactRuleKeepsAsItself()
    {
        var (solo, other) = (await AddTagAsync("Solo"), await AddTagAsync("Other"));
        await AddRuleAsync("SOLO", TagMatchMode.CaseInsensitive, other);
        await AddRuleAsync("Solo", TagMatchMode.Exact, solo);

        await ApplyToLibraryAsync();

        Assert.Equal("Solo", await ImportAsync("Solo"));
        Assert.Equal("Other", await ImportAsync("solo"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AMerge_KeepsAnExactRuleInAnotherCase(bool bulk)
    {
        var (source, target) = (await AddTagAsync("Solowork"), await AddTagAsync("Alone"));
        await AddRuleAsync("solo", TagMatchMode.Exact, target);
        await AddRuleAsync("SOLO", TagMatchMode.Exact, source);

        await MergeAsync(bulk, source, target, createReplacementRule: false);

        Assert.Equal("Alone", await ImportAsync("solo"));
        Assert.Equal("Alone", await ImportAsync("SOLO"));
    }

    /// <summary>The oldest rule wins, so a merge that dropped it would hand the name to the next oldest, of a third tag.</summary>
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task AMerge_KeepsTheOldestRule_SoTheNameStillLeadsToTheTarget(bool bulk, bool targetHasTheOldest)
    {
        var (source, target, other) = (await AddTagAsync("Source"), await AddTagAsync("Target"), await AddTagAsync("Other"));
        await AddRuleAsync("SOLO", TagMatchMode.CaseInsensitive, targetHasTheOldest ? target : source);
        await AddRuleAsync("Solo", TagMatchMode.CaseInsensitive, other);
        await AddRuleAsync("solo", TagMatchMode.CaseInsensitive, targetHasTheOldest ? source : target);

        await MergeAsync(bulk, source, target, createReplacementRule: false);

        Assert.Equal("Target", await ImportAsync("solo"));
        Assert.Equal([("SOLO", target), ("Solo", other)], await RulesAsync());
    }

    [Fact]
    public async Task ABulkMerge_KeepsTheOldestRule_AlsoWhenANewerSourceHasIt()
    {
        var (first, second, target, other) = (await AddTagAsync("First"), await AddTagAsync("Second"), await AddTagAsync("Target"), await AddTagAsync("Other"));
        await AddRuleAsync("SOLO", TagMatchMode.CaseInsensitive, second);
        await AddRuleAsync("Solo", TagMatchMode.CaseInsensitive, other);
        await AddRuleAsync("solo", TagMatchMode.CaseInsensitive, first);
        await AddRuleAsync("sOLO", TagMatchMode.CaseInsensitive, target);

        Assert.True((await service.MergeManyAsync([first, second], target)).Success);

        Assert.Equal("Target", await ImportAsync("solo"));
        Assert.Equal([("SOLO", target), ("Solo", other)], await RulesAsync());
    }

    [Fact]
    public async Task ABulkMerge_KeepsTheExactRulesOfTwoSources()
    {
        var (first, second, target) = (await AddTagAsync("First"), await AddTagAsync("Second"), await AddTagAsync("Alone"));
        await AddRuleAsync("solo", TagMatchMode.Exact, first);
        await AddRuleAsync("SOLO", TagMatchMode.Exact, second);

        Assert.True((await service.MergeManyAsync([first, second], target)).Success);

        Assert.Equal("Alone", await ImportAsync("solo"));
        Assert.Equal("Alone", await ImportAsync("SOLO"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AMergedTag_DoesNotComeBack_WhenOnlyAnExactRuleInAnotherCaseExists(bool bulk)
    {
        var (source, target, other) = (await AddTagAsync("Solo"), await AddTagAsync("Alone"), await AddTagAsync("Other"));
        await AddRuleAsync("solo", TagMatchMode.Exact, other);

        await MergeAsync(bulk, source, target, createReplacementRule: true);

        Assert.Equal("Alone", await ImportAsync("Solo"));
        Assert.Equal("Alone", await ImportAsync("SOLO"));
        Assert.Equal("Other", await ImportAsync("solo"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AnIgnoredTag_DoesNotComeBack_WhenOnlyAnExactEntryInAnotherCaseExists(bool bulk)
    {
        var tag = await AddTagAsync("Solo");
        await factory.AddAsync(new IgnoredTag { Value = "solo", MatchMode = TagMatchMode.Exact });

        if (bulk) Assert.Equal(1, (await service.IgnoreManyAsync([tag])).Ignored);
        else Assert.True((await service.IgnoreAsync(tag)).Success);

        Assert.Null(await ImportAsync("Solo"));
        Assert.Null(await ImportAsync("solo"));
    }

    private async Task<List<(string, int)>> RulesAsync()
    {
        await using var db = await factory.CreateDbContextAsync();
        return [.. (await db.TagReplacementRules.OrderBy(r => r.Id).ToListAsync()).Select(r => (r.SourceValue, r.TargetTagId))];
    }

    private int imported;

    /// <summary>The genre text of a new movie whose metadata names <paramref name="genre"/>.</summary>
    private async Task<string?> ImportAsync(string genre)
    {
        await using var db = await factory.CreateDbContextAsync();
        var movie = new Movie { Code = $"IMP-{++imported:000}" };
        db.Movies.Add(movie);
        await db.SaveChangesAsync();
        await TagNormalization.ApplyToMovieAsync(db, movie, [genre]);
        await db.SaveChangesAsync();
        return movie.MetaGenres;
    }

    private async Task ApplyToLibraryAsync()
    {
        await using var db = await factory.CreateDbContextAsync();
        await TagNormalization.ApplyToLibraryAsync(db);
    }

    private async Task MergeAsync(bool bulk, int source, int target, bool createReplacementRule) => Assert.True((bulk
        ? await service.MergeManyAsync([source], target, createReplacementRule)
        : await service.MergeAsync(source, target, createReplacementRule)).Success);

    private async Task<int> AddTagAsync(string name) => (await factory.AddAsync(new Tag { Name = name })).Id;

    private async Task<int> AddRuleAsync(string value, TagMatchMode mode, int target) =>
        (await factory.AddAsync(new TagReplacementRule { SourceValue = value, MatchMode = mode, TargetTagId = target })).Id;
}
