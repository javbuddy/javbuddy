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
    // The target's uploaded portrait stays, whatever the source has.
    [InlineData(ActorImageCacheService.SourceMovieCodeCustom, ActorImageCacheService.SourceMovieCodeCustom, true)]
    [InlineData("ABC-123", ActorImageCacheService.SourceMovieCodeCustom, true)]
    [InlineData(ActorImageCacheService.SourceMovieCodeRemote, ActorImageCacheService.SourceMovieCodeCustom, true)]
    // The source's uploaded portrait replaces any other.
    [InlineData(ActorImageCacheService.SourceMovieCodeCustom, "ABC-123", false)]
    [InlineData(ActorImageCacheService.SourceMovieCodeCustom, ActorImageCacheService.SourceMovieCodeRemote, false)]
    public async Task MergingActors_DeletesTheRedundantPortraitOnlyOnceItIsSaved(string sourcePortrait, string targetPortrait, bool keepsTheTargets)
    {
        var source = await factory.AddAsync(new Actor { FirstName = "Yui", LastName = "Hatano" });
        var target = await factory.AddAsync(new Actor { FirstName = "Yui", LastName = "Hatano (2)" });
        await AddPortraitAsync(source.Id, sourcePortrait);
        await AddPortraitAsync(target.Id, targetPortrait);
        await AddPhotoAsync(source.Id);
        var kept = await PortraitAsync(keepsTheTargets ? target.Id : source.Id);
        var service = TestServices.ActorMergeService(factory, images);

        await AssertKeepsEverythingAsync(() => service.MergeAsync(source.Id, target.Id), FailWhenDeleting<Actor>);
        var merged = await service.MergeAsync(source.Id, target.Id);
        Assert.True(merged.Success, merged.ErrorMessage);

        Assert.Equal(kept, await PortraitAsync(target.Id));
        await AssertOnlyReferencedFilesAsync();
        var after = await StateAsync();
        // A thumb and a full image each for the portrait and the photo, and their two originals.
        Assert.Equal((4, 2), (after.Cached.Count, after.Originals.Count));
        Assert.All(after.Images.Concat(after.Photos), row => Assert.StartsWith($"{target.Id} ", row));
        Assert.Equal((2, 1), (after.Images.Count, after.Photos.Count));
    }

    [Theory]
    [InlineData(ActorImageCacheService.SourceMovieCodeCustom)]
    [InlineData("ABC-123")]
    public async Task MergingActors_KeepsTheOriginalOfADiscardedPortraitThatAGalleryPhotoUses(string sourcePortrait)
    {
        var source = await factory.AddAsync(new Actor { FirstName = "Yui", LastName = "Hatano" });
        var target = await factory.AddAsync(new Actor { FirstName = "Yui", LastName = "Hatano (2)" });
        await AddPortraitAsync(source.Id, sourcePortrait);
        await AddPortraitAsync(target.Id);
        await using (var db = await factory.CreateDbContextAsync())
        {
            var portrait = await db.ActorImages.FirstAsync(image => image.ActorId == source.Id);
            db.ActorPhotos.Add(new ActorPhoto { ActorId = source.Id, SourceStorageId = portrait.SourceStorageId!.Value, SourceExtension = portrait.SourceExtension });
            await db.SaveChangesAsync();
        }
        var before = await StateAsync();
        var kept = await PortraitAsync(target.Id);

        var merged = await TestServices.ActorMergeService(factory, images).MergeAsync(source.Id, target.Id);
        Assert.True(merged.Success, merged.ErrorMessage);

        Assert.Equal(kept, await PortraitAsync(target.Id));
        var after = await StateAsync();
        Assert.Equal(before.Originals, after.Originals);
        Assert.Equal((2, 2, 1), (after.Cached.Count, after.Images.Count, after.Photos.Count));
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

    /// <param name="actorId">Who gets it.</param>
    /// <param name="from">Where it came from: uploaded, a URL, or the code of the movie in the library.</param>
    private async Task AddPortraitAsync(int actorId, string from = ActorImageCacheService.SourceMovieCodeCustom)
    {
        Assert.NotNull((await images.SaveCustomImageAsync(actorId, TestImages.Png(40, 60, SKColors.Red))).FullPath);
        await using var db = await factory.CreateDbContextAsync();
        await db.ActorImages.Where(image => image.ActorId == actorId).ExecuteUpdateAsync(set => set.SetProperty(image => image.SourceMovieCode, from));
    }

    private async Task AssertOnlyReferencedFilesAsync()
    {
        await using var db = await factory.CreateDbContextAsync();
        var portraits = await db.ActorImages.AsNoTracking().ToListAsync();
        var gallery = await db.ActorPhotos.AsNoTracking().ToListAsync();
        var cached = portraits.Select(image => image.StorageId).Concat(gallery.SelectMany(photo => new[] { photo.ThumbStorageId, photo.FullStorageId }));
        var originals = portraits.Select(image => image.SourceStorageId!.Value).Concat(gallery.Select(photo => photo.SourceStorageId!.Value)).Distinct().ToList();
        var state = await StateAsync();
        Assert.Equal(cached.Select(cache.GetStoragePath).Order(), state.Cached);
        Assert.Equal(originals.Count, state.Originals.Count);
        Assert.All(originals, id => Assert.Contains(state.Originals, key => key.Contains(id.ToString("N"), StringComparison.OrdinalIgnoreCase)));
    }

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
