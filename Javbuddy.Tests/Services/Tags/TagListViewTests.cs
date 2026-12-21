using Javbuddy.Services.Tags;

namespace Javbuddy.Tests.Services.Tags;

public class TagListViewTests
{
    private static readonly DateTime Day = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    private static TagListItem Tag(int id, string name, int movies = 0, bool review = false, string? parent = null, int daysOld = 0) =>
        new(id, name, movies, review, Day.AddDays(-daysOld), parent is null ? null : 99, parent);

    private static readonly TagListItem[] Catalog =
    [
        Tag(1, "Solo", movies: 5),
        Tag(2, "cosplay", movies: 9, daysOld: 3),
        Tag(3, "ram", movies: 9, review: true, parent: "Cosplay", daysOld: 1),
        Tag(4, "Outdoor", movies: 1, review: true, daysOld: 2),
    ];

    [Fact]
    public void ABlankSearch_KeepsEveryTag()
    {
        Assert.Equal(4, TagListView.Apply(Catalog, "  ", TagSortOrder.NameAsc).Count);
        Assert.Equal(4, TagListView.Apply(Catalog, null, TagSortOrder.NameAsc).Count);
    }

    [Fact]
    public void Search_MatchesTheNameOrTheParentsName_IgnoringCase()
    {
        var names = TagListView.Apply(Catalog, " COS ", TagSortOrder.NameAsc).Select(t => t.Name);

        Assert.Equal(["cosplay", "ram"], names);
    }

    [Fact]
    public void NeedsReviewOnly_KeepsTheTagsAwaitingReview()
    {
        var names = TagListView.Apply(Catalog, null, TagSortOrder.NameAsc, needsReviewOnly: true).Select(t => t.Name);

        Assert.Equal(["Outdoor", "ram"], names);
    }

    [Fact]
    public void Sort_OrdersByNameUsageOrDateAdded()
    {
        Assert.Equal(["cosplay", "Outdoor", "ram", "Solo"], TagListView.Sort(Catalog, TagSortOrder.NameAsc).Select(t => t.Name));
        Assert.Equal(["cosplay", "ram", "Solo", "Outdoor"], TagListView.Sort(Catalog, TagSortOrder.UsageDesc).Select(t => t.Name));
        Assert.Equal(["Outdoor", "Solo", "cosplay", "ram"], TagListView.Sort(Catalog, TagSortOrder.UsageAsc).Select(t => t.Name));
        Assert.Equal(["Solo", "ram", "Outdoor", "cosplay"], TagListView.Sort(Catalog, TagSortOrder.DateAddedDesc).Select(t => t.Name));
    }

    [Fact]
    public void Apply_DoesNotChangeTheCatalog()
    {
        var before = Catalog.Select(t => t.Id).ToList();

        TagListView.Apply(Catalog, "cos", TagSortOrder.UsageDesc, needsReviewOnly: true);

        Assert.Equal(before, Catalog.Select(t => t.Id));
    }
}
