using System.Data.Common;
using System.Net;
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

/// <summary>A picture changed while the actor is merged, or while another picture of theirs is being stored: every row still has
/// its files, and an uploaded picture is either kept or reported as not saved.</summary>
public sealed class ActorPictureRaceTests : IDisposable
{
    private const string LibraryCode = "ABC-123";
    private static readonly byte[] Uploaded = TestImages.Png(40, 60, SKColors.Blue);

    private readonly BeforeNextSave nextSave = new();
    private readonly BeforePortraitUpsert nextUpsert = new();
    private readonly TestDbContextFactory factory;
    private readonly TempImageCache cache = new();
    private readonly InMemoryObjectStoreProvider stores = new();
    private readonly ActorEditLock actorLock = new();
    private readonly ActorImageDataStore store;
    private readonly ITestLocalLibrary library = Substitute.For<ITestLocalLibrary>();
    private readonly ActorImageCacheService images;
    private Func<Task> onDownload = () => Task.CompletedTask;

    public ActorPictureRaceTests()
    {
        factory = TestDbContextFactory.WithConnectionPerContext(nextSave, nextUpsert);
        store = TestServices.ActorImageDataStore(stores);
        images = Images(store);
    }

    public void Dispose()
    {
        cache.Dispose();
        factory.Dispose();
    }

