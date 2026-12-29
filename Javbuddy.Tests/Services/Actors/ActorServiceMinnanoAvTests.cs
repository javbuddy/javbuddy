using Javbuddy.Models;
using Javbuddy.Services.Actors;
using Javbuddy.Services.Images;
using Javbuddy.Services.MinnanoAv;
using Javbuddy.Services.Movies;
using Javbuddy.Tests.TestSupport;
using Microsoft.EntityFrameworkCore;
using NSubstitute;
using NSubstitute.ExceptionExtensions;

namespace Javbuddy.Tests.Services.Actors;

public class ActorServiceMinnanoAvTests
{
    [Fact]
    public async Task ImportOrEnrichFromMinnanoAvAsync_NewNameWithAComma_IsRefusedWithTheReason()
    {
        using var dbFactory = new TestDbContextFactory();

        var result = await TestServices.ActorImportService(dbFactory).ImportOrEnrichFromMinnanoAvAsync(new MinnanoAvPerformerDetail { Name = "葵、空" });

        Assert.False(result.Success);
        Assert.Contains("can't contain a comma or a semicolon", result.ErrorMessage);
        await using var db = await dbFactory.CreateDbContextAsync();
        Assert.False(await db.Actors.AnyAsync());
    }

    [Fact]
    public async Task ImportOrEnrichFromMinnanoAvAsync_EnrichesExistingActor()
    {
        using var dbFactory = new TestDbContextFactory();
        await dbFactory.AddAsync(new Actor
        {
            FirstName = "Miho",
            LastName = "Tohno",
            JapaneseNameKanji = "通野未帆"
        });

        var service = TestServices.ActorImportService(dbFactory);
        var detail = new MinnanoAvPerformerDetail
        {
            Name = "通野未帆",
            Kana = "とおのみほ",
            Romaji = "Tohno Miho",
            HeightCm = 160,
            CupSize = "E",
            Bust = 84,
            Waist = 59,
            Hips = 85,
            BirthDate = new DateTime(1991, 1, 21),
            IsRetired = true,
            Aliases = new List<string> { "澤口美帆" }
        };

        var result = await service.ImportOrEnrichFromMinnanoAvAsync(detail);
        Assert.True(result.Success);

        await using var verifyDb = await dbFactory.CreateDbContextAsync();
        var actor = await verifyDb.Actors.Include(a => a.Aliases).FirstAsync(a => a.FirstName == "Miho");
        Assert.Equal("とおのみほ", actor.JapaneseNameKana);
        Assert.Equal(160, actor.HeightCm);
        Assert.Equal("E", actor.CupSize);
        Assert.Equal(84, actor.Bust);
        Assert.Equal(59, actor.Waist);
        Assert.Equal(85, actor.Hips);
        Assert.Equal(new DateTime(1991, 1, 21), actor.BirthDate);
        Assert.True(actor.IsRetired);
        Assert.Contains(actor.Aliases, a => a.Name == "澤口美帆");
    }

    // Full-width letters have a case too, but SQLite only folds ASCII: lowering one side in C# made even the same name differ.
    [Theory]
    [InlineData("ＲＩＯ", "ＲＩＯ")]
    [InlineData("Rio 柚木", "RIO　柚木")]
    public async Task FindMatchingActorAsync_FindsAnActorByAJapaneseNameWithLatinLetters(string stored, string searched)
    {
        using var dbFactory = new TestDbContextFactory();
        await dbFactory.AddAsync(new Actor { FirstName = "Tina", LastName = "Yuzuki", JapaneseNameKanji = stored });

        var match = await TestServices.ActorImportService(dbFactory).FindMatchingActorAsync("Another Name", searched);

        Assert.Equal("Tina", match?.FirstName);
    }

    [Fact]
    public async Task ImportOrEnrichFromMinnanoAvAsync_CreatesNewActorWhenNotTracked_UsingFamilyFirstRomajiOrder()
    {
        using var dbFactory = new TestDbContextFactory();
        var service = TestServices.ActorImportService(dbFactory);

        var detail = new MinnanoAvPerformerDetail
        {
            Name = "通野未帆",
            Kana = "とおのみほ",
            Romaji = "Tohno Miho",
            HeightCm = 160,
            CupSize = "E",
            Bust = 84,
            Waist = 59,
            Hips = 85,
            BirthDate = new DateTime(1991, 1, 21),
            IsRetired = false,
            Aliases = new List<string> { "澤口美帆" }
        };

        var result = await service.ImportOrEnrichFromMinnanoAvAsync(detail);
        Assert.True(result.Success);

        await using var verifyDb = await dbFactory.CreateDbContextAsync();
        var actor = await verifyDb.Actors.Include(a => a.Aliases).FirstOrDefaultAsync(a => a.JapaneseNameKanji == "通野未帆");
        Assert.NotNull(actor);

        // "Tohno Miho" is family-name-first on minnano-av.com, matching Javbuddy's own
        // LastName-FirstName DisplayName convention directly.
        Assert.Equal("Tohno", actor.LastName);
        Assert.Equal("Miho", actor.FirstName);
        Assert.Equal("Tohno Miho", actor.DisplayName);
        Assert.Equal("とおのみほ", actor.JapaneseNameKana);
        Assert.Equal(160, actor.HeightCm);
        Assert.Contains(actor.Aliases, a => a.Name == "澤口美帆");
    }

