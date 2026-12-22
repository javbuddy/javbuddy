namespace Javbuddy.Services.LocalLibrary;

/// <summary>Each library root's folder index, kept for <see cref="Lifetime"/>. A singleton, so that however many posters,
/// circuits and API calls miss it at once, the root (often a network share) is walked once and they share the
/// result.</summary>
public sealed class LibraryFolderIndexCache(TimeProvider? timeProvider = null)
{
    public static readonly TimeSpan Lifetime = TimeSpan.FromSeconds(30);

    private readonly TimeProvider time = timeProvider ?? TimeProvider.System;
    private readonly Lock gate = new();
    private readonly Dictionary<string, Entry> entries = new(StringComparer.Ordinal);

    /// <summary>The root's index, built by <paramref name="build"/> on the thread pool when there's no current one.
    /// Cancelling <paramref name="ct"/> only stops this caller waiting: the build goes on for the others. One that fails
    /// fails its waiters and isn't kept.</summary>
    public Task<IReadOnlyDictionary<string, string>> GetAsync(string root, Func<string, IReadOnlyDictionary<string, string>> build, CancellationToken ct)
    {
        lock (gate)
        {
            if (entries.TryGetValue(root, out var entry) && !IsExpired(entry)) return entry.Index.WaitAsync(ct);

            // Roots no longer configured would otherwise stay for good.
            foreach (var expired in entries.Where(e => IsExpired(e.Value)).Select(e => e.Key).ToList()) entries.Remove(expired);
            entry = new Entry();
            entries[root] = entry;
            entry.Index = Task.Run(() => Build(root, entry, build), CancellationToken.None);
            return entry.Index.WaitAsync(ct);
        }
    }

    /// <summary>Forgets every index, so the next lookup walks its root again. A walk still running serves only those
    /// already waiting for it.</summary>
    public void Invalidate()
    {
        lock (gate) entries.Clear();
    }

    private IReadOnlyDictionary<string, string> Build(string root, Entry entry, Func<string, IReadOnlyDictionary<string, string>> build)
    {
        try
        {
            var index = build(root);
            // From the end of the walk, which can itself take longer than the index is kept.
            lock (gate) entry.BuiltAt = time.GetTimestamp();
            return index;
        }
        catch
        {
            lock (gate)
            {
                if (entries.GetValueOrDefault(root) == entry) entries.Remove(root);
            }
            throw;
        }
    }

    private bool IsExpired(Entry entry) => entry.BuiltAt is { } builtAt && time.GetElapsedTime(builtAt) >= Lifetime;

    private sealed class Entry
    {
        public Task<IReadOnlyDictionary<string, string>> Index { get; set; } = null!;

        /// <summary>Null while it's being built.</summary>
        public long? BuiltAt { get; set; }
    }
}
