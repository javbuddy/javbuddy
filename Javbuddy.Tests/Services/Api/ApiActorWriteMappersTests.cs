using System.Text.Json;
using Javbuddy.Models;
using Javbuddy.Services.ActorEnrichment;
using Javbuddy.Services.Api;

namespace Javbuddy.Tests.Services.Api;

public class ApiActorWriteMappersTests
{
    private static JsonElement Json(string json)
    {
        using var document = JsonDocument.Parse(json);
        return document.RootElement.Clone();
    }

    private static Actor Current()
    {
        var actor = new Actor
        {
            Id = 4,
            FirstName = "Yua",
            LastName = "Mikami",
            JapaneseNameKanji = "三上悠亜",
            JapaneseNameKana = "みかみゆあ",
            R18DevName = "Yua Mikami",
            R18DevId = 77,
            JellyfinPersonId = "jf-1",
            BirthDate = new DateTime(1993, 8, 16),
            HeightCm = 159,
            CupSize = "E",
            Bust = 83,
            Waist = 57,
            Hips = 85,
            IsRetired = true,
        };
        actor.CupSizePeriods.Add(new ActorCupSizePeriod { EffectiveFrom = new DateTime(2022, 1, 1), CupSize = "F" });
        actor.CupSizePeriods.Add(new ActorCupSizePeriod { EffectiveFrom = new DateTime(2020, 1, 1), CupSize = "E" });
        return actor;
    }

    [Fact]
    public void TryReadActorPatch_LeftOutFieldsKeepTheirValues_NullOrEmptyClears_SentOnesChange()
    {
        var ok = ApiMappers.TryReadActorPatch(
            Json("""{"lastName":null,"japaneseNameKana":"","heightCm":160,"bustCm":null,"birthDate":"1993-08-17","isRetired":false,"IsTransgender":true}"""),
            Current(), out var update, out var errors);

        Assert.True(ok, string.Join("; ", errors.SelectMany(e => e.Value)));
        Assert.Equal(4, update.Id);
        Assert.Equal("Yua", update.FirstName);
        Assert.Null(update.LastName);
        Assert.Equal("三上悠亜", update.JapaneseNameKanji);
        Assert.Equal("", update.JapaneseNameKana);
        Assert.Equal(160, update.HeightCm);
        Assert.Null(update.Bust);
        Assert.Equal((57, 85), (update.Waist, update.Hips));
        Assert.Equal("E", update.CupSize);
        Assert.Equal(new DateTime(1993, 8, 17), update.BirthDate);
        Assert.False(update.IsRetired);
        Assert.True(update.IsTransgender);
        // What the patch doesn't reach is carried over, so saving it changes nothing else.
        Assert.Equal(("Yua Mikami", (int?)77, "jf-1"), (update.R18DevName, update.R18DevId, update.JellyfinPersonId));
        Assert.Equal(
            [(new DateTime(2020, 1, 1), "E"), (new DateTime(2022, 1, 1), "F")],
            update.CupSizePeriods.Select(p => (p.EffectiveFrom!.Value, p.CupSize!)));
    }

    [Theory]
    [InlineData("""[]""", "")]
    [InlineData("""{}""", "")]
    [InlineData("""{"firstName":null}""", "firstName")]
    [InlineData("""{"firstName":"  "}""", "firstName")]
    [InlineData("""{"lastName":5}""", "lastName")]
    [InlineData("""{"birthDate":"16/08/1993"}""", "birthDate")]
    [InlineData("""{"heightCm":0}""", "heightCm")]
    [InlineData("""{"waistCm":301}""", "waistCm")]
    [InlineData("""{"hipsCm":85.5}""", "hipsCm")]
    [InlineData("""{"bustCm":"83"}""", "bustCm")]
    [InlineData("""{"isRetired":null}""", "isRetired")]
    [InlineData("""{"cupSize":"ABCDEFGHIJK"}""", "cupSize")]
    [InlineData("""{"cupSize":"e"}""", "cupSize")]
    [InlineData("""{"cupSize":"E "}""", "cupSize")]
    [InlineData("""{"aliases":["x"]}""", "aliases")]
    public void TryReadActorPatch_RefusesWhatItCantApply(string json, string field)
    {
        Assert.False(ApiMappers.TryReadActorPatch(Json(json), Current(), out _, out var errors));
        Assert.True(errors.ContainsKey(field), string.Join(", ", errors.Keys));
    }

