using Javbuddy.Services.Scenes;

namespace Javbuddy.Components.Shared;

/// <summary>Play all / Shuffle over clips (the Scenes wall and Actor Detail's sections). Unlike <see cref="Playlist{T}"/>
/// it holds only the clips' ids, and reads what the player needs a block at a time: the current clip's block and the ones
/// on either side of it, ahead of time, so that Next at a clip's end doesn't wait for a query. A clip deleted since the
/// ids were read is skipped and no longer counted. Used on the circuit only.</summary>
public sealed class ClipPlaylist(PlayerClipKind kind, int[] ids, Func<IReadOnlyCollection<int>, Task<IReadOnlyList<WallPlaylistClip>>> load)
{
    public const int BlockSize = 50;

    // The blocks around the current clip, by number: their clips by id.
    private readonly Dictionary<int, Task<Dictionary<int, PlayerClip>>> blocks = [];
    // The places of the clips found deleted.
    private readonly HashSet<int> deleted = [];
    private int index = -1;
    private bool moving;

    /// <summary>The clip being played; null before the first <see cref="TryNextAsync"/>.</summary>
    public PlayerClip? Current { get; private set; }

    public int Count => ids.Length - deleted.Count;

    /// <summary>1-based, for "3 of 12".</summary>
    public int Position => index + 1 - deleted.Count(place => place < index);

    /// <summary>Reads the ids and starts the playlist at its first clip; null when there is nothing to play.</summary>
    public static async Task<ClipPlaylist?> StartAsync(ISceneWallQueryService wall, PlayerClipKind kind, SceneWallFilter filter, SceneWallSort sort, int randomSeed, bool shuffle)
    {
        var clipKind = kind switch
        {
            PlayerClipKind.Highlight => ClipKind.Highlight,
            PlayerClipKind.Apex => ClipKind.Apex,
            _ => ClipKind.Scene,
        };
        var ids = await wall.GetPlaylistIdsAsync(clipKind, filter, sort, randomSeed);
        if (shuffle) Random.Shared.Shuffle(ids);
        var playlist = new ClipPlaylist(kind, ids, block => wall.GetPlaylistClipsAsync(clipKind, block));
        return await playlist.TryNextAsync() == MoveResult.Moved ? playlist : null;
    }

    /// <summary>Moves to the next clip that still exists; stays at the last.</summary>
    public Task<MoveResult> TryNextAsync() => MoveAsync(1);

    /// <summary>Moves back to the previous clip that still exists; stays at the first.</summary>
    public Task<MoveResult> TryPreviousAsync() => MoveAsync(-1);

    private async Task<MoveResult> MoveAsync(int step)
    {
        // A second press while the first still waits for its block, or the clip ending meanwhile, is the same move.
        if (moving) return MoveResult.AlreadyMoving;
        moving = true;
        try
        {
            for (var place = index + step; place >= 0 && place < ids.Length; place += step)
            {
                if (deleted.Contains(place) || !(await BlockAsync(place / BlockSize)).TryGetValue(ids[place], out var clip)) continue;
                index = place;
                Current = clip;
                LoadAround(place / BlockSize);
                return MoveResult.Moved;
            }
            return MoveResult.AtTheEnd;
        }
        finally
        {
            moving = false;
        }
    }

    private async Task<Dictionary<int, PlayerClip>> BlockAsync(int block)
    {
        // One that failed ahead of time is tried again now that it's needed; a second failure is the caller's to show.
        if (!blocks.TryGetValue(block, out var loading) || loading.IsFaulted || loading.IsCanceled)
        {
            blocks[block] = loading = LoadBlockAsync(block);
        }
        var clips = await loading;
        for (var place = block * BlockSize; place < Math.Min(ids.Length, (block + 1) * BlockSize); place++)
        {
            if (!clips.ContainsKey(ids[place])) deleted.Add(place);
        }
        return clips;
    }

    private async Task<Dictionary<int, PlayerClip>> LoadBlockAsync(int block) =>
        (await load(ids[(block * BlockSize)..Math.Min(ids.Length, (block + 1) * BlockSize)]))
        .ToDictionary(clip => clip.Id, clip => PlayerClip.FromPlaylist(kind, clip));

    // Off the circuit's thread: SQLite's queries run synchronously, and the clip that was moved to should start first.
    private void LoadAround(int current)
    {
        foreach (var far in blocks.Keys.Where(block => Math.Abs(block - current) > 1).ToList()) blocks.Remove(far);
        foreach (var near in (int[])[current + 1, current - 1])
        {
            if (near < 0 || near * BlockSize >= ids.Length || blocks.ContainsKey(near)) continue;
            var loading = Task.Run(() => LoadBlockAsync(near));
            // Its failure shows when the block is needed; until then nobody awaits it.
            _ = loading.ContinueWith(static t => t.Exception, CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted, TaskScheduler.Default);
            blocks[near] = loading;
        }
    }

    public enum MoveResult
    {
        Moved,
        /// <summary>There is no clip that way: it stays where it is.</summary>
        AtTheEnd,
        /// <summary>An earlier move is still waiting for its clips, and will finish on its own.</summary>
        AlreadyMoving,
    }
}