    [Fact]
    public async Task ImportOrEnrichFromMinnanoAvAsync_RespectsSelectiveFieldOptions()
    {
        using var dbFactory = new TestDbContextFactory();
        await dbFactory.AddAsync(new Actor
        {
            FirstName = "Miho",
            LastName = "Tohno",
            JapaneseNameKanji = "旧通野",
            HeightCm = 160,
            CupSize = "E",
            IsRetired = false
        });

        var service = TestServices.ActorImportService(dbFactory);
        var detail = new MinnanoAvPerformerDetail
        {
            Name = "通野未帆",
            Kana = "とおのみほ",
            Romaji = "Tohno Miho",
            HeightCm = 158,
            CupSize = "D",
            Bust = 83,
            Waist = 58,
            Hips = 86,
            BirthDate = new DateTime(1991, 1, 21),
            IsRetired = true,
            Aliases = new List<string> { "澤口美帆" }
        };

        var options = new MinnanoAvImportOptions
        {
            ImportJapaneseName = false,
            ImportHeight = false,
            ImportCupSize = true,
            ImportMeasurements = true,
            ImportBirthDate = false,
            ImportRetiredStatus = false,
            ImportAliases = false
        };

        var result = await service.ImportOrEnrichFromMinnanoAvAsync(detail, options: options);
        Assert.True(result.Success);

        await using var verifyDb = await dbFactory.CreateDbContextAsync();
        var actor = await verifyDb.Actors.Include(a => a.Aliases).FirstAsync(a => a.FirstName == "Miho");

        // Height and Japanese Name were NOT imported
        Assert.Equal(160, actor.HeightCm);
        Assert.Equal("旧通野", actor.JapaneseNameKanji);
        Assert.Null(actor.BirthDate);
        Assert.False(actor.IsRetired);
        Assert.Empty(actor.Aliases);

        // Cup size and measurements WERE imported
        Assert.Equal("D", actor.CupSize);
        Assert.Equal(83, actor.Bust);
        Assert.Equal(58, actor.Waist);
        Assert.Equal(86, actor.Hips);
    }

