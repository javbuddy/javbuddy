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

    private ActorService Service => TestServices.ActorService(factory);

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
    public async Task GetActorCardsAsync_CountsEachActorsOwnMoviesPhotosAndThumbnail()
    {
        var thumbAt = new DateTime(2026, 3, 4, 5, 6, 7, DateTimeKind.Utc);
        int mei, rin, empty;
        await using (var db = await factory.CreateDbContextAsync())
        {
            var meiActor = new Actor { FirstName = "Mei", LastName = "Ito" };
            meiActor.Aliases.Add(new ActorAlias { Name = "Mei-chan" });
            meiActor.Aliases.Add(new ActorAlias { Name = "Mei I." });
            var rinActor = new Actor { FirstName = "Rin", LastName = "Abe" };
            var emptyActor = new Actor { FirstName = "Nobody", LastName = "Yet" };
            var movies = new[]
            {
                new Movie { Code = "CNT-001", Status = MovieStatus.Got, ContentType = MovieContentType.Censored },
                new Movie { Code = "CNT-002", Status = MovieStatus.Got, ContentType = MovieContentType.Uncensored },
                new Movie { Code = "CNT-003", Status = MovieStatus.Missing, ContentType = MovieContentType.Decensored },
                new Movie { Code = "CNT-004", Status = MovieStatus.Missing, ContentType = MovieContentType.Censored },
            };
            db.AddRange(meiActor, rinActor, emptyActor);
            db.Movies.AddRange(movies);
            await db.SaveChangesAsync();
            (mei, rin, empty) = (meiActor.Id, rinActor.Id, emptyActor.Id);
            db.MovieActors.AddRange(movies.Take(3).Select(m => new MovieActor { MovieId = m.Id, ActorId = mei }));
            db.MovieActors.Add(new MovieActor { MovieId = movies[3].Id, ActorId = rin });
            db.ActorPhotos.AddRange(Enumerable.Range(0, 3).Select(_ => new ActorPhoto { ActorId = mei }));
            db.ActorPhotos.Add(new ActorPhoto { ActorId = rin });
            db.ActorImages.AddRange(
                new ActorImage { ActorId = mei, Variant = "thumb", UpdatedAt = thumbAt },
                // Only the thumbnail counts as the card's image.
                new ActorImage { ActorId = rin, Variant = "full" });
            await db.SaveChangesAsync();
        }

        var list = await Service.GetActorCardsAsync();
        var cards = list.ToDictionary(c => c.Id);

        var meiCard = cards[mei];
        Assert.Equal((3, 2, 1, 1, 1, 3), (meiCard.MovieCount, meiCard.OwnedCount, meiCard.CensoredCount, meiCard.UncensoredCount, meiCard.DecensoredCount, meiCard.ImageCount));
        Assert.True(meiCard.HasImage);
        Assert.Equal(thumbAt.Ticks, meiCard.ImageVersion);
        Assert.Equal(["Mei-chan", "Mei I."], meiCard.Aliases);
        var rinCard = cards[rin];
        Assert.Equal((1, 0, 1, 0, 0, 1), (rinCard.MovieCount, rinCard.OwnedCount, rinCard.CensoredCount, rinCard.UncensoredCount, rinCard.DecensoredCount, rinCard.ImageCount));
        Assert.False(rinCard.HasImage);
        Assert.Empty(rinCard.Aliases!);
        var emptyCard = cards[empty];
        Assert.Equal((0, 0, 0, 0, 0, 0), (emptyCard.MovieCount, emptyCard.OwnedCount, emptyCard.CensoredCount, emptyCard.UncensoredCount, emptyCard.DecensoredCount, emptyCard.ImageCount));
        Assert.Null(emptyCard.ImageVersion);
        // Sorted by last name, then first name.
        Assert.Equal(["Abe Rin", "Ito Mei", "Yet Nobody"], list.Select(c => c.DisplayName));
        // One card on its own is the same as in the list.
        Assert.Equivalent(meiCard, await Service.GetActorCardAsync(mei));
    }

    [Fact]
    public async Task GetActorCardPageAsync_ByName_WithoutPlaceholders_PagedWithTheTotal()
    {
        await SeedAsync();

        var all = await Service.GetActorCardPageAsync(null, null, 0, 50);
        var second = await Service.GetActorCardPageAsync(null, null, 1, 1);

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

        var page = await Service.GetActorCardPageAsync(search, null, 0, 50);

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

    [Fact]
    public async Task GetActorCardPageAsync_FavoriteFalse_KeepsOnlyTheOthers()
    {
        await SeedAsync();

        var all = await Service.GetActorCardPageAsync(null, null, 0, 50);
        var others = await Service.GetActorCardPageAsync(null, false, 0, 50);

        Assert.DoesNotContain("Mikami Yua", others.Cards.Select(c => c.DisplayName));
        Assert.Equal(all.TotalCount - 1, others.TotalCount);
    }
}
