using Javbuddy.Services.LocalLibrary;
using Microsoft.Extensions.Time.Testing;

namespace Javbuddy.Tests.Services.LocalLibrary;

public sealed class LibraryFolderIndexCacheTests
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(10);
    private readonly FakeTimeProvider time = new();
    private readonly LibraryFolderIndexCache cache;
    private int builds;

    public LibraryFolderIndexCacheTests() => cache = new LibraryFolderIndexCache(time);

    private LibraryFolderIndex Build(string root)
    {
        Interlocked.Increment(ref builds);
        return new LibraryFolderIndex(new Dictionary<string, string> { ["ABC-123"] = root });
    }

    [Fact]
    public void Index_ByPaddingKey_FindsAFoldersWholeNameBeforeTheCodeWithinALongerOne()
    {
        var index = new LibraryFolderIndex(new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            // "SAVR-001195" here is the code within the first folder's name, listed before the second folder's whole name.
            ["SAVR-001195"] = "/lib/SAVR-001195 [Studio]",
            ["SAVR-01195"] = "/lib/SAVR-01195",
            ["ABC-0007 [Studio]"] = "/lib/ABC-0007 [Studio]",
            ["ABC-0007"] = "/lib/ABC-0007 [Studio]",
            ["Not a code"] = "/lib/Not a code",
        });

        Assert.Equal("/lib/SAVR-01195", index.ByPaddingKey["SAVR-1195"].Value);
        Assert.Equal("/lib/ABC-0007 [Studio]", index.ByPaddingKey["ABC-7"].Value);
        Assert.Equal(2, index.ByPaddingKey.Count);
    }

    [Fact]
    public async Task MissesAtOnce_ShareOneBuild_ThatDoesntRunOnTheCaller()
    {
        using var release = new ManualResetEventSlim();
        LibraryFolderIndex Slow(string root)
        {
            release.Wait(Patience);
            return Build(root);
        }

        // Would block here if the walk ran on the caller's thread.
        var waiting = Enumerable.Range(0, 20).Select(_ => cache.GetAsync("/a", Slow, default)).ToList();
        Assert.All(waiting, w => Assert.False(w.IsCompleted));
        release.Set();

        Assert.Single((await Task.WhenAll(waiting).WaitAsync(Patience)).Distinct());
        Assert.Equal(1, builds);
    }

    [Fact]
    public async Task CancellingOneWaiter_EvenTheFirst_LeavesTheBuildToTheOthers()
    {
        using var release = new ManualResetEventSlim();
        using var cancelled = new CancellationTokenSource();
        LibraryFolderIndex Slow(string root)
        {
            release.Wait(Patience);
            return Build(root);
        }
        var first = cache.GetAsync("/a", Slow, cancelled.Token);
        var second = cache.GetAsync("/a", Slow, default);

        await cancelled.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first);
        release.Set();

        Assert.Equal("/a", (await second.WaitAsync(Patience)).Folders["ABC-123"]);
        Assert.Equal(1, builds);
    }

    [Fact]
    public async Task AFailedBuild_IsntKept()
    {
        await Assert.ThrowsAsync<IOException>(() => cache.GetAsync("/a", _ => throw new IOException("share gone"), default));

        Assert.Equal("/a", (await cache.GetAsync("/a", Build, default)).Folders["ABC-123"]);
    }

    [Fact]
    public async Task AnEmptyIndex_IsntKept_SoADriveMountedSinceIsSeenAtOnce()
    {
        Assert.Empty((await cache.GetAsync("/a", _ => new LibraryFolderIndex(new Dictionary<string, string>()), default)).Folders);

        Assert.Equal("/a", (await cache.GetAsync("/a", Build, default)).Folders["ABC-123"]);
    }

    [Fact]
    public async Task AnIndex_IsKeptPerRoot_UntilItExpires()
    {
        await cache.GetAsync("/a", Build, default);
        await cache.GetAsync("/b", Build, default);
        time.Advance(LibraryFolderIndexCache.Lifetime - TimeSpan.FromSeconds(1));
        await cache.GetAsync("/a", Build, default);
        Assert.Equal(2, builds);

        time.Advance(TimeSpan.FromSeconds(1));
        await cache.GetAsync("/a", Build, default);
        Assert.Equal(3, builds);
    }
}
