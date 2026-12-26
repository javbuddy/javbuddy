using Javbuddy.Models;
using Javbuddy.Services.LocalLibrary;
using Javbuddy.Tests.TestSupport;
using NSubstitute;

namespace Javbuddy.Tests.Services.Movies;

/// <summary>Movie Detail and Movie Cleanup resolve a movie's cast text to its linked actors by the same rule.</summary>
public sealed class MovieCastResolutionTests : IDisposable
{
    private readonly TestDbContextFactory factory = new();

    public void Dispose() => factory.Dispose();

    [Theory]
    [InlineData("Hatano Yui", "Yui")]
    [InlineData("hatano YUI", "Yui")]
    [InlineData("Yui Hatano", "Yui")] // reversed order
    [InlineData("YuiHatano", null)] // a romanised name matches whole only
    [InlineData("Ｙｕｉ Ｈａｔａｎｏ", null)] // full-width letters aren't folded
    [InlineData("波多野結衣", "Yui")]
    [InlineData("波多野\u3000結衣", "Yui")] // an ideographic space counts as a space
    [InlineData("はたの ゆい", "Yui")]
    [InlineData("ハタノユイ", null)] // katakana isn't hiragana
    [InlineData("Yui H.", "Yui")] // r18.dev name
    [InlineData("YuiH.", null)]
    [InlineData("Hata Yu", "Yui")] // alias
    [InlineData("hatayu", "Yui")] // an alias also matches without its spaces
    [InlineData("Yu Hata", null)] // but not reversed
    [InlineData("Aika", "Aika")]
    [InlineData("Unlinked", null)]
    public async Task BothPages_ResolveACastNameToTheSameLinkedActor(string name, string? expectedFirstName)
    {
        var yui = new Actor
        {
            FirstName = "Yui",
            LastName = "Hatano",
            JapaneseNameKanji = "波多野 結衣",
            JapaneseNameKana = "はたのゆい",
            R18DevName = "Yui H.",
            BirthDate = new DateTime(1988, 5, 24),
            Aliases = { new ActorAlias { Name = "Hata Yu" } },
        };
        var aika = new Actor { FirstName = "Aika" };
        var movie = new Movie
        {
            Code = "ABC-123",
            MetaActresses = name,
            MetaReleaseDate = new DateTime(2020, 1, 1),
            MovieActors = { new MovieActor { Actor = yui }, new MovieActor { Actor = aika } },
        };
        await factory.AddRangeAsync(movie, new Actor { FirstName = "Unlinked" });
        int? expected = expectedFirstName switch { "Yui" => yui.Id, "Aika" => aika.Id, _ => null };

        var onDetail = Assert.Single(await TestServices.MovieDetailQueryService(factory).GetCastAsync(movie));
        var onCleanup = await TestServices.MovieCleanupService(factory, Substitute.For<ILibraryFolderResolver>()).GetMovieActorsAsync(movie.Id, name);

        Assert.Equal((name, expected), (onDetail.Name, onDetail.ActorId));
        Assert.Equal(expected == yui.Id ? yui.BirthDate : null, onDetail.BirthDate);
        Assert.Equal(expected, onCleanup[0].ActorId);
        // Cleanup shows a matched actor under her own name, and the linked actors the text doesn't name after it.
        Assert.Equal(expectedFirstName switch { "Yui" => "Hatano Yui", "Aika" => "Aika", _ => name }, onCleanup[0].Name);
        Assert.Equal(new[] { yui.Id, aika.Id }.Where(id => id != expected).Order(), onCleanup.Skip(1).Select(a => a.ActorId!.Value).Order());
    }
}
