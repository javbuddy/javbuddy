using Javbuddy.Models;
using Javbuddy.Services.Javinizer;
using Javbuddy.Services.Tags;
using Javbuddy.Services.Torrents.SortWizard;
using Javbuddy.Tests.TestSupport;
using Microsoft.EntityFrameworkCore;
using NSubstitute;

namespace Javbuddy.Tests.Services.Torrents;

public class SortEditorLookupServiceTests
{
    private static SortEditorLookupService Create(TestDbContextFactory factory, ITagService? tags = null) =>
        new(factory, tags ?? Substitute.For<ITagService>());

    [Fact]
    public async Task ToActressDtoAsync_MapsTrackedActorIncludingPipeSeparatedAliases()
    {
        using var factory = new TestDbContextFactory();
        var actor = new Actor { FirstName = "Moe", LastName = "Sakakibara", JapaneseNameKanji = "榊原萌" };
        actor.Aliases.Add(new ActorAlias { Name = "Moe S" });
        actor.Aliases.Add(new ActorAlias { Name = "M. Sakakibara" });
        await factory.AddAsync(actor);
        var id = actor.Id;

        var dto = await Create(factory).ToActressDtoAsync(id);

        Assert.NotNull(dto);
        Assert.Null(dto!.Id);
        Assert.Equal("Moe", dto.FirstName);
        Assert.Equal("Sakakibara", dto.LastName);
        Assert.Equal("榊原萌", dto.JapaneseName);
        Assert.Equal(["Moe S", "M. Sakakibara"], dto.Aliases!.Split('|').Order().Reverse());
    }

    [Fact]
    public async Task ToActressDtoAsync_UnknownActor_ReturnsNull()
    {
        using var factory = new TestDbContextFactory();

        Assert.Null(await Create(factory).ToActressDtoAsync(999));
    }

    [Fact]
    public async Task MatchTrackedActorsAsync_MatchesByKanjiThenName_ParallelToInput()
    {
        using var factory = new TestDbContextFactory();
        var b = new Actor { FirstName = "Bbb", JapaneseNameKanji = "新木 希空" };
        var c = new Actor { FirstName = "Yui", LastName = "Hatano" };
        await factory.AddRangeAsync(b, c);
        var byKanji = b.Id;
        var byName = c.Id;

        var matches = await Create(factory).MatchTrackedActorsAsync(
        [
            new ActressViewDto { JapaneseName = "新木希空" },
            new ActressViewDto { FirstName = "yui", LastName = "HATANO" },
            new ActressViewDto { FirstName = "Nobody" }
        ]);

        Assert.Equal(3, matches.Count);
        Assert.Equal(byKanji, matches[0]!.ActorId);
        Assert.Equal(byName, matches[1]!.ActorId);
        Assert.Null(matches[2]);
        Assert.False(matches[0]!.HasImage);
    }

    [Fact]
    public async Task GetTopTagsAsync_ReturnsApprovedTagsByUsage_QualifiedWithParent()
    {
        using var factory = new TestDbContextFactory();
        var tags = Substitute.For<ITagService>();
        tags.GetTagsAsync(null, TagSortOrder.UsageDesc, Arg.Any<CancellationToken>()).Returns(
        [
            new TagListItem(1, "VR", 50, false, DateTime.UtcNow),
            new TagListItem(2, "Unreviewed", 40, true, DateTime.UtcNow),
            new TagListItem(3, "Cowgirl", 30, false, DateTime.UtcNow, 9, "Position"),
            new TagListItem(4, "Solo", 20, false, DateTime.UtcNow)
        ]);

        var top = await Create(factory, tags).GetTopTagsAsync(2);

        Assert.Equal(["VR", $"Position{Tag.HierarchyDelimiter}Cowgirl"], top);
    }

    [Fact]
    public async Task MatchTrackedActorsAsync_KanjiStoredWithIdeographicSpace_StillMatches()
    {
        using var factory = new TestDbContextFactory();
        var id = (await factory.AddAsync(new Actor { FirstName = "Yua", JapaneseNameKanji = "三上\u3000悠亜" })).Id;

        var matches = await Create(factory).MatchTrackedActorsAsync([new ActressViewDto { JapaneseName = "三上悠亜" }]);

        Assert.Equal(id, Assert.Single(matches)!.ActorId);
    }

    [Fact]
    public async Task MatchTrackedActorsAsync_NeverMatchesAnUnidentifiedPerformer()
    {
        using var factory = new TestDbContextFactory();
        await using (var db = await factory.CreateDbContextAsync())
        {
            var movie = new Movie { Code = "ABC-123" };
            db.Movies.Add(movie);
            await db.SaveChangesAsync();
            db.Actors.Add(new Actor { FirstName = "Redhead", LastName = "ABC-123", PlaceholderMovieId = movie.Id, JapaneseNameKanji = "素人" });
            await db.SaveChangesAsync();
        }

        var matches = await Create(factory).MatchTrackedActorsAsync(
        [
            new ActressViewDto { FirstName = "Redhead" },
            new ActressViewDto { JapaneseName = "素人" }
        ]);

        Assert.All(matches, Assert.Null);
    }

    [Fact]
    public async Task RefuseGenreAsync_LetsPartsThatAreTagsAlreadyThrough_AndTheImportReusesThem()
    {
        using var factory = new TestDbContextFactory();
        var play = new Tag { Name = "Play" };
        await factory.AddRangeAsync(play, new Tag { Name = "A › B", ParentTag = play }, new Tag { Name = "Old##Name" });
        await factory.AddRangeAsync(
            new IgnoredTag { Value = "Ignored › Name", MatchMode = TagMatchMode.CaseInsensitive },
            new TagReplacementRule { SourceValue = "Replaced › Name", MatchMode = TagMatchMode.CaseInsensitive, TargetTagId = play.Id });
        var lookup = Create(factory);

        string[] fine = ["Cosplay", "Play##Radio", "Play##a › b", "A › B", "Old##Name", "Ignored › Name", "Replaced › Name"];
        foreach (var genre in fine) Assert.Null(await lookup.RefuseGenreAsync(genre));
        // An ignored or replaced name is that only as a whole: here the import would create a tag with it.
        string[] refused = ["Play##C › D", "C › D##A › B", "Play##Ignored › Name", "Play##Replaced › Name"];
        foreach (var genre in refused) Assert.Equal(TagNames.RefuseGenre(genre), await lookup.RefuseGenreAsync(genre));

        await using var db = await factory.CreateDbContextAsync();
        var movie = new Movie { Code = "ABC-814" };
        db.Movies.Add(movie);
        await db.SaveChangesAsync();
        await TagNormalization.ApplyToMovieAsync(db, movie, await TagNormalization.NormalizeRawValuesAsync(db, ["Play##A › B"]));
        Assert.Equal("Play##A › B", movie.MetaGenres);
        Assert.Equal(3, await db.Tags.CountAsync());
    }
}
