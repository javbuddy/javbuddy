using Javbuddy.Models;
using Javbuddy.Services.Actors;
using Javbuddy.Services.Api;
using Javbuddy.Services.Tags;

namespace Javbuddy.Tests.Services.Api;

public class ApiActorMappersTests
{
    [Fact]
    public void ToActorSummary_LinksThePageAndAThumbnailOnlyWhenThereIsOne()
    {
        var withImage = ApiMappers.ToActorSummary(new ActorCardModel(3, "Mikami Yua", 4, HasImage: true, JapaneseNameKana: "みかみ", OwnedCount: 3), "/jb");
        var without = ApiMappers.ToActorSummary(new ActorCardModel(4, "Aika", 0, HasImage: false), "");

        Assert.Equal("/jb/actor-image/3/thumb", withImage.ImageUrl);
        Assert.Equal("/jb/actors/Mikami%20Yua", withImage.WebUrl);
        Assert.Equal("みかみ", withImage.JapaneseName);
        Assert.Equal((4, 3), (withImage.MovieCount, withImage.OwnedCount));
        Assert.Null(without.ImageUrl);
    }

    [Fact]
    public void ToActorDetail_TakesTheProfileFromTheActor_AndCountsFromItsCard()
    {
        var actor = new Actor
        {
            Id = 3,
            FirstName = "Yua",
            LastName = "Mikami",
            BirthDate = new DateTime(1993, 8, 16),
            HeightCm = 159,
            Bust = 83,
            CreatedAt = new DateTime(2024, 1, 2, 3, 4, 5, DateTimeKind.Unspecified),
        };
        actor.Aliases.Add(new ActorAlias { Id = 7, Name = "Yua M" });
        actor.Aliases.Add(new ActorAlias { Id = 8, Name = "Mikami" });
        var card = new ActorCardModel(3, "Mikami Yua", 5, HasImage: false, OwnedCount: 2, BirthDate: actor.BirthDate);

        var detail = ApiMappers.ToActorDetail(actor, card, "/jb");

        Assert.Equal("Mikami Yua", detail.Name);
        Assert.Equal([new ActorAliasItem(8, "Mikami"), new ActorAliasItem(7, "Yua M")], detail.Aliases);
        Assert.Equal(new DateOnly(1993, 8, 16), detail.BirthDate);
        Assert.Equal((5, 2, 3), (detail.MovieCount, detail.OwnedCount, detail.WantedCount));
        Assert.Equal(DateTimeKind.Utc, detail.AddedAt.Kind);
        Assert.Null(detail.ImageUrl);
        Assert.Equal("/jb/actors/Mikami%20Yua/missing", detail.MissingReleasesUrl);
    }

    [Fact]
    public void ToTagItem_LabelsASubtagWithItsParent()
    {
        var item = ApiMappers.ToTagItem(new TagListItem(7, "Black", 3, true, new DateTime(2024, 1, 1), 2, "Hair", 0) { SceneCount = 4 });

        Assert.Equal("Hair › Black", item.Label);
        Assert.Equal((2, "Hair"), (item.ParentTagId, item.ParentName));
        Assert.Equal((3, 4), (item.MovieCount, item.SceneCount));
        Assert.Equal(DateTimeKind.Utc, item.AddedAt.Kind);
    }

    [Fact]
    public void ToTagTreeItem_NestsSubtags_EachWithNoSubtagsOfItsOwn()
    {
        var node = new TagTreeNode(2, "Hair", 1, 5, false, new DateTime(2024, 1, 1), [new TagListItem(7, "Black", 4, false, new DateTime(2024, 1, 2), 2, "Hair")]);

        var item = ApiMappers.ToTagTreeItem(node);

        Assert.Equal((1, 5), (item.MovieCount, item.TotalMovieCount));
        var sub = Assert.Single(item.Subtags);
        Assert.Equal((7, "Black", 4, 4), (sub.Id, sub.Name, sub.MovieCount, sub.TotalMovieCount));
        Assert.Empty(sub.Subtags);
    }
}
