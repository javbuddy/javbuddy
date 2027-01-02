using System.Globalization;
using Javbuddy.Models;
using Javbuddy.Services.Actors;
using Javbuddy.Services.Ffmpeg;
using Javbuddy.Services.Images;
using Javbuddy.Services.Infrastructure;
using Javbuddy.Tests.TestSupport;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using NSubstitute;
using SkiaSharp;

namespace Javbuddy.Tests.Services.Actors;

public class ActorPhotoServiceTests : IDisposable
{
    private readonly string cacheRoot = Path.Combine(Path.GetTempPath(), $"javbuddy-actor-photo-tests-{Guid.NewGuid():N}");

    public void Dispose()
    {
        if (Directory.Exists(cacheRoot)) Directory.Delete(cacheRoot, recursive: true);
    }

    [Fact]
    public async Task GetGalleryAsync_ReturnsAlbumsWithCountsAndNewestPhotosFirst()
    {
        using var factory = new TestDbContextFactory();
        int actorId;
        await using (var db = await factory.CreateDbContextAsync())
        {
            var actor = new Actor { FirstName = "Yua", LastName = "Mikami" };
            db.Actors.Add(actor);
            await db.SaveChangesAsync();
            actorId = actor.Id;
            var album = new ActorAlbum { ActorId = actorId, Name = "Events" };
            db.ActorAlbums.Add(album);
            await db.SaveChangesAsync();
            db.ActorPhotos.AddRange(
                new ActorPhoto { ActorId = actorId, AlbumId = album.Id, AspectRatio = 1.5, UploadedAt = DateTime.UtcNow.AddMinutes(-1) },
                new ActorPhoto { ActorId = actorId, AspectRatio = 0.75, UploadedAt = DateTime.UtcNow });
            await db.SaveChangesAsync();
        }

        var service = CreateService(factory);
        var gallery = await service.GetGalleryAsync(actorId);

        var albumResult = Assert.Single(gallery.Albums);
        Assert.Equal("Events", albumResult.Name);
        Assert.Equal(1, albumResult.PhotoCount);
        Assert.Null(gallery.Photos[0].AlbumId);
        Assert.Equal(0.75, gallery.Photos[0].AspectRatio);
        Assert.Equal(albumResult.Id, gallery.Photos[1].AlbumId);
        Assert.Equal(1.5, gallery.Photos[1].AspectRatio);
    }

    [Fact]
    public async Task GetGalleryAsync_BreaksUploadTimeTiesByNewestId()
    {
        using var factory = new TestDbContextFactory();
        int actorId;
        var uploadedAt = DateTime.UtcNow;
        await using (var db = await factory.CreateDbContextAsync())
        {
            var actor = new Actor { FirstName = "Yua", LastName = "Mikami" };
            db.Actors.Add(actor);
            await db.SaveChangesAsync();
            actorId = actor.Id;
            db.ActorPhotos.AddRange(
                new ActorPhoto { ActorId = actorId, UploadedAt = uploadedAt },
                new ActorPhoto { ActorId = actorId, UploadedAt = uploadedAt },
                new ActorPhoto { ActorId = actorId, UploadedAt = uploadedAt });
            await db.SaveChangesAsync();
        }

        var gallery = await CreateService(factory).GetGalleryAsync(actorId);

        Assert.Equal(gallery.Photos.Select(photo => photo.Id).OrderDescending(), gallery.Photos.Select(photo => photo.Id));
    }

    [Fact]
    public async Task DeleteAlbumAsync_RemovesItsPhotosAndStorageFiles()
    {
        using var factory = new TestDbContextFactory();
        int actorId;
        int albumId;
        var thumbId = Guid.NewGuid();
        var fullId = Guid.NewGuid();
        await using (var db = await factory.CreateDbContextAsync())
        {
            var actor = new Actor { FirstName = "Yua", LastName = "Mikami" };
            db.Actors.Add(actor);
            await db.SaveChangesAsync();
            actorId = actor.Id;
            var album = new ActorAlbum { ActorId = actorId, Name = "Gravure" };
            db.ActorAlbums.Add(album);
            await db.SaveChangesAsync();
            albumId = album.Id;
            db.ActorPhotos.Add(new ActorPhoto { ActorId = actorId, AlbumId = albumId, ThumbStorageId = thumbId, FullStorageId = fullId });
            await db.SaveChangesAsync();
        }
        Directory.CreateDirectory(cacheRoot);
        await File.WriteAllBytesAsync(StoragePath(thumbId), [1]);
        await File.WriteAllBytesAsync(StoragePath(fullId), [2]);

        var result = await CreateService(factory).DeleteAlbumAsync(actorId, albumId);

        Assert.True(result.Success);
        Assert.False(File.Exists(StoragePath(thumbId)));
        Assert.False(File.Exists(StoragePath(fullId)));
        await using var verify = await factory.CreateDbContextAsync();
        Assert.Empty(await verify.ActorPhotos.ToListAsync());
        Assert.Empty(await verify.ActorAlbums.ToListAsync());
    }

    [Fact]
    public async Task UploadAsync_PreservesSourceAndLazilyGeneratesVariantsOnFirstAccess()
    {
        using var factory = new TestDbContextFactory();
        var actorId = (await factory.AddAsync(new Actor { FirstName = "Yua", LastName = "Mikami" })).Id;

        var image = TestImages.Png(2, 2);
        var dataStore = new InMemoryDataStore();
        var service = CreateService(factory, dataStore);

        Assert.True((await service.UploadAsync(actorId, [image], albumId: null)).Success);
        await using var verify = await factory.CreateDbContextAsync();
        var photo = await verify.ActorPhotos.SingleAsync();
        var sourceStorageId = Assert.IsType<Guid>(photo.SourceStorageId);
        Assert.Equal(".png", photo.SourceExtension);
        Assert.Equal(ActorPhotoMediaKind.Still, photo.MediaKind);
        Assert.Equal(image, await dataStore.ReadAsync(sourceStorageId, photo.SourceExtension));
        Assert.False(File.Exists(StoragePath(photo.ThumbStorageId)));
        Assert.False(File.Exists(StoragePath(photo.FullStorageId)));

        var regeneratedPath = (await service.GetImageAsync(photo.Id, ActorImageCacheService.VariantFull)).FilePath;
        Assert.Equal(StoragePath(photo.FullStorageId), regeneratedPath);
        Assert.True(File.Exists(regeneratedPath));
    }

    [Fact]
    public async Task MovePhotoAsync_RejectsAlbumOwnedByAnotherActor()
    {
        using var factory = new TestDbContextFactory();
        int firstActorId;
        int secondAlbumId;
        int photoId;
        await using (var db = await factory.CreateDbContextAsync())
        {
            var first = new Actor { FirstName = "Yua", LastName = "Mikami" };
            var second = new Actor { FirstName = "Ai", LastName = "Uehara" };
            db.Actors.AddRange(first, second);
            await db.SaveChangesAsync();
            firstActorId = first.Id;
            var album = new ActorAlbum { ActorId = second.Id, Name = "Private" };
            var photo = new ActorPhoto { ActorId = firstActorId };
            db.AddRange(album, photo);
            await db.SaveChangesAsync();
            secondAlbumId = album.Id;
            photoId = photo.Id;
        }

        var result = await CreateService(factory).MovePhotoAsync(firstActorId, photoId, secondAlbumId);

        Assert.False(result.Success);
        await using var verify = await factory.CreateDbContextAsync();
        Assert.Null((await verify.ActorPhotos.SingleAsync()).AlbumId);
    }

    [Fact]
    public async Task MovePhotosAsync_MovesTheActorsPhotos_AndLeavesOutTheOthers()
    {
        using var factory = new TestDbContextFactory();
        var actor = await factory.AddAsync(new Actor { FirstName = "Yua", LastName = "Mikami" });
        var other = await factory.AddAsync(new Actor { FirstName = "Ai", LastName = "Uehara" });
        var album = await factory.AddAsync(new ActorAlbum { ActorId = actor.Id, Name = "Beach" });
        var first = await factory.AddAsync(new ActorPhoto { ActorId = actor.Id });
        var second = await factory.AddAsync(new ActorPhoto { ActorId = actor.Id });
        var untouched = await factory.AddAsync(new ActorPhoto { ActorId = actor.Id });
        var foreign = await factory.AddAsync(new ActorPhoto { ActorId = other.Id });
        var service = CreateService(factory);

        Assert.True((await service.MovePhotosAsync(actor.Id, [first.Id, second.Id, foreign.Id, 9999], album.Id)).Success);

        await using (var db = await factory.CreateDbContextAsync())
        {
            var inAlbum = await db.ActorPhotos.Where(photo => photo.AlbumId == album.Id).OrderBy(photo => photo.Id).Select(photo => photo.Id).ToListAsync();
            Assert.Equal([first.Id, second.Id], inAlbum);
        }

        Assert.True((await service.MovePhotosAsync(actor.Id, [first.Id, untouched.Id], null)).Success);
        Assert.False((await service.MovePhotosAsync(actor.Id, [foreign.Id, 9999], album.Id)).Success);
        await using var verify = await factory.CreateDbContextAsync();
        Assert.Equal(second.Id, (await verify.ActorPhotos.SingleAsync(photo => photo.AlbumId != null)).Id);
    }

