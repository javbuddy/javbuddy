using Javbuddy.Models;
using Javbuddy.Services.Actors;
using Javbuddy.Services.Movies;
using Javbuddy.Tests.TestSupport;

namespace Javbuddy.Tests.Services.Actors;

public class ActorDetailQueryServiceTests
{
    [Fact]
    public async Task GetMoviesAsync_ReturnsOnlyThisActorsMoviesNewestFirst_WithTagsAndScenes()
    {
        using var factory = new TestDbContextFactory();
        int actorId;
        await using (var db = await factory.CreateDbContextAsync())
        {
            var actor = new Actor { FirstName = "Yua", LastName = "Mikami" };
            var otherActor = new Actor { FirstName = "Remu" };
            var tag = new Tag { Name = "Drama", ParentTag = new Tag { Name = "Genre" } };
            var older = new Movie { Code = "OLD-1", Status = MovieStatus.Got, CreatedAt = new DateTime(2026, 1, 1) };
            var newer = new Movie { Code = "NEW-1", Status = MovieStatus.Got, CreatedAt = new DateTime(2026, 6, 1) };
            var notHers = new Movie { Code = "OTH-1", Status = MovieStatus.Got };
            newer.MovieTags.Add(new MovieTag { Tag = tag });
            db.Movies.AddRange(older, newer, notHers);
            db.Actors.AddRange(actor, otherActor);
            await db.SaveChangesAsync();
            db.MovieActors.AddRange(
                new MovieActor { MovieId = older.Id, ActorId = actor.Id },
                new MovieActor { MovieId = newer.Id, ActorId = actor.Id },
                new MovieActor { MovieId = notHers.Id, ActorId = otherActor.Id });
            await db.SaveChangesAsync();
            actorId = actor.Id;
        }

        var movies = await TestServices.ActorDetailQueryService(factory).GetMoviesAsync(actorId);

        Assert.Equal(["NEW-1", "OLD-1"], movies.Select(m => m.Code));
        var tagLink = Assert.Single(movies[0].MovieTags);
        Assert.Equal("Genre", tagLink.Tag.ParentTag?.Name);
    }

    [Fact]
    public async Task GetMoviesAsync_CarriesWhatTheFiltersRead_ClipCountsFavoriteScenesAndCastFlags()
    {
        using var factory = new TestDbContextFactory();
        int actorId;
        await using (var db = await factory.CreateDbContextAsync())
        {
            var actor = new Actor { FirstName = "Yua" };
            var costar = new Actor { FirstName = "Remu", IsFavorite = true, IsRetired = true };
            var movie = new Movie { Code = "ABC-1", Status = MovieStatus.Got, MediaVideoCodec = "hevc", LocalRootPath = "/lib", MetaDescription = "Long text", CleanupBlacklisted = true, CleanupSnoozedUntil = new DateTime(2099, 1, 1, 0, 0, 0, DateTimeKind.Utc) };
            movie.Scenes.Add(new Scene { StartSeconds = 0 });
            movie.Scenes.Add(new Scene { StartSeconds = 60, IsFavorite = true });
            movie.Highlights.Add(new MovieHighlight { StartSeconds = 0, EndSeconds = 5 });
            movie.Apexes.Add(new MovieApex { Seconds = 10 });
            movie.Apexes.Add(new MovieApex { Seconds = 20 });
            db.Movies.Add(movie);
            db.Actors.AddRange(actor, costar);
            await db.SaveChangesAsync();
            db.MovieActors.AddRange(new MovieActor { MovieId = movie.Id, ActorId = actor.Id }, new MovieActor { MovieId = movie.Id, ActorId = costar.Id });
            await db.SaveChangesAsync();
            actorId = actor.Id;
        }

        var loaded = Assert.Single(await TestServices.ActorDetailQueryService(factory).GetMoviesAsync(actorId));

        Assert.Equal((2, 1, 2), (loaded.Scenes.Count, loaded.Highlights.Count, loaded.Apexes.Count));
        Assert.Single(loaded.Scenes, s => s.IsFavorite);
        Assert.Equal(("hevc", "/lib"), (loaded.MediaVideoCodec, loaded.LocalRootPath));
        Assert.Equal((true, 2099), (loaded.CleanupBlacklisted, loaded.CleanupSnoozedUntil?.Year));
        Assert.Null(loaded.MetaDescription);
        var remu = Assert.Single(loaded.MovieActors, ma => ma.Actor.FirstName == "Remu").Actor;
        Assert.True(remu.IsFavorite && remu.IsRetired);
    }

