using System.Data.Common;
using Javbuddy.Data;
using Javbuddy.Models;
using Javbuddy.Services.Actors;
using Javbuddy.Services.Images;
using Javbuddy.Services.Infrastructure;
using Javbuddy.Tests.TestSupport;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using NSubstitute;
using SkiaSharp;

namespace Javbuddy.Tests.Services.Actors;

/// <summary>Merging and deleting an actor with real image files: nothing is lost when the change can't be saved, and nothing
/// is left behind when it can.</summary>
public sealed class ActorImageFilesTests : IDisposable
{
    private readonly BeforeNextSave nextSave = new();
    private readonly TestDbContextFactory factory;
    private readonly TempImageCache cache = new();
    private readonly InMemoryObjectStoreProvider stores = new();
    private readonly ActorImageCacheService images;
    private readonly ActorPhotoService photos;

    public ActorImageFilesTests()
    {
        factory = new TestDbContextFactory(nextSave);
        var store = TestServices.ActorImageDataStore(stores);
        images = TestServices.ActorImageCacheService(Substitute.For<ITestLocalLibrary>(), cache, factory, Substitute.For<IImageCacheMaintenanceService>(), dataStore: store);
        photos = TestServices.ActorPhotoService(factory, cache, store);
    }

    public void Dispose()
    {
        cache.Dispose();
        factory.Dispose();
    }