    [Fact]
    public async Task DeletePhotosAsync_DeletesOnlyTheActorsPhotos()
    {
        using var factory = new TestDbContextFactory();
        var actor = await factory.AddAsync(new Actor { FirstName = "Yua", LastName = "Mikami" });
        var other = await factory.AddAsync(new Actor { FirstName = "Ai", LastName = "Uehara" });
        var first = await factory.AddAsync(new ActorPhoto { ActorId = actor.Id });
        var second = await factory.AddAsync(new ActorPhoto { ActorId = actor.Id });
        var kept = await factory.AddAsync(new ActorPhoto { ActorId = actor.Id });
        var foreign = await factory.AddAsync(new ActorPhoto { ActorId = other.Id });
        var service = CreateService(factory);

        Assert.True((await service.DeletePhotosAsync(actor.Id, [first.Id, second.Id, foreign.Id])).Success);
        Assert.False((await service.DeletePhotosAsync(actor.Id, [first.Id, foreign.Id])).Success);

        await using var verify = await factory.CreateDbContextAsync();
        Assert.Equal([kept.Id, foreign.Id], await verify.ActorPhotos.OrderBy(photo => photo.Id).Select(photo => photo.Id).ToListAsync());
    }

    [Fact]
    public async Task UploadAsync_RejectsAnImageWithTooManyPixels_BeforeStoringIt()
    {
        using var factory = new TestDbContextFactory();
        var actorId = (await factory.AddAsync(new Actor { FirstName = "Yua", LastName = "Mikami" })).Id;

        // With a source store nothing is converted at upload, so only an explicit check can refuse it.
        var result = await CreateService(factory, new InMemoryDataStore())
            .UploadAsync(actorId, [TestImages.PngHeaderOnly(30_000, 30_000)], albumId: null);

        Assert.False(result.Success);
        Assert.Contains("too many pixels", result.ErrorMessage);
        await using var verify = await factory.CreateDbContextAsync();
        Assert.Empty(await verify.ActorPhotos.ToListAsync());
    }

    [Fact]
    public async Task UploadAsync_RejectsImageExceedingConfiguredUploadLimit()
    {
        using var factory = new TestDbContextFactory();
        var actorId = (await factory.AddAsync(new Actor { FirstName = "Yua", LastName = "Mikami" })).Id;

        var customSettings = new ImageUploadSettings(1);
        var service = CreateService(factory, uploadSettings: customSettings);

        var oversized = new byte[1 * 1024 * 1024 + 1];
        var result = await service.UploadAsync(actorId, [oversized], albumId: null);

        Assert.False(result.Success);
        Assert.Equal("Each image must be no larger than 1 MB.", result.ErrorMessage);
    }

    [Fact]
    public async Task UploadAsync_WithItems_StreamsAndStoresImagesWithProgress()
    {
        using var factory = new TestDbContextFactory();
        var actorId = (await factory.AddAsync(new Actor { FirstName = "Yua", LastName = "Mikami" })).Id;

        var imageBytes = TestImages.Png(2, 2);

        var reportedProgress = new List<int>();
        var progress = new ImmediateProgress<int>(reportedProgress.Add);

        var items = new List<ActorPhotoUploadItem>
        {
            new(() => new MemoryStream(imageBytes), imageBytes.LongLength),
            new(() => new MemoryStream(imageBytes), imageBytes.LongLength),
        };

        var service = CreateService(factory);
        var result = await service.UploadAsync(actorId, items, albumId: null, progress: progress);

        Assert.True(result.Success);
        await using var verify = await factory.CreateDbContextAsync();
        var photos = await verify.ActorPhotos.ToListAsync();
        Assert.Equal(2, photos.Count);
        Assert.Contains(1, reportedProgress);
        Assert.Contains(2, reportedProgress);
    }

    [Fact]
    public async Task UploadAsync_StoresTheBatchInFileNameOrder_AfterTheAlbumsExistingPhotos()
    {
        using var factory = new TestDbContextFactory();
        var actorId = (await factory.AddAsync(new Actor { FirstName = "Yua", LastName = "Mikami" })).Id;

        // Each image is as wide as its page number, so the stored aspect ratio says which file a row came from.
        static ActorPhotoUploadItem Page(int number)
        {
            var bytes = TestImages.Png(number, 1, SKColors.Transparent);
            return new ActorPhotoUploadItem(() => new MemoryStream(bytes), bytes.LongLength, $"{number}.png");
        }

        var service = CreateService(factory);
        Assert.True((await service.UploadAsync(actorId, [Page(20)], albumId: null)).Success);
        Assert.True((await service.UploadAsync(actorId, [Page(10), Page(2), Page(1)], albumId: null)).Success);

        await using var verify = await factory.CreateDbContextAsync();
        var pages = await verify.ActorPhotos.OrderBy(p => p.UploadedAt).ThenBy(p => p.Id).Select(p => p.AspectRatio).ToListAsync();
        Assert.Equal([20d, 1d, 2d, 10d], pages);
        var batch = await verify.ActorPhotos.Where(p => p.AspectRatio != 20d).OrderBy(p => p.UploadedAt).Select(p => p.UploadedAt).ToListAsync();
        Assert.Equal([batch[0], batch[0].AddMicroseconds(1), batch[0].AddMicroseconds(2)], batch);
    }

    [Fact]
    public async Task UploadAsync_RejectsBatchExceedingConfiguredBatchLimit()
    {
        using var factory = new TestDbContextFactory();
        var actorId = (await factory.AddAsync(new Actor { FirstName = "Yua", LastName = "Mikami" })).Id;

        var customSettings = new ImageUploadSettings(20, 2);
        var service = CreateService(factory, uploadSettings: customSettings);

        var items = new List<ActorPhotoUploadItem>
        {
            new(() => new MemoryStream([1]), 1),
            new(() => new MemoryStream([2]), 1),
            new(() => new MemoryStream([3]), 1),
        };
        var result = await service.UploadAsync(actorId, items, albumId: null);

        Assert.False(result.Success);
        Assert.Equal("You can upload at most 2 photos at a time.", result.ErrorMessage);
    }

    [Fact]
    public async Task UploadAsync_WhenCancelledMidway_CleansUpStagedFilesAndRethrows()
    {
        using var factory = new TestDbContextFactory();
        var actorId = (await factory.AddAsync(new Actor { FirstName = "Yua", LastName = "Mikami" })).Id;

        var imageBytes = TestImages.Png(2, 2);

        using var cts = new CancellationTokenSource();
        var dataStore = new InMemoryDataStore();
        var service = CreateService(factory, dataStore: dataStore);

        var items = new List<ActorPhotoUploadItem>
        {
            new(() => new MemoryStream(imageBytes), imageBytes.LongLength),
            new(() =>
            {
                cts.Cancel();
                cts.Token.ThrowIfCancellationRequested();
                return new MemoryStream(imageBytes);
            }, imageBytes.LongLength),
        };

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            service.UploadAsync(actorId, items, albumId: null, ct: cts.Token));

        Assert.Equal(0, dataStore.Count);
        Assert.Equal(0, dataStore.StagedCount);
        if (Directory.Exists(cacheRoot))
        {
            Assert.Empty(Directory.GetFiles(cacheRoot));
        }

