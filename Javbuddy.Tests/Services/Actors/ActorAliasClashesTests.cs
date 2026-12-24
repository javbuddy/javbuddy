using Javbuddy.Models;
using Javbuddy.Services.Actors;
using Javbuddy.Tests.TestSupport;
using Microsoft.EntityFrameworkCore;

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

    // Movie linking ignores the spaces in aliases and Japanese names, so a name spaced differently is the same name.
    [Theory]
    [InlineData("通野 未帆")]
    [InlineData("通野\u3000未帆")]
    [InlineData("とおの みほ")]
    [InlineData("tohnomiho")]
    [InlineData("MihoTohno")]
    [InlineData("mihot")]
    [InlineData("沢口みほ")]
    public async Task AddAliasAsync_RefusesAnotherActorsName_SpacedDifferently(string alias)
    {
        using var factory = new TestDbContextFactory();
        await using var db = await factory.CreateDbContextAsync();
        var actor = new Actor { FirstName = "Yua", LastName = "Mikami" };
        var other = new Actor
        {
            FirstName = "Miho",
            LastName = "Tohno",
            JapaneseNameKanji = "通野未帆",
            JapaneseNameKana = "とおの\u3000みほ",
            R18DevName = "Miho T",
            Aliases = { new ActorAlias { Name = "沢口 みほ" } }
        };
        db.Actors.AddRange(actor, other);
        await db.SaveChangesAsync();

        var result = await TestServices.ActorService(factory).AddAliasAsync(actor.Id, alias);

        Assert.False(result.Success);
        Assert.Contains("Tohno Miho", result.ErrorMessage);
        Assert.Equal(1, await db.ActorAliases.CountAsync());
    }

    [Fact]
    public async Task FindAsync_ReportsEverySpellingAskedFor()
    {
        using var factory = new TestDbContextFactory();
        await using var db = await factory.CreateDbContextAsync();
        db.Actors.Add(new Actor { FirstName = "Miho", JapaneseNameKanji = "通野未帆" });
        await db.SaveChangesAsync();

        var clashes = await ActorAliasClashes.FindAsync(db, null, ["通野未帆", "通野 未帆", "通野"], CancellationToken.None);

        Assert.Equal(new[] { "通野 未帆", "通野未帆" }, clashes.Keys.Order(StringComparer.Ordinal));
    }
}
