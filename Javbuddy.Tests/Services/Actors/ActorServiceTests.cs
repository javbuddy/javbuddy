using Javbuddy.Data;
using Javbuddy.Models;
using Javbuddy.Services.Actors;
using Javbuddy.Services.Movies;
using Javbuddy.Tests.TestSupport;
using Microsoft.EntityFrameworkCore;
using NSubstitute;

namespace Javbuddy.Tests.Services.Actors;

public class ActorServiceTests
{
    [Fact]
    public async Task ExistsAsync_IsTrueOnlyForAnActorsId()
    {
        using var factory = new TestDbContextFactory();
        var actor = new Actor { FirstName = "Yua", LastName = "Mikami" };
        await factory.AddAsync(actor);
        var service = TestServices.ActorService(factory);

        Assert.True(await service.ExistsAsync(actor.Id));
        Assert.False(await service.ExistsAsync(actor.Id + 1));
    }

    [Fact]
    public async Task GetUnknownIdsAsync_NamesEachIdNoActorHas_Once_InTheOrderGiven()
    {
        using var factory = new TestDbContextFactory();
        var actor = new Actor { FirstName = "Yua", LastName = "Mikami" };
        await factory.AddAsync(actor);
        var service = TestServices.ActorService(factory);

        Assert.Equal([actor.Id + 2, actor.Id + 1], await service.GetUnknownIdsAsync([actor.Id + 2, actor.Id, actor.Id + 1, actor.Id + 2]));
        Assert.Empty(await service.GetUnknownIdsAsync([actor.Id]));
        Assert.Equal([0, -1], await service.GetUnknownIdsAsync([0, actor.Id, -1, 0]));
    }

    [Fact]
    public async Task GetUnknownIdsAsync_TakesMoreIdsThanAStatementHasParameters()
    {
        using var factory = new TestDbContextFactory();
        var actor = new Actor { FirstName = "Yua", LastName = "Mikami" };
        await factory.AddAsync(actor);

        var unknown = await TestServices.ActorService(factory).GetUnknownIdsAsync([.. Enumerable.Range(actor.Id, 70_000)]);

        Assert.Equal(69_999, unknown.Count);
        Assert.DoesNotContain(actor.Id, unknown);
    }

    [Fact]
    public async Task GetByRouteNameAsync_ReturnsNull_ForEmptyOrWhitespace()
    {
        using var factory = new TestDbContextFactory();
        var service = TestServices.ActorService(factory);

        var result = await service.GetByRouteNameAsync("   ");
        Assert.Null(result);
    }

    [Fact]
    public async Task GetByRouteNameAsync_FindsSingleAndTwoWordActors_CaseInsensitively()
    {
        using var factory = new TestDbContextFactory();
        await factory.AddRangeAsync(
            new Actor { FirstName = "Yua", LastName = "Mikami" },
            new Actor { FirstName = "Remu", LastName = null });

        var service = TestServices.ActorService(factory);

        var actor1 = await service.GetByRouteNameAsync("mikami yua");
        Assert.NotNull(actor1);
        Assert.Equal("Yua", actor1.FirstName);
        Assert.Equal("Mikami", actor1.LastName);

        var actor2 = await service.GetByRouteNameAsync("REMU");
        Assert.NotNull(actor2);
        Assert.Equal("Remu", actor2.FirstName);
        Assert.Null(actor2.LastName);

        var notFound = await service.GetByRouteNameAsync("Nonexistent Actor");
        Assert.Null(notFound);
    }

    [Fact]
    public async Task GetByRouteNameAsync_FindsActorsWithNonAsciiNames()
    {
        using var factory = new TestDbContextFactory();
        await factory.AddRangeAsync(
            new Actor { FirstName = "Ichiiyūka", LastName = null },
            new Actor { FirstName = "Yūka", LastName = "Kōno" },
            new Actor { FirstName = "Mei", LastName = "Satō", Aliases = { new ActorAlias { Name = "Satō Meī" } } });

        var service = TestServices.ActorService(factory);

        Assert.Equal("Ichiiyūka", (await service.GetByRouteNameAsync("Ichiiyūka"))?.FirstName);
        Assert.Equal("Ichiiyūka", (await service.GetByRouteNameAsync("ichiiyūka"))?.FirstName);
        Assert.Equal("Kōno", (await service.GetByRouteNameAsync("Kōno Yūka"))?.LastName);
        Assert.Equal("Satō", (await service.GetByRouteNameAsync("satō meī"))?.LastName);
    }

    [Fact]
    public async Task GetByIdAsync_ReturnsActor_WhenExists()
    {
        using var factory = new TestDbContextFactory();
        var actorId = (await factory.AddAsync(new Actor { FirstName = "Ichika", LastName = "Matsumoto" })).Id;

        var service = TestServices.ActorService(factory);

        var found = await service.GetByIdAsync(actorId);
        Assert.NotNull(found);
        Assert.Equal("Ichika", found.FirstName);

        var notFound = await service.GetByIdAsync(99999);
        Assert.Null(notFound);
    }

    [Fact]
    public async Task UpdateAsync_RejectsEmptyFirstName()
    {
        using var factory = new TestDbContextFactory();
        var actor = await factory.AddAsync(new Actor { FirstName = "Yua" });
        var service = TestServices.ActorService(factory);

        var result = await service.UpdateAsync(new ActorUpdateModel
        {
            Id = actor.Id,
            FirstName = "   "
        });

        Assert.False(result.Success);
        Assert.Equal("First name is required.", result.ErrorMessage);
    }

    [Fact]
    public async Task UpdateAsync_RejectsDuplicateActorName()
    {
        using var factory = new TestDbContextFactory();
        var existing = new Actor { FirstName = "Yua", LastName = "Mikami" };
        var target = new Actor { FirstName = "Ai", LastName = "Uehara" };
        await factory.AddRangeAsync(existing, target);
        var targetId = target.Id;

        var service = TestServices.ActorService(factory);

        var result = await service.UpdateAsync(new ActorUpdateModel
        {
            Id = targetId,
            FirstName = "Yua",
            LastName = "Mikami"
        });

        Assert.False(result.Success);
        Assert.Equal("An actor named \"Mikami Yua\" already exists.", result.ErrorMessage);
    }

    [Fact]
    public async Task UpdateAsync_AllowsSavingUnchangedName_OnSameActor()
    {
        using var factory = new TestDbContextFactory();
        var actorId = (await factory.AddAsync(new Actor { FirstName = "Yua", LastName = "Mikami" })).Id;

        var service = TestServices.ActorService(factory);

        var result = await service.UpdateAsync(new ActorUpdateModel
        {
            Id = actorId,
            FirstName = "Yua",
            LastName = "Mikami",
            R18DevId = 12345
        });

        Assert.True(result.Success);
        Assert.Null(result.ErrorMessage);
        Assert.Equal(12345, result.Actor?.R18DevId);
    }

    [Fact]
    public async Task UpdateAsync_AddsUpdatesAndRemovesCupSizePeriods_ByDate()
    {
        using var factory = new TestDbContextFactory();
        var actor = new Actor { FirstName = "Cup" };
        actor.CupSizePeriods.Add(new ActorCupSizePeriod { EffectiveFrom = new DateTime(2020, 1, 1), CupSize = "C" });
        actor.CupSizePeriods.Add(new ActorCupSizePeriod { EffectiveFrom = new DateTime(2022, 1, 1), CupSize = "E" });
        await factory.AddAsync(actor);
        var actorId = actor.Id;
        var service = TestServices.ActorService(factory);

        // 2020 kept with a new cup, 2022 dropped, 2024 added.
        var result = await service.UpdateAsync(new ActorUpdateModel
        {
            Id = actorId,
            FirstName = "Cup",
            CupSizePeriods = [new() { EffectiveFrom = new DateTime(2024, 1, 1), CupSize = " g " }, new() { EffectiveFrom = new DateTime(2020, 1, 1), CupSize = "D" }],
        });

        Assert.True(result.Success, result.ErrorMessage);
        var periods = (await service.GetByRouteNameAsync("Cup"))!.CupSizePeriods.OrderBy(p => p.EffectiveFrom).Select(p => (p.EffectiveFrom, p.CupSize));
        Assert.Equal([(new DateTime(2020, 1, 1), "D"), (new DateTime(2024, 1, 1), "G")], periods);
    }

    [Theory]
    [InlineData("2020-01-01", null, "2021-01-01", "E", "needs both a date and a cup size")]
    [InlineData(null, "C", "2021-01-01", "E", "needs both a date and a cup size")]
    [InlineData("2020-01-01", "Z", "2021-01-01", "E", "must be one of")]
    [InlineData("2020-01-01", "C", "2020-01-01", "E", "same date")]
    public void ValidateCupSizePeriods_RejectsIncompleteNonStandardAndDuplicateRows(string? from1, string? cup1, string? from2, string? cup2, string expected)
    {
        var error = ActorService.ValidateCupSizePeriods(
        [
            new() { EffectiveFrom = from1 is null ? null : DateTime.Parse(from1), CupSize = cup1 },
            new() { EffectiveFrom = from2 is null ? null : DateTime.Parse(from2), CupSize = cup2 },
        ], birthDate: null, ValidationToday);

        Assert.Contains(expected, error);
        Assert.Null(ActorService.ValidateCupSizePeriods([new() { EffectiveFrom = new DateTime(2020, 1, 1), CupSize = "c" }], null, ValidationToday));
    }

    private static readonly DateOnly ValidationToday = new(2026, 6, 15);

    [Theory]
    [InlineData("2018-03-01", null)]      // her 18th birthday
    [InlineData("2018-02-28", "turned 18")]
    [InlineData("2026-06-15", null)]      // today
    [InlineData("2026-06-16", "future")]
    public void ValidateCupSizePeriods_AllowsDatesFromThe18thBirthdayToToday(string from, string? expected)
    {
        var error = ActorService.ValidateCupSizePeriods([new() { EffectiveFrom = DateTime.Parse(from), CupSize = "C" }], new DateTime(2000, 3, 1), ValidationToday);

        if (expected is null) Assert.Null(error);
        else Assert.Contains(expected, error);
    }

    [Fact]
    public void ValidateCupSizePeriods_WithoutABirthdate_OnlyBoundsByToday()
    {
        Assert.Null(ActorService.ValidateCupSizePeriods([new() { EffectiveFrom = new DateTime(1990, 1, 1), CupSize = "C" }], null, ValidationToday));
    }

    [Fact]
    public async Task UpdateAsync_RejectsInvalidCupSizePeriods_WithoutSaving()
    {
        using var factory = new TestDbContextFactory();
        await factory.AddAsync(new Actor { FirstName = "Cup" });
        var service = TestServices.ActorService(factory);
        var id = (await service.GetByRouteNameAsync("Cup"))!.Id;

        var result = await service.UpdateAsync(new ActorUpdateModel { Id = id, FirstName = "Cup", CupSizePeriods = [new() { CupSize = "C" }] });

        Assert.False(result.Success);
        Assert.Empty((await service.GetByRouteNameAsync("Cup"))!.CupSizePeriods);
    }

    [Fact]
    public async Task UpdateAsync_UpdatesAllSettledFields_AndSynchronizesMovieAssociations()
    {
        using var factory = new TestDbContextFactory();
        var movie = new Movie { Code = "TEST-001", MetaActresses = "Mikami Yua, 新木希空" };
        var actor = new Actor { FirstName = "Old", LastName = "Name", JellyfinRetryAt = DateTime.UtcNow.AddDays(7) };
        await factory.AddRangeAsync(movie, actor);
        var actorId = actor.Id;

        var service = TestServices.ActorService(factory);

        var result = await service.UpdateAsync(new ActorUpdateModel
        {
            Id = actorId,
            FirstName = "Yua",
            LastName = "Mikami",
            JapaneseNameKanji = "三上悠亜",
            JapaneseNameKana = "みかみ ゆあ",
            R18DevName = "Yua Mikami",
            JellyfinPersonId = "guid-1234",
            R18DevId = 200
        });

        Assert.True(result.Success);

        await using (var db = await factory.CreateDbContextAsync())
        {
            var updated = await db.Actors.Include(a => a.MovieActors).SingleAsync(a => a.Id == actorId);
            Assert.Equal("Yua", updated.FirstName);
            Assert.Equal("Mikami", updated.LastName);
            Assert.Equal("三上悠亜", updated.JapaneseNameKanji);
            Assert.Equal("みかみ ゆあ", updated.JapaneseNameKana);
            Assert.Equal("Yua Mikami", updated.R18DevName);
            Assert.Equal("guid-1234", updated.JellyfinPersonId);
            Assert.Null(updated.JellyfinRetryAt);
            Assert.Equal(200, updated.R18DevId);

            // Verified that MovieActor association was synchronized
            var link = Assert.Single(updated.MovieActors);
            var linkedMovie = await db.Movies.FindAsync(link.MovieId);
            Assert.Equal("TEST-001", linkedMovie?.Code);
        }
    }