    // A crop rewrites the movie's cached poster, so its thumbnail URL must change with it.
    [Fact]
    public async Task GetWindowAsync_IsTheSliceOfTheLoadedFilmographyInItsDefaultOrder_WithItsCounts()
    {
        using var factory = new TestDbContextFactory();
        int actorId;
        await using (var db = await factory.CreateDbContextAsync())
        {
            var actor = new Actor { FirstName = "Yua", LastName = "Mikami" };
            var movies = Enumerable.Range(1, 30).Select(i => new Movie
            {
                Code = $"WIN-{i:000}",
                Status = i % 3 == 0 ? MovieStatus.Missing : MovieStatus.Got,
                // Ties and missing dates, which the primary key and the nulls-last rule have to order the same way.
                MetaReleaseDate = i % 5 == 0 ? null : new DateTime(2020 + i % 4, 1, 1, 0, 0, 0, DateTimeKind.Utc),
            }).ToList();
            db.Movies.AddRange(movies);
            db.Movies.Add(new Movie { Code = "OTH-001", Status = MovieStatus.Got });
            db.Actors.Add(actor);
            await db.SaveChangesAsync();
            db.MovieActors.AddRange(movies.Select(m => new MovieActor { MovieId = m.Id, ActorId = actor.Id }));
            await db.SaveChangesAsync();
            actorId = actor.Id;
        }
        var service = TestServices.ActorDetailQueryService(factory);
        var loaded = MovieSortOrders.Apply((await service.GetMoviesAsync(actorId)).AsQueryable(), ActorDetailQueryService.DefaultSort, m => m.CreatedAt).ToList();

        var window = await service.GetWindowAsync(actorId, 10, 8);

        Assert.Equal(loaded.Skip(10).Take(8).Select(m => m.Code), window.Movies.Select(m => m.Code));
        Assert.Equal(10, window.Start);
        Assert.Equal(new MovieStatusCounts(30, 10, 20), window.Counts);

        var pastTheEnd = await service.GetWindowAsync(actorId, 500, 8);

        Assert.Equal(22, pastTheEnd.Start);
        Assert.Equal(loaded.Skip(22).Select(m => m.Code), pastTheEnd.Movies.Select(m => m.Code));
    }

    [Fact]
    public async Task GetMoviesAsync_PosterVersionChangesWhenCachedPosterIsRewritten()
    {
        using var factory = new TestDbContextFactory();
        int actorId;
        await using (var db = await factory.CreateDbContextAsync())
        {
            var actor = new Actor { FirstName = "Yua" };
            var cropped = new Movie { Code = "CRP-1", Status = MovieStatus.Got, CreatedAt = new DateTime(2026, 6, 1) };
            var untouched = new Movie { Code = "UNT-1", Status = MovieStatus.Got, CreatedAt = new DateTime(2026, 1, 1) };
            db.Movies.AddRange(cropped, untouched);
            db.Actors.Add(actor);
            db.CachedImages.AddRange(
                new CachedImage { Code = "CRP-1", Role = "poster", Variant = "thumb", UpdatedAt = new DateTime(2026, 1, 1) },
                new CachedImage { Code = "UNT-1", Role = "poster", Variant = "thumb", UpdatedAt = new DateTime(2026, 1, 1) });
            await db.SaveChangesAsync();
            db.MovieActors.AddRange(
                new MovieActor { MovieId = cropped.Id, ActorId = actor.Id },
                new MovieActor { MovieId = untouched.Id, ActorId = actor.Id });
            await db.SaveChangesAsync();
            actorId = actor.Id;
        }
        var service = TestServices.ActorDetailQueryService(factory);

        var before = await service.GetMoviesAsync(actorId);
        await using (var db = await factory.CreateDbContextAsync())
        {
            db.CachedImages.Single(c => c.Code == "CRP-1").UpdatedAt = new DateTime(2026, 2, 1);
            await db.SaveChangesAsync();
        }
        var after = await service.GetMoviesAsync(actorId);

        Assert.NotNull(before[0].PosterVersion);
        Assert.NotEqual(before[0].PosterVersion, after[0].PosterVersion);
        Assert.Equal(before[1].PosterVersion, after[1].PosterVersion);
    }

