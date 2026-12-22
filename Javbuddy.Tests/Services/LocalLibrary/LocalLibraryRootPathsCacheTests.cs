using Javbuddy.Models;
using Javbuddy.Services.LocalLibrary;
using Javbuddy.Services.MediaInfo;
using Javbuddy.Services.Settings;
using Javbuddy.Tests.TestSupport;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;

namespace Javbuddy.Tests.Services.LocalLibrary;

public class LocalLibraryRootPathsCacheTests
{
    private static LocalLibraryClient Client(TestDbContextFactory factory, LocalLibraryRootPathsCache cache, IConfiguration? configuration = null) =>
        new(factory, configuration ?? new ConfigurationBuilder().Build(), new MemoryCache(new MemoryCacheOptions()),
            Substitute.For<IMediaInfoProber>(), NullLogger<LocalLibraryClient>.Instance, rootPathsCache: cache);

    [Fact]
    public async Task SavedRootsAreReadOnce_AndReadAgainAfterTheyAreSaved()
    {
        using var factory = new TestDbContextFactory();
        var cache = new LocalLibraryRootPathsCache();
        var settings = new ConnectionSettingsSaveService(factory, cache);
        await settings.SaveLocalLibraryAsync(new LocalLibrarySettings { RootPaths = "/first" });
        Assert.Equal(["/first"], await Client(factory, cache).GetRootPathsAsync());

        // A change behind the app's back shows that the next call, from another scope's client, reads nothing.
        await new ConnectionSettingsSaveService(factory).SaveLocalLibraryAsync(new LocalLibrarySettings { RootPaths = "/second" });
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
        var settings = new ConnectionSettingsSaveService(factory, cache);
        await settings.SaveLocalLibraryAsync(new LocalLibrarySettings { RootPaths = "/first" });
        Assert.Equal(["/first"], await Client(factory, cache).GetRootPathsAsync());

        failure.Armed = true;
        await Assert.ThrowsAsync<OperationCanceledException>(() => settings.SaveLocalLibraryAsync(new LocalLibrarySettings { RootPaths = "/second" }));

        Assert.Equal(["/second"], await Client(factory, cache).GetRootPathsAsync());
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
        await new ConnectionSettingsSaveService(factory, cache).SaveLocalLibraryAsync(new LocalLibrarySettings { RootPaths = "/saved" });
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