    [Theory]
    [InlineData("person-2", null)]
    [InlineData("", null)]
    [InlineData("person-1", "old-server")]
    public async Task UpdateAsync_ChangingThePersonId_ClearsTheOldServerId(string personId, string? expectedServerId)
    {
        using var factory = new TestDbContextFactory();
        var id = (await factory.AddAsync(new Actor { FirstName = "Yua", JellyfinPersonId = "person-1", JellyfinServerId = "old-server" })).Id;

        var result = await TestServices.ActorService(factory).UpdateAsync(new ActorUpdateModel { Id = id, FirstName = "Yua", JellyfinPersonId = personId, HeightCm = 160 });

        Assert.True(result.Success);
        await using var db = await factory.CreateDbContextAsync();
        var updated = await db.Actors.SingleAsync();
        Assert.Equal(160, updated.HeightCm);
        Assert.Equal(expectedServerId, updated.JellyfinServerId);
    }

    [Fact]
    public async Task UpdateAsync_RenamingActor_PreservesOldNameAsAlias_AndUpdatesLinkedMovieMetaActresses()
    {
        using var factory = new TestDbContextFactory();
        int actorId;
        int movieId;
        await using (var db = await factory.CreateDbContextAsync())
        {
            var actor = new Actor { FirstName = "Yui", LastName = "Hatano" };
            db.Actors.Add(actor);
            await db.SaveChangesAsync();
            actorId = actor.Id;

            var movie = new Movie
            {
                Code = "ABC-123",
                MetaActresses = "Hatano Yui, Julia",
                Status = MovieStatus.Got
            };
            db.Movies.Add(movie);
            await db.SaveChangesAsync();
            movieId = movie.Id;

            db.MovieActors.Add(new MovieActor { MovieId = movieId, ActorId = actorId });
            await db.SaveChangesAsync();
        }

        var service = TestServices.ActorService(factory);
        var result = await service.UpdateAsync(new ActorUpdateModel
        {
            Id = actorId,
            FirstName = "Yui",
            LastName = "UpdatedHatano"
        });

        Assert.True(result.Success);

        await using (var db = await factory.CreateDbContextAsync())
        {
            var updatedActor = await db.Actors.Include(a => a.Aliases).SingleAsync(a => a.Id == actorId);
            Assert.Equal("UpdatedHatano Yui", updatedActor.DisplayName);
            Assert.Contains(updatedActor.Aliases, a => a.Name == "Hatano Yui");

            var updatedMovie = await db.Movies.SingleAsync(m => m.Id == movieId);
            // Movie MetaActresses was updated to the new canonical name
            Assert.Equal("UpdatedHatano Yui, Julia", updatedMovie.MetaActresses);

            // MovieActor link is preserved
            var link = await db.MovieActors.SingleOrDefaultAsync(ma => ma.MovieId == movieId && ma.ActorId == actorId);
            Assert.NotNull(link);
        }
    }

    [Fact]
    public async Task DeleteAsync_RemovesActorFromDatabase()
    {
        using var factory = new TestDbContextFactory();
        var actorId = (await factory.AddAsync(new Actor { FirstName = "Delete", LastName = "Me" })).Id;

        var service = TestServices.ActorService(factory);
        await service.DeleteAsync(actorId);

        await using (var db = await factory.CreateDbContextAsync())
        {
            var exists = await db.Actors.AnyAsync(a => a.Id == actorId);
            Assert.False(exists);
        }
    }

    [Fact]
    public async Task DeleteAsync_FlagsMovieAsHavingUnmatchedActorsWhenItsLinkedActorIsDeleted()
    {
        using var factory = new TestDbContextFactory();
        int actorId, movieId;
        await using (var db = await factory.CreateDbContextAsync())
        {
            var actor = new Actor { FirstName = "Delete", LastName = "Me" };
            var movie = new Movie { Code = "ABC-123", MetaActresses = "Me Delete" };
            db.AddRange(actor, movie);
            await db.SaveChangesAsync();
            actorId = actor.Id;
            movieId = movie.Id;

            await MovieActorAssociation.SynchronizeAsync(db, movie);
            await db.SaveChangesAsync();
            Assert.False(movie.HasUnmatchedActors);
        }

        var service = TestServices.ActorService(factory);
        await service.DeleteAsync(actorId);

        await using (var db = await factory.CreateDbContextAsync())
        {
            var movie = await db.Movies.SingleAsync(m => m.Id == movieId);
            Assert.True(movie.HasUnmatchedActors);
            Assert.Equal("Me Delete", movie.UnmatchedActorNames);
            Assert.False(await db.MovieActors.AnyAsync(l => l.MovieId == movieId));
        }
    }

    [Fact]
    public async Task GetByRouteNameAsync_MatchesActorByAlias()
    {
        using var factory = new TestDbContextFactory();
        var actor = new Actor { FirstName = "Yua", LastName = "Mikami" };
        actor.Aliases.Add(new ActorAlias { Name = "Alternate Stage Name" });
        await factory.AddAsync(actor);

        var service = TestServices.ActorService(factory);
        var found = await service.GetByRouteNameAsync("alternate stage name");

        Assert.NotNull(found);
        Assert.Equal("Yua", found.FirstName);
        Assert.Equal("Mikami", found.LastName);
    }

    // Stored before a new name was checked against aliases (#632). The alias's owner has the lower id.
    [Theory]
    [InlineData("Ichii", "Yūka", "Ichii Yūka", "ichii yūka")]
    [InlineData(null, "Yuka", "YUKA", "yuka")]
    public async Task GetByRouteNameAsync_PrefersAnActorsOwnName_OverAnothersAlias(string? lastName, string firstName, string alias, string route)
    {
        using var factory = new TestDbContextFactory();
        var renamed = new Actor { FirstName = "Yua", LastName = "Mikami", Aliases = { new ActorAlias { Name = alias } } };
        await factory.AddAsync(renamed);
        var named = new Actor
        {
            FirstName = firstName,
            LastName = lastName,
            Aliases = { new ActorAlias { Name = "Other Name" } },
            CupSizePeriods = { new ActorCupSizePeriod { EffectiveFrom = new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc), CupSize = "C" } }
        };
        await factory.AddAsync(named);
        var service = TestServices.ActorService(factory);

        var found = await service.GetByRouteNameAsync(route);

