using Javbuddy.Models;
using Javbuddy.Services.LocalLibrary;
using Javbuddy.Services.MediaInfo;
using Javbuddy.Services.Settings;
using Javbuddy.Tests.TestSupport;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Configuration;
using NSubstitute;

namespace Javbuddy.Tests.Services.LocalLibrary;

public class LocalLibraryRootPathsCacheTests
{
    private static TestLocalLibrary Client(TestDbContextFactory factory, LocalLibraryRootPathsCache cache, IConfiguration? configuration = null, LibraryFolderIndexCache? folderIndexes = null) =>
        new(factory, configuration ?? new ConfigurationBuilder().Build(), folderIndexes ?? TestServices.LibraryFolderIndexCache(),
            Substitute.For<IMediaInfoProber>(), rootPathsCache: cache);

    [Fact]
    public async Task SavedRootsAreReadOnce_AndReadAgainAfterTheyAreSaved()
    {
        using var factory = new TestDbContextFactory();
        var cache = new LocalLibraryRootPathsCache();
        var settings = TestServices.ConnectionSettingsSaveService(factory, cache);
        await settings.SaveLocalLibraryAsync(new LocalLibrarySettings { RootPaths = "/first" });
        Assert.Equal(["/first"], await Client(factory, cache).GetRootPathsAsync());

        // A change behind the app's back shows that the next call, from another scope's client, reads nothing.
        await TestServices.ConnectionSettingsSaveService(factory).SaveLocalLibraryAsync(new LocalLibrarySettings { RootPaths = "/second" });
        Assert.Equal(["/first"], await Client(factory, cache).GetRootPathsAsync());

        await settings.SaveLocalLibraryAsync(new LocalLibrarySettings { RootPaths = "/third" });
        Assert.Equal(["/third"], await Client(factory, cache).GetRootPathsAsync());
    }

    [Fact]
    public async Task ASaveThatFailsAfterItsCommit_StillDropsTheKeptRoots()
    {
        var failure = new FailAfterCommit();
        using var factory = new TestDbContextFactory(failure);
        var cache = new LocalLibraryRootPathsCache();
        var settings = TestServices.ConnectionSettingsSaveService(factory, cache);
        await settings.SaveLocalLibraryAsync(new LocalLibrarySettings { RootPaths = "/first" });
        Assert.Equal(["/first"], await Client(factory, cache).GetRootPathsAsync());

        failure.Armed = true;
        await Assert.ThrowsAsync<OperationCanceledException>(() => settings.SaveLocalLibraryAsync(new LocalLibrarySettings { RootPaths = "/second" }));

        Assert.Equal(["/second"], await Client(factory, cache).GetRootPathsAsync());
    }

    [Fact]
    public async Task ASave_AlsoDropsTheFolderListings_EvenWhenItFailsAfterItsCommit()
    {
        var root = Directory.CreateTempSubdirectory("javbuddy-roots-");
        try
        {
            var failure = new FailAfterCommit();
            using var factory = new TestDbContextFactory(failure);
            var roots = new LocalLibraryRootPathsCache();
            var indexes = TestServices.LibraryFolderIndexCache();
            var settings = new ConnectionSettingsSaveService(factory, roots, indexes);
            var saved = new LocalLibrarySettings { RootPaths = root.FullName };
            await settings.SaveLocalLibraryAsync(saved);
            var client = Client(factory, roots, folderIndexes: indexes);

            // An empty listing isn't kept, so the root holds another movie.
            root.CreateSubdirectory("XYZ-999");
            // Found through the listing: the exact-name lookup is case-sensitive on Linux.
            Assert.Null(await client.ResolveMovieFolderPathAsync("ABC-1"));
            var folder = root.CreateSubdirectory("[x] ABC-001").FullName;
            await File.WriteAllTextAsync(Path.Combine(folder, "ABC-001.nfo"), "<movie/>");
            Assert.Null(await client.ResolveMovieFolderPathAsync("ABC-1"));

            failure.Armed = true;
            await Assert.ThrowsAsync<OperationCanceledException>(() => settings.SaveLocalLibraryAsync(saved));

            Assert.Equal(folder, await client.ResolveMovieFolderPathAsync("ABC-1"));
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    private sealed class FailAfterCommit : SaveChangesInterceptor
    {
        public bool Armed { get; set; }

        public override ValueTask<int> SavedChangesAsync(SaveChangesCompletedEventData eventData, int result, CancellationToken cancellationToken = default) =>
            Armed ? throw new OperationCanceledException() : ValueTask.FromResult(result);
    }

    [Fact]
    public async Task EnvironmentRootsOverrideSavedOnes_AndAreNotKept()
    {
        using var factory = new TestDbContextFactory();
        var cache = new LocalLibraryRootPathsCache();
        await TestServices.ConnectionSettingsSaveService(factory, cache).SaveLocalLibraryAsync(new LocalLibrarySettings { RootPaths = "/saved" });
        var environment = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["LocalLibrary:RootPaths:0"] = "/env" })
            .Build();

        Assert.Equal(["/env"], await Client(factory, cache, environment).GetRootPathsAsync());
        Assert.Equal(["/saved"], await Client(factory, cache).GetRootPathsAsync());
    }

    [Fact]
    public async Task AReadOvertakenByASaveIsNotKept()
    {
        var cache = new LocalLibraryRootPathsCache();
        var read = new TaskCompletionSource<List<string>>();
        var overtaken = cache.GetAsync(() => read.Task);

        cache.Invalidate();
        read.SetResult(["/old"]);
        await overtaken;

        Assert.Equal(["/new"], await cache.GetAsync(() => Task.FromResult(new List<string> { "/new" })));
    }

    [Fact]
    public async Task ChangingAReturnedListLeavesTheKeptOneAlone()
    {
        var cache = new LocalLibraryRootPathsCache();
        static Task<List<string>> Load() => Task.FromResult(new List<string> { "/a" });

        (await cache.GetAsync(Load)).Add("/b");
        (await cache.GetAsync(Load)).Add("/c");

        Assert.Equal(["/a"], await cache.GetAsync(Load));
    }
}