    [Fact]
    public async Task GetMoviesAsync_OrdersTiesById_AndGoesByTheLinkedCastOnly()
    {
        using var factory = new TestDbContextFactory();
        int actorId, unlinkedId;
        List<int> hers;
        await using (var db = await factory.CreateDbContextAsync())
        {
            var actor = new Actor { FirstName = "Yua", LastName = "Mikami" };
            var costar = new Actor { FirstName = "Remu" };
            var unlinked = new Actor { FirstName = "Mei" };
            db.Actors.AddRange(actor, costar, unlinked);
            await db.SaveChangesAsync();
            db.ActorAliases.Add(new ActorAlias { ActorId = actor.Id, Name = "Kito Momona" });
            var sameTime = new DateTime(2026, 6, 1, 0, 0, 0, DateTimeKind.Utc);
            var movies = Enumerable.Range(1, 12).Select(i => new Movie { Code = $"TIE-{i:000}", CreatedAt = sameTime }).ToList();
            foreach (var movie in movies.Where((_, i) => i % 3 != 0))
            {
                movie.MovieActors.Add(new MovieActor { ActorId = costar.Id });
                movie.MovieActors.Add(new MovieActor { ActorId = actor.Id });
            }
            // Named on the movie, by her name or an alias, but not linked: not in her filmography.
            (movies[0].MetaActresses, movies[0].HasUnmatchedActors, movies[0].UnmatchedActorNames) = ("Kito Momona", true, "Kito Momona");
            movies[3].MetaActresses = "Mikami Yua";
            // Linked, with another name that matched nobody.
            (movies[1].HasUnmatchedActors, movies[1].UnmatchedActorNames) = (true, "Someone Else");
            db.Movies.AddRange(movies);
            await db.SaveChangesAsync();
            (actorId, unlinkedId) = (actor.Id, unlinked.Id);
            hers = [.. movies.Where((_, i) => i % 3 != 0).Select(m => m.Id)];
        }
        var service = TestServices.ActorDetailQueryService(factory);

        var loaded = await service.GetMoviesAsync(actorId);

        Assert.Equal(hers.Order(), loaded.Select(m => m.Id));
        Assert.All(loaded, m => Assert.Equal(["Remu", "Yua"], m.MovieActors.Select(ma => ma.Actor.FirstName).Order(StringComparer.Ordinal)));
        Assert.Equal("Someone Else", Assert.Single(loaded, m => m.HasUnmatchedActors).UnmatchedActorNames);
        Assert.Empty(await service.GetMoviesAsync(unlinkedId));
    }

    [Fact]
    public async Task GetPhotoCountAsync_CountsOnlyThisActorsPhotos()
    {
        using var factory = new TestDbContextFactory();
        int actorId;
        await using (var db = await factory.CreateDbContextAsync())
        {
            var actor = new Actor { FirstName = "Yua" };
            var other = new Actor { FirstName = "Remu" };
            db.Actors.AddRange(actor, other);
            await db.SaveChangesAsync();
            db.ActorPhotos.AddRange(
                new ActorPhoto { ActorId = actor.Id },
                new ActorPhoto { ActorId = actor.Id },
                new ActorPhoto { ActorId = other.Id });
            await db.SaveChangesAsync();
            actorId = actor.Id;
        }

        Assert.Equal(2, await TestServices.ActorDetailQueryService(factory).GetPhotoCountAsync(actorId));
    }

    [Fact]
    public async Task GetDownloadingCodesAsync_ReturnsCodesWithAnActiveOrFinishedTorrent()
    {
        using var factory = new TestDbContextFactory();
        await using (var db = await factory.CreateDbContextAsync())
        {
            var movie = new Movie { Code = "DL-1", Status = MovieStatus.Missing };
            db.Movies.Add(movie);
            await db.SaveChangesAsync();
            db.TorrentDownloads.AddRange(
                new TorrentDownload { MovieId = movie.Id, MovieCode = "DL-1", Status = TorrentDownloadStatus.Downloading },
                new TorrentDownload { MovieId = movie.Id, MovieCode = "ERR-1", Status = TorrentDownloadStatus.Error });
            await db.SaveChangesAsync();
        }

        var codes = await TestServices.ActorDetailQueryService(factory).GetDownloadingCodesAsync();

        Assert.Equal(["DL-1"], codes);
        Assert.Contains("dl-1", codes);
    }
}