    [Fact]
    public async Task DeletingAnActor_DeletesTheirFilesOnlyOnceItIsSaved()
    {
        var actor = await factory.AddAsync(new Actor { FirstName = "Yui", LastName = "Hatano" });
        await AddPortraitAsync(actor.Id);
        await AddPhotoAsync(actor.Id);
        var service = TestServices.ActorService(factory, images, actorPhotoService: photos);

        await AssertKeepsEverythingAsync(() => service.DeleteAsync(actor.Id), FailWhenDeleting<Actor>);
        await service.DeleteAsync(actor.Id);

        Assert.Empty((await StateAsync()).All);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DeletingAMovie_DeletesItsPerformersFilesOnlyOnceItIsSaved(bool losesARace)
    {
        var movie = await factory.AddAsync(new Movie { Code = "ABC-123" });
        var performer = await factory.AddAsync(new Actor { FirstName = "Unidentified 1", LastName = "ABC-123", PlaceholderMovieId = movie.Id });
        await AddPortraitAsync(performer.Id);
        await AddPhotoAsync(performer.Id);
        var service = TestServices.MovieService(factory, actorImageCache: images, actorPhotos: photos);

        await AssertKeepsEverythingAsync(() => service.DeleteAsync(movie.Id), FailWhenDeleting<Movie>);
        if (losesARace) nextSave.Do(() => throw new MovieConflictException([movie.Id]), IsDeleting<Movie>);
        Assert.True((await service.DeleteAsync(movie.Id)).Success);

        Assert.Empty((await StateAsync()).All);
    }

    [Fact]
    public async Task DeletingAMovie_WhenAPerformerIsMergedJustBeforeItsTransaction_KeepsTheImagesTheActorNowHas()
    {
        var start = new BeforeNextTransaction();
        using var concurrent = TestDbContextFactory.WithConnectionPerContext(start);
        await RunDeleteAndMergeAsync(concurrent, merge => start.Action = merge, mergeWins: true);
    }

    [Fact]
    public async Task DeletingAMovie_WhenAMergeTriesDuringItsTransaction_LeavesNoActorWithoutTheirFiles()
    {
        var save = new BeforeNextSave();
        using var concurrent = TestDbContextFactory.WithConnectionPerContext(save);
        Task? merging = null;
        await RunDeleteAndMergeAsync(concurrent, merge => save.Do(async () =>
        {
            merging = Task.Run(merge);
            // Long enough for the merge to reach its save, where it waits for the delete.
            await Task.WhenAny(merging, Task.Delay(500));
        }, IsDeleting<Movie>), mergeWins: null, () => merging!);
    }

    private async Task RunDeleteAndMergeAsync(TestDbContextFactory db, Action<Func<Task>> arrange, bool? mergeWins, Func<Task>? merging = null)
    {
        var store = TestServices.ActorImageDataStore(stores);
        var portraits = TestServices.ActorImageCacheService(Substitute.For<ITestLocalLibrary>(), cache, db, Substitute.For<IImageCacheMaintenanceService>(), dataStore: store);
        var gallery = TestServices.ActorPhotoService(db, cache, store);
        var movie = await db.AddAsync(new Movie { Code = "ABC-123" });
        var performer = (await TestServices.ActorService(db).CreatePlaceholderAsync(movie.Id)).Actor!;
        var target = await db.AddAsync(new Actor { FirstName = "Yui", LastName = "Hatano" });
        await portraits.SaveCustomImageAsync(performer.Id, TestImages.Png(40, 60, SKColors.Red));
        var upload = await gallery.UploadAsync(performer.Id, [TestImages.Png(60, 40, SKColors.Blue)], albumId: null);
        await gallery.GetOrCreateBothAsync(upload.PhotoIds.Single());
        ActorOperationResult? merged = null;
        arrange(async () => merged = await TestServices.ActorMergeService(db, portraits).MergeAsync(performer.Id, target.Id));

        var deleted = await TestServices.MovieService(db, actorImageCache: portraits, actorPhotos: gallery).DeleteAsync(movie.Id);
        // Which one wins is up to the database: on Postgres they deadlock, and it ends one of them. The merge can throw either
        // way, since the movie is gone before it is done.
        if (merging is not null) await Record.ExceptionAsync(merging);

        Assert.True(deleted.Success, deleted.ErrorMessage);
        if (mergeWins is { } wins) Assert.Equal(wins, merged?.Success ?? false);
        await using var check = await db.CreateDbContextAsync();
        Assert.False(await check.Movies.AnyAsync());
        Assert.Equal(target.Id, (await check.Actors.SingleAsync()).Id);
        var files = await check.ActorImages.Select(image => image.StorageId).ToListAsync();
        var photo = await check.ActorPhotos.SingleOrDefaultAsync();
        if (photo is not null) files.AddRange([photo.ThumbStorageId, photo.FullStorageId]);
        // All of the images became the actor's, or none did.
        var moved = mergeWins ?? photo is not null;
        Assert.Equal(moved ? 4 : 0, files.Count);
        Assert.Equal(files.Select(cache.GetStoragePath).Order(), cache.Files.Order());
        var originals = 0;
        await foreach (var _ in stores.Get(ObjectStoreArea.ActorImages).ListAsync("")) originals++;
        Assert.Equal(moved ? 2 : 0, originals);
    }

    /// <summary>Runs <see cref="Action"/> once, right before the next transaction starts.</summary>
    private sealed class BeforeNextTransaction : DbTransactionInterceptor
    {
        public Func<Task>? Action { get; set; }

        public override async ValueTask<InterceptionResult<DbTransaction>> TransactionStartingAsync(
            DbConnection connection, TransactionStartingEventData eventData, InterceptionResult<DbTransaction> result, CancellationToken cancellationToken = default)
        {
            if (Action is { } action)
            {
                Action = null;
                await action();
            }
            return result;
        }
    }

    [Theory]
    [InlineData(true)] // the target's own portrait stays, the source's goes
    [InlineData(false)] // the source's uploaded portrait replaces one from the library
    public async Task MergingActors_DeletesTheRedundantPortraitOnlyOnceItIsSaved(bool targetHasUploadedPortrait)
    {
        var source = await factory.AddAsync(new Actor { FirstName = "Yui", LastName = "Hatano" });
        var target = await factory.AddAsync(new Actor { FirstName = "Yui", LastName = "Hatano (2)" });
        await AddPortraitAsync(source.Id);
        await AddPortraitAsync(target.Id);
        await AddPhotoAsync(source.Id);
        if (!targetHasUploadedPortrait)
        {
            await using var db = await factory.CreateDbContextAsync();
            await db.ActorImages.Where(image => image.ActorId == target.Id).ExecuteUpdateAsync(set => set.SetProperty(image => image.SourceMovieCode, "ABC-123"));
        }
        var kept = await PortraitAsync(targetHasUploadedPortrait ? target.Id : source.Id);
        var service = TestServices.ActorMergeService(factory, images);

        await AssertKeepsEverythingAsync(() => service.MergeAsync(source.Id, target.Id), FailWhenDeleting<Actor>);
        Assert.True((await service.MergeAsync(source.Id, target.Id)).Success);

        Assert.Equal(kept, await PortraitAsync(target.Id));
        var after = await StateAsync();
        // A thumb and a full image each for the portrait and the photo, and their two originals.
        Assert.Equal((4, 2), (after.Cached.Count, after.Originals.Count));
        Assert.All(after.Images.Concat(after.Photos), row => Assert.StartsWith($"{target.Id} ", row));
        Assert.Equal((2, 1), (after.Images.Count, after.Photos.Count));
    }

    [Fact]
    public async Task MergingAnUnidentifiedPerformer_DiscardsTheirPortraitOnlyOnceItIsSaved()
    {
        var movie = await factory.AddAsync(new Movie { Code = "ABC-123" });
        var performer = await factory.AddAsync(new Actor { FirstName = "Unidentified 1", LastName = "ABC-123", PlaceholderMovieId = movie.Id });
        var target = await factory.AddAsync(new Actor { FirstName = "Yui", LastName = "Hatano" });
        await AddPortraitAsync(performer.Id);
        await AddPortraitAsync(target.Id);
        var kept = await PortraitAsync(target.Id);
        var service = TestServices.ActorMergeService(factory, images);

        await AssertKeepsEverythingAsync(() => service.MergeAsync(performer.Id, target.Id), FailWhenDeleting<Actor>);
        Assert.True((await service.MergeAsync(performer.Id, target.Id)).Success);

        Assert.Equal(kept, await PortraitAsync(target.Id));
        var after = await StateAsync();
        Assert.Equal((2, 1, 2), (after.Cached.Count, after.Originals.Count, after.Images.Count));
    }

    private async Task AssertKeepsEverythingAsync(Func<Task> change, Action fail)
    {
        var before = await StateAsync();
        fail();

        await Assert.ThrowsAsync<DatabaseMaintenanceException>(change);

        Assert.True(nextSave.Ran);
        Assert.Equal(before.All, (await StateAsync()).All);
    }

    private void FailWhenDeleting<T>() where T : class => nextSave.Do(() => throw new DatabaseMaintenanceException(), IsDeleting<T>);

    private static bool IsDeleting<T>(AppDbContext db) where T : class => db.ChangeTracker.Entries<T>().Any(entry => entry.State == EntityState.Deleted);

    private async Task AddPortraitAsync(int actorId) =>
        Assert.NotNull((await images.SaveCustomImageAsync(actorId, TestImages.Png(40, 60, SKColors.Red))).FullPath);

    private async Task AddPhotoAsync(int actorId)
    {
        var upload = await photos.UploadAsync(actorId, [TestImages.Png(60, 40, SKColors.Blue)], albumId: null);
        Assert.NotNull((await photos.GetOrCreateBothAsync(upload.PhotoIds.Single())).FullPath);
    }

    private async Task<List<Guid>> PortraitAsync(int actorId)
    {
        await using var db = await factory.CreateDbContextAsync();
        return await db.ActorImages.Where(image => image.ActorId == actorId).OrderBy(image => image.Variant).Select(image => image.StorageId).ToListAsync();
    }

    private sealed record State(List<string> Cached, List<string> Originals, List<string> Images, List<string> Photos)
    {
        public IEnumerable<string> All => [.. Cached, .. Originals, .. Images, .. Photos];
    }

    private async Task<State> StateAsync()
    {
        var originals = new List<string>();
        await foreach (var item in stores.Get(ObjectStoreArea.ActorImages).ListAsync("")) originals.Add(item.Key);
        await using var db = await factory.CreateDbContextAsync();
        return new State(
            [.. cache.Files.Order()],
            [.. originals.Order()],
            [.. (await db.ActorImages.AsNoTracking().OrderBy(image => image.Id).ToListAsync()).Select(image => $"{image.ActorId} {image.Variant} {image.StorageId} {image.SourceStorageId}")],
            [.. (await db.ActorPhotos.AsNoTracking().OrderBy(photo => photo.Id).ToListAsync()).Select(photo => $"{photo.ActorId} {photo.ThumbStorageId} {photo.FullStorageId} {photo.SourceStorageId}")]);
    }
}
