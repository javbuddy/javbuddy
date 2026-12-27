using Javbuddy.Services.Images;
using Javbuddy.Services.Infrastructure;
using Javbuddy.Services.Monitoring;
using Javbuddy.Tests.TestSupport;
using Microsoft.AspNetCore.Hosting;
using NSubstitute;

namespace Javbuddy.Tests.Services.Monitoring;

public class DiskSpaceServiceTests
{
    private static ITestLocalLibrary CreateLocalLibraryClient(params string[] rootPaths)
    {
        var client = Substitute.For<ITestLocalLibrary>();
        client.GetRootPathsAsync(Arg.Any<CancellationToken>()).Returns(rootPaths.ToList());
        return client;
    }

    /// <summary>An object store whose local folder is the given path; null is a store with no local
    /// disk (e.g. S3).</summary>
    private static IObjectStoreProvider Stores(string? objectStore)
    {
        var provider = Substitute.For<IObjectStoreProvider>();
        provider.LocalRoot.Returns(objectStore);
        return provider;
    }

    private static DiskSpaceService CreateService(
        ITestLocalLibrary localLibraryClient,
        IObjectStoreProvider objectStores,
        string imageCacheRoot = "",
        string? connectionString = null,
        string contentRootPath = "")
    {
        var imageCache = Substitute.For<ILocalImageCache>();
        imageCache.RootPath.Returns(imageCacheRoot);
        var configuration = connectionString is null ? TestConfig.Empty : TestConfig.Of(("ConnectionStrings:Default", connectionString));
        var environment = Substitute.For<IWebHostEnvironment>();
        environment.ContentRootPath.Returns(contentRootPath);
        return new DiskSpaceService(localLibraryClient, objectStores, imageCache, configuration, environment);
    }

    [Fact]
    public async Task GetDiskSpaceAsync_ReturnsDataDirectoryAndConfiguredRoots()
    {
        using var dataDir = new TempDirectory();
        using var libraryRoot = new TempDirectory();
        using var imageCache = new TempDirectory();
        using var objects = new TempDirectory();
        var service = CreateService(CreateLocalLibraryClient(libraryRoot.Path), Stores(objects.Path));

        var result = await service.GetDiskSpaceAsync(dataDir.Path, imageCache.Path);

        Assert.Equal(4, result.Count);
        Assert.Equal(dataDir.Path, result[0].Location);
        Assert.Null(result[0].Label);
        Assert.Equal(libraryRoot.Path, result[1].Location);
        Assert.Null(result[1].Label);
        Assert.Equal(imageCache.Path, result[2].Location);
        Assert.Equal("Image Cache", result[2].Label);
        Assert.Equal(objects.Path, result[3].Location);
        Assert.Equal("Object Store", result[3].Label);
        Assert.All(result, r =>
        {
            Assert.True(r.TotalBytes > 0);
            Assert.True(r.FreeBytes >= 0);
        });
    }

    [Fact]
    public async Task GetDiskSpaceAsync_SkipsUnreachableRootPath()
    {
        using var dataDir = new TempDirectory();
        using var imageCache = new TempDirectory();
        using var objects = new TempDirectory();
        var missingRoot = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "javbuddy-tests-missing-" + Guid.NewGuid().ToString("N"));
        var service = CreateService(CreateLocalLibraryClient(missingRoot), Stores(objects.Path));

        var result = await service.GetDiskSpaceAsync(dataDir.Path, imageCache.Path);

