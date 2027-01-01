using Javbuddy.Models;
using Javbuddy.Services.Images;
using Javbuddy.Services.Infrastructure;
using Javbuddy.Services.Movies;
using Javbuddy.Tests.TestSupport;
using Microsoft.EntityFrameworkCore;
using NSubstitute;
using SkiaSharp;

namespace Javbuddy.Tests.Services.Movies;

/// <summary>The life of a cover crop saved for a movie without a local folder.</summary>
public sealed class MovieCoverCropCacheTests : IDisposable
{
    private readonly TestDbContextFactory factory = new();
    private readonly TempImageCache cache = new();
    private readonly InMemoryObjectStoreProvider stores = new();

    private InMemoryObjectStore Objects => stores.Get(ObjectStoreArea.MovieCovers);

    public MovieCoverCropCacheTests()
    {
        using var db = factory.CreateDbContext();
        db.Movies.Add(new Movie { Code = "ABC-123", Status = MovieStatus.Missing });
        db.SaveChanges();
    }

    public void Dispose()
    {
        cache.Dispose();
        factory.Dispose();
    }

    private MovieCoverCropCache Crops => TestServices.MovieCoverCropCache(factory, cache, stores);

    private MovieCoverCropService CropService(string? folder = null)
    {
        var library = Substitute.For<ITestLocalLibrary>();
        library.ResolveMovieFolderPathAsync("ABC-123", Arg.Any<CancellationToken>()).Returns(folder);
        return TestServices.MovieCoverCropService(factory, library, library, library, cache, Substitute.For<IImageCacheMaintenanceService>(),
            Substitute.For<IHttpClientFactory>(), stores: stores);
    }

    [Fact]
    public async Task APurge_LosesOnlyTheVariants_WhichAreMadeAgain()
    {
        Assert.True((await CropService().SaveCroppedCoverAsync("abc-123", Jpeg(SKColors.Red), new NormalizedCropRect(0.5, 0, 0.5, 1))).Success);
        Assert.Equal(["ABC-123.jpg"], Objects.Keys);
        Assert.Equal(2, cache.Files.Count);

        await TestServices.ImageCacheMaintenanceService(cache, factory, new ImageCacheSizeTracker(), stores).PurgeAsync();
        Assert.Empty(cache.Files);

        var thumb = await Crops.GetOrCreateAsync("ABC-123", "thumb");
        var full = await Crops.GetOrCreateAsync("ABC-123", "full");
        AssertColor(SKColors.Red, thumb!.Value.FilePath);
        AssertColor(SKColors.Red, full!.Value.FilePath);
        await using var db = await factory.CreateDbContextAsync();
        Assert.All(await db.CachedImages.ToListAsync(), row => Assert.Equal((MovieCoverCropCache.CustomSourceUrl, true), (row.SourceUrl, row.BlurHash != null)));
    }

    [Theory]
    [MemberData(nameof(TestImages.Unconvertible), MemberType = typeof(TestImages))]
    public async Task AStoredCropThatCantBeConverted_CountsAsNone(byte[] image)
    {
        await new MovieCoverStore(stores, TimeProvider.System).SaveAsync("ABC-123", image);

        Assert.Null(await Crops.GetOrCreateAsync("ABC-123", "thumb"));
        Assert.Equal(["ABC-123.jpg"], Objects.Keys);
    }

    [Fact]
    public async Task ANewCrop_ReplacesTheStoredOneAndItsVariants()
    {
        await Crops.SaveAsync("ABC-123", Jpeg(SKColors.Red));
        await Crops.SaveAsync("ABC-123", Jpeg(SKColors.Blue));

        Assert.Single(Objects.Keys);
        Assert.Equal(2, cache.Files.Count);
        Assert.All(cache.Files, file => AssertColor(SKColors.Blue, file));
    }

    [Fact]
    public async Task ACropSavedWhileVariantsAreMade_Wins()
    {
        await Crops.SaveAsync("ABC-123", Jpeg(SKColors.Red));
        // The variants of the first crop are being made from bytes read just before the second is stored.
        var store = Substitute.For<IMovieCoverStore>();
        var reads = 0;
        store.OpenReadAsync("ABC-123", Arg.Any<CancellationToken>()).Returns(_ => reads++ == 0
            ? new StoredObject("ABC-123.jpg", new MemoryStream(Jpeg(SKColors.Red)), 1, DateTimeOffset.UtcNow, "\"old\"")
            : new StoredObject("ABC-123.jpg", new MemoryStream(Jpeg(SKColors.Blue)), 1, DateTimeOffset.UtcNow, "\"new\""));
        var crops = new MovieCoverCropCache(store, cache, factory, Substitute.For<IImageCacheMaintenanceService>(), new InFlightImageConversions(),
            Microsoft.Extensions.Logging.Abstractions.NullLogger<MovieCoverCropCache>.Instance, TimeProvider.System);

        AssertColor(SKColors.Blue, (await crops.GetOrCreateAsync("ABC-123", "full"))!.Value.FilePath);
    }

