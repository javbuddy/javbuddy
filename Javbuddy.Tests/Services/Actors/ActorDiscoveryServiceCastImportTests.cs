using Javbuddy.Models;
using Javbuddy.Services.Actors;
using Javbuddy.Services.Images;
using Javbuddy.Services.LocalLibrary;
using Javbuddy.Services.Movies;
using Javbuddy.Tests.TestSupport;
using Microsoft.EntityFrameworkCore;
using NSubstitute;

namespace Javbuddy.Tests.Services.Actors;

public class ActorDiscoveryServiceCastImportTests : IDisposable
{
    private readonly TestDbContextFactory factory = new();
    private readonly ITestLocalLibrary localLibrary = Substitute.For<ITestLocalLibrary>();
    private readonly IActorImageCacheService imageCache = Substitute.For<IActorImageCacheService>();

    public ActorDiscoveryServiceCastImportTests()
    {
        localLibrary.GetMovieActorsAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns([]);
        // No local .actors headshot.
        localLibrary.ResolveActorImagePathAsync(Arg.Any<string>(), Arg.Any<IReadOnlyList<string>>(), Arg.Any<CancellationToken>())
            .Returns((string?)null);
        imageCache.DownloadAndCacheRemoteImageAsync(Arg.Any<int>(), Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(((string?)null, (string?)null));
    }

    public void Dispose() => factory.Dispose();

    private ActorDiscoveryService Service() => TestServices.ActorDiscoveryService(factory, localLibrary, localLibrary, imageCache);

    private async Task<int> AddMovieAsync(string cast)
    {
        await using var db = await factory.CreateDbContextAsync();
        var movie = new Movie { Code = "SIVR-505", MetaActresses = cast };
        db.Movies.Add(movie);
        await db.SaveChangesAsync();
        return movie.Id;
    }

    private async Task<MovieCastEntry> CastEntryAsync(int movieId, string name) =>
        (await TestServices.MovieDetailQueryService(factory).GetCastAsync(movieId)).Single(c => c.Name == name);

    [Fact]
    public async Task LatinCastName_BecomesATrackedActorLinkedToTheMovie()
    {
        var movieId = await AddMovieAsync("Araki Noa, Mikami Yua");

        var result = await Service().ImportCastMemberAsync(movieId, "Araki Noa");

        Assert.True(result.Success, result.ErrorMessage);
        Assert.Equal("Noa", result.Actor!.FirstName);
        Assert.Equal("Araki", result.Actor.LastName);
        Assert.Equal(result.Actor.Id, (await CastEntryAsync(movieId, "Araki Noa")).ActorId);
        Assert.Null((await CastEntryAsync(movieId, "Mikami Yua")).ActorId);
    }

    [Fact]
    public async Task CastNameWithAFullWidthComma_IsRefusedWithTheReason()
    {
        // A plain comma can't get here: the cast text is split at it.
        var movieId = await AddMovieAsync("Aoi，Sora");

        var result = await Service().ImportCastMemberAsync(movieId, "Aoi，Sora");

        Assert.False(result.Success);
        Assert.Contains("can't contain a comma or a semicolon", result.ErrorMessage);
        await using var db = await factory.CreateDbContextAsync();
        Assert.False(await db.Actors.AnyAsync());
    }

    [Fact]
    public async Task KanjiCastName_KeepsTheKanjiName_AndTakesThePhotoFromTheMoviesNfo()
    {
        var movieId = await AddMovieAsync("新木希空");
        localLibrary.GetMovieActorsAsync("SIVR-505", Arg.Any<CancellationToken>()).Returns([
            new LocalActorMetadata { Name = "Araki Noa", AltName = "新木希空", Thumb = "https://pics.dmm.co.jp/mono/actjpgs/araki_noa.jpg" }
        ]);

        var result = await Service().ImportCastMemberAsync(movieId, "新木希空");

        Assert.True(result.Success, result.ErrorMessage);
        await using var db = await factory.CreateDbContextAsync();
        var actor = await db.Actors.SingleAsync();
        Assert.Equal("新木希空", actor.FirstName);
        Assert.Null(actor.LastName);
        Assert.Equal("新木希空", actor.JapaneseNameKanji);
        await imageCache.Received(1).DownloadAndCacheRemoteImageAsync(actor.Id, "https://pics.dmm.co.jp/mono/actjpgs/araki_noa.jpg", Arg.Any<CancellationToken>());
        Assert.Equal(actor.Id, (await CastEntryAsync(movieId, "新木希空")).ActorId);
    }

    [Fact]
    public async Task LatinCastName_TakesTheJapaneseNameFromItsNfoEntry_NotAnotherCastMembers()
    {
        var movieId = await AddMovieAsync("Araki Noa, Mikami Yua");
        localLibrary.GetMovieActorsAsync("SIVR-505", Arg.Any<CancellationToken>()).Returns([
            new LocalActorMetadata { Name = "Mikami Yua", AltName = "三上悠亜" },
            new LocalActorMetadata { Name = "Araki Noa", AltName = "新木希空" }
        ]);

        var result = await Service().ImportCastMemberAsync(movieId, "Araki Noa");

        Assert.True(result.Success, result.ErrorMessage);
        Assert.Equal("新木希空", result.Actor!.JapaneseNameKanji);
    }

    [Fact]
    public async Task AnExistingActorMatchingTheName_FailsInsteadOfDoingNothing()
    {
        var movieId = await AddMovieAsync("Araki Noa");
        await factory.AddAsync(new Actor { FirstName = "Noa", LastName = "Araki" });

        var result = await Service().ImportCastMemberAsync(movieId, "Araki Noa");

        Assert.False(result.Success);
        Assert.Contains("already matches", result.ErrorMessage);
        await using var verifyDb = await factory.CreateDbContextAsync();
        Assert.Equal(1, await verifyDb.Actors.CountAsync());
    }

    [Fact]
    public async Task ANameNotInTheMoviesCast_Fails()
    {
        var movieId = await AddMovieAsync("Araki Noa");

        var result = await Service().ImportCastMemberAsync(movieId, "Mikami Yua");

        Assert.False(result.Success);
        await using var db = await factory.CreateDbContextAsync();
        Assert.Empty(await db.Actors.ToListAsync());
    }
}