        Assert.Equal(3, result.Count);
        Assert.Equal(dataDir.Path, result[0].Location);
    }

    [Fact]
    public async Task GetDiskSpaceAsync_SkipsUnreachableImageCacheAndObjectStorePaths()
    {
        using var dataDir = new TempDirectory();
        var missingCache = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "javbuddy-tests-missing-cache-" + Guid.NewGuid().ToString("N"));
        var missingObjects = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "javbuddy-tests-missing-objects-" + Guid.NewGuid().ToString("N"));
        var service = CreateService(CreateLocalLibraryClient(), Stores(missingObjects));

        var result = await service.GetDiskSpaceAsync(dataDir.Path, missingCache);

        Assert.Single(result);
        Assert.Equal(dataDir.Path, result[0].Location);
    }

    [Fact]
    public async Task GetDiskSpaceAsync_DedupesIdenticalLocations()
    {
        using var dataDir = new TempDirectory();
        var service = CreateService(CreateLocalLibraryClient(dataDir.Path), Stores(dataDir.Path));

        var result = await service.GetDiskSpaceAsync(dataDir.Path, dataDir.Path);

        Assert.Single(result);
        Assert.Null(result[0].Label);
    }

    [Fact]
    public async Task GetDiskSpaceAsync_LeavesOutAnObjectStoreWithNoLocalDisk()
    {
        using var dataDir = new TempDirectory();
        using var imageCache = new TempDirectory();
        var service = CreateService(CreateLocalLibraryClient(), Stores(objectStore: null));

        var result = await service.GetDiskSpaceAsync(dataDir.Path, imageCache.Path);

        Assert.Equal([null, "Image Cache"], result.Select(r => r.Label));
    }

    [Fact]
    public async Task GetDiskSpaceAsync_WithoutArguments_UsesTheDatabasesDirectoryAndTheImageCacheRoot()
    {
        using var dataDir = new TempDirectory();
        using var imageCache = new TempDirectory();
        var service = CreateService(
            CreateLocalLibraryClient(),
            Stores(objectStore: null),
            imageCacheRoot: imageCache.Path,
            connectionString: $"Data Source={System.IO.Path.Combine(dataDir.Path, "Javbuddy.db")}");

        var result = await service.GetDiskSpaceAsync();

        Assert.Equal([(dataDir.Path, null), (imageCache.Path, "Image Cache")], result.Select(r => (r.Location, r.Label)));
    }

    [Fact]
    public async Task GetLocationsAsync_ListsEachLocationOnce_WithoutAskingTheLibraryRoots()
    {
        using var dataDir = new TempDirectory();
        var service = CreateService(
            CreateLocalLibraryClient("/gone/a", "/gone/b", "/gone/a"),
            Stores(objectStore: null),
            imageCacheRoot: "/gone/cache",
            connectionString: $"Data Source={System.IO.Path.Combine(dataDir.Path, "Javbuddy.db")}");

        var result = await service.GetLocationsAsync();

        Assert.Equal([(dataDir.Path, null), ("/gone/a", null), ("/gone/b", null)], result.Select(l => (l.Location, l.Label)));
    }

    [Fact]
    public async Task GetDiskSpaceAsync_WithoutArguments_FallsBackToTheContentRootForABareDatabaseFileName()
    {
        using var contentRoot = new TempDirectory();
        var service = CreateService(CreateLocalLibraryClient(), Stores(objectStore: null), connectionString: "Data Source=Javbuddy.db", contentRootPath: contentRoot.Path);

        var result = await service.GetDiskSpaceAsync();

        Assert.Equal(contentRoot.Path, Assert.Single(result).Location);
    }

    [Fact]
    public void ResolveDataDirectory_TakesARelativeDirectoryFromTheContentRoot()
    {
        var contentRoot = OperatingSystem.IsWindows() ? @"C:pp" : "/app";
        var configuration = TestConfig.Of(("ConnectionStrings:Default", "Data Source=data/Javbuddy.db"));

        Assert.Equal(System.IO.Path.Combine(contentRoot, "data"), DiskSpaceService.ResolveDataDirectory(configuration, contentRoot));
    }

    [Fact]
    public void ResolveDataDirectory_UsesProgramsDefaultConnectionStringWhenUnset()
    {
        var contentRoot = OperatingSystem.IsWindows() ? @"C:pp" : "/app";

        Assert.Equal(contentRoot, DiskSpaceService.ResolveDataDirectory(TestConfig.Empty, contentRoot));
    }
}
