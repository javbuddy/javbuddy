namespace Javbuddy.Services.SceneMedia;

/// <summary>Puts a batch's clips back in the order its caller listed the movies. A page passes its cards' movies top
/// first, and SceneMediaQueue runs its jobs first in, first out, so the cards on screen get their media first; the
/// database returns the rows in no particular order.</summary>
public static class MovieOrder
{
    /// <summary>Stable: clips of one movie keep their order. A movie the caller didn't list goes last.</summary>
    public static List<T> As<T>(IEnumerable<T> items, IReadOnlyCollection<int> movieIds, Func<T, int> movieId)
    {
        var position = new Dictionary<int, int>();
        foreach (var id in movieIds) position.TryAdd(id, position.Count);
        return [.. items.OrderBy(item => position.GetValueOrDefault(movieId(item), int.MaxValue))];
    }
}
