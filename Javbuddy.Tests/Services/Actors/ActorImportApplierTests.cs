using Javbuddy.Models;
using Javbuddy.Services.Actors;
using Javbuddy.Tests.TestSupport;

namespace Javbuddy.Tests.Services.Actors;

public class ActorImportApplierTests
{
    private static readonly ImportSelection All = new(true, true, true, true, true, true, true);
    private static readonly ImportSelection None = new(false, false, false, false, false, false, false);
    private static readonly IReadOnlySet<string> NoneTaken = new HashSet<string>();

    private static ImportedActorData Data(params string[] aliases) => new(
        HeightCm: 160, CupSize: "d", Bust: 90, Waist: 58, Hips: 88, BirthDate: new DateTime(1993, 8, 16),
        IsRetired: true, JapaneseNameKanji: " 三上悠亜 ", JapaneseNameKana: " みかみゆあ ", Aliases: aliases);

    [Fact]
    public void CreateNew_AppliesOnlyTickedFields()
    {
        var all = ActorImportApplier.CreateNew("Yua", "Mikami", Data("Alias"), All, NoneTaken, DateTime.UtcNow);
        Assert.Equal(160, all.HeightCm);
        Assert.Equal("D", all.CupSize);
        Assert.Equal((90, 58, 88), (all.Bust, all.Waist, all.Hips));
        Assert.Equal("三上悠亜", all.JapaneseNameKanji);
        Assert.Equal("みかみゆあ", all.JapaneseNameKana);
        Assert.True(all.IsRetired);
        Assert.Equal(["Alias"], all.Aliases.Select(a => a.Name));

        var none = ActorImportApplier.CreateNew("Yua", "Mikami", Data("Alias"), None, NoneTaken, DateTime.UtcNow);
        Assert.Null(none.HeightCm);
        Assert.Null(none.CupSize);
        Assert.Null(none.BirthDate);
        Assert.Null(none.JapaneseNameKanji);
        Assert.False(none.IsRetired);
        Assert.Empty(none.Aliases);
    }

    [Theory]
    [InlineData("L")]
    [InlineData("DD")]
    public async Task NonStandardCupSize_IsSkipped_LeavingTheRestOfTheImport(string cupSize)
    {
        var data = Data() with { CupSize = cupSize };

        var created = ActorImportApplier.CreateNew("Yua", "Mikami", data, All, NoneTaken, DateTime.UtcNow);
        Assert.Null(created.CupSize);
        Assert.Equal(160, created.HeightCm);

        using var factory = new TestDbContextFactory();
        await using var db = await factory.CreateDbContextAsync();
        var actor = new Actor { FirstName = "Yua", LastName = "Mikami", CupSize = "C" };
        db.Actors.Add(actor);
        await db.SaveChangesAsync();

        ActorImportApplier.ApplyToExisting(db, actor, data, All, NoneTaken, DateTime.UtcNow);

        Assert.Equal("C", actor.CupSize);
        Assert.Equal(160, actor.HeightCm);
    }

    [Fact]
    public async Task ApplyToExisting_KeepsUntickedFields_AndSkipsDuplicateAndDisplayNameAliases()
    {
        using var factory = new TestDbContextFactory();
        await using var db = await factory.CreateDbContextAsync();
        var actor = new Actor { FirstName = "Yua", LastName = "Mikami", HeightCm = 150 };
        actor.Aliases.Add(new ActorAlias { Name = "Existing" });
        db.Actors.Add(actor);
        await db.SaveChangesAsync();

        ActorImportApplier.ApplyToExisting(db, actor, Data("existing", "Mikami Yua", " New "), None with { Aliases = true, Height = false }, NoneTaken, DateTime.UtcNow);

        Assert.Equal(150, actor.HeightCm);
        Assert.Equal(["Existing", "New"], actor.Aliases.Select(a => a.Name));
    }

    [Fact]
    public async Task ApplyToExisting_OverwritesTickedFieldsAndTrimsJapaneseNames()
    {
        using var factory = new TestDbContextFactory();
        await using var db = await factory.CreateDbContextAsync();
        var actor = new Actor { FirstName = "Yua", HeightCm = 150 };
        db.Actors.Add(actor);
        await db.SaveChangesAsync();

        ActorImportApplier.ApplyToExisting(db, actor, Data(), All, NoneTaken, DateTime.UtcNow);

        Assert.Equal(160, actor.HeightCm);
        Assert.Equal("三上悠亜", actor.JapaneseNameKanji);
        Assert.Equal("みかみゆあ", actor.JapaneseNameKana);
    }

    [Fact]
    public async Task Import_SkipsTakenAliases_AndCaseOnlyDuplicates()
    {
        var taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "あい" };

        var created = ActorImportApplier.CreateNew("Ai", "Mukai", Data("あい", "Alias", "ALIAS"), All, taken, DateTime.UtcNow);
        Assert.Equal(["Alias"], created.Aliases.Select(a => a.Name));

        using var factory = new TestDbContextFactory();
        await using var db = await factory.CreateDbContextAsync();
        var actor = new Actor { FirstName = "Ai", LastName = "Mukai" };
        db.Actors.Add(actor);
        await db.SaveChangesAsync();

        ActorImportApplier.ApplyToExisting(db, actor, Data("あい", "New"), All, taken, DateTime.UtcNow);
        Assert.Equal(["New"], actor.Aliases.Select(a => a.Name));
    }
}
