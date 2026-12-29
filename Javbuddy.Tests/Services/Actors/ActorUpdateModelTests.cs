using Javbuddy.Models;
using Javbuddy.Services.Actors;

namespace Javbuddy.Tests.Services.Actors;

public sealed class ActorUpdateModelTests
{
    private static Actor Actor(params (int Year, string Cup)[] periods)
    {
        var actor = new Actor { Id = 1, FirstName = "Aika", HeightCm = 160 };
        foreach (var (year, cup) in periods) actor.CupSizePeriods.Add(new ActorCupSizePeriod { EffectiveFrom = new DateTime(year, 1, 1), CupSize = cup });
        return actor;
    }

    private static ActorCupSizePeriodModel Period(int year, string? cup) => new() { EffectiveFrom = new DateTime(year, 1, 1), CupSize = cup };

    [Fact]
    public void EditsOver_TakesEditedFields_AndTheActorsOwnOtherwise()
    {
        var startedFrom = ActorUpdateModel.From(Actor());
        var form = ActorUpdateModel.From(Actor());
        form.HeightCm = null;
        form.LastName = "Mikami";
        // Typed in and emptied again.
        form.JapaneseNameKanji = " ";
        var now = Actor();
        (now.FirstName, now.HeightCm, now.JapaneseNameKanji, now.IsRetired) = ("Aiko", 170, "漢字", true);

        var saved = form.EditsOver(startedFrom, now);

        Assert.Equal((1, "Aiko", "Mikami", null, "漢字", true),
            (saved.Id, saved.FirstName, saved.LastName, saved.HeightCm, saved.JapaneseNameKanji, saved.IsRetired));
    }

    [Fact]
    public void EditsOver_TakesDatedCupSizes_DateByDate()
    {
        var startedFrom = ActorUpdateModel.From(Actor((2018, "A"), (2019, "B"), (2020, "C"), (2021, "D")));
        var form = ActorUpdateModel.From(Actor((2018, "A"), (2020, "E"), (2021, "D"), (2022, "F")));
        // Meanwhile 2018 was changed, 2021 removed and 2023 added.
        var now = Actor((2018, "B"), (2019, "B"), (2020, "C"), (2023, "G"));

        var saved = form.EditsOver(startedFrom, now);

        Assert.Equal(["2018 B", "2020 E", "2022 F", "2023 G"],
            saved.CupSizePeriods.OrderBy(p => p.EffectiveFrom).Select(p => $"{p.EffectiveFrom!.Value.Year} {p.CupSize}"));
    }

    [Fact]
    public void EditsOver_KeepsRowsTheValidationRefuses()
    {
        var form = ActorUpdateModel.From(Actor((2020, "C")));
        form.CupSizePeriods.AddRange([Period(2020, "D"), new ActorCupSizePeriodModel { CupSize = "E" }]);
        var today = new DateOnly(2026, 1, 1);

        var saved = form.EditsOver(ActorUpdateModel.From(Actor((2020, "C"))), Actor((2020, "C")));

        Assert.NotNull(ActorService.ValidateCupSizePeriods(saved.CupSizePeriods, null, today));
        form.CupSizePeriods.RemoveAt(2);
        saved = form.EditsOver(ActorUpdateModel.From(Actor((2020, "C"))), Actor((2020, "C")));
        Assert.Equal("Two dated cup sizes can't start on the same date.", ActorService.ValidateCupSizePeriods(saved.CupSizePeriods, null, today));
    }
}
