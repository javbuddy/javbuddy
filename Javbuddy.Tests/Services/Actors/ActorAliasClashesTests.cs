using Javbuddy.Models;
using Javbuddy.Services.Actors;
using Javbuddy.Tests.TestSupport;

namespace Javbuddy.Tests.Services.Actors;

public class ActorAliasClashesTests
{
    [Fact]
    public async Task FindAsync_FindsOtherActorsNamesAndAliases_IgnoringCase()
    {
        using var factory = new TestDbContextFactory();
        await using var db = await factory.CreateDbContextAsync();
        var self = new Actor { FirstName = "Ai", LastName = "Mukai", Aliases = { new ActorAlias { Name = "Own" } } };
        var other = new Actor
        {
            FirstName = "Miho",
            LastName = "Tohno",
            JapaneseNameKanji = "通野未帆",
            JapaneseNameKana = "とおのみほ",
            R18DevName = "Miho T",
            Aliases = { new ActorAlias { Name = "あい" }, new ActorAlias { Name = "Shared" } }
        };
        var mononym = new Actor { FirstName = "Aika" };
        db.Actors.AddRange(self, other, mononym);
        await db.SaveChangesAsync();

        var clashes = await ActorAliasClashes.FindAsync(db, self.Id,
            ["Tohno Miho", "miho tohno", "通野未帆", "とおのみほ", "MIHO T", " shared ", "あい", "AIKA", "Own", "Ai Mukai", "Miho", "Free", " "],
            CancellationToken.None);

        Assert.Equal(
            new[] { "Tohno Miho", "miho tohno", "通野未帆", "とおのみほ", "MIHO T", "shared", "あい", "AIKA" }.Order(StringComparer.Ordinal),
            clashes.Values.Select(c => c.Name).Order(StringComparer.Ordinal));
        Assert.Equal(new ActorAliasClash("miho tohno", other.Id, "Tohno Miho", IsPrimaryName: true), clashes["Miho Tohno"]);
        Assert.Equal(new ActorAliasClash("shared", other.Id, "Tohno Miho", IsPrimaryName: false), clashes["Shared"]);
        Assert.Equal(mononym.Id, clashes["Aika"].ActorId);

        // A new actor has no id yet: every tracked actor is another one.
        var forNew = await ActorAliasClashes.FindAsync(db, null, ["Own", "Ai Mukai", "Free"], CancellationToken.None);
        Assert.Equal(["Ai Mukai", "Own"], forNew.Keys.Order(StringComparer.Ordinal));
    }
}