        await using var verify = await factory.CreateDbContextAsync();
        Assert.Empty(await verify.ActorPhotos.ToListAsync());
    }

    [Fact]
    public async Task GetGlobalPhotosAsync_ReturnsPhotosAcrossActors_WithFilteringAndSorting()
    {
        using var factory = new TestDbContextFactory();
        int actor1Id;
        int actor2Id;
        int album1Id;

        await using (var db = await factory.CreateDbContextAsync())
        {
            var actor1 = new Actor { FirstName = "Yua", LastName = "Mikami", IsFavorite = true };
            var actor2 = new Actor { FirstName = "Eimi", LastName = "Fukada", IsFavorite = false };
            db.Actors.AddRange(actor1, actor2);
            await db.SaveChangesAsync();

            actor1Id = actor1.Id;
            actor2Id = actor2.Id;

            var album1 = new ActorAlbum { ActorId = actor1Id, Name = "Summer Gravure" };
            db.ActorAlbums.Add(album1);
            await db.SaveChangesAsync();
            album1Id = album1.Id;

            db.ActorPhotos.AddRange(
                new ActorPhoto { ActorId = actor1Id, AlbumId = album1Id, AspectRatio = 1.5, UploadedAt = DateTime.UtcNow.AddHours(-2) },
                new ActorPhoto { ActorId = actor1Id, AlbumId = null, AspectRatio = 0.75, UploadedAt = DateTime.UtcNow.AddHours(-1) },
                new ActorPhoto { ActorId = actor2Id, AlbumId = null, AspectRatio = 1.33, UploadedAt = DateTime.UtcNow });
            await db.SaveChangesAsync();
        }

        var service = CreateService(factory);

        // 1. All photos - default newest first
        var all = await service.GetGlobalPhotosAsync();
        Assert.Equal(3, all.Count);
        Assert.Equal("Fukada Eimi", all[0].ActorDisplayName);
        Assert.Equal("Mikami Yua", all[1].ActorDisplayName);
        Assert.Null(all[1].AlbumName);
        Assert.Equal(0.75, all[1].AspectRatio);
        Assert.Equal("Summer Gravure", all[2].AlbumName);
        Assert.Equal(1.5, all[2].AspectRatio);

        // 2. Filter by actor
        var actor1Photos = await service.GetGlobalPhotosAsync(actorId: actor1Id);
        Assert.Equal(2, actor1Photos.Count);
        Assert.All(actor1Photos, p => Assert.Equal(actor1Id, p.ActorId));

        // 3. Filter by album
        var albumPhotos = await service.GetGlobalPhotosAsync(albumId: album1Id);
        var albumPhoto = Assert.Single(albumPhotos);
        Assert.Equal(album1Id, albumPhoto.AlbumId);

        // 4. Filter uncategorized only
        var uncategorized = await service.GetGlobalPhotosAsync(uncategorizedOnly: true);
        Assert.Equal(2, uncategorized.Count);
        Assert.All(uncategorized, p => Assert.Null(p.AlbumId));

        // 5. Favorites only
        var favorites = await service.GetGlobalPhotosAsync(favoritesOnly: true);
        Assert.Equal(2, favorites.Count);
        Assert.All(favorites, p => Assert.Equal(actor1Id, p.ActorId));

        // 6. Search by album
        var searchAlbum = await service.GetGlobalPhotosAsync(search: "Gravure");
        Assert.Single(searchAlbum);
        Assert.Equal("Summer Gravure", searchAlbum[0].AlbumName);

        // 7. Search by actor name
        var searchActor = await service.GetGlobalPhotosAsync(search: "Fukada");
        Assert.Single(searchActor);
        Assert.Equal("Fukada Eimi", searchActor[0].ActorDisplayName);

        // 7b. Search ignores case
        Assert.Single(await service.GetGlobalPhotosAsync(search: "fukada eimi"));
        Assert.Single(await service.GetGlobalPhotosAsync(search: "SUMMER gravure"));

        // 7c. The filter record: in an album only, and the actor sort groups an actor's photos newest first
        var inAlbum = await service.GetGlobalPhotosAsync(new GlobalPhotoFilter(InAlbumOnly: true));
        Assert.Equal(album1Id, Assert.Single(inAlbum).AlbumId);
        var byActor = await service.GetGlobalPhotosAsync(new GlobalPhotoFilter(Sort: "actor"));
        Assert.Equal(["Fukada Eimi", "Mikami Yua", "Mikami Yua"], byActor.Select(p => p.ActorDisplayName).ToArray());
        Assert.Equal([0.75, 1.5], byActor.Skip(1).Select(p => p.AspectRatio).ToArray());

        // 8. Sort oldest first
        var oldest = await service.GetGlobalPhotosAsync(sort: "oldest");
        Assert.Equal(1.5, oldest[0].AspectRatio);
        Assert.Equal(1.33, oldest[2].AspectRatio);
    }

    [Fact]
    public async Task GetGlobalPhotosAsync_ActorSort_OrdersByDisplayName_NewestFirstWithinAnActor()
    {
        using var factory = new TestDbContextFactory();
        var now = DateTime.UtcNow;
        await using (var db = await factory.CreateDbContextAsync())
        {
            // Display names: "Madonna" (no last name, so a last-name sort would put her first),
            // "Mikami Yua" and "Fukada Eimi".
            var madonna = new Actor { FirstName = "Madonna" };
            var mikami = new Actor { FirstName = "Yua", LastName = "Mikami" };
            var fukada = new Actor { FirstName = "Eimi", LastName = "Fukada" };
            db.Actors.AddRange(madonna, mikami, fukada);
            await db.SaveChangesAsync();
            db.ActorPhotos.AddRange(
                new ActorPhoto { ActorId = mikami.Id, AspectRatio = 1.0, UploadedAt = now.AddHours(-3) },
                new ActorPhoto { ActorId = madonna.Id, AspectRatio = 2.0, UploadedAt = now.AddHours(-2) },
                new ActorPhoto { ActorId = mikami.Id, AspectRatio = 3.0, UploadedAt = now.AddHours(-1) },
                new ActorPhoto { ActorId = fukada.Id, AspectRatio = 4.0, UploadedAt = now });
            await db.SaveChangesAsync();
        }

        var photos = await CreateService(factory).GetGlobalPhotosAsync(new GlobalPhotoFilter(Sort: "actor"));

        Assert.Equal(["Fukada Eimi", "Madonna", "Mikami Yua", "Mikami Yua"], photos.Select(p => p.ActorDisplayName));
        Assert.Equal([3.0, 1.0], photos.Skip(2).Select(p => p.AspectRatio));
    }

    // English sorts "Ä" next to "A"; the actor names sort the same whatever the server's language is.
    [Fact]
    public async Task ActorNames_SortDoesNotDependOnTheServersLanguage()
    {
        using var factory = new TestDbContextFactory();
        await using (var db = await factory.CreateDbContextAsync())
        {
            var accented = new Actor { FirstName = "Änne" };
            var plain = new Actor { FirstName = "Zoe" };
            db.Actors.AddRange(accented, plain);
            await db.SaveChangesAsync();
            db.ActorPhotos.AddRange(new ActorPhoto { ActorId = accented.Id }, new ActorPhoto { ActorId = plain.Id });
            await db.SaveChangesAsync();
        }
        var service = CreateService(factory);

        var previous = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("en-US");
        try
        {
            Assert.Equal(["Zoe", "Änne"], (await service.GetGlobalPhotosAsync(new GlobalPhotoFilter(Sort: "actor"))).Select(p => p.ActorDisplayName));
            Assert.Equal(["Zoe", "Änne"], (await service.GetActorsWithPhotosAsync()).Select(a => a.DisplayName));
        }
        finally
        {
            CultureInfo.CurrentCulture = previous;
        }
    }

    [Fact]
    public async Task GetGlobalPhotosAsync_ReportsHasOriginal_OnlyForPhotosWithSourceStorageId()
    {
        using var factory = new TestDbContextFactory();
        await using (var db = await factory.CreateDbContextAsync())
        {
            var actor = new Actor { FirstName = "Yua", LastName = "Mikami" };
            db.Actors.Add(actor);
            await db.SaveChangesAsync();
            db.ActorPhotos.AddRange(
                new ActorPhoto { ActorId = actor.Id, SourceStorageId = Guid.NewGuid(), UploadedAt = DateTime.UtcNow },
                new ActorPhoto { ActorId = actor.Id, SourceStorageId = null, UploadedAt = DateTime.UtcNow.AddMinutes(-1) });
            await db.SaveChangesAsync();
        }

        var service = CreateService(factory);
        var photos = await service.GetGlobalPhotosAsync();

        Assert.True(photos[0].HasOriginal);
        Assert.False(photos[1].HasOriginal);
    }

    [Fact]
    public async Task GetActorsWithPhotosAsync_CountsEachActorsPhotos_AndLeavesOutActorsWithNone()
    {
        using var factory = new TestDbContextFactory();
        await using (var db = await factory.CreateDbContextAsync())
        {
            var actor1 = new Actor { FirstName = "Yua", LastName = "Mikami" };
            var actor2 = new Actor { FirstName = "Eimi", LastName = "Fukada" };
            var actor3 = new Actor { FirstName = "Arina", LastName = "Hashimoto" };
            db.Actors.AddRange(actor1, actor2, actor3);
            await db.SaveChangesAsync();

            db.ActorPhotos.AddRange(
                new ActorPhoto { ActorId = actor1.Id, UploadedAt = DateTime.UtcNow },
                new ActorPhoto { ActorId = actor1.Id, UploadedAt = DateTime.UtcNow },
                new ActorPhoto { ActorId = actor2.Id, UploadedAt = DateTime.UtcNow });
            await db.SaveChangesAsync();
        }

        var service = CreateService(factory);

        var actors = await service.GetActorsWithPhotosAsync();
        Assert.Equal(2, actors.Count);
        // Ordered alphabetically by DisplayName ("Fukada Eimi", "Mikami Yua")
        Assert.Equal("Fukada Eimi", actors[0].DisplayName);
        Assert.Equal(1, actors[0].PhotoCount);
        Assert.Equal("Mikami Yua", actors[1].DisplayName);
        Assert.Equal(2, actors[1].PhotoCount);
    }

    [Fact]
    public async Task UploadAsync_CalculatesAndStoresAspectRatio()
    {
        using var factory = new TestDbContextFactory();
        var actorId = (await factory.AddAsync(new Actor { FirstName = "Yua", LastName = "Mikami" })).Id;

        var imageBytes = TestImages.Png(300, 200);

        var service = CreateService(factory);
        var result = await service.UploadAsync(actorId, [imageBytes], albumId: null);

        Assert.True(result.Success);
        await using (var db = await factory.CreateDbContextAsync())
        {
            var photo = await db.ActorPhotos.SingleAsync(p => p.ActorId == actorId);
            Assert.NotNull(photo.AspectRatio);
            Assert.Equal(1.5, photo.AspectRatio!.Value, precision: 2);
        }
    }

    [Fact]
    public async Task GetOrCreateBothAsync_WhenFilesExist_BackfillsMissingAspectRatio()
    {
        using var factory = new TestDbContextFactory();
        int photoId;
        var thumbId = Guid.NewGuid();
        var fullId = Guid.NewGuid();

        await using (var db = await factory.CreateDbContextAsync())
        {
            var actor = new Actor { FirstName = "Yua", LastName = "Mikami" };
            db.Actors.Add(actor);
            await db.SaveChangesAsync();

            var photo = new ActorPhoto
            {
                ActorId = actor.Id,
                ThumbStorageId = thumbId,
                FullStorageId = fullId,
                AspectRatio = null
            };
            db.ActorPhotos.Add(photo);
            await db.SaveChangesAsync();
            photoId = photo.Id;
        }

        Directory.CreateDirectory(cacheRoot);
        using var bitmap = new SKBitmap(400, 300);
        bitmap.Erase(SKColors.Green);
        using var image = SKImage.FromBitmap(bitmap);
        using var data = image.Encode(SKEncodedImageFormat.Webp, 80);
        await File.WriteAllBytesAsync(StoragePath(fullId), data.ToArray());
        await File.WriteAllBytesAsync(StoragePath(thumbId), data.ToArray());

        var service = CreateService(factory);
        var (thumb, full) = await service.GetOrCreateBothAsync(photoId);

        Assert.NotNull(thumb);
        Assert.NotNull(full);
        Assert.True(File.Exists(thumb));
        Assert.True(File.Exists(full));

        await using (var db = await factory.CreateDbContextAsync())
        {
            var photo = await db.ActorPhotos.SingleAsync(p => p.Id == photoId);
            Assert.NotNull(photo.AspectRatio);
            Assert.Equal(1.3333, photo.AspectRatio!.Value, precision: 3);
        }
    }

    [Fact]
    public async Task GetOrCreateBothAsync_WhenFilesMissing_RegeneratesFromDataStoreAndBackfillsAspectRatio()
    {
        using var factory = new TestDbContextFactory();
        var dataStore = new InMemoryDataStore();
        int photoId;
        var thumbId = Guid.NewGuid();
        var fullId = Guid.NewGuid();
        var sourceId = Guid.NewGuid();

        await using (var db = await factory.CreateDbContextAsync())
        {
            var actor = new Actor { FirstName = "Yua", LastName = "Mikami" };
            db.Actors.Add(actor);
            await db.SaveChangesAsync();

            var photo = new ActorPhoto
            {
                ActorId = actor.Id,
                ThumbStorageId = thumbId,
                FullStorageId = fullId,
                SourceStorageId = sourceId,
                AspectRatio = null
            };
            db.ActorPhotos.Add(photo);
            await db.SaveChangesAsync();
            photoId = photo.Id;
        }

        await dataStore.WriteAsync(sourceId, TestImages.Png(400, 200, SKColors.Red));

        var maintenance = Substitute.For<IImageCacheMaintenanceService>();
        var service = CreateService(factory, dataStore, cacheMaintenance: maintenance);
        var (thumb, full) = await service.GetOrCreateBothAsync(photoId);

        Assert.NotNull(thumb);
        Assert.NotNull(full);
        Assert.True(File.Exists(thumb));
        Assert.True(File.Exists(full));
        var reportedBytes = maintenance.ReceivedCalls()
            .Where(call => call.GetMethodInfo().Name == nameof(IImageCacheMaintenanceService.ReportWritten))
            .Sum(call => (long)call.GetArguments()[0]!);
        Assert.Equal(new FileInfo(thumb).Length + new FileInfo(full).Length, reportedBytes);

        await using (var db = await factory.CreateDbContextAsync())
        {
            var photo = await db.ActorPhotos.SingleAsync(p => p.Id == photoId);
            Assert.NotNull(photo.AspectRatio);
            Assert.Equal(2.0, photo.AspectRatio!.Value, precision: 2);
        }
    }

    [Fact]
    public async Task GetImageAsync_WhenFileExists_BackfillsMissingAspectRatio()
    {
        using var factory = new TestDbContextFactory();
        int photoId;
        var thumbId = Guid.NewGuid();
        var fullId = Guid.NewGuid();

        await using (var db = await factory.CreateDbContextAsync())
        {
            var actor = new Actor { FirstName = "Yua", LastName = "Mikami" };
            db.Actors.Add(actor);
            await db.SaveChangesAsync();

            var photo = new ActorPhoto
            {
                ActorId = actor.Id,
                ThumbStorageId = thumbId,
                FullStorageId = fullId,
                AspectRatio = null
            };
            db.ActorPhotos.Add(photo);
            await db.SaveChangesAsync();
            photoId = photo.Id;
        }

        Directory.CreateDirectory(cacheRoot);
        using var bitmap = new SKBitmap(300, 150);
        bitmap.Erase(SKColors.Blue);
        using var image = SKImage.FromBitmap(bitmap);
        using var data = image.Encode(SKEncodedImageFormat.Webp, 80);
        await File.WriteAllBytesAsync(StoragePath(fullId), data.ToArray());
        await File.WriteAllBytesAsync(StoragePath(thumbId), data.ToArray());

        var service = CreateService(factory);
        var path = (await service.GetImageAsync(photoId, "thumb")).FilePath;

        Assert.Equal(StoragePath(thumbId), path);

        await using (var db = await factory.CreateDbContextAsync())
        {
            var photo = await db.ActorPhotos.SingleAsync(p => p.Id == photoId);
            Assert.NotNull(photo.AspectRatio);
            Assert.Equal(2.0, photo.AspectRatio!.Value, precision: 2);
        }
    }

    [Fact]
    public async Task GetImageAsync_OriginalVariant_ServesStoredSource_WhenPhotoHasOriginal()
    {
        using var factory = new TestDbContextFactory();
        var dataStore = new InMemoryDataStore();
        var sourceId = Guid.NewGuid();
        int photoId;

        await using (var db = await factory.CreateDbContextAsync())
        {
            var actor = new Actor { FirstName = "Yua", LastName = "Mikami" };
            db.Actors.Add(actor);
            await db.SaveChangesAsync();

            var photo = new ActorPhoto { ActorId = actor.Id, SourceStorageId = sourceId };
            db.ActorPhotos.Add(photo);
            await db.SaveChangesAsync();
            photoId = photo.Id;
        }

        await dataStore.WriteAsync(sourceId, new byte[] { 1, 2, 3 });
        var service = CreateService(factory, dataStore);

        var result = await service.GetImageAsync(photoId, "original");

        Assert.Equal(ImageServingResultKind.Stored, result.Kind);
        await using var stored = result.Object!;
        Assert.Equal($"{sourceId:N}.jpg", stored.Key);
        using var bytes = new MemoryStream();
        await stored.Content.CopyToAsync(bytes);
        Assert.Equal(new byte[] { 1, 2, 3 }, bytes.ToArray());
    }

    [Fact]
    public async Task GetImageAsync_OriginalVariant_NotFound_WhenPhotoHasNoSourceStorageId()
    {
        using var factory = new TestDbContextFactory();
        var dataStore = new InMemoryDataStore();
        int photoId;

        await using (var db = await factory.CreateDbContextAsync())
        {
            var actor = new Actor { FirstName = "Yua", LastName = "Mikami" };
            db.Actors.Add(actor);
            await db.SaveChangesAsync();

            var photo = new ActorPhoto { ActorId = actor.Id, SourceStorageId = null };
            db.ActorPhotos.Add(photo);
            await db.SaveChangesAsync();
            photoId = photo.Id;
        }

        var service = CreateService(factory, dataStore);

        var result = await service.GetImageAsync(photoId, "original");

        Assert.Equal(ImageServingResultKind.NotFound, result.Kind);
    }

    [Fact]
    public async Task GetGalleryAsync_ReportsHasOriginal_OnlyForPhotosWithSourceStorageId()
    {
        using var factory = new TestDbContextFactory();
        int actorId;
        await using (var db = await factory.CreateDbContextAsync())
        {
            var actor = new Actor { FirstName = "Yua", LastName = "Mikami" };
            db.Actors.Add(actor);
            await db.SaveChangesAsync();
            actorId = actor.Id;
            db.ActorPhotos.AddRange(
                new ActorPhoto { ActorId = actorId, SourceStorageId = Guid.NewGuid(), UploadedAt = DateTime.UtcNow },
                new ActorPhoto { ActorId = actorId, SourceStorageId = null, UploadedAt = DateTime.UtcNow.AddMinutes(-1) });
            await db.SaveChangesAsync();
        }

        var service = CreateService(factory);
        var gallery = await service.GetGalleryAsync(actorId);

        Assert.True(gallery.Photos.Single(p => p.UploadedAt == gallery.Photos.Max(x => x.UploadedAt)).HasOriginal);
        Assert.False(gallery.Photos.Single(p => p.UploadedAt == gallery.Photos.Min(x => x.UploadedAt)).HasOriginal);
    }

    [Fact]
    public async Task UploadAsync_AnimatedGif_KeepsOriginalAndServesFirstFrameAsVariants()
    {
        using var factory = new TestDbContextFactory();
        var actorId = await AddActorAsync(factory);
        var dataStore = new InMemoryDataStore();
        var service = CreateService(factory, dataStore);

        Assert.True((await service.UploadAsync(actorId, [AnimatedImageFixtures.AnimatedGif], albumId: null)).Success);

        await using var verify = await factory.CreateDbContextAsync();
        var photo = await verify.ActorPhotos.SingleAsync();
        Assert.Equal(ActorPhotoMediaKind.AnimatedImage, photo.MediaKind);
        Assert.Equal(".gif", photo.SourceExtension);
        Assert.Equal(2.0, photo.AspectRatio);
        Assert.Equal(AnimatedImageFixtures.AnimatedGif, await dataStore.ReadAsync(photo.SourceStorageId!.Value, photo.SourceExtension));

        var full = await service.GetImageAsync(photo.Id, ActorImageCacheService.VariantFull);
        Assert.True(File.Exists(full.FilePath));
        Assert.Equal(ActorPhotoMediaKind.AnimatedImage, (await service.GetGalleryAsync(actorId)).Photos.Single().MediaKind);
        Assert.Equal(ActorPhotoMediaKind.AnimatedImage, (await service.GetGlobalPhotosAsync()).Single().MediaKind);

        // "Set portrait" gets the still first frame, not the animated original.
        var portraitBytes = await service.GetPhotoBytesAsync(actorId, photo.Id);
        Assert.NotNull(portraitBytes);
        Assert.Equal("RIFF"u8.ToArray(), portraitBytes[..4]);
    }

    [Fact]
    public async Task UploadAsync_Video_StoresClipAndPosterAndIgnoresImageSizeLimit()
    {
        using var factory = new TestDbContextFactory();
        var actorId = await AddActorAsync(factory);
        var dataStore = new InMemoryDataStore();
        var ffmpeg = PosterFfmpeg();
        var service = CreateService(factory, dataStore, new ImageUploadSettings(MaxSizeMb: 1), ffmpeg: ffmpeg);
        var clip = AnimatedImageFixtures.Mp4Header.Concat(new byte[2 * 1024 * 1024]).ToArray();

        var result = await service.UploadAsync(actorId, [clip], albumId: null);

        Assert.True(result.Success, result.ErrorMessage);
        await using var verify = await factory.CreateDbContextAsync();
        var photo = await verify.ActorPhotos.SingleAsync();
        Assert.Equal(ActorPhotoMediaKind.Video, photo.MediaKind);
        Assert.Equal(".mp4", photo.SourceExtension);
        Assert.Equal(2.0, photo.AspectRatio);
        Assert.Equal(clip, await dataStore.ReadAsync(photo.SourceStorageId!.Value, photo.SourceExtension));
        // The poster is made at upload, while the clip is a local file.
        Assert.True(File.Exists(StoragePath(photo.ThumbStorageId)));
        Assert.True(File.Exists(StoragePath(photo.FullStorageId)));

        var original = await service.GetImageAsync(photo.Id, ActorPhotoService.VariantOriginal);
        await using (original.Object)
        {
            Assert.Equal(ImageServingResultKind.Stored, original.Kind);
            Assert.EndsWith(".mp4", original.Object!.Key);
        }
    }

    [Fact]
    public async Task GetImageAsync_Video_RebuildsPosterFromStoredClip()
    {
        using var factory = new TestDbContextFactory();
        var actorId = await AddActorAsync(factory);
        var dataStore = new InMemoryDataStore();
        var ffmpeg = PosterFfmpeg();
        var service = CreateService(factory, dataStore, ffmpeg: ffmpeg);
        Assert.True((await service.UploadAsync(actorId, [AnimatedImageFixtures.WebmHeader], albumId: null)).Success);
        await using var verify = await factory.CreateDbContextAsync();
        var photo = await verify.ActorPhotos.SingleAsync();
        File.Delete(StoragePath(photo.ThumbStorageId));
        File.Delete(StoragePath(photo.FullStorageId));

        var thumb = await service.GetImageAsync(photo.Id, ActorImageCacheService.VariantThumb);

        Assert.Equal(StoragePath(photo.ThumbStorageId), thumb.FilePath);
        Assert.True(File.Exists(thumb.FilePath));
        await ffmpeg.Received(2).ExtractFrameWebpAsync(Arg.Any<string>(), 0, false, Arg.Any<string>(), Arg.Any<CancellationToken>());
        await ffmpeg.Received(1).ExtractFrameWebpAsync(Arg.Is<string>(path => path.EndsWith(".webm")), 0, false, Arg.Any<string>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task UploadAsync_Video_FailsWithoutFfmpegAndKeepsNothing()
    {
        using var factory = new TestDbContextFactory();
        var actorId = await AddActorAsync(factory);
        var dataStore = new InMemoryDataStore();
        var service = CreateService(factory, dataStore);

        var result = await service.UploadAsync(actorId, [AnimatedImageFixtures.AnimatedGif, AnimatedImageFixtures.Mp4Header], albumId: null);

        Assert.False(result.Success);
        Assert.Contains("ffmpeg", result.ErrorMessage);
        await using var verify = await factory.CreateDbContextAsync();
        Assert.Empty(verify.ActorPhotos);
        Assert.Equal(0, dataStore.StagedCount);
        Assert.Equal(0, dataStore.Count);
    }

    [Fact]
    public async Task GetPhotoBytesAsync_SingleFrameGif_ReturnsWebpForThePortrait()
    {
        using var factory = new TestDbContextFactory();
        var actorId = await AddActorAsync(factory);
        var service = CreateService(factory, new InMemoryDataStore());
        Assert.True((await service.UploadAsync(actorId, [AnimatedImageFixtures.SingleFrameGif], albumId: null)).Success);
        await using var verify = await factory.CreateDbContextAsync();
        var photo = await verify.ActorPhotos.SingleAsync();
        Assert.Equal(ActorPhotoMediaKind.Still, photo.MediaKind);
        Assert.Equal(".gif", photo.SourceExtension);

        var portraitBytes = await service.GetPhotoBytesAsync(actorId, photo.Id);

        // A portrait's original must be JPEG, PNG or WebP (ActorImageDataStore rejects a GIF).
        Assert.NotNull(portraitBytes);
        Assert.Equal("RIFF"u8.ToArray(), portraitBytes[..4]);
    }

    [Fact]
    public async Task UploadAsync_Video_StagingFailure_RemovesItsPosterVariants()
    {
        using var factory = new TestDbContextFactory();
        var actorId = await AddActorAsync(factory);
        var dataStore = Substitute.For<IActorImageDataStore>();
        dataStore.StageAsync(Arg.Any<Guid>(), Arg.Any<Stream>(), Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns<Task>(_ => throw new IOException("disk full"));
        var logger = new ListLogger<ActorPhotoService>();
        var service = CreateService(factory, dataStore, ffmpeg: PosterFfmpeg(), logger: logger);

        var clip = AnimatedImageFixtures.Mp4Header;
        var result = await service.UploadAsync(actorId, [new ActorPhotoUploadItem(() => new MemoryStream(clip), clip.Length, "private name.mp4")], albumId: null);

        Assert.False(result.Success);
        var (level, message, exception) = Assert.Single(logger.Entries);
        Assert.Equal(LogLevel.Warning, level);
        Assert.Contains($"actor {actorId}", message);
        Assert.DoesNotContain("private name", message);
        Assert.IsType<IOException>(exception);
        await using var verify = await factory.CreateDbContextAsync();
        Assert.Empty(verify.ActorPhotos);
        Assert.False(Directory.Exists(cacheRoot) && Directory.EnumerateFiles(cacheRoot, "*", SearchOption.AllDirectories).Any());
        dataStore.Received().DeleteStaged(Arg.Any<Guid>());
    }

    // A gallery photo from before originals were kept has only a copy of its cached WebP: it isn't offered as the original.
    [Fact]
    public async Task GetGalleryAsync_ACacheCopyIsNotAnOriginal()
    {
        using var factory = new TestDbContextFactory();
        var actorId = await AddActorAsync(factory);
        await using (var db = await factory.CreateDbContextAsync())
        {
            foreach (var extension in new[] { ".jpg", null, StoredCacheCopy.Extension })
            {
                db.ActorPhotos.Add(new ActorPhoto { ActorId = actorId, SourceStorageId = Guid.NewGuid(), SourceExtension = extension });
            }
            db.ActorPhotos.Add(new ActorPhoto { ActorId = actorId });
            await db.SaveChangesAsync();
        }
        var service = CreateService(factory);

        Assert.Equal([true, true, false, false], (await service.GetGalleryAsync(actorId)).Photos.OrderBy(p => p.Id).Select(p => p.HasOriginal));
        Assert.Equal([true, true, false, false], (await service.GetGlobalPhotosAsync()).OrderBy(p => p.Id).Select(p => p.HasOriginal));
    }

    private static async Task<int> AddActorAsync(TestDbContextFactory factory)
    {
        await using var db = await factory.CreateDbContextAsync();
        var actor = new Actor { FirstName = "Yua", LastName = "Mikami" };
        db.Actors.Add(actor);
        await db.SaveChangesAsync();
        return actor.Id;
    }

    /// <summary>An ffmpeg whose frame extraction writes a 4x2 PNG poster to the requested output path.</summary>
    private static IFfmpegClient PosterFfmpeg()
    {
        var poster = TestImages.Png(4, 2);

        var ffmpeg = Substitute.For<IFfmpegClient>();
        ffmpeg.ExtractFrameWebpAsync(Arg.Any<string>(), Arg.Any<double>(), Arg.Any<bool>(), Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                Assert.True(File.Exists(call.ArgAt<string>(0)));
                File.WriteAllBytes(call.ArgAt<string>(3), poster);
                return FfmpegRunResult.Ok();
            });
        return ffmpeg;
    }

    private ActorPhotoService CreateService(TestDbContextFactory factory, IActorImageDataStore? dataStore = null, ImageUploadSettings? uploadSettings = null, IImageCacheMaintenanceService? cacheMaintenance = null, IFfmpegClient? ffmpeg = null, ILogger<ActorPhotoService>? logger = null)
    {
        var cache = Substitute.For<ILocalImageCache>();
        cache.QualityFull.Returns(ImageConverter.WebPQualityFull);
        cache.QualityThumb.Returns(ImageConverter.WebPQualityThumb);
        cache.GetStoragePath(Arg.Any<Guid>()).Returns(call => StoragePath(call.Arg<Guid>()));
        return TestServices.ActorPhotoService(factory, cache, dataStore, uploadSettings, cacheMaintenance, ffmpeg, logger);
    }

    private string StoragePath(Guid id) => Path.Combine(cacheRoot, id.ToString("N") + ".webp");

    private sealed class InMemoryDataStore : IActorImageDataStore
    {
        public Task<string> WriteCacheCopyAsync(Guid storageId, byte[] webpBytes, CancellationToken ct = default) => throw new NotSupportedException();
        public string StagingPath => "";

        private readonly Dictionary<Guid, byte[]> files = [];
        private readonly Dictionary<Guid, byte[]> staged = [];
        private readonly Dictionary<Guid, string> extensions = [];

        public Task<string> WriteAsync(Guid storageId, ReadOnlyMemory<byte> bytes, CancellationToken ct = default)
        {
            files[storageId] = bytes.ToArray();
            return Task.FromResult(".jpg");
        }

        public Task<string> StageAsync(Guid storageId, ReadOnlyMemory<byte> bytes, CancellationToken ct = default)
        {
            staged[storageId] = bytes.ToArray();
            return Task.FromResult(".jpg");
        }

        public async Task StageAsync(Guid storageId, Stream content, string extension, CancellationToken ct = default)
        {
            using var memory = new MemoryStream();
            await content.CopyToAsync(memory, ct);
            staged[storageId] = memory.ToArray();
            extensions[storageId] = extension;
        }

        public string? ExtensionOf(Guid storageId) => extensions.GetValueOrDefault(storageId);

        public Task CommitAsync(Guid storageId, CancellationToken ct = default)
        {
            if (staged.Remove(storageId, out var bytes))
            {
                files[storageId] = bytes;
            }
            return Task.CompletedTask;
        }

        public void DeleteStaged(Guid storageId) => staged.Remove(storageId);

        public void PurgeStaging() => staged.Clear();

        public int Reads { get; private set; }

        /// <summary>Awaited by every read of an original.</summary>
        public Task ReadGate { get; set; } = Task.CompletedTask;

        public async Task<byte[]?> ReadAsync(Guid storageId, string? extension, CancellationToken ct = default)
        {
            Reads++;
            await ReadGate;
            return files.GetValueOrDefault(storageId);
        }

        public Task DeleteAsync(Guid storageId, string? extension, CancellationToken ct = default)
        {
            files.Remove(storageId);
            return Task.CompletedTask;
        }

        public int Count => files.Count;

        public int StagedCount => staged.Count;

        public Task<StoredObject?> OpenReadAsync(Guid storageId, string? extension, CancellationToken ct = default) =>
            Task.FromResult(files.TryGetValue(storageId, out var bytes)
                ? new StoredObject($"{storageId:N}{extensions.GetValueOrDefault(storageId, ".jpg")}", new MemoryStream(bytes), bytes.Length, DateTimeOffset.UnixEpoch, "\"test\"")
                : null);

        public Task<bool> ExistsAsync(Guid storageId, string? extension, CancellationToken ct = default) => Task.FromResult(files.ContainsKey(storageId));

        public IAsyncEnumerable<StoredActorImageSource> ListAsync(CancellationToken ct = default) =>
            files.Keys.Select(id => new StoredActorImageSource(id, ".jpg", DateTimeOffset.UnixEpoch)).ToAsyncEnumerable();
    }

    private async Task<(ActorPhotoService Service, InMemoryDataStore Store, ActorPhoto Photo)> UploadOneAsync(
        TestDbContextFactory factory, IImageCacheMaintenanceService? cacheMaintenance = null)
    {
        var actorId = (await factory.AddAsync(new Actor { FirstName = "Yua", LastName = "Mikami" })).Id;
        var store = new InMemoryDataStore();
        var service = CreateService(factory, store, cacheMaintenance: cacheMaintenance);
        Assert.True((await service.UploadAsync(actorId, [TestImages.Png(300, 200, SKColors.Red)], albumId: null)).Success);
        await using var db = await factory.CreateDbContextAsync();
        return (service, store, await db.ActorPhotos.AsNoTracking().SingleAsync());
    }

    public static TheoryData<byte[]> UnconvertibleOriginals => TestImages.Unconvertible;

    // Stored directly: an upload would refuse it.
    private async Task<(ActorPhotoService Service, ActorPhoto Photo)> StoreUnconvertibleAsync(
        TestDbContextFactory factory, byte[] original, string extension = ".png")
    {
        var store = new InMemoryDataStore();
        var sourceId = Guid.NewGuid();
        await store.StageAsync(sourceId, new MemoryStream(original), extension);
        await store.CommitAsync(sourceId);
        var photo = await factory.AddAsync(new ActorPhoto
        {
            ActorId = await AddActorAsync(factory),
            ThumbStorageId = Guid.NewGuid(),
            FullStorageId = Guid.NewGuid(),
            SourceStorageId = sourceId,
            SourceExtension = extension,
        });
        return (CreateService(factory, store), photo);
    }

    [Theory]
    [MemberData(nameof(UnconvertibleOriginals))]
    public async Task GetImageAsync_UnconvertibleOriginal_IsNotFound(byte[] original)
    {
        using var factory = new TestDbContextFactory();
        var (service, photo) = await StoreUnconvertibleAsync(factory, original);

        Assert.Equal(ImageServingResultKind.NotFound, (await service.GetImageAsync(photo.Id, ActorImageCacheService.VariantThumb)).Kind);
        Assert.Equal(ImageServingResultKind.NotFound, (await service.GetImageAsync(photo.Id, ActorImageCacheService.VariantFull)).Kind);
    }

    [Theory]
    [MemberData(nameof(UnconvertibleOriginals))]
    public async Task GetImageAsync_UnconvertibleOriginal_StillServesACachedThumb(byte[] original)
    {
        using var factory = new TestDbContextFactory();
        var (service, photo) = await StoreUnconvertibleAsync(factory, original);
        // The cache cleanup removes files one by one, so the thumb can outlast the full image.
        Directory.CreateDirectory(Path.GetDirectoryName(StoragePath(photo.ThumbStorageId))!);
        await File.WriteAllBytesAsync(StoragePath(photo.ThumbStorageId), [1]);

        Assert.Equal(StoragePath(photo.ThumbStorageId), (await service.GetImageAsync(photo.Id, ActorImageCacheService.VariantThumb)).FilePath);
        Assert.Equal(ImageServingResultKind.NotFound, (await service.GetImageAsync(photo.Id, ActorImageCacheService.VariantFull)).Kind);
    }

    [Theory]
    [MemberData(nameof(UnconvertibleOriginals))]
    public async Task GetPhotoBytesAsync_UnconvertibleGif_IsNull(byte[] original)
    {
        using var factory = new TestDbContextFactory();
        var (service, photo) = await StoreUnconvertibleAsync(factory, original, ".gif");

        Assert.Null(await service.GetPhotoBytesAsync(photo.ActorId, photo.Id));
    }

    [Fact]
    public async Task GetImageAsync_ForThumbAndFullAtOnce_ConvertsOnce()
    {
        using var factory = new TestDbContextFactory();
        var (service, store, photo) = await UploadOneAsync(factory);
        var gate = new TaskCompletionSource();
        store.ReadGate = gate.Task;

        var thumb = service.GetImageAsync(photo.Id, ActorImageCacheService.VariantThumb);
        var full = service.GetImageAsync(photo.Id, ActorImageCacheService.VariantFull);
        gate.SetResult();

        Assert.Equal(StoragePath(photo.ThumbStorageId), (await thumb).FilePath);
        Assert.Equal(StoragePath(photo.FullStorageId), (await full).FilePath);
        Assert.Equal(1, store.Reads);
    }

    [Fact]
    public async Task GetImageAsync_WhenTheViewerLeavesWhileTheFilesAreWritten_LeavesNoPartialFile()
    {
        using var factory = new TestDbContextFactory();
        using var cts = new CancellationTokenSource();
        var maintenance = Substitute.For<IImageCacheMaintenanceService>();
        // Reported after each file, so this is between the thumb and the full image.
        maintenance.When(m => m.ReportWritten(Arg.Any<long>())).Do(_ => cts.Cancel());
        var (service, store, photo) = await UploadOneAsync(factory, maintenance);

        // The viewer may still get the image, when it was done before the cancellation reached them.
        await Record.ExceptionAsync(() => service.GetImageAsync(photo.Id, ActorImageCacheService.VariantFull, cts.Token));

        Assert.True(cts.IsCancellationRequested);
        // Joins the conversion if it is still running.
        var (thumb, full) = await service.GetOrCreateBothAsync(photo.Id);
        Assert.Equal(1, store.Reads);
        Assert.False(WebPFile.IsTruncated(thumb!));
        Assert.False(WebPFile.IsTruncated(full!));
        Assert.Equal(new[] { thumb!, full! }.Order(), Directory.GetFiles(cacheRoot).Order());
    }

    [Fact]
    public async Task GetOrCreateBothAsync_ReplacesAFileInOneStep_SoAnOpenReaderKeepsTheWholeOldOne()
    {
        using var factory = new TestDbContextFactory();
        var (service, _, photo) = await UploadOneAsync(factory);
        byte[] old = [.. Enumerable.Repeat((byte)1, 64 * 1024)];
        Directory.CreateDirectory(cacheRoot);
        await File.WriteAllBytesAsync(StoragePath(photo.ThumbStorageId), old);

        await using var reader = new FileStream(StoragePath(photo.ThumbStorageId), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        await service.GetOrCreateBothAsync(photo.Id);

        using var read = new MemoryStream();
        await reader.CopyToAsync(read);
        Assert.Equal(old, read.ToArray());
        Assert.NotEqual(old, await File.ReadAllBytesAsync(StoragePath(photo.ThumbStorageId)));
    }

    [Theory]
    [InlineData(true, 0)]
    [InlineData(true, 40)]
    [InlineData(false, 0)]
    [InlineData(false, 40)]
    public async Task GetOrRepairBothAsync_ConvertsATruncatedFileAgain(bool thumb, int bytesLeft)
    {
        using var factory = new TestDbContextFactory();
        var (service, store, photo) = await UploadOneAsync(factory);
        await service.GetOrCreateBothAsync(photo.Id);
        var path = StoragePath(thumb ? photo.ThumbStorageId : photo.FullStorageId);
        var whole = await File.ReadAllBytesAsync(path);
        await File.WriteAllBytesAsync(path, whole[..bytesLeft]);

        await service.GetOrRepairBothAsync(photo.Id);
        await service.GetOrRepairBothAsync(photo.Id);

        Assert.Equal(whole, await File.ReadAllBytesAsync(path));
        // The upload's first conversion and the repair; the second run finds nothing to do.
        Assert.Equal(2, store.Reads);
    }

    [Theory]
    [InlineData(true)] // the only stored copy was made from the truncated file
    [InlineData(false)]
    public async Task GetOrRepairBothAsync_WithoutAUsableOriginal_KeepsTheTruncatedFile(bool hasTruncatedCopy)
    {
        using var factory = new TestDbContextFactory();
        var (service, store, photo) = await UploadOneAsync(factory);
        await service.GetOrCreateBothAsync(photo.Id);
        var path = StoragePath(photo.FullStorageId);
        var truncated = (await File.ReadAllBytesAsync(path))[..40];
        await File.WriteAllBytesAsync(path, truncated);
        await store.DeleteAsync(photo.SourceStorageId!.Value, photo.SourceExtension);
        if (hasTruncatedCopy) await store.WriteAsync(photo.SourceStorageId.Value, truncated);

        var (thumbPath, fullPath, _) = await service.GetOrRepairBothAsync(photo.Id);

        Assert.Equal((StoragePath(photo.ThumbStorageId), path), (thumbPath, fullPath));
        Assert.Equal(truncated, await File.ReadAllBytesAsync(path));
    }

    // #671: the Image Cache task hands in rows it read a while ago.
    [Fact]
    public async Task GetOrRepairBothAsync_GivenAnOutdatedRow_ConvertsIntoTheFilesOfTheCurrentOne()
    {
        using var factory = new TestDbContextFactory();
        var (service, _, known) = await UploadOneAsync(factory);
        var (thumb, full) = (Guid.NewGuid(), Guid.NewGuid());
        await using (var db = await factory.CreateDbContextAsync())
        {
            await db.ActorPhotos.ExecuteUpdateAsync(set => set.SetProperty(p => p.ThumbStorageId, thumb).SetProperty(p => p.FullStorageId, full));
        }

        Assert.Equal((StoragePath(thumb), StoragePath(full), false), await service.GetOrRepairBothAsync(known.Id, known: known));

        Assert.True(File.Exists(StoragePath(thumb)) && File.Exists(StoragePath(full)));
        Assert.False(File.Exists(StoragePath(known.ThumbStorageId)) || File.Exists(StoragePath(known.FullStorageId)));
    }

    [Fact]
    public async Task GetOrRepairBothAsync_GivenTheRowOfAPhotoDeletedSince_WritesNothing()
    {
        using var factory = new TestDbContextFactory();
        var (service, store, known) = await UploadOneAsync(factory);
        await using (var db = await factory.CreateDbContextAsync()) await db.ActorPhotos.ExecuteDeleteAsync();

        Assert.Equal((null, null, false), await service.GetOrRepairBothAsync(known.Id, known: known));

        Assert.False(File.Exists(StoragePath(known.ThumbStorageId)) || File.Exists(StoragePath(known.FullStorageId)));
        Assert.Equal(0, store.Reads);
    }

    [Theory]
    [InlineData(true)] // a file cut off while it was written
    [InlineData(false)] // no aspect ratio stored yet
    public async Task GetOrRepairBothAsync_GivenARowThatNeedsWork_StillDoesIt(bool truncated)
    {
        using var factory = new TestDbContextFactory();
        var (service, _, known) = await UploadOneAsync(factory);
        await service.GetOrCreateBothAsync(known.Id);
        var path = StoragePath(known.FullStorageId);
        var whole = await File.ReadAllBytesAsync(path);
        if (truncated) await File.WriteAllBytesAsync(path, whole[..40]);
        else
        {
            known.AspectRatio = null;
            await using var db = await factory.CreateDbContextAsync();
            await db.ActorPhotos.ExecuteUpdateAsync(set => set.SetProperty(p => p.AspectRatio, (double?)null));
        }

        await service.GetOrRepairBothAsync(known.Id, known: known);

        Assert.Equal(whole, await File.ReadAllBytesAsync(path));
        await using var verify = await factory.CreateDbContextAsync();
        Assert.Equal(1.5, (await verify.ActorPhotos.SingleAsync()).AspectRatio);
    }

    [Fact]
    public async Task CreateAlbumAsync_ANameInAnotherCasing_IsTaken_ButOnlyForThatActor()
    {
        using var factory = new TestDbContextFactory();
        var (mine, other) = (new Actor { FirstName = "Yua", LastName = "Mikami" }, new Actor { FirstName = "Yui", LastName = "Hatano" });
        await factory.AddRangeAsync(mine, other);
        var service = CreateService(factory);
        var album = (await service.CreateAlbumAsync(mine.Id, "Portraits")).Album!;

        var (refused, none) = await service.CreateAlbumAsync(mine.Id, " portraits ");

        Assert.Equal(new ActorAlbumNameTaken(album.Id), refused);
        Assert.Null(none);
        Assert.Equal("Portraits", Assert.Single(await service.GetAlbumsAsync(mine.Id)).Name);
        Assert.True((await service.CreateAlbumAsync(other.Id, "portraits")).Result.Success);
    }

    [Fact]
    public async Task CreateAlbumAsync_TheNameTakenJustBeforeTheSave_NamesTheAlbumThatHasIt()
    {
        var before = new BeforeNextSave();
        using var factory = new TestDbContextFactory(before);
        var actor = await factory.AddAsync(new Actor { FirstName = "Yua", LastName = "Mikami" });
        ActorAlbum? first = null;
        before.Do(async () => first = await factory.AddAsync(new ActorAlbum { ActorId = actor.Id, Name = "Portraits" }));

        var (result, album) = await CreateService(factory).CreateAlbumAsync(actor.Id, "Portraits");

        Assert.Equal(new ActorAlbumNameTaken(first!.Id), result);
        Assert.Null(album);
        Assert.Single(await CreateService(factory).GetAlbumsAsync(actor.Id));
    }

    [Fact]
    public async Task RenameAlbumAsync_TakesAnotherCasingOfItsOwnName_ButNotOfAnotherAlbums()
    {
        using var factory = new TestDbContextFactory();
        var actor = await factory.AddAsync(new Actor { FirstName = "Yua", LastName = "Mikami" });
        var service = CreateService(factory);
        var portraits = (await service.CreateAlbumAsync(actor.Id, "Portraits")).Album!;
        var events = (await service.CreateAlbumAsync(actor.Id, "Events")).Album!;

        Assert.Equal(new ActorAlbumNameTaken(portraits.Id), await service.RenameAlbumAsync(actor.Id, events.Id, "PORTRAITS"));
        Assert.True((await service.RenameAlbumAsync(actor.Id, portraits.Id, "portraits")).Success);

        Assert.Equal(["Events", "portraits"], (await service.GetAlbumsAsync(actor.Id)).Select(a => a.Name).Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task RenameAlbumAsync_TheNameTakenJustBeforeTheSave_NamesTheAlbumThatHasIt()
    {
        var before = new BeforeNextSave();
        using var factory = new TestDbContextFactory(before);
        var actor = await factory.AddAsync(new Actor { FirstName = "Yua", LastName = "Mikami" });
        var album = await factory.AddAsync(new ActorAlbum { ActorId = actor.Id, Name = "Events" });
        ActorAlbum? first = null;
        before.Do(async () => first = await factory.AddAsync(new ActorAlbum { ActorId = actor.Id, Name = "Portraits" }));

        var result = await CreateService(factory).RenameAlbumAsync(actor.Id, album.Id, "Portraits");

        Assert.Equal(new ActorAlbumNameTaken(first!.Id), result);
    }

    // In one test, so that no control character ends up in a test's name.
    [Fact]
    public async Task AnAlbumsName_HasToBeOnOneLine_AndUpTo100Characters()
    {
        using var factory = new TestDbContextFactory();
        var actor = await factory.AddAsync(new Actor { FirstName = "Yua", LastName = "Mikami" });
        var service = CreateService(factory);
        var album = (await service.CreateAlbumAsync(actor.Id, $" {new string('x', 100)} ")).Album!;

        foreach (var (name, reason) in new[]
        {
            ("One\nTwo", "An album's name can't contain a line break."),
            ("One\u2028Two", "An album's name can't contain a line break."),
            ("One\u0007Two", "An album's name can't contain a control character (U+0007)."),
            (new string('y', 101), "Album names can be at most 100 characters."),
        })
        {
            var (created, none) = await service.CreateAlbumAsync(actor.Id, name);
            var renamed = await service.RenameAlbumAsync(actor.Id, album.Id, name);

            Assert.Null(none);
            Assert.Equal((false, reason), (created.Success, created.ErrorMessage));
            Assert.Equal((false, reason), (renamed.Success, renamed.ErrorMessage));
        }
        Assert.Equal(album.Name, Assert.Single(await service.GetAlbumsAsync(actor.Id)).Name);
    }

    // Earlier versions took any name.
    [Fact]
    public async Task RenameAlbumAsync_AnAlbumWithALineBreakInItsName_KeepsItOrGetsAnother()
    {
        using var factory = new TestDbContextFactory();
        var actor = await factory.AddAsync(new Actor { FirstName = "Yua", LastName = "Mikami" });
        var album = await factory.AddAsync(new ActorAlbum { ActorId = actor.Id, Name = "One\nTwo" });
        var service = CreateService(factory);

        Assert.True((await service.RenameAlbumAsync(actor.Id, album.Id, "One\nTwo")).Success);
        Assert.False((await service.RenameAlbumAsync(actor.Id, album.Id, "One\nThree")).Success);
        Assert.True((await service.RenameAlbumAsync(actor.Id, album.Id, "One")).Success);
        Assert.Equal("One", Assert.Single(await service.GetAlbumsAsync(actor.Id)).Name);
    }

    // Earlier versions let an actor have both.
    [Fact]
    public async Task AlbumsThatDifferOnlyInCase_KeepWorking()
    {
        using var factory = new TestDbContextFactory();
        var actor = await factory.AddAsync(new Actor { FirstName = "Yua", LastName = "Mikami" });
        var upper = await factory.AddAsync(new ActorAlbum { ActorId = actor.Id, Name = "Portraits" });
        var lower = await factory.AddAsync(new ActorAlbum { ActorId = actor.Id, Name = "portraits" });
        var service = CreateService(factory);

        // The one spelled the same is named, else the older one.
        Assert.Equal(new ActorAlbumNameTaken(lower.Id), (await service.CreateAlbumAsync(actor.Id, "portraits")).Result);
        Assert.Equal(new ActorAlbumNameTaken(upper.Id), (await service.CreateAlbumAsync(actor.Id, "PORTRAITS")).Result);

        Assert.True((await service.RenameAlbumAsync(actor.Id, lower.Id, "portraits")).Success);
        Assert.Equal(new ActorAlbumNameTaken(upper.Id), await service.RenameAlbumAsync(actor.Id, lower.Id, "Portraits"));
        Assert.True((await service.RenameAlbumAsync(actor.Id, lower.Id, "PORTRAITS")).Success);
        Assert.True((await service.RenameAlbumAsync(actor.Id, lower.Id, "Events")).Success);
        Assert.Equal(["Events", "Portraits"], (await service.GetAlbumsAsync(actor.Id)).Select(a => a.Name).Order(StringComparer.Ordinal));
    }

    // API-8 and API-12 (#293): the API checks and answers with these instead of reading the whole gallery.
    [Fact]
    public async Task UploadAsync_AnswersTheIdsItAdded_WhichGetPhotosAsyncReadsBackNewestFirst()
    {
        using var factory = new TestDbContextFactory();
        var (mine, other) = (new Actor { FirstName = "Yua", LastName = "Mikami" }, new Actor { FirstName = "Yui", LastName = "Hatano" });
        await factory.AddRangeAsync(mine, other);
        var service = CreateService(factory);
        var (_, album) = await service.CreateAlbumAsync(mine.Id, "Events");
        await service.CreateAlbumAsync(mine.Id, "Another");
        var earlier = await service.UploadAsync(mine.Id, [TestImages.Png(20, 10)], null);

        var added = await service.UploadAsync(mine.Id, [TestImages.Png(20, 10), TestImages.Png(10, 20)], album!.Id);

        Assert.True(added.Success);
        Assert.Equal(2, added.PhotoIds.Distinct().Count());
        Assert.DoesNotContain(Assert.Single(earlier.PhotoIds), added.PhotoIds);
        var gallery = await service.GetGalleryAsync(mine.Id);
        Assert.Equal(gallery.Photos.Where(p => added.PhotoIds.Contains(p.Id)), await service.GetPhotosAsync(mine.Id, added.PhotoIds));
        Assert.Equal(gallery.Albums, await service.GetAlbumsAsync(mine.Id));
        Assert.Equal(["Another", "Events"], gallery.Albums.Select(a => a.Name));

        Assert.True(await service.OwnsPhotoAsync(mine.Id, added.PhotoIds[0]));
        Assert.False(await service.OwnsPhotoAsync(other.Id, added.PhotoIds[0]));
        Assert.True(await service.OwnsAlbumAsync(mine.Id, album.Id));
        Assert.False(await service.OwnsAlbumAsync(other.Id, album.Id));
        Assert.Empty(await service.GetPhotosAsync(other.Id, added.PhotoIds));
        Assert.Empty((await service.UploadAsync(mine.Id, Array.Empty<byte[]>(), null)).PhotoIds);
    }
}
