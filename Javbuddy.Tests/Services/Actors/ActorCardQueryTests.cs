using Javbuddy.Models;
using Javbuddy.Services.Actors;
using Javbuddy.Tests.TestSupport;

namespace Javbuddy.Tests.Services.Actors;

/// <summary><see cref="ActorService.GetActorCardAsync"/> and <see cref="ActorService.GetActorCardPageAsync"/>, the
/// API's actor reads.</summary>
public sealed class ActorCardQueryTests : IDisposable
{
    private readonly TestDbContextFactory factory = new();

    public void Dispose() => factory.Dispose();

    private ActorService Service => new(factory);

    private async Task<Dictionary<string, int>> SeedAsync()
    {
        await using var db = await factory.CreateDbContextAsync();
        var yua = new Actor { FirstName = "Yua", LastName = "Mikami", IsFavorite = true, JapaneseNameKanji = "三上悠亜" };
        var remu = new Actor { FirstName = "Remu", LastName = "Suzumori" };
        var aika = new Actor { FirstName = "Aika" };
        aika.Aliases.Add(new ActorAlias { Name = "Aika Yumeno" });
        var got = new Movie { Code = "ACT-001", Status = MovieStatus.Got };
        var wanted = new Movie { Code = "ACT-002", Status = MovieStatus.Missing };
        db.AddRange(yua, remu, aika, got, wanted);
        await db.SaveChangesAsync();
        var placeholder = new Actor { FirstName = "Unidentified 1", LastName = "ACT-001", PlaceholderMovieId = got.Id };
        db.Actors.Add(placeholder);
        await db.SaveChangesAsync();
        db.MovieActors.AddRange(
            new MovieActor { MovieId = got.Id, ActorId = yua.Id },
            new MovieActor { MovieId = wanted.Id, ActorId = yua.Id },
            new MovieActor { MovieId = got.Id, ActorId = placeholder.Id });
        await db.SaveChangesAsync();
        return new() { ["yua"] = yua.Id, ["remu"] = remu.Id, ["aika"] = aika.Id, ["placeholder"] = placeholder.Id };
    }

    [Fact]
    public async Task GetActorCardAsync_HasTheCardsCounts()
    {
        var ids = await SeedAsync();

        var card = await Service.GetActorCardAsync(ids["yua"]);

        Assert.NotNull(card);
        Assert.Equal("Mikami Yua", card.DisplayName);
        Assert.Equal(2, card.MovieCount);
        Assert.Equal(1, card.OwnedCount);
        Assert.True(card.IsFavorite);
        Assert.Null(await Service.GetActorCardAsync(12345));
    }

    [Fact]
    public async Task GetActorCardPageAsync_ByName_WithoutPlaceholders_PagedWithTheTotal()
    {
        await SeedAsync();

        var all = await Service.GetActorCardPageAsync(null, false, 0, 50);
        var second = await Service.GetActorCardPageAsync(null, false, 1, 1);

        Assert.Equal(["Aika", "Mikami Yua", "Suzumori Remu"], all.Cards.Select(c => c.DisplayName));
        Assert.Equal(3, all.TotalCount);
        Assert.Equal(["Mikami Yua"], second.Cards.Select(c => c.DisplayName));
        Assert.Equal(3, second.TotalCount);
    }

    [Theory]
    [InlineData("yua", "Mikami Yua")]
    [InlineData("三上", "Mikami Yua")]
    [InlineData("yumeno", "Aika")]
    [InlineData("SUZU", "Suzumori Remu")]
    public async Task GetActorCardPageAsync_SearchMatchesNameJapaneseNameOrAlias(string search, string expected)
    {
        await SeedAsync();

        var page = await Service.GetActorCardPageAsync(search, false, 0, 50);

        Assert.Equal([expected], page.Cards.Select(c => c.DisplayName));
    }

    [Fact]
    public async Task GetActorCardPageAsync_FavoritesOnly()
    {
        await SeedAsync();

        var page = await Service.GetActorCardPageAsync(null, true, 0, 50);

        Assert.Equal(["Mikami Yua"], page.Cards.Select(c => c.DisplayName));
        Assert.Equal(1, page.TotalCount);
    }
}