    [Fact]
    public void TryReadActorPatch_RefusesAnOverLongName()
    {
        var name = new string('x', ApiMappers.MaxNameLength + 1);

        Assert.False(ApiMappers.TryReadActorPatch(Json(JsonSerializer.Serialize(new { firstName = name })), Current(), out _, out var errors));
        Assert.True(errors.ContainsKey("firstName"));
        Assert.False(ApiMappers.TryReadActorPatch(Json(JsonSerializer.Serialize(new { japaneseNameKanji = name })), Current(), out _, out errors));
        Assert.True(errors.ContainsKey("japaneseNameKanji"));
    }

    [Theory]
    [InlineData("Bust", "bustCm")]
    [InlineData("Waist", "waistCm")]
    [InlineData("Hips", "hipsCm")]
    [InlineData("HeightCm", "heightCm")]
    [InlineData("JapaneseNameKanji", "japaneseNameKanji")]
    [InlineData("R18DevId", "r18DevId")]
    [InlineData("IsRetired", "isRetired")]
    public void ToActorFieldName_UsesTheApiNames(string field, string expected)
    {
        Assert.Equal(expected, ApiMappers.ToActorFieldName(field));
    }

    [Fact]
    public void ToActorRefresh_CarriesTheSourceFieldsAliasesAndPicture()
    {
        var detail = ApiMappers.ToActorDetail(Current(), new Javbuddy.Services.Actors.ActorCardModel(4, "Mikami Yua", 1, HasImage: true));
        var result = ActorEnrichmentResult.Ok("Local", 3, ["JapaneseNameKana", "Bust"], ["Yua-chan"], imageRefreshed: true, skippedAliases: ["Tohno Miho"]);

        var refresh = ApiMappers.ToActorRefresh(detail, result);

        Assert.Same(detail, refresh.Actor);
        Assert.Equal("Local", refresh.Source);
        Assert.Equal(["japaneseNameKana", "bustCm"], refresh.UpdatedFields);
        Assert.Equal(["Yua-chan"], refresh.AddedAliases);
        Assert.Equal(["Tohno Miho"], refresh.SkippedAliases);
        Assert.True(refresh.ImageRefreshed);
    }

    [Fact]
    public void TryReadTagPatch_ReadsTheNameAndTheParent_NullParentMakesItTopLevel()
    {
        Assert.True(ApiMappers.TryReadTagPatch(Json("""{"name":" Big Hats ","parentTagId":12}"""), "Drama", out var edit, out _));
        Assert.Equal(new TagEdit(true, "Big Hats", true, 12), edit);

        Assert.True(ApiMappers.TryReadTagPatch(Json("""{"parentTagId":null}"""), "Drama", out edit, out _));
        Assert.Equal(new TagEdit(false, null, true, null), edit);
    }

    [Theory]
    [InlineData("""{}""", "")]
    [InlineData("""{"name":null}""", "name")]
    [InlineData("""{"name":"  "}""", "name")]
    [InlineData("""{"parentTagId":"12"}""", "parentTagId")]
    [InlineData("""{"parentTagId":1.5}""", "parentTagId")]
    [InlineData("""{"needsReview":false}""", "needsReview")]
    public void TryReadTagPatch_RefusesWhatItCantApply(string json, string field)
    {
        Assert.False(ApiMappers.TryReadTagPatch(Json(json), "Drama", out _, out var errors));
        Assert.True(errors.ContainsKey(field), string.Join(", ", errors.Keys));
    }

    [Fact]
    public void ValidateTagName_NeedsANameOfAtMost200Characters()
    {
        Assert.Null(ApiMappers.ValidateTagName("Creampie"));
        Assert.NotNull(ApiMappers.ValidateTagName(null));
        Assert.NotNull(ApiMappers.ValidateTagName(" "));
        Assert.NotNull(ApiMappers.ValidateTagName(new string('x', 201)));
    }

    [Fact]
    public void ValidateTagName_RefusesASeparator_PointingToParentTagId_UnlessTheTagHasTheNameAlready()
    {
        Assert.Equal("A tag's name can't contain \"##\", which stands between a parent tag and its subtag. To make a subtag, send the parent's id as parentTagId.",
            ApiMappers.ValidateTagName("Play##Radio"));
        Assert.NotNull(ApiMappers.ValidateTagName("Play##Radio", "Play"));
        Assert.Null(ApiMappers.ValidateTagName(" Play##Radio ", "Play##Radio"));
    }
}
