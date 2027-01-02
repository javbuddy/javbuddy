using System.Collections.Concurrent;

namespace Javbuddy.Services.Movies;

/// <summary>The lookups of movies just added that are still running, so that a second add of the same movie can wait for the
/// first one's. Not a lock: nothing is refused or held back, and nobody waits when no lookup is running.
/// <para>Goes by the code the movie is stored with, not its id, so that a lookup is registered before its movie can be seen.
/// Don't wait for one while holding <see cref="MovieAddLock"/>. A singleton rather than static, so tests running at the same
/// time don't see each other's.</para></summary>
public sealed class MovieAddLookups
{
    private readonly ConcurrentDictionary<string, Task> running = new(StringComparer.Ordinal);

    /// <summary>Registers the lookup of the movie that is about to be saved as <paramref name="code"/>. Disposing the result
    /// ends it for everyone who waits, however it went.</summary>
    public IDisposable Start(string code)
    {
        var ended = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        // Replaces the one of a movie that was deleted while it was being looked up.
        running[code] = ended.Task;
        return new Registration(running, code, ended);
    }

    /// <summary>Completes, and never fails, when the movie's lookup ends. Null when none is running.</summary>
    public Task? Find(string code) => running.GetValueOrDefault(code);

    private sealed class Registration(ConcurrentDictionary<string, Task> running, string code, TaskCompletionSource ended) : IDisposable
    {
        public void Dispose()
        {
            // Only its own, not one that replaced it.
            running.TryRemove(KeyValuePair.Create(code, ended.Task));
            ended.TrySetResult();
        }
    }
}