    [Fact]
    public async Task ImportOrEnrichFromMinnanoAvAsync_WithImportImage_SavesDownloadedImageAsPortrait()
    {
        using var dbFactory = new TestDbContextFactory();
        var actorId = (await dbFactory.AddAsync(new Actor { FirstName = "Miho", LastName = "Tohno" })).Id;

        var imageCache = Substitute.For<IActorImageCacheService>();
        imageCache.DownloadImageFromUrlAsync("https://img.example/a.jpg", Arg.Any<CancellationToken>())
            .Returns(new ActorImageDownloadResult(true, new byte[] { 1, 2, 3 }, "image/jpeg"));
        imageCache.SaveCustomImageAsync(actorId, Arg.Any<byte[]>(), null, Arg.Any<CancellationToken>()).Returns(("thumb.jpg", "full.jpg"));

        var service = TestServices.ActorImportService(dbFactory, imageCache);
        var detail = new MinnanoAvPerformerDetail { Name = "通野未帆", Romaji = "Tohno Miho", ImageUrl = "https://img.example/a.jpg" };

        var result = await service.ImportOrEnrichFromMinnanoAvAsync(detail, actorId, new MinnanoAvImportOptions { ImportImage = true });

        Assert.True(result.Success);
        Assert.Null(result.Warning);
        await imageCache.Received(1).SaveCustomImageAsync(
            actorId, Arg.Is<byte[]>(b => b.SequenceEqual(new byte[] { 1, 2, 3 })), null, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ImportOrEnrichFromMinnanoAvAsync_WhenTheActorIsGoneBeforeTheImageIsSaved_Warns()
    {
        using var dbFactory = new TestDbContextFactory();
        var actorId = (await dbFactory.AddAsync(new Actor { FirstName = "Miho", LastName = "Tohno" })).Id;

        var imageCache = Substitute.For<IActorImageCacheService>();
        imageCache.DownloadImageFromUrlAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(new ActorImageDownloadResult(true, new byte[] { 1, 2, 3 }, "image/jpeg"));
        imageCache.SaveCustomImageAsync(actorId, Arg.Any<byte[]>(), null, Arg.Any<CancellationToken>()).Returns((null, null));

        var detail = new MinnanoAvPerformerDetail { Name = "通野未帆", Romaji = "Tohno Miho", ImageUrl = "https://img.example/a.jpg" };

        var result = await TestServices.ActorImportService(dbFactory, imageCache)
            .ImportOrEnrichFromMinnanoAvAsync(detail, actorId, new MinnanoAvImportOptions { ImportImage = true });

        Assert.True(result.Success);
        Assert.Equal("The image from minnano-av.com wasn't saved: this actor was deleted or merged into another one in the meantime.", result.Warning);
    }

    [Fact]
    public async Task ImportOrEnrichFromMinnanoAvAsync_WhenImageDownloadFails_StillImportsFieldsAndWarns()
    {
        using var dbFactory = new TestDbContextFactory();
        var actorId = (await dbFactory.AddAsync(new Actor { FirstName = "Miho", LastName = "Tohno" })).Id;

        var imageCache = Substitute.For<IActorImageCacheService>();
        imageCache.DownloadImageFromUrlAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(new ActorImageDownloadResult(false, ErrorMessage: "HTTP 403"));

        var service = TestServices.ActorImportService(dbFactory, imageCache);
        var detail = new MinnanoAvPerformerDetail { Name = "通野未帆", Romaji = "Tohno Miho", HeightCm = 160, ImageUrl = "https://img.example/a.jpg" };

        var result = await service.ImportOrEnrichFromMinnanoAvAsync(detail, actorId, new MinnanoAvImportOptions { ImportImage = true });

        Assert.True(result.Success);
        Assert.Contains("HTTP 403", result.Warning);
        await using var verifyDb = await dbFactory.CreateDbContextAsync();
        Assert.Equal(160, (await verifyDb.Actors.FirstAsync(a => a.Id == actorId)).HeightCm);
        await imageCache.DidNotReceive().SaveCustomImageAsync(Arg.Any<int>(), Arg.Any<byte[]>(), null, Arg.Any<CancellationToken>());
    }

    // An import can offer another actor's main name as an alias; adding it would link that actor's movies to both.
    [Theory]
    [InlineData("Tohno Miho")]
    [InlineData("miho tohno")]
    [InlineData("通野未帆")]
    [InlineData("通野 未帆")]
    [InlineData("とおのみほ")]
    [InlineData("Miho T")]
    [InlineData("Sawaguchi Miho")]
    public async Task ImportOrEnrichFromMinnanoAvAsync_SkipsAnAliasThatIsAnotherActorsName(string clash)
    {
        using var dbFactory = new TestDbContextFactory();
        var seededTarget = new Actor { FirstName = "Yua", LastName = "Mikami" };
        var other = new Actor
        {
            FirstName = "Miho",
            LastName = "Tohno",
            JapaneseNameKanji = "通野未帆",
            JapaneseNameKana = "とおのみほ",
            R18DevName = "Miho T",
            Aliases = { new ActorAlias { Name = "Sawaguchi Miho" } }
        };
        await dbFactory.AddRangeAsync(seededTarget, other, new Movie { Code = "ABC-123", MetaActresses = clash });
        var (targetId, otherId) = (seededTarget.Id, other.Id);

        var detail = new MinnanoAvPerformerDetail { Name = "三上悠亜", Romaji = "Mikami Yua", HeightCm = 159, Aliases = [clash, "Yuachan"] };
        var result = await TestServices.ActorImportService(dbFactory).ImportOrEnrichFromMinnanoAvAsync(detail, targetId);

        Assert.True(result.Success);
        await using (var verifyDb = await dbFactory.CreateDbContextAsync())
        {
            var target = await verifyDb.Actors.Include(a => a.Aliases).SingleAsync(a => a.Id == targetId);
            Assert.Equal(["Yuachan"], target.Aliases.Select(a => a.Name));
            Assert.Equal(159, target.HeightCm);
        }
        Assert.Contains($"\"{clash}\" (Tohno Miho)", result.Warning);

        // The other actor's movies stay theirs alone, also when their own links are worked out next.
        await using var syncDb = await dbFactory.CreateDbContextAsync();
        await MovieActorAssociation.SynchronizeAllAsync(syncDb, CancellationToken.None);
        Assert.Equal([otherId], await syncDb.MovieActors.Select(ma => ma.ActorId).ToListAsync());
    }

    [Fact]
    public async Task ImportOrEnrichFromMinnanoAvAsync_SkipsAClashingAlias_ForANewActorToo()
    {
        using var dbFactory = new TestDbContextFactory();
        var service = TestServices.ActorImportService(dbFactory);

        // Imported one after the other: the second names the first as an alias.
        var first = await service.ImportOrEnrichFromMinnanoAvAsync(new MinnanoAvPerformerDetail { Name = "通野未帆", Romaji = "Tohno Miho" });
        await using (var db = await dbFactory.CreateDbContextAsync())
        {
            var actor = await db.Actors.SingleAsync();
            // The import matches performers on the display name and the kanji; this one is only known by its kana.
            actor.JapaneseNameKana = "とおのみほ";
            await db.SaveChangesAsync();
        }
        var second = await service.ImportOrEnrichFromMinnanoAvAsync(
            new MinnanoAvPerformerDetail { Name = "三上悠亜", Romaji = "Mikami Yua", Aliases = ["とおのみほ", "Yuachan"] });

        Assert.Null(first.Warning);
        Assert.Contains("とおのみほ", second.Warning);
        Assert.NotEqual(first.Actor!.Id, second.Actor!.Id);
        await using var verifyDb = await dbFactory.CreateDbContextAsync();
        Assert.Equal(["Yuachan"], await verifyDb.ActorAliases.Select(a => a.Name).ToListAsync());
    }

    // The import finds a tracked actor by an alias spelled the same; this one is spaced differently, which movie linking ignores.
    [Fact]
    public async Task ImportOrEnrichFromMinnanoAvAsync_RefusesANewActor_NamedLikeAnothersAlias()
    {
        using var dbFactory = new TestDbContextFactory();
        var holder = new Actor { FirstName = "Yua", LastName = "Mikami", Aliases = { new ActorAlias { Name = "TohnoMiho" } } };
        await dbFactory.AddAsync(holder);

        var result = await TestServices.ActorImportService(dbFactory).ImportOrEnrichFromMinnanoAvAsync(
            new MinnanoAvPerformerDetail { Name = "通野未帆", Romaji = "Tohno Miho" });

        Assert.False(result.Success);
        Assert.Equal(holder.Id, result.DuplicateOfId);
        await using var db = await dbFactory.CreateDbContextAsync();
        Assert.Equal(1, await db.Actors.CountAsync());
    }

    [Fact]
    public async Task ImportOrEnrichFromMinnanoAvAsync_DoesNotWarn_AboutNamesTheActorAlreadyHas()
    {
        using var dbFactory = new TestDbContextFactory();
        // Stored before imports checked for it: "Shared" stays with both.
        var target = new Actor { FirstName = "Yua", LastName = "Mikami", Aliases = { new ActorAlias { Name = "Shared" } } };
        await dbFactory.AddRangeAsync(target, new Actor { FirstName = "Shared" });
        var targetId = target.Id;

        var result = await TestServices.ActorImportService(dbFactory).ImportOrEnrichFromMinnanoAvAsync(
            new MinnanoAvPerformerDetail { Name = "三上悠亜", Romaji = "Mikami Yua", Aliases = ["shared", "Mikami Yua"] }, targetId);

        Assert.True(result.Success);
        Assert.Null(result.Warning);
        await using var verifyDb = await dbFactory.CreateDbContextAsync();
        Assert.Equal(["Shared"], await verifyDb.ActorAliases.Select(a => a.Name).ToListAsync());
    }

    [Fact]
    public async Task ImportOrEnrichFromMinnanoAvAsync_WhenTheImageCantBeSaved_WarnsAndLogsWhy()
    {
        using var dbFactory = new TestDbContextFactory();
        var actorId = (await dbFactory.AddAsync(new Actor { FirstName = "Miho", LastName = "Tohno" })).Id;
        var imageCache = Substitute.For<IActorImageCacheService>();
        imageCache.DownloadImageFromUrlAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(new ActorImageDownloadResult(true, [1, 2, 3], "image/jpeg"));
        imageCache.SaveCustomImageAsync(default, default!, default).ThrowsAsyncForAnyArgs(new IOException("disk full"));
        var logger = new ListLogger<ActorImportService>();
        var service = new ActorImportService(dbFactory, imageCache, new ActorEditLock(), TimeProvider.System, logger);

        var result = await service.ImportOrEnrichFromMinnanoAvAsync(
            new MinnanoAvPerformerDetail { Name = "通野未帆", ImageUrl = "https://img.example/a.jpg" }, actorId, new MinnanoAvImportOptions { ImportImage = true });

        Assert.True(result.Success);
        Assert.Contains("could not be saved: disk full", result.Warning);
        Assert.IsType<IOException>(Assert.Single(logger.Entries).Exception);
    }
}
