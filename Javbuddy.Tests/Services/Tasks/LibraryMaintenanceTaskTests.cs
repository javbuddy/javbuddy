using Javbuddy.Models;
using Javbuddy.Services.Images;
using Javbuddy.Services.Infrastructure;
using Javbuddy.Services.Movies;
using Javbuddy.Services.Tasks;
using Javbuddy.Tests.TestSupport;
using SkiaSharp;

namespace Javbuddy.Tests.Services.Tasks;

public class LibraryMaintenanceTaskTests
{
    [Fact]
    public async Task RunAsync_DeletesAnOldUnreferencedOriginal_ButKeepsReferencedAndNewOnes()
    {
        // An original no ActorImage or ActorPhoto row references is deleted once a
        // day old; a new one may belong to a save that hasn't written its row yet.
        using var factory = new TestDbContextFactory();
        var stores = new InMemoryObjectStoreProvider();
        var objects = stores.Get(ObjectStoreArea.ActorImages);
        // Its own staging folder: the constructor purges it, and nothing here stages.
        var dataStore = new ActorImageDataStore(stores, Path.Combine(Path.GetTempPath(), $"javbuddy-test-staging-{Guid.NewGuid():N}"));

        var imageSourceId = Guid.NewGuid();
        var photoSourceId = Guid.NewGuid();
        var oldOrphanId = Guid.NewGuid();
        var newOrphanId = Guid.NewGuid();
        var keys = new Dictionary<Guid, string>();
        foreach (var id in new[] { imageSourceId, photoSourceId, oldOrphanId, newOrphanId })
        {
            await dataStore.WriteAsync(id, CreatePngBytes());
            keys[id] = Assert.Single(objects.Keys, k => k.Contains(id.ToString("N"), StringComparison.Ordinal));
        }
        var twoDaysAgo = DateTimeOffset.UtcNow.AddDays(-2);
        objects.SetLastModified(keys[imageSourceId], twoDaysAgo);
        objects.SetLastModified(keys[photoSourceId], twoDaysAgo);
        objects.SetLastModified(keys[oldOrphanId], twoDaysAgo);

        using (var db = factory.CreateDbContext())
        {
            var actor = new Actor { FirstName = "Someone" };
            db.Actors.Add(actor);
            db.SaveChanges();
            db.ActorImages.Add(new ActorImage { ActorId = actor.Id, SourceMovieCode = "ABC-123", Variant = "full", StorageId = Guid.NewGuid(), SourceStorageId = imageSourceId, SourceExtension = ".png" });
            db.ActorPhotos.Add(new ActorPhoto { ActorId = actor.Id, ThumbStorageId = Guid.NewGuid(), FullStorageId = Guid.NewGuid(), SourceStorageId = photoSourceId, SourceExtension = ".png" });
            db.SaveChanges();
        }

        var summary = await new LibraryMaintenanceTask(factory, dataStore, new MovieCoverStore(stores)).RunAsync(CancellationToken.None, new Progress<TaskProgress>());

        Assert.True(await dataStore.ExistsAsync(imageSourceId, ".png"), "an original an actor image references must be kept");
        Assert.True(await dataStore.ExistsAsync(photoSourceId, ".png"), "an original an actor photo references must be kept");
        Assert.True(await dataStore.ExistsAsync(newOrphanId, ".png"), "a new unreferenced original may be an in-flight save and must be kept");
        Assert.False(await dataStore.ExistsAsync(oldOrphanId, ".png"), "an old unreferenced original should be deleted");
        Assert.Equal("checked 4 actor image originals and 0 cover crops, deleted 1 unreferenced", summary);
    }

    [Fact]
    public async Task RunAsync_DeletesOldCoverCropsOfMoviesThatAreGone()
    {
        using var factory = new TestDbContextFactory();
        var stores = new InMemoryObjectStoreProvider();
        var objects = stores.Get(ObjectStoreArea.MovieCovers);
        var covers = new MovieCoverStore(stores);
        await covers.SaveAsync("ABC-123", [1]);
        await covers.SaveCacheCopyAsync("ABC-124", [1]);
        await covers.SaveAsync("GONE-1", [1]);
        await covers.SaveCacheCopyAsync("GONE-2", [1]);
        foreach (var key in objects.Keys.ToList()) objects.SetLastModified(key, DateTimeOffset.UtcNow.AddDays(-2));
        await covers.SaveAsync("JUST-GONE", [1]);
        using (var db = factory.CreateDbContext())
        {
            // Codes ignore case, and so must their crops.
            db.Movies.AddRange(new Movie { Code = "abc-123" }, new Movie { Code = "ABC-124" });
            db.SaveChanges();
        }

        var summary = await new LibraryMaintenanceTask(factory, TestServices.ActorImageDataStore(stores), covers).RunAsync(CancellationToken.None, new Progress<TaskProgress>());

        Assert.Equal(["ABC-123.jpg", "ABC-124.copy.webp", "JUST-GONE.jpg"], objects.Keys.Order());
        Assert.Equal("checked 0 actor image originals and 5 cover crops, deleted 2 unreferenced", summary);
    }

    private static byte[] CreatePngBytes()
    {
        using var bitmap = new SKBitmap(1, 1);
        using var image = SKImage.FromBitmap(bitmap);
        using var data = image.Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }
}