        Assert.Equal(named.Id, found?.Id);
        Assert.Equal("Other Name", Assert.Single(found!.Aliases).Name);
        Assert.Single(found.CupSizePeriods);
        Assert.Equal(renamed.Id, (await service.GetByRouteNameAsync("Mikami Yua"))?.Id);
    }

    [Theory]
    [InlineData("Sora", "Aoi")]
    [InlineData("SORA", "aoi")]
    [InlineData("Aoi", "Sora")] // the alias is the reversed name
    [InlineData("Aoi Sora", null)]
    public async Task CreateAsync_RefusesAnotherActorsAlias(string firstName, string? lastName)
    {
        using var factory = new TestDbContextFactory();
        var holder = new Actor { FirstName = "Yua", LastName = "Mikami", Aliases = { new ActorAlias { Name = "Aoi Sora" } } };
        await factory.AddAsync(holder);

        var result = await TestServices.ActorService(factory).CreateAsync(firstName, lastName);

        Assert.False(result.Success);
        Assert.Equal(holder.Id, result.DuplicateOfId);
        Assert.Contains("already an alias of actor \"Mikami Yua\"", result.ErrorMessage);
        await using var db = await factory.CreateDbContextAsync();
        Assert.Equal(1, await db.Actors.CountAsync());
    }

    [Theory]
    [InlineData("YUA", "mikami")]
    [InlineData("Mikami", "Yua")]
    [InlineData("Mikami Yua", null)]
    [InlineData("yua mikami", null)]
    [InlineData("三上", "悠亜")]
    [InlineData("三上\u3000悠亜", null)]
    [InlineData("Mikami\u3000Yuachan", null)] // an alias, with a full-width space
    public async Task CreateAsync_RefusesAnotherActorsNames_InEitherOrder(string firstName, string? lastName)
    {
        using var factory = new TestDbContextFactory();
        var holder = await factory.AddAsync(new Actor { FirstName = "Yua", LastName = "Mikami", JapaneseNameKanji = "悠亜 三上", Aliases = { new ActorAlias { Name = "Mikami Yuachan" }, new ActorAlias { Name = "三上悠亜" } } });

        var result = await TestServices.ActorService(factory).CreateAsync(firstName, lastName);

        Assert.False(result.Success);
        Assert.Equal(holder.Id, result.DuplicateOfId);
        await using var db = await factory.CreateDbContextAsync();
        Assert.Equal(1, await db.Actors.CountAsync());
    }

    [Fact]
    public async Task CreateAsync_RefusesAnUnidentifiedPerformersName()
    {
        using var factory = new TestDbContextFactory();
        var movie = await factory.AddAsync(new Movie { Code = "ABC-001" });
        var service = TestServices.ActorService(factory);
        var performer = (await service.CreatePlaceholderAsync(movie.Id)).Actor!;

        Assert.Equal(performer.Id, (await service.CreateAsync(performer.FirstName, performer.LastName)).DuplicateOfId);
        Assert.Equal(performer.Id, (await service.CreateAsync(performer.LastName!, performer.FirstName)).DuplicateOfId);
    }

    [Theory]
    [InlineData(0, "Hatano Yui", "Mikami Yuachan", null)]
    [InlineData(1, "Mikami Yua")]
    [InlineData(2, "Yua Mikami", "Hatano Yui, mikami yua", "Hatano Yui")]
    // Credited in both orders: one movie.
    [InlineData(1, "Yua Mikami, Mikami Yua")]
    public async Task CreateAsync_LinksAndCountsTheMoviesCreditingTheName(int linkedMovies, params string?[] casts)
    {
        using var factory = new TestDbContextFactory();
        await factory.AddRangeAsync([.. casts.Select((cast, i) => new Movie { Code = $"ABC-{i + 1:000}", MetaActresses = cast })]);

        var result = await TestServices.ActorService(factory).CreateAsync("Yua", "Mikami");

        Assert.True(result.Success, result.ErrorMessage);
        Assert.Equal(linkedMovies, result.LinkedMovies);
        await using var db = await factory.CreateDbContextAsync();
        Assert.Equal(linkedMovies, await db.MovieActors.CountAsync(link => link.ActorId == result.Actor!.Id));
        Assert.Equal(linkedMovies, await db.Movies.CountAsync(m => m.MetaActresses!.Contains("Mikami Yua") && !m.MetaActresses.Contains("Yuachan")));
    }

    [Fact]
    public async Task CreateAsync_ADeletedActorsName_AddsANewOne_WithTheMoviesButNotTheAliasesOrTheFavoriteMark()
    {
        using var factory = new TestDbContextFactory();
        var deleted = await factory.AddAsync(new Actor { FirstName = "Yua", LastName = "Mikami", HeightCm = 159, IsFavorite = true, Aliases = { new ActorAlias { Name = "Momona Kito" } } });
        var movie = await factory.AddAsync(new Movie { Code = "ABC-001", MetaActresses = "Mikami Yua", MovieActors = { new MovieActor { ActorId = deleted.Id } } });
        var service = TestServices.ActorService(factory);
        await service.DeleteAsync(deleted.Id);

        var result = await service.CreateAsync("Yua", "Mikami");

        Assert.Equal(1, result.LinkedMovies);
        Assert.NotEqual(deleted.Id, result.Actor!.Id);
        await using var db = await factory.CreateDbContextAsync();
        var added = await db.Actors.Include(a => a.Aliases).Include(a => a.MovieActors).SingleAsync();
        Assert.Equal((null, false, 0), (added.HeightCm, added.IsFavorite, added.Aliases.Count));
        Assert.Equal([movie.Id], added.MovieActors.Select(link => link.MovieId));
    }

    [Fact]
    public async Task CreateAsync_RefusesTheNameARenamedActorKept()
    {
        using var factory = new TestDbContextFactory();
        var actor = new Actor { FirstName = "Sora", LastName = "Aoi" };
        await factory.AddAsync(actor);
        var service = TestServices.ActorService(factory);
        var model = ActorUpdateModel.From((await service.GetByIdAsync(actor.Id))!);
        (model.FirstName, model.LastName) = ("Yua", "Mikami");
        Assert.True((await service.UpdateAsync(model)).Success);

        Assert.Equal(actor.Id, (await service.CreateAsync("Sora", "Aoi")).DuplicateOfId);

        // Once the alias is gone, the name is free for someone else.
        var alias = (await service.GetByIdAsync(actor.Id))!.Aliases.Single(a => a.Name == "Aoi Sora");
        var reversed = (await service.GetByIdAsync(actor.Id))!.Aliases.Single(a => a.Name == "Sora Aoi");
        Assert.True((await service.RemoveAliasAsync(actor.Id, alias.Id)).Success);
        Assert.True((await service.RemoveAliasAsync(actor.Id, reversed.Id)).Success);
        Assert.True((await service.CreateAsync("Sora", "Aoi")).Success);
    }

    // Movie linking keeps these two apart, so they aren't the same name.
    [Fact]
    public async Task CreateAsync_AllowsANameThatDiffersFromAnotherOnlyInItsSpaces()
    {
        using var factory = new TestDbContextFactory();
        await factory.AddAsync(new Actor { FirstName = "Na", LastName = "Mi" });

        Assert.True((await TestServices.ActorService(factory).CreateAsync("Mina", null)).Success);
    }

    [Theory]
    [InlineData("Sora", "Aoi")]
    [InlineData("Aoi", "Sora")]
    public async Task UpdateAsync_RefusesRenamingToAnotherActorsAlias(string firstName, string lastName)
    {
        using var factory = new TestDbContextFactory();
        var holder = new Actor { FirstName = "Yua", LastName = "Mikami", Aliases = { new ActorAlias { Name = "Aoi Sora" } } };
        var actor = new Actor { FirstName = "Eimi", LastName = "Fukada" };
        await factory.AddRangeAsync(holder, actor);
        var service = TestServices.ActorService(factory);
        var model = ActorUpdateModel.From((await service.GetByIdAsync(actor.Id))!);
        (model.FirstName, model.LastName) = (firstName, lastName);

        var result = await service.UpdateAsync(model);

        Assert.False(result.Success);
        Assert.Equal(holder.Id, result.DuplicateOfId);
        Assert.Contains("Mikami Yua", result.ErrorMessage);
        var unchanged = (await service.GetByIdAsync(actor.Id))!;
        Assert.Equal("Fukada Eimi", unchanged.DisplayName);
        Assert.Empty(unchanged.Aliases);
    }

    [Fact]
    public async Task UpdateAsync_StillEditsAnActorWhoseNameIsAlreadyAnothersAlias()
    {
        using var factory = new TestDbContextFactory();
        var holder = new Actor { FirstName = "Yua", LastName = "Mikami", Aliases = { new ActorAlias { Name = "Aoi Sora" } } };
        var actor = new Actor { FirstName = "sora", LastName = "aoi" };
        await factory.AddRangeAsync(holder, actor);
        var service = TestServices.ActorService(factory);
        var model = ActorUpdateModel.From((await service.GetByIdAsync(actor.Id))!);
        // Fixing the case of the name doesn't make it a new one.
        (model.FirstName, model.LastName, model.HeightCm) = ("Sora", "Aoi", 160);

        Assert.True((await service.UpdateAsync(model)).Success);

        var saved = (await service.GetByIdAsync(actor.Id))!;
        Assert.Equal(("Aoi Sora", 160), (saved.DisplayName, saved.HeightCm));

        // So does a rename to a free name.
        model.FirstName = "Sola";
        Assert.True((await service.UpdateAsync(model)).Success);
    }

    [Fact]
    public async Task GetMergeCandidatesAsync_ExcludesSource_AndRanksSuggestedFirst()
    {
        using var factory = new TestDbContextFactory();
        var source = new Actor { FirstName = "Yua", LastName = "Mikami", JapaneseNameKanji = "三上悠亜" };
        var candidate1 = new Actor { FirstName = "Mikami", LastName = "Yua" };
        var candidate2 = new Actor { FirstName = "Yui", LastName = "Hatano" };
        await factory.AddRangeAsync(source, candidate1, candidate2);
        var sourceId = source.Id;

        var service = TestServices.ActorMergeService(factory);
        var candidates = await service.GetMergeCandidatesAsync(sourceId);

        Assert.Equal(2, candidates.Count);
        Assert.DoesNotContain(candidates, c => c.Id == sourceId);
        Assert.True(candidates[0].IsSuggested);
        Assert.Equal("Yua Mikami", candidates[0].DisplayName);
        Assert.False(candidates[1].IsSuggested);
    }

    [Fact]
    public async Task GetMergeCandidatesAsync_SuggestsAnActorBehindTheFirstFiftyNames()
    {
        using var factory = new TestDbContextFactory();
        var source = new Actor { FirstName = "Yua", LastName = "Mikami" };
        var duplicate = new Actor { FirstName = "Yua", LastName = "Zaizen" };
        await factory.AddRangeAsync([source, duplicate, .. Enumerable.Range(1, 60).Select(i => new Actor { FirstName = $"First{i:00}", LastName = $"Abe{i:00}" })]);

        var candidates = await TestServices.ActorMergeService(factory).GetMergeCandidatesAsync(source.Id);

        Assert.Equal(50, candidates.Count);
        Assert.Equal((duplicate.Id, true), (candidates[0].Id, candidates[0].IsSuggested));
        // The rest of the list is filled up by name.
        Assert.Equal(Enumerable.Range(1, 49).Select(i => $"Abe{i:00} First{i:00}"), candidates.Skip(1).Select(c => c.DisplayName));
        Assert.All(candidates.Skip(1), c => Assert.False(c.IsSuggested));
    }

    [Fact]
    public async Task GetMergeCandidatesAsync_PutsAJapaneseOrFullNameMatchBeforeASharedFirstName()
    {
        using var factory = new TestDbContextFactory();
        var source = new Actor { FirstName = "Yua", LastName = "Mikami", JapaneseNameKanji = "三上悠亜" };
        var sameKanji = new Actor { FirstName = "Momona", LastName = "Zaizen", JapaneseNameKanji = "三上 悠亜" };
        var swappedName = new Actor { FirstName = "Mikami", LastName = "Yua" };
        await factory.AddRangeAsync([source, sameKanji, swappedName, .. Enumerable.Range(1, 60).Select(i => new Actor { FirstName = "Yua", LastName = $"Abe{i:00}" })]);
        // The one who only shares the first name has more movies than either.
        await factory.AddRangeAsync(new Movie { Code = "ABC-001", MovieActors = { new MovieActor { ActorId = await ActorIdAsync(factory, "Abe01") } } });

        var candidates = await TestServices.ActorMergeService(factory).GetMergeCandidatesAsync(source.Id);

        Assert.Equal(50, candidates.Count);
        Assert.All(candidates, c => Assert.True(c.IsSuggested));
        Assert.Equal(["Yua Mikami", "Zaizen Momona", "Abe01 Yua"], candidates.Take(3).Select(c => c.DisplayName));
        Assert.Equal([true, true, false], candidates.Take(3).Select(c => c.IsFullNameMatch));
        Assert.Equal(1, candidates[2].MovieCount);
    }

    [Fact]
    public async Task GetMergeCandidatesAsync_KeepsTheOneWithTheMostMovies_AmongMoreEqualMatchesThanItLists()
    {
        using var factory = new TestDbContextFactory();
        var source = new Actor { FirstName = "Yui", LastName = "Hatano" };
        var busy = new Actor { FirstName = "Yui", LastName = "Zaizen" };
        await factory.AddRangeAsync([source, busy, .. Enumerable.Range(1, 60).Select(i => new Actor { FirstName = "Yui", LastName = $"Abe{i:00}" })]);
        await factory.AddRangeAsync([.. Enumerable.Range(1, 3).Select(i => new Movie { Code = $"ABC-{i:000}", MovieActors = { new MovieActor { ActorId = busy.Id } } })]);

        var candidates = await TestServices.ActorMergeService(factory).GetMergeCandidatesAsync(source.Id);

        Assert.Equal((busy.Id, 3), (candidates[0].Id, candidates[0].MovieCount));
        // Without movies to tell them apart, the others are taken by name.
        Assert.Equal(Enumerable.Range(1, 49).Select(i => $"Abe{i:00} Yui"), candidates.Skip(1).Select(c => c.DisplayName));
    }

    [Theory]
    [InlineData("Julia", null)]
    [InlineData(null, "Julia")]
    public async Task GetMergeCandidatesAsync_TakesAOneWordNameForAFullMatch_OnlyWhenItIsAWholeName(string? r18DevName, string? alias)
    {
        using var factory = new TestDbContextFactory();
        var source = new Actor { FirstName = "Kyoka", LastName = "Tachibana", R18DevName = r18DevName };
        if (alias is not null) source.Aliases.Add(new ActorAlias { Name = alias });
        await factory.AddRangeAsync(source,
            new Actor { FirstName = "Kyoka", LastName = "Abe" },
            new Actor { FirstName = "JULIA" },
            // Only a part of the source's name, so no better than Abe Kyoka.
            new Actor { FirstName = "Tachibana" });

        var candidates = await TestServices.ActorMergeService(factory).GetMergeCandidatesAsync(source.Id);

        Assert.Equal(["JULIA", "Abe Kyoka", "Tachibana"], candidates.Select(c => c.DisplayName));
        Assert.Equal([true, false, false], candidates.Select(c => c.IsFullNameMatch));
        Assert.All(candidates, c => Assert.True(c.IsSuggested));
    }

    [Fact]
    public async Task GetMergeCandidatesAsync_PutsAPartOfAJapaneseNameBehindTheWholeOne()
    {
        using var factory = new TestDbContextFactory();
        var source = new Actor { FirstName = "Yua", LastName = "Mikami", JapaneseNameKanji = "三上 悠亜", JapaneseNameKana = "みかみ ゆあ" };
        await factory.AddRangeAsync(source,
            new Actor { FirstName = "Aoi", LastName = "Abe", JapaneseNameKanji = "悠亜" },
            new Actor { FirstName = "Emi", LastName = "Baba", JapaneseNameKana = "ゆあ" },
            new Actor { FirstName = "Momona", LastName = "Yoshida", JapaneseNameKana = "みかみゆあ" },
            new Actor { FirstName = "Rin", LastName = "Zaizen", JapaneseNameKanji = "三上悠亜" });

        var candidates = await TestServices.ActorMergeService(factory).GetMergeCandidatesAsync(source.Id);

        Assert.Equal(["Yoshida Momona", "Zaizen Rin", "Abe Aoi", "Baba Emi"], candidates.Select(c => c.DisplayName));
        Assert.Equal([true, true, false, false], candidates.Select(c => c.IsFullNameMatch));
        Assert.All(candidates, c => Assert.True(c.IsSuggested));
    }

    private static async Task<int> ActorIdAsync(TestDbContextFactory factory, string lastName)
    {
        await using var db = await factory.CreateDbContextAsync();
        return await db.Actors.Where(a => a.LastName == lastName).Select(a => a.Id).SingleAsync();
    }

    [Fact]
    public async Task SearchActorsAsync_ReturnsEmpty_ForBlankSearch()
    {
        using var factory = new TestDbContextFactory();
        var service = TestServices.ActorService(factory);

        var results = await service.SearchActorsAsync("   ");
        Assert.Empty(results);
    }

    [Fact]
    public async Task SearchActorsAsync_MatchesNameOrAlias_CaseInsensitively()
    {
        using var factory = new TestDbContextFactory();
        var mikami = new Actor { FirstName = "Yua", LastName = "Mikami" };
        var withAlias = new Actor { FirstName = "Someone", LastName = "Else" };
        withAlias.Aliases.Add(new ActorAlias { Name = "Yua Alt Name" });
        var unrelated = new Actor { FirstName = "Yui", LastName = "Hatano" };
        await factory.AddRangeAsync(mikami, withAlias, unrelated);

        var service = TestServices.ActorService(factory);
        var results = await service.SearchActorsAsync("yua");

        Assert.Equal(2, results.Count);
        Assert.Contains(results, r => r.DisplayName == "Mikami Yua");
        Assert.Contains(results, r => r.DisplayName == "Else Someone");
    }

    [Fact]
    public async Task SearchActorsAsync_ReportsHasImage_OnlyForActorsWithAThumbCached()
    {
        using var factory = new TestDbContextFactory();
        int withImageId, withoutImageId;
        await using (var db = await factory.CreateDbContextAsync())
        {
            var withImage = new Actor { FirstName = "Yua", LastName = "Mikami" };
            var withoutImage = new Actor { FirstName = "Yui", LastName = "Mikamoto" };
            db.Actors.AddRange(withImage, withoutImage);
            await db.SaveChangesAsync();
            withImageId = withImage.Id;
            withoutImageId = withoutImage.Id;

            db.ActorImages.Add(new ActorImage
            {
                ActorId = withImageId,
                Variant = "thumb",
                SourceMovieCode = "custom",
                StorageId = Guid.NewGuid()
            });
            await db.SaveChangesAsync();
        }

        var service = TestServices.ActorService(factory);
        var results = await service.SearchActorsAsync("mikam");

        Assert.True(results.Single(r => r.Id == withImageId).HasImage);
        Assert.False(results.Single(r => r.Id == withoutImageId).HasImage);
    }

    [Fact]
    public async Task MergeAsync_Fails_WhenMergingIntoSelf()
    {
        using var factory = new TestDbContextFactory();
        var service = TestServices.ActorMergeService(factory);

        var result = await service.MergeAsync(1, 1);
        Assert.False(result.Success);
        Assert.Equal("Cannot merge an actor into themselves.", result.ErrorMessage);
    }

    [Fact]
    public async Task MergeAsync_CopiesCupSizePeriods_OnlyWhenTheTargetHasNone()
    {
        using var factory = new TestDbContextFactory();
        int sourceId, emptyTargetId, datedTargetId;
        await using (var db = await factory.CreateDbContextAsync())
        {
            static Actor Dated(string name, string cup)
            {
                var actor = new Actor { FirstName = name };
                actor.CupSizePeriods.Add(new ActorCupSizePeriod { EffectiveFrom = new DateTime(2022, 1, 1), CupSize = cup });
                return actor;
            }
            var source = Dated("Source", "F");
            var source2 = Dated("Source2", "H");
            var emptyTarget = new Actor { FirstName = "Empty" };
            var datedTarget = Dated("Dated", "D");
            db.Actors.AddRange(source, source2, emptyTarget, datedTarget);
            await db.SaveChangesAsync();
            (sourceId, emptyTargetId, datedTargetId) = (source.Id, emptyTarget.Id, datedTarget.Id);
        }
        var service = TestServices.ActorService(factory);
        var merges = TestServices.ActorMergeService(factory);

        Assert.True((await merges.MergeAsync(sourceId, emptyTargetId)).Success);
        var source2Id = (await service.GetByRouteNameAsync("Source2"))!.Id;
        Assert.True((await merges.MergeAsync(source2Id, datedTargetId)).Success);

        Assert.Equal(["F"], (await service.GetByRouteNameAsync("Empty"))!.CupSizePeriods.Select(p => p.CupSize));
        Assert.Equal(["D"], (await service.GetByRouteNameAsync("Dated"))!.CupSizePeriods.Select(p => p.CupSize));
        await using var check = await factory.CreateDbContextAsync();
        Assert.Equal(2, await check.ActorCupSizePeriods.CountAsync());
    }

    [Fact]
    public async Task MergeAsync_CopiesTheJellyfinServerId_WithThePersonId()
    {
        using var factory = new TestDbContextFactory();
        var source = new Actor { FirstName = "Source", JellyfinPersonId = "person-1", JellyfinServerId = "server-1" };
        var target = new Actor { FirstName = "Target" };
        await factory.AddRangeAsync(source, target);
        var (sourceId, targetId) = (source.Id, target.Id);

        Assert.True((await TestServices.ActorMergeService(factory).MergeAsync(sourceId, targetId)).Success);

        await using var check = await factory.CreateDbContextAsync();
        var merged = await check.Actors.SingleAsync();
        Assert.Equal("person-1", merged.JellyfinPersonId);
        Assert.Equal("server-1", merged.JellyfinServerId);
    }

    [Fact]
    public async Task MergeAsync_ReturnsOnlyTheMarksItSwitchedOn()
    {
        using var factory = new TestDbContextFactory();
        var source = new Actor { FirstName = "Source", IsFavorite = true, IsRetired = true };
        var target = new Actor { FirstName = "Target", IsRetired = true, IsTransgender = true };
        var plain = new Actor { FirstName = "Plain" };
        await factory.AddRangeAsync(source, target, plain);
        var merges = TestServices.ActorMergeService(factory);

        var switched = await merges.MergeAsync(source.Id, target.Id);
        var unchanged = await merges.MergeAsync(plain.Id, target.Id);

        Assert.Equal(new ActorMarks(Favorite: true, Retired: false, Transgender: false), switched.NewMarks);
        Assert.True(unchanged.Success);
        Assert.Equal(default, unchanged.NewMarks);
        await using var check = await factory.CreateDbContextAsync();
        var merged = await check.Actors.SingleAsync();
        Assert.Equal((true, true, true), (merged.IsFavorite, merged.IsRetired, merged.IsTransgender));
    }

    [Fact]
    public async Task MergeAsync_ConsolidatesMetadata_Aliases_Relations_AndDeletesSource()
    {
        using var factory = new TestDbContextFactory();
        int sourceId, targetId, movie1Id, movie2Id;

        await using (var db = await factory.CreateDbContextAsync())
        {
            var movie1 = new Movie { Code = "MOV-001", MetaActresses = "Mikami Yua" };
            var movie2 = new Movie { Code = "MOV-002", MetaActresses = "Yua Mikami" };
            db.Movies.AddRange(movie1, movie2);

            var source = new Actor
            {
                FirstName = "Momona",
                LastName = "Koizumi",
                JapaneseNameKanji = "三上悠亜"
            };
            source.Aliases.Add(new ActorAlias { Name = "Old Alias" });

            var target = new Actor
            {
                FirstName = "Yua",
                LastName = "Mikami",
                R18DevId = 999
            };

            db.Actors.AddRange(source, target);
            await db.SaveChangesAsync();

            sourceId = source.Id;
            targetId = target.Id;
            movie1Id = movie1.Id;
            movie2Id = movie2.Id;

            // Link movie1 to both source and target (duplicate association)
            db.MovieActors.Add(new MovieActor { MovieId = movie1Id, ActorId = sourceId });
            db.MovieActors.Add(new MovieActor { MovieId = movie1Id, ActorId = targetId });
            // Link movie2 to source only
            db.MovieActors.Add(new MovieActor { MovieId = movie2Id, ActorId = sourceId });
            await db.SaveChangesAsync();
        }

        var imageCacheService = NSubstitute.Substitute.For<Javbuddy.Services.Images.IActorImageCacheService>();
        var service = TestServices.ActorMergeService(factory, imageCacheService);

        var result = await service.MergeAsync(sourceId, targetId);

        Assert.True(result.Success);
        Assert.NotNull(result.Actor);
        Assert.Equal(targetId, result.Actor.Id);

        // Verify image cache transfer was invoked
        await imageCacheService.Received(1).TransferImagesAsync(Arg.Any<AppDbContext>(), sourceId, targetId, Arg.Any<CancellationToken>());

        await using (var db = await factory.CreateDbContextAsync())
        {
            // Source actor is deleted
            var sourceExists = await db.Actors.AnyAsync(a => a.Id == sourceId);
            Assert.False(sourceExists);

            // Target actor has consolidated metadata
            var targetInDb = await db.Actors
                .Include(a => a.Aliases)
                .Include(a => a.MovieActors)
                .SingleAsync(a => a.Id == targetId);

            Assert.Equal("三上悠亜", targetInDb.JapaneseNameKanji);
            Assert.Equal(999, targetInDb.R18DevId);

            // Aliases: source DisplayName and "Old Alias" registered on target
            var aliasNames = targetInDb.Aliases.Select(a => a.Name).ToList();
            Assert.Contains("Koizumi Momona", aliasNames);
            Assert.Contains("Old Alias", aliasNames);

            // MovieActor associations: both movies now linked to target, no duplicates
            Assert.Equal(2, targetInDb.MovieActors.Count);
            Assert.Contains(targetInDb.MovieActors, m => m.MovieId == movie1Id);
            Assert.Contains(targetInDb.MovieActors, m => m.MovieId == movie2Id);

            var orphanLinks = await db.MovieActors.Where(m => m.ActorId == sourceId).ToListAsync();
            Assert.Empty(orphanLinks);
        }
    }

    [Fact]
    public async Task HasImageAsync_ResolvesCorrectly_BasedOnCache()
    {
        using var factory = new TestDbContextFactory();
        int actorWithCacheId, actorWithoutImageId;

        await using (var db = await factory.CreateDbContextAsync())
        {
            var a1 = new Actor { FirstName = "Cached", LastName = "Actor" };
            var a2 = new Actor { FirstName = "NoImage", LastName = "Actor" };
            db.Actors.AddRange(a1, a2);
            await db.SaveChangesAsync();

            actorWithCacheId = a1.Id;
            actorWithoutImageId = a2.Id;

            db.ActorImages.Add(new ActorImage
            {
                ActorId = actorWithCacheId,
                Variant = "thumb",
                SourceMovieCode = "custom",
                StorageId = Guid.NewGuid()
            });
            await db.SaveChangesAsync();
        }

        var service = TestServices.ActorService(factory);

        Assert.True(await service.HasImageAsync(actorWithCacheId));
        Assert.False(await service.HasImageAsync(actorWithoutImageId));
        Assert.False(await service.HasImageAsync(99999));
    }

    [Fact]
    public async Task GetActorCardsAsync_ReturnsEmptyList_WhenNoActorsExist()
    {
        using var factory = new TestDbContextFactory();
        var service = TestServices.ActorService(factory);

        var result = await service.GetActorCardsAsync();

        Assert.Empty(result);
    }

    [Fact]
    public async Task GetActorCardsAsync_ReturnsProjectedActorCards_WithNormalizedMovieCounts_AndImages()
    {
        using var factory = new TestDbContextFactory();
        int a1Id, a2Id, a3Id;
        var a1UpdatedAt = new DateTime(2026, 3, 15, 10, 0, 0, DateTimeKind.Utc);

        await using (var db = await factory.CreateDbContextAsync())
        {
            var movie1 = new Movie { Code = "MOV-101", MetaTitle = "Movie 1" };
            var movie2 = new Movie { Code = "MOV-102", MetaTitle = "Movie 2" };
            db.Movies.AddRange(movie1, movie2);

            var a1 = new Actor { FirstName = "Yua", LastName = "Mikami" };
            var a2 = new Actor { FirstName = "Ai", LastName = "Uehara" };
            var a3 = new Actor { FirstName = "Remu", LastName = null };
            db.Actors.AddRange(a1, a2, a3);
            await db.SaveChangesAsync();

            a1Id = a1.Id;
            a2Id = a2.Id;
            a3Id = a3.Id;

            // Actor 1 has 2 movies linked via MovieActor and a thumb ActorImage
            db.MovieActors.Add(new MovieActor { MovieId = movie1.Id, ActorId = a1Id });
            db.MovieActors.Add(new MovieActor { MovieId = movie2.Id, ActorId = a1Id });
            db.ActorImages.Add(new ActorImage
            {
                ActorId = a1Id,
                Variant = "thumb",
                SourceMovieCode = "MOV-101",
                StorageId = Guid.NewGuid(),
                UpdatedAt = a1UpdatedAt
            });
            db.ActorPhotos.AddRange(
                new ActorPhoto { ActorId = a1Id },
                new ActorPhoto { ActorId = a1Id });

            // Actor 2 has 1 movie linked and a remote ActorImage
            db.MovieActors.Add(new MovieActor { MovieId = movie1.Id, ActorId = a2Id });
            db.ActorImages.Add(new ActorImage
            {
                ActorId = a2Id,
                Variant = "thumb",
                SourceMovieCode = "remote",
                StorageId = Guid.NewGuid()
            });

            // Actor 3 has 0 movies and no image

            await db.SaveChangesAsync();
        }

        var service = TestServices.ActorService(factory);
        var result = await service.GetActorCardsAsync();

        Assert.Equal(3, result.Count);

        // Ordered by LastName, then FirstName. Remu (LastName null) comes first in SQLite, then Mikami Yua, then Uehara Ai.
        var remu = result.Single(a => a.Id == a3Id);
        Assert.Equal("Remu", remu.DisplayName);
        Assert.Equal(0, remu.MovieCount);
        Assert.False(remu.HasImage);
        Assert.Null(remu.ImageVersion);

        var yua = result.Single(a => a.Id == a1Id);
        Assert.Equal("Mikami Yua", yua.DisplayName);
        Assert.Equal(2, yua.MovieCount);
        Assert.Equal(2, yua.ImageCount);
        Assert.True(yua.HasImage);
        Assert.Equal(a1UpdatedAt.Ticks, yua.ImageVersion);

        var ai = result.Single(a => a.Id == a2Id);
        Assert.Equal("Uehara Ai", ai.DisplayName);
        Assert.Equal(1, ai.MovieCount);
        Assert.Equal(0, ai.ImageCount);
        Assert.True(ai.HasImage);
        Assert.NotNull(ai.ImageVersion);
    }

    [Fact]
    public async Task GetActorCardsAsync_ProjectsIsFavorite()
    {
        using var factory = new TestDbContextFactory();
        var a1 = new Actor { FirstName = "Yua", LastName = "Mikami", IsFavorite = true };
        var a2 = new Actor { FirstName = "Remu", LastName = null, IsFavorite = false };
        await factory.AddRangeAsync(a1, a2);
        var a1Id = a1.Id;
        var a2Id = a2.Id;

        var service = TestServices.ActorService(factory);
        var cards = await service.GetActorCardsAsync();

        var card1 = cards.Single(c => c.Id == a1Id);
        Assert.True(card1.IsFavorite);

        var card2 = cards.Single(c => c.Id == a2Id);
        Assert.False(card2.IsFavorite);
    }

    [Fact]
    public async Task GetActorCardsAsync_CountsMoviesPerContentType()
    {
        using var factory = new TestDbContextFactory();
        int actorId;
        await using (var db = await factory.CreateDbContextAsync())
        {
            var actor = new Actor { FirstName = "Yua", LastName = "Mikami" };
            var movies = new[]
            {
                new Movie { Code = "CEN-001", ContentType = MovieContentType.Censored },
                new Movie { Code = "UNC-001", ContentType = MovieContentType.Uncensored },
                new Movie { Code = "UNC-002", ContentType = MovieContentType.Uncensored },
                new Movie { Code = "DEC-001", ContentType = MovieContentType.Decensored },
            };
            db.Actors.Add(actor);
            db.Movies.AddRange(movies);
            await db.SaveChangesAsync();
            actorId = actor.Id;
            db.MovieActors.AddRange(movies.Select(m => new MovieActor { MovieId = m.Id, ActorId = actorId }));
            await db.SaveChangesAsync();
        }

        var card = (await TestServices.ActorService(factory).GetActorCardsAsync()).Single(c => c.Id == actorId);

        Assert.Equal(1, card.CensoredCount);
        Assert.Equal(2, card.UncensoredCount);
        Assert.Equal(1, card.DecensoredCount);
    }

    [Fact]
    public async Task MergeAsync_MovesApexActorsOntoTheTarget()
    {
        using var factory = new TestDbContextFactory();
        int sourceId, targetId, soloApexId, sharedApexId;
        await using (var db = await factory.CreateDbContextAsync())
        {
            // The merge re-syncs the cast from MetaActresses, so it must name the target.
            var movie = new Movie { Code = "MOV-001", MetaActresses = "Target" };
            var source = new Actor { FirstName = "Source" };
            var target = new Actor { FirstName = "Target" };
            db.AddRange(movie, source, target);
            await db.SaveChangesAsync();
            sourceId = source.Id;
            targetId = target.Id;
            db.MovieActors.AddRange(new MovieActor { MovieId = movie.Id, ActorId = sourceId }, new MovieActor { MovieId = movie.Id, ActorId = targetId });
            var solo = new MovieApex { MovieId = movie.Id, Seconds = 10 };
            solo.ApexActors.Add(new ApexActor { MovieId = movie.Id, ActorId = sourceId });
            var shared = new MovieApex { MovieId = movie.Id, Seconds = 20 };
            shared.ApexActors.Add(new ApexActor { MovieId = movie.Id, ActorId = sourceId });
            shared.ApexActors.Add(new ApexActor { MovieId = movie.Id, ActorId = targetId });
            db.MovieApexes.AddRange(solo, shared);
            await db.SaveChangesAsync();
            soloApexId = solo.Id;
            sharedApexId = shared.Id;
        }

        var result = await TestServices.ActorMergeService(factory, Substitute.For<Javbuddy.Services.Images.IActorImageCacheService>()).MergeAsync(sourceId, targetId);

        Assert.True(result.Success);
        await using (var db = await factory.CreateDbContextAsync())
        {
            var links = await db.ApexActors.OrderBy(aa => aa.ApexId).Select(aa => new { aa.ApexId, aa.ActorId }).ToListAsync();
            Assert.Equal([new { ApexId = soloApexId, ActorId = targetId }, new { ApexId = sharedApexId, ActorId = targetId }], links);
        }
    }

    [Fact]
    public async Task MergeAsync_MovesHighlightActorsOntoTheTarget()
    {
        using var factory = new TestDbContextFactory();
        int sourceId, targetId, soloId, sharedId;
        await using (var db = await factory.CreateDbContextAsync())
        {
            // The merge re-syncs the cast from MetaActresses, so it must name the target.
            var movie = new Movie { Code = "MOV-001", MetaActresses = "Target" };
            var source = new Actor { FirstName = "Source" };
            var target = new Actor { FirstName = "Target" };
            db.AddRange(movie, source, target);
            await db.SaveChangesAsync();
            sourceId = source.Id;
            targetId = target.Id;
            db.MovieActors.AddRange(new MovieActor { MovieId = movie.Id, ActorId = sourceId }, new MovieActor { MovieId = movie.Id, ActorId = targetId });
            var solo = new MovieHighlight { MovieId = movie.Id, StartSeconds = 10, EndSeconds = 20 };
            solo.HighlightActors.Add(new HighlightActor { MovieId = movie.Id, ActorId = sourceId });
            var shared = new MovieHighlight { MovieId = movie.Id, StartSeconds = 30, EndSeconds = 40 };
            shared.HighlightActors.Add(new HighlightActor { MovieId = movie.Id, ActorId = sourceId });
            shared.HighlightActors.Add(new HighlightActor { MovieId = movie.Id, ActorId = targetId });
            db.MovieHighlights.AddRange(solo, shared);
            await db.SaveChangesAsync();
            soloId = solo.Id;
            sharedId = shared.Id;
        }

        var result = await TestServices.ActorMergeService(factory, Substitute.For<Javbuddy.Services.Images.IActorImageCacheService>()).MergeAsync(sourceId, targetId);

        Assert.True(result.Success);
        await using (var db = await factory.CreateDbContextAsync())
        {
            var links = await db.HighlightActors.OrderBy(ha => ha.HighlightId).Select(ha => new { ha.HighlightId, ha.ActorId }).ToListAsync();
            Assert.Equal([new { HighlightId = soloId, ActorId = targetId }, new { HighlightId = sharedId, ActorId = targetId }], links);
        }
    }

    [Fact]
    public async Task MergeAsync_MovesActorTagsOntoTheTarget()
    {
        using var factory = new TestDbContextFactory();
        int sourceId, targetId, sharedMovieId, soloMovieId, sceneId, blondeId, longId;
        await using (var db = await factory.CreateDbContextAsync())
        {
            // The merge re-syncs the cast from MetaActresses, so it must name the target. In the solo movie only
            // the source is cast, so the merge replaces the cast link the tags hang off.
            var shared = new Movie { Code = "MOV-001", MetaActresses = "Target" };
            var solo = new Movie { Code = "MOV-002", MetaActresses = "Target" };
            var source = new Actor { FirstName = "Source" };
            var target = new Actor { FirstName = "Target" };
            var blonde = new Tag { Name = "Blonde", IsActorTag = true };
            var hairLong = new Tag { Name = "Long", IsActorTag = true };
            db.AddRange(shared, solo, source, target, blonde, hairLong);
            await db.SaveChangesAsync();
            (sourceId, targetId, sharedMovieId, soloMovieId, blondeId, longId) = (source.Id, target.Id, shared.Id, solo.Id, blonde.Id, hairLong.Id);
            db.MovieActors.AddRange(
                new MovieActor { MovieId = sharedMovieId, ActorId = sourceId },
                new MovieActor { MovieId = sharedMovieId, ActorId = targetId },
                new MovieActor { MovieId = soloMovieId, ActorId = sourceId });
            var scene = new Scene { MovieId = soloMovieId, StartSeconds = 0 };
            db.Scenes.Add(scene);
            await db.SaveChangesAsync();
            sceneId = scene.Id;
            // In the shared movie both have Blonde (deduplicated) and only the source has Long.
            db.MovieActorTags.AddRange(
                new MovieActorTag { MovieId = sharedMovieId, ActorId = sourceId, TagId = blondeId },
                new MovieActorTag { MovieId = sharedMovieId, ActorId = sourceId, TagId = longId },
                new MovieActorTag { MovieId = sharedMovieId, ActorId = targetId, TagId = blondeId });
            db.SceneActorTags.Add(new SceneActorTag { SceneId = sceneId, MovieId = soloMovieId, ActorId = sourceId, TagId = blondeId });
            await db.SaveChangesAsync();
        }

        var result = await TestServices.ActorMergeService(factory, Substitute.For<Javbuddy.Services.Images.IActorImageCacheService>()).MergeAsync(sourceId, targetId);

        Assert.True(result.Success);
        await using (var db = await factory.CreateDbContextAsync())
        {
            var movieTags = await db.MovieActorTags.OrderBy(t => t.TagId).Select(t => new { t.MovieId, t.ActorId, t.TagId }).ToListAsync();
            Assert.Equal([new { MovieId = sharedMovieId, ActorId = targetId, TagId = blondeId }, new { MovieId = sharedMovieId, ActorId = targetId, TagId = longId }], movieTags);
            var sceneTags = await db.SceneActorTags.Select(t => new { t.SceneId, t.ActorId, t.TagId }).ToListAsync();
            Assert.Equal([new { SceneId = sceneId, ActorId = targetId, TagId = blondeId }], sceneTags);
        }
    }

    [Fact]
    public async Task MergeAsync_PreservesFavorite_WhenSourceOrTargetIsFavorite()
    {
        using var factory = new TestDbContextFactory();
        var source = new Actor { FirstName = "Yua", LastName = "Mikami", IsFavorite = true, FavoritedAt = DateTime.UtcNow };
        var target = new Actor { FirstName = "Yuua", LastName = "Mikami", IsFavorite = false };
        await factory.AddRangeAsync(source, target);
        var sourceId = source.Id;
        var targetId = target.Id;

        var service = TestServices.ActorMergeService(factory);
        var result = await service.MergeAsync(sourceId, targetId);

        Assert.True(result.Success);

        await using (var db = await factory.CreateDbContextAsync())
        {
            var targetInDb = await db.Actors.FindAsync(targetId);
            Assert.NotNull(targetInDb);
            Assert.True(targetInDb.IsFavorite);
            Assert.NotNull(targetInDb.FavoritedAt);
        }
    }

    [Fact]
    public async Task GetActorCardsAsync_ProjectsCreatedAtAndSearchMetadata()
    {
        using var factory = new TestDbContextFactory();
        var created = new DateTime(2025, 5, 10, 12, 0, 0, DateTimeKind.Utc);
        var actor = new Actor
        {
            FirstName = "Yua",
            LastName = "Mikami",
            CreatedAt = created,
            JapaneseNameKanji = "三上悠亜",
            JapaneseNameKana = "みかみゆあ"
        };
        actor.Aliases.Add(new ActorAlias { Name = "Momona Kito" });
        await factory.AddAsync(actor);
        var actorId = actor.Id;

        var service = TestServices.ActorService(factory);
        var cards = await service.GetActorCardsAsync();

        var card = cards.Single(c => c.Id == actorId);
        Assert.Equal(created, card.CreatedAt);
        Assert.Equal("三上悠亜", card.JapaneseNameKanji);
        Assert.Equal("みかみゆあ", card.JapaneseNameKana);
        Assert.NotNull(card.Aliases);
        Assert.Contains("Momona Kito", card.Aliases);
    }

    [Fact]
    public async Task CreateAsync_TrimsNamesAndPersistsActor()
    {
        using var factory = new TestDbContextFactory();
        var service = TestServices.ActorService(factory);

        var result = await service.CreateAsync("  Yua ", " Mikami  ");

        Assert.True(result.Success);
        Assert.Equal("Mikami Yua", result.Actor!.DisplayName);
        await using var db = await factory.CreateDbContextAsync();
        var stored = await db.Actors.SingleAsync();
        Assert.Equal("Yua", stored.FirstName);
        Assert.Equal("Mikami", stored.LastName);
    }

    [Fact]
    public async Task CreateAsync_BlankLastName_StoresNull()
    {
        using var factory = new TestDbContextFactory();
        var service = TestServices.ActorService(factory);

        await service.CreateAsync("Remu", "  ");

        await using var db = await factory.CreateDbContextAsync();
        Assert.Null((await db.Actors.SingleAsync()).LastName);
    }

    [Fact]
    public async Task CreateAsync_ReturnsFail_WhenNameExistsCaseInsensitively()
    {
        using var factory = new TestDbContextFactory();
        var service = TestServices.ActorService(factory);
        await service.CreateAsync("Yua", "Mikami");

        var result = await service.CreateAsync("YUA", "Mikami");

        Assert.False(result.Success);
        Assert.Contains("already exists", result.ErrorMessage);
        await using var db = await factory.CreateDbContextAsync();
        Assert.Equal(1, await db.Actors.CountAsync());
    }

    [Fact]
    public async Task CreateAsync_ReturnsFail_WhenFirstNameBlank()
    {
        using var factory = new TestDbContextFactory();
        var service = TestServices.ActorService(factory);

        var result = await service.CreateAsync("  ", "Mikami");

        Assert.False(result.Success);
    }

    [Theory]
    [InlineData("Sora, Mina", null)]
    [InlineData("Sora", "Aoi，Mina")]
    [InlineData("葵、空", null)]
    [InlineData("Sora; Mina", null)]
    [InlineData("Sora", "Aoi；Mina")]
    public async Task CreateAsync_RefusesACommaOrASemicolon(string firstName, string? lastName)
    {
        using var factory = new TestDbContextFactory();

        var result = await TestServices.ActorService(factory).CreateAsync(firstName, lastName);

        Assert.False(result.Success);
        Assert.Null(result.DuplicateOfId);
        Assert.Contains("can't contain a comma or a semicolon", result.ErrorMessage);
        await using var db = await factory.CreateDbContextAsync();
        Assert.Equal(0, await db.Actors.CountAsync());
    }

    [Theory]
    [InlineData("Sora, Mina", "Aoi")]
    [InlineData("Sora", "Aoi；Mina")]
    public async Task UpdateAsync_RefusesRenamingToACommaOrASemicolon(string firstName, string lastName)
    {
        using var factory = new TestDbContextFactory();
        var actor = new Actor { FirstName = "Sora", LastName = "Aoi" };
        await factory.AddAsync(actor);
        var service = TestServices.ActorService(factory);
        var model = ActorUpdateModel.From((await service.GetByIdAsync(actor.Id))!);
        (model.FirstName, model.LastName) = (firstName, lastName);

        var result = await service.UpdateAsync(model);

        Assert.False(result.Success);
        Assert.Contains("can't contain a comma or a semicolon", result.ErrorMessage);
        Assert.Equal("Aoi Sora", (await service.GetByIdAsync(actor.Id))!.DisplayName);
    }

    [Fact]
    public async Task UpdateAsync_StillEditsAnActorWhoAlreadyHasAComma()
    {
        using var factory = new TestDbContextFactory();
        var actor = new Actor { FirstName = "Sora; Mina", LastName = "Aoi, Rin" };
        await factory.AddAsync(actor);
        var service = TestServices.ActorService(factory);
        var model = ActorUpdateModel.From((await service.GetByIdAsync(actor.Id))!);

        model.HeightCm = 160;
        Assert.True((await service.UpdateAsync(model)).Success);

        // Only the part that changes is checked, so the name can also be corrected one part at a time.
        model.FirstName = "Sora";
        Assert.True((await service.UpdateAsync(model)).Success);
        var saved = (await service.GetByIdAsync(actor.Id))!;
        Assert.Equal(("Aoi, Rin Sora", 160), (saved.DisplayName, saved.HeightCm));

        model.LastName = "Aoi, Mei";
        Assert.False((await service.UpdateAsync(model)).Success);
        model.LastName = "Aoi";
        Assert.True((await service.UpdateAsync(model)).Success);
    }

    [Fact]
    public async Task AddAliasAsync_ReturnsFail_WhenAliasIsEmptyOrWhitespace()
    {
        using var factory = new TestDbContextFactory();
        var service = TestServices.ActorService(factory);

        var emptyResult = await service.AddAliasAsync(1, "");
        Assert.False(emptyResult.Success);
        Assert.Contains("empty", emptyResult.ErrorMessage);

        var wsResult = await service.AddAliasAsync(1, "   ");
        Assert.False(wsResult.Success);
        Assert.Contains("empty", wsResult.ErrorMessage);
    }

    // In one test, so that no control character ends up in a test's name.
    [Fact]
    public async Task AddAliasAsync_RefusesSeparatorsLineBreaksAndControlCharacters()
    {
        using var factory = new TestDbContextFactory();
        var actor = await factory.AddAsync(new Actor { FirstName = "Sora", LastName = "Aoi" });
        var service = TestServices.ActorService(factory);
        (string Alias, string Reason)[] cases =
        [
            ("Rin, Mei", "can't contain a comma or a semicolon"),
            ("Rin，Mei", "can't contain a comma or a semicolon"),
            ("葵、空", "can't contain a comma or a semicolon"),
            ("Rin; Mei", "can't contain a comma or a semicolon"),
            ("Rin；Mei", "can't contain a comma or a semicolon"),
            ("Rin\nMei", "An alias can't contain a line break."),
            ("Rin,\u2028Mei", "An alias can't contain a line break."),
            ("Rin\u0007Mei", "An alias can't contain a control character (U+0007)."),
        ];

        foreach (var (alias, reason) in cases)
        {
            var result = await service.AddAliasAsync(actor.Id, alias);

            Assert.False(result.Success);
            Assert.Null(result.DuplicateOfId);
            Assert.Contains(reason, result.ErrorMessage);
        }
        Assert.Empty((await service.GetByIdAsync(actor.Id))!.Aliases);
    }

    [Theory]
    [InlineData(200, true)]
    [InlineData(201, false)]
    public async Task AddAliasAsync_TakesUpTo200Characters(int length, bool taken)
    {
        using var factory = new TestDbContextFactory();
        var actor = await factory.AddAsync(new Actor { FirstName = "Sora", LastName = "Aoi" });

        var result = await TestServices.ActorService(factory).AddAliasAsync(actor.Id, $" {new string('x', length)} ");

        Assert.Equal(taken, result.Success);
    }

    /// <summary>Metadata can bring in such an alias, and a rename or a merge keep an old name as one.</summary>
    [Fact]
    public async Task AnActorWithACommaInAnAlias_CanBeEditedRenamedAndMerged_AndTheAliasRemoved()
    {
        using var factory = new TestDbContextFactory();
        var actor = new Actor { FirstName = "Sora; Mina", LastName = "Aoi", Aliases = { new ActorAlias { Name = "Rin, Mei" } } };
        var target = new Actor { FirstName = "Yui", LastName = "Hatano" };
        await factory.AddRangeAsync(actor, target);
        var service = TestServices.ActorService(factory);
        async Task<List<string>> AliasesAsync(int id) => [.. (await service.GetByIdAsync(id))!.Aliases.Select(a => a.Name).Order(StringComparer.Ordinal)];

        var model = ActorUpdateModel.From((await service.GetByIdAsync(actor.Id))!);
        (model.HeightCm, model.FirstName) = (160, "Sora");
        Assert.True((await service.UpdateAsync(model)).Success);
        Assert.Equal(["Aoi Sora; Mina", "Rin, Mei", "Sora; Mina Aoi"], await AliasesAsync(actor.Id));

        Assert.True((await TestServices.ActorMergeService(factory).MergeAsync(actor.Id, target.Id)).Success);
        Assert.Contains("Rin, Mei", await AliasesAsync(target.Id));

        var alias = (await service.GetByIdAsync(target.Id))!.Aliases.Single(a => a.Name == "Rin, Mei");
        Assert.True((await service.RemoveAliasAsync(target.Id, alias.Id)).Success);
        Assert.DoesNotContain("Rin, Mei", await AliasesAsync(target.Id));
    }

    [Fact]
    public async Task AddAliasAsync_ReturnsFail_WhenActorNotFound()
    {
        using var factory = new TestDbContextFactory();
        var service = TestServices.ActorService(factory);

        var result = await service.AddAliasAsync(999, "Some Alias");
        Assert.False(result.Success);
        Assert.Equal("Actor not found.", result.ErrorMessage);
    }

    [Fact]
    public async Task AddAliasAsync_ReturnsFail_WhenActorAlreadyHasAlias()
    {
        using var factory = new TestDbContextFactory();
        var actor = new Actor { FirstName = "Yua", LastName = "Mikami" };
        actor.Aliases.Add(new ActorAlias { Name = "Momona Kito" });
        await factory.AddAsync(actor);
        var actorId = actor.Id;

        var service = TestServices.ActorService(factory);
        var result = await service.AddAliasAsync(actorId, "momona kito");

        Assert.False(result.Success);
        Assert.Contains("already has alias", result.ErrorMessage);
    }

    [Fact]
    public async Task AddAliasAsync_ReturnsFail_WhenAliasMatchesActorsOwnNameOrVariations()
    {
        using var factory = new TestDbContextFactory();
        var actor = new Actor
        {
            FirstName = "Yua",
            LastName = "Mikami",
            JapaneseNameKanji = "三上悠亜",
            JapaneseNameKana = "みかみ ゆあ",
            R18DevName = "Yua Mikami"
        };
        await factory.AddAsync(actor);
        var actorId = actor.Id;

        var service = TestServices.ActorService(factory);

        // DisplayName
        var r1 = await service.AddAliasAsync(actorId, "Yua Mikami");
        Assert.False(r1.Success);
        Assert.Contains("matches the actor's current name", r1.ErrorMessage);

        // Kanji (compact variation without matching spaces)
        var r2 = await service.AddAliasAsync(actorId, "三上 悠亜");
        Assert.False(r2.Success);
        Assert.Contains("matches the actor's current Japanese kanji", r2.ErrorMessage);

        // Kana (compact variation without matching spaces)
        var r3 = await service.AddAliasAsync(actorId, "みかみゆあ");
        Assert.False(r3.Success);
        Assert.Contains("matches the actor's current Japanese kana", r3.ErrorMessage);
    }

    [Fact]
    public async Task AddAliasAsync_ReturnsFail_WhenAliasCollidesWithAnotherActorsPrimaryName()
    {
        using var factory = new TestDbContextFactory();
        var a1 = new Actor { FirstName = "Yua", LastName = "Mikami" };
        var a2 = new Actor { FirstName = "Eimi", LastName = "Fukada" };
        await factory.AddRangeAsync(a1, a2);
        var a1Id = a1.Id;
        var a2Id = a2.Id;
        var expectedName = a2.DisplayName;

        var service = TestServices.ActorService(factory);
        var result = await service.AddAliasAsync(a1Id, "Eimi Fukada");

        Assert.False(result.Success);
        Assert.Equal(a2Id, result.DuplicateOfId);
        Assert.Contains($"already the primary name of actor \"{expectedName}\"", result.ErrorMessage);
        Assert.Contains("Merge", result.ErrorMessage);
    }

    [Fact]
    public async Task AddAliasAsync_ReturnsFail_WhenAliasCollidesWithAnotherActorsAlias()
    {
        using var factory = new TestDbContextFactory();
        var a1 = new Actor { FirstName = "Yua", LastName = "Mikami" };
        var a2 = new Actor { FirstName = "Eimi", LastName = "Fukada" };
        a2.Aliases.Add(new ActorAlias { Name = "Alternate Name" });
        await factory.AddRangeAsync(a1, a2);
        var a1Id = a1.Id;
        var a2Id = a2.Id;
        var expectedName = a2.DisplayName;

        var service = TestServices.ActorService(factory);
        var result = await service.AddAliasAsync(a1Id, "Alternate Name");

        Assert.False(result.Success);
        Assert.Equal(a2Id, result.DuplicateOfId);
        Assert.Contains($"already assigned to actor \"{expectedName}\"", result.ErrorMessage);
        Assert.Contains("Merge", result.ErrorMessage);
    }

    [Fact]
    public async Task AddAliasAsync_Succeeds_AndSynchronizesMovieAssociations()
    {
        using var factory = new TestDbContextFactory();
        var actor = new Actor { FirstName = "Yua", LastName = "Mikami" };
        var movie = new Movie { Code = "SSNI-001", MetaActresses = "Momona Kito" };
        await factory.AddRangeAsync(actor, movie);
        var actorId = actor.Id;
        var movieId = movie.Id;

        var service = TestServices.ActorService(factory);
        var result = await service.AddAliasAsync(actorId, "Momona Kito");

        Assert.True(result.Success);
        Assert.NotNull(result.Actor);
        Assert.Contains(result.Actor.Aliases, a => a.Name == "Momona Kito");

        // Verify movie association was created because of the alias
        await using (var db = await factory.CreateDbContextAsync())
        {
            var link = await db.MovieActors.FirstOrDefaultAsync(ma => ma.MovieId == movieId && ma.ActorId == actorId);
            Assert.NotNull(link);

            var alias = await db.ActorAliases.FirstOrDefaultAsync(a => a.ActorId == actorId && a.Name == "Momona Kito");
            Assert.NotNull(alias);
        }
    }

    [Theory]
    [InlineData(0, "Hatano Yui", "Mikami Yua", null)]
    [InlineData(1, "Momona Kito", "Hatano Yui")]
    [InlineData(2, "Momona Kito", "Hatano Yui, momona kito", "Hatano Yui")]
    // Credited under several of the actor's names: one movie when it's new, none when it was linked already.
    [InlineData(1, "Momona Kito, MOMONA KITO, Hatano Yui")]
    [InlineData(0, "Mikami Yua, Momona Kito")]
    [InlineData(1, "Mikami Yua, Momona Kito", "Momona Kito", "Mikami Yua")]
    public async Task AddAliasAsync_CountsTheMoviesThatWerentLinkedBefore(int linkedMovies, params string?[] casts)
    {
        using var factory = new TestDbContextFactory();
        var actor = await factory.AddAsync(new Actor { FirstName = "Yua", LastName = "Mikami" });
        await factory.AddRangeAsync([.. casts.Select((cast, i) => new Movie { Code = $"ABC-{i + 1:000}", MetaActresses = cast })]);
        await using (var db = await factory.CreateDbContextAsync())
        {
            await MovieActorAssociation.SynchronizeAllAsync(db);
        }

        var result = await TestServices.ActorService(factory).AddAliasAsync(actor.Id, "Momona Kito");

        Assert.True(result.Success, result.ErrorMessage);
        Assert.Equal(linkedMovies, result.LinkedMovies);
    }

    [Theory]
    [InlineData("edited", 2)]
    [InlineData("linked", 2)]
    [InlineData("recast", 1)]
    [InlineData("deleted", 1)]
    public async Task AddAliasAsync_AMovieChangedElsewhereMeanwhile_IsCountedOnceAndOnlyWhenLinked(string change, int linkedMovies)
    {
        var race = new BeforeNextSave();
        using var factory = new TestDbContextFactory(race);
        var actor = await factory.AddAsync(new Actor { FirstName = "Yua", LastName = "Mikami" });
        var movie = await factory.AddAsync(new Movie { Code = "ABC-001", MetaActresses = "Momona Kito" });
        await factory.AddAsync(new Movie { Code = "ABC-002", MetaActresses = "Momona Kito" });
        race.Do(async () =>
        {
            await using var other = await factory.CreateDbContextAsync();
            var changed = await other.Movies.SingleAsync(m => m.Id == movie.Id);
            switch (change)
            {
                case "edited": changed.MetaTitle = "Title"; break;
                case "linked": other.MovieActors.Add(new MovieActor { MovieId = movie.Id, ActorId = actor.Id }); break;
                case "recast": changed.MetaActresses = "Hatano Yui"; break;
                case "deleted": other.Movies.Remove(changed); break;
            }
            await other.SaveChangesAsync();
        }, db => db.ChangeTracker.Entries<MovieActor>().Any(link => link.State == EntityState.Added));

        var result = await TestServices.ActorService(factory).AddAliasAsync(actor.Id, "Momona Kito");

        Assert.True(result.Success, result.ErrorMessage);
        Assert.True(race.Ran);
        Assert.Equal(linkedMovies, result.LinkedMovies);
        await using var verify = await factory.CreateDbContextAsync();
        Assert.Equal(linkedMovies, await verify.MovieActors.CountAsync(link => link.ActorId == actor.Id));
    }

    [Fact]
    public async Task RemoveAliasAsync_KeepsTheMoviesThatAddingTheAliasLinked()
    {
        using var factory = new TestDbContextFactory();
        var actor = await factory.AddAsync(new Actor { FirstName = "Yua", LastName = "Mikami" });
        await factory.AddRangeAsync(
            new Movie { Code = "ABC-001", MetaActresses = "Momona Kito" },
            new Movie { Code = "ABC-002", MetaActresses = "Hatano Yui, Momona Kito" });
        var service = TestServices.ActorService(factory);
        var added = await service.AddAliasAsync(actor.Id, "Momona Kito");

        var removed = await service.RemoveAliasAsync(actor.Id, Assert.Single(added.Actor!.Aliases).Id);

        Assert.True(removed.Success, removed.ErrorMessage);
        Assert.Null(removed.LinkedMovies);
        await using var verify = await factory.CreateDbContextAsync();
        Assert.False(await verify.ActorAliases.AnyAsync());
        Assert.Equal(2, await verify.MovieActors.CountAsync(link => link.ActorId == actor.Id));
        Assert.Equal(["Mikami Yua", "Hatano Yui, Mikami Yua"], await verify.Movies.OrderBy(m => m.Code).Select(m => m.MetaActresses).ToListAsync());
    }

    [Fact]
    public async Task RemoveAliasAsync_ReturnsFail_WhenAliasNotFound()
    {
        using var factory = new TestDbContextFactory();
        var actorId = (await factory.AddAsync(new Actor { FirstName = "Yua", LastName = "Mikami" })).Id;

        var service = TestServices.ActorService(factory);
        var result = await service.RemoveAliasAsync(actorId, 999);

        Assert.False(result.Success);
        Assert.Equal("Alias not found.", result.ErrorMessage);
    }

    [Fact]
    public async Task RemoveAliasAsync_Succeeds_AndSynchronizesMovieAssociations()
    {
        using var factory = new TestDbContextFactory();
        int actorId;
        int aliasId;
        int movieId;
        await using (var db = await factory.CreateDbContextAsync())
        {
            var actor = new Actor { FirstName = "Yua", LastName = "Mikami" };
            var alias = new ActorAlias { Name = "Momona Kito" };
            actor.Aliases.Add(alias);
            var movie = new Movie { Code = "SSNI-001", MetaActresses = "Momona Kito" };
            db.Actors.Add(actor);
            db.Movies.Add(movie);
            await db.SaveChangesAsync();
            actorId = actor.Id;
            aliasId = alias.Id;
            movieId = movie.Id;

            // Link movie to actor via alias. Seeded directly: a sync would also rewrite the cast to
            // the main name, after which removing the alias no longer unlinks it (by design).
            db.MovieActors.Add(new MovieActor { MovieId = movie.Id, ActorId = actor.Id });
            await db.SaveChangesAsync();
        }

        // Verify initially linked
        await using (var db = await factory.CreateDbContextAsync())
        {
            Assert.True(await db.MovieActors.AnyAsync(ma => ma.MovieId == movieId && ma.ActorId == actorId));
        }

        var service = TestServices.ActorService(factory);
        var result = await service.RemoveAliasAsync(actorId, aliasId);

        Assert.True(result.Success);

        // Verify alias was removed and movie unlinked because it only matched Momona Kito
        await using (var db = await factory.CreateDbContextAsync())
        {
            var alias = await db.ActorAliases.FirstOrDefaultAsync(a => a.Id == aliasId);
            Assert.Null(alias);

            var link = await db.MovieActors.FirstOrDefaultAsync(ma => ma.MovieId == movieId && ma.ActorId == actorId);
            Assert.Null(link);
        }
    }

    [Fact]
    public async Task RemoveAliasAsync_KeepsAMovieWhoseCastWasAlreadyNormalizedToTheMainName()
    {
        using var factory = new TestDbContextFactory();
        int actorId, aliasId, movieId;
        await using (var db = await factory.CreateDbContextAsync())
        {
            var actor = new Actor { FirstName = "Yua", LastName = "Mikami" };
            var alias = new ActorAlias { Name = "Momona Kito" };
            actor.Aliases.Add(alias);
            var movie = new Movie { Code = "SSNI-001", MetaActresses = "Momona Kito" };
            db.AddRange(actor, movie);
            await db.SaveChangesAsync();
            await MovieActorAssociation.SynchronizeAllAsync(db);
            await db.SaveChangesAsync();
            (actorId, aliasId, movieId) = (actor.Id, alias.Id, movie.Id);
        }

        var result = await TestServices.ActorService(factory).RemoveAliasAsync(actorId, aliasId);

        // The sync already rewrote the alias credit to the main name, so the movie stays linked.
        Assert.True(result.Success);
        await using var verify = await factory.CreateDbContextAsync();
        Assert.Equal("Mikami Yua", (await verify.Movies.SingleAsync(m => m.Id == movieId)).MetaActresses);
        Assert.True(await verify.MovieActors.AnyAsync(ma => ma.MovieId == movieId && ma.ActorId == actorId));
    }

    [Fact]
    public async Task GetPortraitInfoAsync_NoImages_ReturnsAllFalse()
    {
        using var factory = new TestDbContextFactory();
        var service = TestServices.ActorService(factory);

        var info = await service.GetPortraitInfoAsync(999);
        Assert.False(info.HasImage);
        Assert.False(info.HasCroppedImage);
        Assert.False(info.HasSourceImage);
    }

    [Fact]
    public async Task GetPortraitInfoAsync_UncroppedImage_ReturnsHasImageTrueAndCroppedFalse()
    {
        using var factory = new TestDbContextFactory();
        int actorId;
        await using (var db = await factory.CreateDbContextAsync())
        {
            var actor = new Actor { FirstName = "Yua", LastName = "Mikami" };
            db.Actors.Add(actor);
            await db.SaveChangesAsync();
            actorId = actor.Id;

            db.ActorImages.Add(new ActorImage
            {
                ActorId = actorId,
                Variant = "full",
                SourceMovieCode = "custom",
                StorageId = Guid.NewGuid(),
                CropWidth = null
            });
            await db.SaveChangesAsync();
        }

        var service = TestServices.ActorService(factory);
        var info = await service.GetPortraitInfoAsync(actorId);

        Assert.True(info.HasImage);
        Assert.False(info.HasCroppedImage);
        Assert.False(info.HasSourceImage);
    }

    [Fact]
    public async Task GetPortraitInfoAsync_CroppedImage_WithSourceFile_ReturnsAllTrue()
    {
        using var factory = new TestDbContextFactory();
        var sourceStorageId = Guid.NewGuid();
        var tempFile = Path.GetTempFileName();
        try
        {
            int actorId;
            await using (var db = await factory.CreateDbContextAsync())
            {
                var actor = new Actor { FirstName = "Yua", LastName = "Mikami" };
                db.Actors.Add(actor);
                await db.SaveChangesAsync();
                actorId = actor.Id;

                db.ActorImages.Add(new ActorImage
                {
                    ActorId = actorId,
                    Variant = "full",
                    SourceMovieCode = "custom",
                    StorageId = Guid.NewGuid(),
                    SourceStorageId = sourceStorageId,
                    SourceExtension = ".jpg",
                    CropWidth = 0.5
                });
                await db.SaveChangesAsync();
            }

            var dataStore = Substitute.For<Javbuddy.Services.Images.IActorImageDataStore>();
            dataStore.ExistsAsync(sourceStorageId, ".jpg", Arg.Any<CancellationToken>()).Returns(true);

            var service = TestServices.ActorService(factory, dataStore: dataStore);
            var info = await service.GetPortraitInfoAsync(actorId);

            Assert.True(info.HasImage);
            Assert.True(info.HasCroppedImage);
            Assert.True(info.HasSourceImage);
        }
        finally
        {
            if (File.Exists(tempFile)) File.Delete(tempFile);
        }
    }

    [Fact]
    public async Task GetPortraitInfoAsync_ReturnsImageVersion_FromMostRecentlyUpdatedImage()
    {
        using var factory = new TestDbContextFactory();
        int actorId;
        var olderUpdatedAt = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        var newerUpdatedAt = new DateTime(2026, 2, 1, 0, 0, 0, DateTimeKind.Utc);
        await using (var db = await factory.CreateDbContextAsync())
        {
            var actor = new Actor { FirstName = "Yua", LastName = "Mikami" };
            db.Actors.Add(actor);
            await db.SaveChangesAsync();
            actorId = actor.Id;

            db.ActorImages.Add(new ActorImage
            {
                ActorId = actorId,
                Variant = "thumb",
                SourceMovieCode = "custom",
                StorageId = Guid.NewGuid(),
                UpdatedAt = olderUpdatedAt
            });
            db.ActorImages.Add(new ActorImage
            {
                ActorId = actorId,
                Variant = "full",
                SourceMovieCode = "custom",
                StorageId = Guid.NewGuid(),
                UpdatedAt = newerUpdatedAt
            });
            await db.SaveChangesAsync();
        }

        var service = TestServices.ActorService(factory);
        var info = await service.GetPortraitInfoAsync(actorId);

        Assert.Equal(newerUpdatedAt.Ticks, info.ImageVersion);
    }

    [Theory]
    [InlineData(null, "DD", false, null)]
    [InlineData(null, "Huge", false, null)]
    [InlineData("DD", "dd", true, "DD")]
    [InlineData("DD", "C", true, "C")]
    [InlineData("DD", null, true, null)]
    [InlineData("C", "", true, null)]
    public async Task UpdateAsync_CupSize_AllowsStandardOrUnchangedStoredValue(
        string? stored, string? submitted, bool success, string? expected)
    {
        using var factory = new TestDbContextFactory();
        var actorId = (await factory.AddAsync(new Actor { FirstName = "Yua", LastName = "Mikami", CupSize = stored })).Id;

        var service = TestServices.ActorService(factory);
        var result = await service.UpdateAsync(new ActorUpdateModel { Id = actorId, FirstName = "Yua", LastName = "Mikami", CupSize = submitted });

        Assert.Equal(success, result.Success);
        await using (var db = await factory.CreateDbContextAsync())
        {
            var saved = await db.Actors.FindAsync(actorId);
            Assert.NotNull(saved);
            Assert.Equal(success ? expected : stored, saved.CupSize);
        }
        if (!success)
        {
            Assert.Equal("Cup size must be one of A-K.", result.ErrorMessage);
        }
    }

    [Fact]
    public async Task UpdateAsync_PersistsPhysicalAttributes_NormalizedCupSize()
    {
        using var factory = new TestDbContextFactory();
        var actorId = (await factory.AddAsync(new Actor { FirstName = "Yua", LastName = "Mikami" })).Id;

        var service = TestServices.ActorService(factory);
        var model = new ActorUpdateModel
        {
            Id = actorId,
            FirstName = "Yua",
            LastName = "Mikami",
            HeightCm = 157,
            CupSize = " c ",
            Bust = 89,
            Waist = 65,
            Hips = 94,
            BirthDate = new DateTime(1993, 8, 16),
            IsRetired = true
        };

        var result = await service.UpdateAsync(model);

        Assert.True(result.Success);
        Assert.NotNull(result.Actor);
        Assert.Equal(157, result.Actor.HeightCm);
        Assert.Equal("C", result.Actor.CupSize);
        Assert.Equal(89, result.Actor.Bust);
        Assert.Equal(65, result.Actor.Waist);
        Assert.Equal(94, result.Actor.Hips);
        Assert.Equal(new DateTime(1993, 8, 16), result.Actor.BirthDate);
        Assert.True(result.Actor.IsRetired);

        // Verify from fresh DB context
        await using (var db = await factory.CreateDbContextAsync())
        {
            var saved = await db.Actors.FindAsync(actorId);
            Assert.NotNull(saved);
            Assert.Equal(157, saved.HeightCm);
            Assert.Equal("C", saved.CupSize);
            Assert.Equal(89, saved.Bust);
            Assert.Equal(65, saved.Waist);
            Assert.Equal(94, saved.Hips);
            Assert.Equal(new DateTime(1993, 8, 16), saved.BirthDate);
            Assert.True(saved.IsRetired);
            Assert.Equal("157 cm", saved.FormattedHeight);
            Assert.Equal("89-65-94", saved.FormattedMeasurements);
        }
    }

    [Fact]
    public async Task MergeAsync_DoesNotCopyNonStandardCupSize()
    {
        using var factory = new TestDbContextFactory();
        var source = new Actor { FirstName = "Source", LastName = "Actor", HeightCm = 160, CupSize = "L" };
        var seededTarget = new Actor { FirstName = "Target", LastName = "Actor" };
        await factory.AddRangeAsync(source, seededTarget);
        var sourceId = source.Id;
        var targetId = seededTarget.Id;

        var service = TestServices.ActorMergeService(factory);
        var result = await service.MergeAsync(sourceId, targetId);

        Assert.True(result.Success);
        await using (var db = await factory.CreateDbContextAsync())
        {
            var target = await db.Actors.FindAsync(targetId);
            Assert.NotNull(target);
            Assert.Null(target.CupSize);
            Assert.Equal(160, target.HeightCm);
        }
    }

    [Fact]
    public async Task MergeAsync_ConsolidatesPhysicalAttributes_WhenTargetMissing()
    {
        using var factory = new TestDbContextFactory();
        var source = new Actor
        {
            FirstName = "Source",
            LastName = "Actor",
            HeightCm = 160,
            CupSize = "d",
            Bust = 90,
            Waist = 60,
            Hips = 88,
            BirthDate = new DateTime(1995, 5, 20),
            IsRetired = true
        };
        var seededTarget = new Actor
        {
            FirstName = "Target",
            LastName = "Actor",
            HeightCm = null,
            CupSize = null,
            Bust = null,
            Waist = null,
            Hips = null,
            BirthDate = null,
            IsRetired = false
        };
        await factory.AddRangeAsync(source, seededTarget);
        var sourceId = source.Id;
        var targetId = seededTarget.Id;

        var service = TestServices.ActorMergeService(factory);
        var result = await service.MergeAsync(sourceId, targetId);

        Assert.True(result.Success);
        await using (var db = await factory.CreateDbContextAsync())
        {
            var target = await db.Actors.FindAsync(targetId);
            Assert.NotNull(target);
            Assert.Equal(160, target.HeightCm);
            Assert.Equal("D", target.CupSize);
            Assert.Equal(90, target.Bust);
            Assert.Equal(60, target.Waist);
            Assert.Equal(88, target.Hips);
            Assert.Equal(new DateTime(1995, 5, 20), target.BirthDate);
            Assert.True(target.IsRetired);
        }
    }

    [Fact]
    public async Task GetActorCardsAsync_IncludesCupSize()
    {
        using var factory = new TestDbContextFactory();
        await factory.AddRangeAsync(
            new Actor { FirstName = "Yua", LastName = "Mikami", CupSize = "F", BirthDate = new DateTime(1993, 8, 16), IsRetired = true, HeightCm = 158 },
            new Actor { FirstName = "Remu", LastName = null, CupSize = null, BirthDate = null, IsRetired = false, HeightCm = null });

        var service = TestServices.ActorService(factory);
        var cards = await service.GetActorCardsAsync();

        Assert.Equal(2, cards.Count);
        var yua = cards.FirstOrDefault(c => c.DisplayName == "Mikami Yua");
        Assert.NotNull(yua);
        Assert.Equal("F", yua.CupSize);
        Assert.Equal(new DateTime(1993, 8, 16), yua.BirthDate);
        Assert.True(yua.IsRetired);
        Assert.Equal(158, yua.HeightCm);

        var remu = cards.FirstOrDefault(c => c.DisplayName == "Remu");
        Assert.NotNull(remu);
        Assert.Null(remu.CupSize);
        Assert.Null(remu.BirthDate);
        Assert.False(remu.IsRetired);
        Assert.Null(remu.HeightCm);
    }

    [Fact]
    public async Task UpdateAsync_RejectsBirthDateMakingActorUnder18_AndKeepsExistingBirthDate()
    {
        using var factory = new TestDbContextFactory();
        var actorId = (await factory.AddAsync(new Actor { FirstName = "Yua", LastName = "Mikami", BirthDate = new DateTime(1993, 8, 16) })).Id;

        var service = TestServices.ActorService(factory);
        var result = await service.UpdateAsync(new ActorUpdateModel
        {
            Id = actorId,
            FirstName = "Yua",
            LastName = "Mikami",
            BirthDate = DateTime.UtcNow.Date.AddYears(-17)
        });

        Assert.False(result.Success);
        Assert.Equal("Birthdate must make the actor at least 18 years old.", result.ErrorMessage);

        await using var verifyDb = await factory.CreateDbContextAsync();
        var saved = await verifyDb.Actors.SingleAsync(a => a.Id == actorId);
        Assert.Equal(new DateTime(1993, 8, 16), saved.BirthDate);
    }

    [Fact]
    public async Task UpdateAsync_AllowsClearingBirthDate()
    {
        using var factory = new TestDbContextFactory();
        var actorId = (await factory.AddAsync(new Actor { FirstName = "Yua", LastName = "Mikami", BirthDate = new DateTime(1993, 8, 16) })).Id;

        var service = TestServices.ActorService(factory);
        var result = await service.UpdateAsync(new ActorUpdateModel { Id = actorId, FirstName = "Yua", LastName = "Mikami", BirthDate = null });

        Assert.True(result.Success);
        await using var verifyDb = await factory.CreateDbContextAsync();
        Assert.Null((await verifyDb.Actors.SingleAsync(a => a.Id == actorId)).BirthDate);
    }

    [Fact]
    public async Task SetFavoriteAsync_SetsAndClears_AndFavoritingAFavoriteKeepsWhenItWasFavorited()
    {
        using var factory = new TestDbContextFactory();
        var favoritedAt = new DateTime(2024, 5, 1, 0, 0, 0, DateTimeKind.Utc);
        var seededFavorite = new Actor { FirstName = "Fav", IsFavorite = true, FavoritedAt = favoritedAt };
        var seededPlain = new Actor { FirstName = "Plain" };
        await factory.AddRangeAsync(seededFavorite, seededPlain);
        var (favoriteId, plainId) = (seededFavorite.Id, seededPlain.Id);
        var service = TestServices.ActorService(factory);

        Assert.True((await service.SetFavoriteAsync(favoriteId, true)).Success);
        Assert.True((await service.SetFavoriteAsync(plainId, true)).Success);
        Assert.True((await service.SetFavoriteAsync(plainId, true)).Success);

        await using (var db = await factory.CreateDbContextAsync())
        {
            var favorite = await db.Actors.SingleAsync(a => a.Id == favoriteId);
            Assert.True(favorite.IsFavorite);
            Assert.Equal(favoritedAt, favorite.FavoritedAt);
            var plain = await db.Actors.SingleAsync(a => a.Id == plainId);
            Assert.True(plain.IsFavorite);
            Assert.NotNull(plain.FavoritedAt);
        }

        Assert.True((await service.SetFavoriteAsync(favoriteId, false)).Success);
        Assert.True((await service.SetFavoriteAsync(favoriteId, false)).Success);
        await using (var db = await factory.CreateDbContextAsync())
        {
            var unfavorited = await db.Actors.SingleAsync(a => a.Id == favoriteId);
            Assert.False(unfavorited.IsFavorite);
            Assert.Null(unfavorited.FavoritedAt);
        }
    }

    [Fact]
    public async Task SetFavoriteAsync_FailsForAnUnknownActor_AndRefusesToFavoriteAPlaceholder()
    {
        using var factory = new TestDbContextFactory();
        int placeholderId;
        await using (var db = await factory.CreateDbContextAsync())
        {
            var movie = new Movie { Code = "PLH-001" };
            db.Movies.Add(movie);
            await db.SaveChangesAsync();
            var placeholder = new Actor { FirstName = "Unidentified 1", LastName = "PLH-001", PlaceholderMovieId = movie.Id };
            db.Actors.Add(placeholder);
            await db.SaveChangesAsync();
            placeholderId = placeholder.Id;
        }
        var service = TestServices.ActorService(factory);

        Assert.False((await service.SetFavoriteAsync(placeholderId + 1000, true)).Success);
        var refused = await service.SetFavoriteAsync(placeholderId, true);
        Assert.False(refused.Success);
        Assert.Contains("unidentified", refused.ErrorMessage, StringComparison.OrdinalIgnoreCase);
        Assert.True((await service.SetFavoriteAsync(placeholderId, false)).Success);

        await using var verify = await factory.CreateDbContextAsync();
        Assert.False((await verify.Actors.SingleAsync(a => a.Id == placeholderId)).IsFavorite);
    }

    [Fact]
    public async Task CreateAsync_AndUpdateAsync_NameTheActorThatAlreadyHasTheName()
    {
        using var factory = new TestDbContextFactory();
        var existing = new Actor { FirstName = "Yua", LastName = "Mikami" };
        var other = new Actor { FirstName = "Remu" };
        await factory.AddRangeAsync(existing, other);
        var (existingId, otherId) = (existing.Id, other.Id);
        var service = TestServices.ActorService(factory);

        var created = await service.CreateAsync("Yua", "Mikami");
        Assert.False(created.Success);
        Assert.Equal(existingId, created.DuplicateOfId);

        var renamed = await service.UpdateAsync(new ActorUpdateModel { Id = otherId, FirstName = "Yua", LastName = "Mikami" });
        Assert.False(renamed.Success);
        Assert.Equal(existingId, renamed.DuplicateOfId);

        var refused = await service.CreateAsync("  ", null);
        Assert.False(refused.Success);
        Assert.Null(refused.DuplicateOfId);
    }

    [Fact]
    public async Task GetByIdAsync_ReadsTheDatedCupSizes_SoSavingItsEditModelKeepsThem()
    {
        using var factory = new TestDbContextFactory();
        var actor = new Actor { FirstName = "Periods" };
        actor.CupSizePeriods.Add(new ActorCupSizePeriod { EffectiveFrom = new DateTime(2020, 1, 1), CupSize = "C" });
        actor.CupSizePeriods.Add(new ActorCupSizePeriod { EffectiveFrom = new DateTime(2022, 1, 1), CupSize = "E" });
        await factory.AddAsync(actor);
        var actorId = actor.Id;
        var service = TestServices.ActorService(factory);

        var read = await service.GetByIdAsync(actorId);
        Assert.NotNull(read);
        var model = ActorUpdateModel.From(read);
        model.HeightCm = 160;
        Assert.True((await service.UpdateAsync(model)).Success);

        await using var verify = await factory.CreateDbContextAsync();
        var saved = await verify.Actors.Include(a => a.CupSizePeriods).SingleAsync(a => a.Id == actorId);
        Assert.Equal(160, saved.HeightCm);
        Assert.Equal(["C", "E"], saved.CupSizePeriods.OrderBy(p => p.EffectiveFrom).Select(p => p.CupSize));
    }

    [Fact]
    public async Task SetR18DevNameAsync_LinksTheMoviesCreditingIt_AndReplacesTheCreditForGood()
    {
        using var factory = new TestDbContextFactory();
        var actor = await factory.AddAsync(new Actor { FirstName = "Hana", LastName = "Example" });
        await factory.AddAsync(new Movie { Code = "ABC-123", MetaActresses = "Hanako Sample, Someone Else" });
        var service = TestServices.ActorService(factory);

        var set = await service.SetR18DevNameAsync(actor.Id, "  Hanako Sample ");

        Assert.True(set.Success);
        Assert.Equal("Hanako Sample", set.Actor!.R18DevName);
        await AssertLinkedUnderTheMainNameAsync();

        Assert.True((await service.SetR18DevNameAsync(actor.Id, "  ")).Success);

        await using (var db = await factory.CreateDbContextAsync())
        {
            Assert.Null((await db.Actors.SingleAsync()).R18DevName);
        }
        await AssertLinkedUnderTheMainNameAsync();

        async Task AssertLinkedUnderTheMainNameAsync()
        {
            await using var db = await factory.CreateDbContextAsync();
            Assert.Equal(actor.Id, (await db.MovieActors.SingleAsync()).ActorId);
            Assert.Equal("Example Hana, Someone Else", (await db.Movies.SingleAsync()).MetaActresses);
        }
    }

    [Fact]
    public async Task PreviewR18DevNameAsync_CountsEveryMovieWhoseCreditWouldBeReplaced_AndSavesNothing()
    {
        using var factory = new TestDbContextFactory();
        var actor = new Actor { FirstName = "Hana", LastName = "Example" };
        await factory.AddRangeAsync(
            new MovieActor { Actor = actor, Movie = new Movie { Code = "ABC-001", MetaActresses = "Example Hana, Costar Wrong" } },
            new Movie { Code = "ABC-002", MetaActresses = "costar wrong" },
            new Movie { Code = "ABC-003", MetaActresses = "Costar Wrongly, Mycostar Wrong" },
            new Movie { Code = "ABC-004", MetaActresses = "Someone Else" });
        var service = TestServices.ActorService(factory);

        Assert.Equal(new R18DevNamePreview(null, 2), await service.PreviewR18DevNameAsync(actor.Id, " Costar Wrong "));
        Assert.Equal(new R18DevNamePreview(null, 0), await service.PreviewR18DevNameAsync(actor.Id, "Nobody Known"));
        Assert.Equal(new R18DevNamePreview(null, 0), await service.PreviewR18DevNameAsync(actor.Id, " "));

        await using var db = await factory.CreateDbContextAsync();
        Assert.Null((await db.Actors.SingleAsync()).R18DevName);
        Assert.Equal(1, await db.MovieActors.CountAsync());
    }

    [Fact]
    public async Task UpdateAsync_RefusesAnR18DevNameAnotherActorHas_OnlyWhenItChanges()
    {
        using var factory = new TestDbContextFactory();
        var other = await factory.AddAsync(new Actor { FirstName = "Mei", LastName = "Other", R18DevName = "Shared Name" });
        // Older data can have both.
        var actor = await factory.AddAsync(new Actor { FirstName = "Hana", LastName = "Example", R18DevName = "Shared Name" });
        var service = TestServices.ActorService(factory);
        var model = ActorUpdateModel.From(actor);

        model.HeightCm = 160;
        Assert.True((await service.UpdateAsync(model)).Success);

        model.R18DevName = "Mei Other";
        var refused = await service.UpdateAsync(model);

        Assert.False(refused.Success);
        Assert.Equal(other.Id, refused.DuplicateOfId);
        await using var db = await factory.CreateDbContextAsync();
        Assert.Equal("Shared Name", (await db.Actors.SingleAsync(a => a.Id == actor.Id)).R18DevName);
    }

    [Theory]
    [InlineData("mei other")]
    [InlineData("Meichan")]
    public async Task SetR18DevNameAsync_RefusesANameAnotherActorHas(string name)
    {
        using var factory = new TestDbContextFactory();
        var actor = await factory.AddAsync(new Actor { FirstName = "Hana", LastName = "Example" });
        var other = await factory.AddAsync(new Actor { FirstName = "Mei", LastName = "Other", Aliases = { new ActorAlias { Name = "Meichan" } } });

        var result = await TestServices.ActorService(factory).SetR18DevNameAsync(actor.Id, name);

        Assert.False(result.Success);
        Assert.Equal(other.Id, result.DuplicateOfId);
        Assert.Equal(result.ErrorMessage, (await TestServices.ActorService(factory).PreviewR18DevNameAsync(actor.Id, name)).RefusedBecause);
        await using var db = await factory.CreateDbContextAsync();
        Assert.Null((await db.Actors.SingleAsync(a => a.Id == actor.Id)).R18DevName);
    }
}
