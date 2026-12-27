namespace Javbuddy.Services.Playback;

/// <summary>What one opened player records. Going back to a movie, or playing several clips of it, adds to the same
/// playback, so it counts as one play until the player is closed.</summary>
public sealed class PlaybackSession(IPlaybackHistoryService history)
{
    private readonly SemaphoreSlim gate = new(1, 1);
    private readonly Dictionary<int, int?> playbacks = [];

    public async Task AddAsync(int movieId, double seconds)
    {
        // One at a time: two first reports of a movie would each start a playback.
        await gate.WaitAsync();
        try
        {
            playbacks[movieId] = await history.RecordAsync(playbacks.GetValueOrDefault(movieId), movieId, seconds);
        }
        finally
        {
            gate.Release();
        }
    }
}