    [Theory]
    [InlineData(ImageCacheMode.Thumbnails, 1)]
    [InlineData(ImageCacheMode.Disabled, 0)]
    public async Task AModeThatDoesNotCacheAVariant_ServesTheStoredCrop(ImageCacheMode mode, int cachedFiles)
    {
        cache.Settings = ImageCacheSettings.Default with { Mode = mode };
        await Crops.SaveAsync("ABC-123", Jpeg(SKColors.Red));

        var full = await Crops.GetOrCreateAsync("ABC-123", "full");

        Assert.Equal(ImageServingResultKind.Stored, full!.Value.Kind);
        await full.Value.Object!.DisposeAsync();
        Assert.Equal(cachedFiles, cache.Files.Count);
        // The poster's URL changes with the crop in every mode.
        await using var db = await factory.CreateDbContextAsync();
        Assert.True(await db.CachedImages.AnyAsync(c => c.Code == "ABC-123" && c.BlurHash != null));
    }

    [Fact]
    public async Task ACropSavedToTheMoviesFolder_ReplacesTheStoredOne()
    {
        await Crops.SaveAsync("ABC-123", Jpeg(SKColors.Red));
        var folder = Directory.CreateTempSubdirectory("javbuddy-tests-crop-");
        try
        {
            Assert.True((await CropService(folder.FullName).SaveCroppedCoverAsync("ABC-123", Jpeg(SKColors.Blue), new NormalizedCropRect(0, 0, 1, 1))).Success);

            AssertColor(SKColors.Blue, Path.Combine(folder.FullName, "poster.jpg"));
            Assert.Empty(Objects.Keys);
            await using var db = await factory.CreateDbContextAsync();
            Assert.All(await db.CachedImages.ToListAsync(), row => Assert.Null(row.SourceUrl));
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task DeletingTheMovie_DeletesItsCrop_SoAddingItAgainDoesNotShowIt()
    {
        await Crops.SaveAsync("ABC-123", Jpeg(SKColors.Red));
        await factory.AddAsync(new CachedImage { Code = "ABC-123", Role = LocalImageCacheService.RoleFanart, Variant = "thumb", StorageId = Guid.NewGuid() });

        Assert.True((await TestServices.MovieService(factory, coverCrops: Crops).DeleteAsync(1)).Success);

        Assert.Empty(Objects.Keys);
        Assert.Empty(cache.Files);
        await using var verify = await factory.CreateDbContextAsync();
        Assert.Equal(LocalImageCacheService.RoleFanart, Assert.Single(await verify.CachedImages.ToListAsync()).Role);
        Assert.Null(await Crops.GetOrCreateAsync("ABC-123", "thumb"));
    }

    [Fact]
    public async Task SavingFails_WhenTheMovieIsGone_OrTheCropCannotBeStored()
    {
        var gone = await CropService().SaveCroppedCoverAsync("XYZ-999", Jpeg(SKColors.Red), new NormalizedCropRect(0, 0, 1, 1));
        Assert.Equal("This movie is no longer in your library.", gone.ErrorMessage);

        Objects.WriteFailure = new IOException("read-only file system");
        var failed = await CropService().SaveCroppedCoverAsync("ABC-123", Jpeg(SKColors.Red), new NormalizedCropRect(0, 0, 1, 1));
        Assert.False(failed.Success);
        Assert.Contains("read-only file system", failed.ErrorMessage);
        Assert.Empty(cache.Files);
    }

    private static byte[] Jpeg(SKColor color) => TestImages.Jpeg(600, 850, color, 92);

    private static void AssertColor(SKColor expected, string? path)
    {
        using var bitmap = SKBitmap.Decode(path);
        var pixel = bitmap.GetPixel(bitmap.Width / 2, bitmap.Height / 2);
        Assert.InRange(pixel.Red, expected.Red - 20, expected.Red + 20);
        Assert.InRange(pixel.Blue, expected.Blue - 20, expected.Blue + 20);
    }
}