    private ActorImageCacheService Images(IActorImageDataStore dataStore) => TestServices.ActorImageCacheService(
        library, cache, factory, Substitute.For<IImageCacheMaintenanceService>(),
        new FakeHttpClientFactory(new FakeHttpMessageHandler(async (_, _) =>
        {
            await onDownload();
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(TestImages.Png(40, 60, SKColors.Green)) };
        })),
        dataStore: dataStore, actorLock: actorLock);

    private ActorMergeService Merges => TestServices.ActorMergeService(factory, images, actorLock: actorLock);

    [Fact]
    public async Task APortraitUploadedForTheKeptActorWhileTheMergeSaves_IsKept()
    {
        var (source, target) = await SeedActorsAsync();
        await AddPortraitAsync(source.Id);
        await AddPortraitAsync(target.Id, LibraryCode);
        Task<(string? ThumbPath, string? FullPath)>? upload = null;
        nextSave.Do(() => StartAsync(upload = Task.Run(() => images.SaveCustomImageAsync(target.Id, Uploaded))), IsMerging);

        var merged = await Merges.MergeAsync(source.Id, target.Id);

        Assert.True(merged.Success, merged.ErrorMessage);
        Assert.NotNull((await upload!).ThumbPath);
        Assert.Equal(Uploaded, await OriginalAsync(target.Id));
        await AssertRowsAndFilesMatchAsync();
    }

    [Fact]
    public async Task APortraitUploadedForTheMergedActorWhileTheMergeSaves_IsReportedAsNotSaved()
    {
        var (source, target) = await SeedActorsAsync();
        Task<(string? ThumbPath, string? FullPath)>? upload = null;
        nextSave.Do(() => StartAsync(upload = Task.Run(() => images.SaveCustomImageAsync(source.Id, Uploaded))), IsMerging);

        var merged = await Merges.MergeAsync(source.Id, target.Id);

        Assert.True(merged.Success, merged.ErrorMessage);
        Assert.Equal((null, null), await upload!);
        await AssertRowsAndFilesMatchAsync();
    }

    [Fact]
    public async Task AMergeDuringAnUploadForTheMergedActor_LeavesTheKeptActorAPortraitWithItsFiles()
    {
        var (source, target) = await SeedActorsAsync();
        await AddPortraitAsync(source.Id);
        Task<ActorOperationResult>? merge = null;
        nextUpsert.Do(() => StartAsync(merge = Task.Run(() => Merges.MergeAsync(source.Id, target.Id))));

        await images.SaveCustomImageAsync(source.Id, Uploaded);

        var merged = await merge!;
        Assert.True(merged.Success, merged.ErrorMessage);
        Assert.Equal(Uploaded, await OriginalAsync(target.Id));
        await AssertRowsAndFilesMatchAsync();
    }

    [Fact]
    public async Task AGalleryPhotoUploadedForTheMergedActorWhileTheMergeSaves_IsKeptOrReportedAsNotSaved()
    {
        var (source, target) = await SeedActorsAsync();
        var photos = TestServices.ActorPhotoService(factory, cache, store, actorLock: actorLock);
        Task<ActorPhotoUploadResult>? upload = null;
        nextSave.Do(() => StartAsync(upload = Task.Run(() => photos.UploadAsync(source.Id, [Uploaded], albumId: null))), IsMerging);

        var merged = await Merges.MergeAsync(source.Id, target.Id);

        Assert.True(merged.Success, merged.ErrorMessage);
        var result = await upload!;
        await using var db = await factory.CreateDbContextAsync();
        Assert.Equal(result.Success, await db.ActorPhotos.AnyAsync(photo => photo.ActorId == target.Id));
        Assert.Equal("The actor or the album was deleted or merged in the meantime, so nothing was saved.", result.ErrorMessage);
        Assert.Empty(stores.Get(ObjectStoreArea.ActorImages).Keys);
    }

    [Theory]
    [InlineData("portrait")]
    [InlineData("gallery")]
    public async Task APictureUploadedWhileTheActorIsDeleted_IsReportedAsNotSaved(string picture)
    {
        var (actor, _) = await SeedActorsAsync();
        await AddPortraitAsync(actor.Id);
        var photos = TestServices.ActorPhotoService(factory, cache, store, actorLock: actorLock);
        Task<bool>? upload = null;
        nextSave.Do(() => StartAsync(upload = Task.Run(async () => picture == "portrait"
            ? (await images.SaveCustomImageAsync(actor.Id, Uploaded)).ThumbPath is not null
            : (await photos.UploadAsync(actor.Id, [Uploaded], albumId: null)).Success)), IsMerging);

        await TestServices.ActorService(factory, images, actorPhotoService: photos, actorLock: actorLock).DeleteAsync(actor.Id);

        Assert.False(await upload!);
        await using var db = await factory.CreateDbContextAsync();
        Assert.False(await db.ActorPhotos.AnyAsync());
        await AssertRowsAndFilesMatchAsync();
    }

    [Theory]
    [InlineData("library")]
    [InlineData("download")]
    public async Task APortraitUploadedWhileAnotherIsFetched_IsKept(string fetched)
    {
        var actor = await factory.AddAsync(new Actor { FirstName = "Yui", LastName = "Hatano" });
        await factory.AddAsync(new Movie { Code = LibraryCode, MovieActors = { new MovieActor { ActorId = actor.Id } } });
        await AddPortraitAsync(actor.Id, ActorImageCacheService.SourceMovieCodeRemote);
        using var folder = new TempDirectory();
        var file = Path.Combine(folder.Path, "Hatano Yui.png");
        await File.WriteAllBytesAsync(file, TestImages.Png(40, 60, SKColors.Green));
        var fetches = 0;
        async Task UploadAsync()
        {
            fetches++;
            await images.SaveCustomImageAsync(actor.Id, Uploaded);
        }
        onDownload = UploadAsync;
        library.ResolveActorImagePathAsync(LibraryCode, Arg.Any<IReadOnlyList<string>>(), Arg.Any<CancellationToken>()).Returns(async _ =>
        {
            await UploadAsync();
            return (string?)file;
        });

        var (thumb, full) = fetched == "library"
            ? await images.GetOrCreateBothAsync(actor.Id)
            : await images.DownloadAndCacheRemoteImageAsync(actor.Id, "https://pics.dmm.co.jp/mono/actjpgs/new.jpg");

        Assert.Equal(1, fetches);
        Assert.True(File.Exists(thumb) && File.Exists(full));
        Assert.Equal(Uploaded, await OriginalAsync(actor.Id));
        await AssertRowsAndFilesMatchAsync();
    }

    [Theory]
    [InlineData(ActorImageCacheService.SourceMovieCodeCustom)]
    [InlineData(ActorImageCacheService.SourceMovieCodeRemote)]
    public async Task APortraitUploadedWhileTheOldOneIsConvertedAgain_IsWhatIsShown(string old)
    {
        var actor = await factory.AddAsync(new Actor { FirstName = "Yui", LastName = "Hatano" });
        await AddPortraitAsync(actor.Id, old);
        foreach (var path in cache.Files.ToList()) File.Delete(path);
        var original = await OriginalAsync(actor.Id);
        var slow = Substitute.For<IActorImageDataStore>();
        byte[]? shown = null;
        slow.ReadAsync(Arg.Any<Guid>(), Arg.Any<string?>(), Arg.Any<CancellationToken>()).Returns(async _ =>
        {
            var (_, uploaded) = await images.SaveCustomImageAsync(actor.Id, Uploaded);
            shown = await File.ReadAllBytesAsync(uploaded!);
            return original;
        });

        var (_, full) = await Images(slow).GetOrCreateBothAsync(actor.Id);

        Assert.NotNull(shown);
        Assert.Equal(shown, await File.ReadAllBytesAsync(full!));
        await AssertRowsAndFilesMatchAsync();
    }

    [Fact]
    public async Task APortraitUploadedWhileTheOldOneIsRemoved_IsKept()
    {
        var actor = await factory.AddAsync(new Actor { FirstName = "Yui", LastName = "Hatano" });
        await AddPortraitAsync(actor.Id);
        Task? upload = null;
        nextSave.Do(() => StartAsync(upload = Task.Run(() => images.SaveCustomImageAsync(actor.Id, Uploaded))));

        Assert.True(await images.DeleteCustomImageAsync(actor.Id));

        await upload!;
        Assert.Equal(Uploaded, await OriginalAsync(actor.Id));
        await AssertRowsAndFilesMatchAsync();
    }

    /// <summary>Lets the other change finish if it can; one that has to wait for this one is left waiting.</summary>
    private static Task StartAsync(Task other) => Task.WhenAny(other, Task.Delay(700));

    private static bool IsMerging(AppDbContext db) => db.ChangeTracker.Entries<Actor>().Any(entry => entry.State == EntityState.Deleted);

    private async Task<(Actor Source, Actor Target)> SeedActorsAsync() =>
        (await factory.AddAsync(new Actor { FirstName = "Yui", LastName = "Hatano" }), await factory.AddAsync(new Actor { FirstName = "Yui", LastName = "Hatano (2)" }));

    private async Task AddPortraitAsync(int actorId, string from = ActorImageCacheService.SourceMovieCodeCustom)
    {
        await images.SaveCustomImageAsync(actorId, TestImages.Png(40, 60, SKColors.Red));
        await using var db = await factory.CreateDbContextAsync();
        await db.ActorImages.Where(image => image.ActorId == actorId).ExecuteUpdateAsync(set => set.SetProperty(image => image.SourceMovieCode, from));
    }

    private async Task<byte[]?> OriginalAsync(int actorId)
    {
        await using var db = await factory.CreateDbContextAsync();
        var sources = await db.ActorImages.Where(image => image.ActorId == actorId).Select(image => new { image.SourceStorageId, image.SourceExtension }).Distinct().ToListAsync();
        var source = Assert.Single(sources);
        return await store.ReadAsync(source.SourceStorageId!.Value, source.SourceExtension);
    }

    /// <summary>Every portrait belongs to an actor and has its files, and no other file is left.</summary>
    private async Task AssertRowsAndFilesMatchAsync()
    {
        await using var db = await factory.CreateDbContextAsync();
        var rows = await db.ActorImages.AsNoTracking().ToListAsync();
        var actorIds = await db.Actors.Select(actor => actor.Id).ToListAsync();
        Assert.All(rows, row => Assert.Contains(row.ActorId, actorIds));
        Assert.Equal(rows.Select(row => cache.GetStoragePath(row.StorageId)).Order(), cache.Files.Order());
        var originals = rows.Select(row => row.SourceStorageId!.Value).Distinct().ToList();
        var keys = stores.Get(ObjectStoreArea.ActorImages).Keys;
        Assert.Equal(originals.Count, keys.Count);
        Assert.All(originals, id => Assert.Contains(keys, key => key.Contains(id.ToString("N"), StringComparison.OrdinalIgnoreCase)));
    }

    /// <summary>Runs something once, when a portrait's files are written and its rows are about to be.</summary>
    private sealed class BeforePortraitUpsert : DbCommandInterceptor
    {
        private Func<Task>? action;

        public void Do(Func<Task> run) => action = run;

        public override async ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (action is { } run && command.CommandText.Contains("ON CONFLICT", StringComparison.Ordinal))
            {
                action = null;
                await run();
            }
            return result;
        }
    }
}
