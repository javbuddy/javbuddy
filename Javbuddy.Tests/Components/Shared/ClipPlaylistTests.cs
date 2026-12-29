using Javbuddy.Components.Shared;
using Javbuddy.Services.Scenes;
using static Javbuddy.Components.Shared.ClipPlaylist;

namespace Javbuddy.Tests.Components.Shared;

public sealed class ClipPlaylistTests
{
    private readonly HashSet<int> gone = [];
    private readonly List<int[]> loads = [];
    // Set to hold back every load after the first.
    private TaskCompletionSource? held;
    private Exception? failure;

    private static WallPlaylistClip Clip(int id) => new(id, id * 10, $"ABC-{id}", $"Clip {id}", 0, 60, null, null, 600);

    private async Task<IReadOnlyList<WallPlaylistClip>> LoadAsync(IReadOnlyCollection<int> ids)
    {
        bool first;
        lock (loads)
        {
            first = loads.Count == 0;
            loads.Add([.. ids]);
        }
        if (!first && held is { } gate) await gate.Task;
        if (failure is { } error) throw error;
        return [.. ids.Where(id => !gone.Contains(id)).Select(Clip)];
    }

    private ClipPlaylist Create(int count) => new(PlayerClipKind.Scene, [.. Enumerable.Range(1, count)], LoadAsync);

    private int LoadCount
    {
        get { lock (loads) return loads.Count; }
    }

    private async Task LoadedAsync(int count) => Assert.True(await WaitAsync(() => LoadCount >= count), $"{LoadCount} of {count} blocks were loaded");

    private static async Task<bool> WaitAsync(Func<bool> condition)
    {
        for (var i = 0; i < 500 && !condition(); i++) await Task.Delay(10);
        return condition();
    }

    private static async Task<List<int>> PlayToTheEndAsync(ClipPlaylist playlist)
    {
        List<int> played = [];
        while (await playlist.TryNextAsync() == MoveResult.Moved) played.Add(playlist.Current!.Id);
        return played;
    }

    [Fact]
    public async Task PlaysEveryClipInOrder_ReadingOnlyTheBlocksAroundIt()
    {
        var playlist = Create(BlockSize * 3 + 1);

        await playlist.TryNextAsync();
        await LoadedAsync(2);

        Assert.Equal((1, 1, 151), (playlist.Current!.Id, playlist.Position, playlist.Count));
        Assert.Equal([50, 50], loads.Select(l => l.Length)); // its own block and the next, not all 151

        Assert.Equal(Enumerable.Range(2, 150), await PlayToTheEndAsync(playlist));
        Assert.Equal((151, 151), (playlist.Position, playlist.Count));
        Assert.Equal(151, playlist.Current!.Id); // stays on the last
        Assert.Equal([50, 50, 50, 1], loads.OrderBy(l => l[0]).Select(l => l.Length)); // each block read once
    }

    [Fact]
    public async Task Next_AcrossABlocksEdge_DoesNotWaitForAQuery_InEitherDirection()
    {
        var playlist = Create(BlockSize * 3);
        for (var i = 0; i < BlockSize; i++) await playlist.TryNextAsync();
        await LoadedAsync(2);
        Assert.Equal(BlockSize, playlist.Position);
        // The next block was read ahead; whatever is asked for from here on never answers.
        await playlist.TryNextAsync();
        await playlist.TryPreviousAsync();
        await LoadedAsync(3);
        held = new TaskCompletionSource();

        Assert.True(playlist.TryNextAsync().IsCompletedSuccessfully);
        Assert.Equal(BlockSize + 1, playlist.Current!.Id);
        Assert.True(playlist.TryPreviousAsync().IsCompletedSuccessfully);
        Assert.Equal(BlockSize, playlist.Current!.Id);
    }

    [Fact]
    public async Task ADeletedClip_IsSkipped_AndNotCounted()
    {
        gone.UnionWith([1, 4, 5]);
        var playlist = Create(6);

        Assert.Equal([2, 3, 6], await PlayToTheEndAsync(playlist));
        Assert.Equal((3, 3), (playlist.Position, playlist.Count));

        Assert.Equal(MoveResult.Moved, await playlist.TryPreviousAsync());
        Assert.Equal((3, 2, 3), (playlist.Current!.Id, playlist.Position, playlist.Count));
        await playlist.TryPreviousAsync();
        // Nothing before it exists any more, so it is the first.
        Assert.Equal((2, 1), (playlist.Current!.Id, playlist.Position));
        Assert.Equal(MoveResult.AtTheEnd, await playlist.TryPreviousAsync());
        Assert.Equal(2, playlist.Current!.Id);
    }

    [Fact]
    public async Task ABlockWhoseClipsAreAllDeleted_IsSkipped()
    {
        gone.UnionWith(Enumerable.Range(BlockSize, BlockSize + 1)); // the last of the first block and all of the second
        var playlist = Create(BlockSize * 2 + 3);
        for (var i = 1; i < BlockSize; i++) await playlist.TryNextAsync();

        await playlist.TryNextAsync();

        Assert.Equal((BlockSize * 2 + 1, BlockSize, BlockSize + 2), (playlist.Current!.Id, playlist.Position, playlist.Count));
    }

    [Fact]
    public async Task WithNothingLeft_ThereIsNoFirstClip()
    {
        gone.UnionWith([1, 2]);

        Assert.Equal(MoveResult.AtTheEnd, await Create(2).TryNextAsync());
        Assert.Equal(MoveResult.AtTheEnd, await Create(0).TryNextAsync());
    }

    [Fact]
    public async Task ABlockThatFailedAheadOfTime_IsReadAgainWhenItIsNeeded()
    {
        var playlist = Create(BlockSize + 1);
        failure = new InvalidOperationException("database is locked");
        await Assert.ThrowsAsync<InvalidOperationException>(playlist.TryNextAsync);

        // The first block works again, but the second fails while it is read ahead.
        failure = null;
        held = new TaskCompletionSource();
        var first = playlist.TryNextAsync();
        held.SetResult();
        await first;
        await LoadedAsync(3);

        Assert.Equal(BlockSize, (await PlayToTheEndAsync(playlist)).Count);
        Assert.Equal((BlockSize + 1, BlockSize + 1), (playlist.Position, playlist.Count));
    }

    [Fact]
    public async Task ASecondPress_WhileTheFirstWaitsForItsBlock_IsTheSameMove()
    {
        held = new TaskCompletionSource();
        var playlist = Create(BlockSize + 2);
        for (var i = 0; i < BlockSize; i++) await playlist.TryNextAsync();

        var waiting = playlist.TryNextAsync();
        Assert.Equal(MoveResult.AlreadyMoving, await playlist.TryNextAsync());
        Assert.Equal(BlockSize, playlist.Position); // still on its clip
        held.SetResult();

        Assert.Equal(MoveResult.Moved, await waiting);
        Assert.Equal(BlockSize + 1, playlist.Current!.Id);
    }
}
