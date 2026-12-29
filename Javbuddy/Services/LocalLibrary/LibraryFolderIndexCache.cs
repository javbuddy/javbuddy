using Javbuddy.Services.Movies;

namespace Javbuddy.Services.LocalLibrary;

/// <summary>One library root's movie folders as a walk of it found them.</summary>
public sealed class LibraryFolderIndex
{
    public LibraryFolderIndex(IReadOnlyDictionary<string, string> folders, IReadOnlyCollection<string>? groupFolders = null, IReadOnlyCollection<string>? unreadableFolders = null)
    {
        Folders = folders;
        GroupFolders = groupFolders ?? [];
        UnreadableFolders = unreadableFolders ?? [];

        var byPaddingKey = new Dictionary<string, KeyValuePair<string, string>>(StringComparer.Ordinal);
        foreach (var entry in folders)
        {
            if (CodeNormalization.GetZeroPaddingToleranceKey(entry.Key) is not { } key) continue;
            // A folder's whole name comes before the code within a longer one; of two alike, the first.
            if (!byPaddingKey.TryGetValue(key, out var kept) || (!IsFolderName(kept) && IsFolderName(entry))) byPaddingKey[key] = entry;
        }
        ByPaddingKey = byPaddingKey;
    }

    /// <summary>Each folder's path by its name and, for a longer name, by the code within it. Ignores case.</summary>
    public IReadOnlyDictionary<string, string> Folders { get; }

    /// <summary>The folders searched for movies, empty ones included, as <see cref="Models.Movie.LocalGroupFolder"/>
    /// stores them.</summary>
    public IReadOnlyCollection<string> GroupFolders { get; }

    /// <summary>The paths of the folders the walk wasn't allowed to look into, or couldn't. Only those it has to look into: a
    /// folder named after a movie isn't one.</summary>
    public IReadOnlyCollection<string> UnreadableFolders { get; }

    /// <summary>The entry of <see cref="Folders"/> a code finds when only its zero-padding differs ("SAVR-1195" for a
    /// folder named "SAVR-01195"), by <see cref="CodeNormalization.GetZeroPaddingToleranceKey"/>. Worked out once per
    /// walk: a movie without a folder ends up here on every lookup.</summary>
    public IReadOnlyDictionary<string, KeyValuePair<string, string>> ByPaddingKey { get; }

    /// <summary>The path of the folder a code finds in this root, or null.</summary>
    public string? Find(string code) =>
        Folders.TryGetValue(code, out var folder) ? folder
        : CodeNormalization.GetZeroPaddingToleranceKey(code) is { } key && ByPaddingKey.TryGetValue(key, out var entry) ? entry.Value
        : null;

    /// <summary>Whether an entry of <see cref="Folders"/> is a folder's whole name, rather than the code within it.</summary>
    public static bool IsFolderName(KeyValuePair<string, string> entry) =>
        string.Equals(Path.GetFileName(entry.Value), entry.Key, StringComparison.OrdinalIgnoreCase);
}

/// <summary>Each library root's folder index, kept for <see cref="Lifetime"/>. A singleton, so that however many posters,
/// circuits and API calls miss it at once, the root (often a network share) is walked once and they share the
/// result.</summary>
public sealed class LibraryFolderIndexCache(TimeProvider time)
{
    public static readonly TimeSpan Lifetime = TimeSpan.FromSeconds(30);

    private readonly Lock gate = new();
    private readonly Dictionary<string, Entry> entries = new(StringComparer.Ordinal);

    /// <summary>The root's index, built by <paramref name="build"/> on the thread pool when there's no current one.
    /// Cancelling <paramref name="ct"/> only stops this caller waiting: the build goes on for the others. One that fails
    /// fails its waiters and isn't kept. Nor is an empty one: the root may be a drive about to be mounted, whose movies would
    /// be taken for gone, and walking it again costs next to nothing.</summary>
    public Task<LibraryFolderIndex> GetAsync(string root, Func<string, LibraryFolderIndex> build, CancellationToken ct)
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

    private LibraryFolderIndex Build(string root, Entry entry, Func<string, LibraryFolderIndex> build)
    {
        try
        {
            var index = build(root);
            // From the end of the walk, which can itself take longer than the index is kept.
            lock (gate)
            {
                entry.BuiltAt = time.GetTimestamp();
                if (index.Folders.Count == 0 && entries.GetValueOrDefault(root) == entry) entries.Remove(root);
            }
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
        public Task<LibraryFolderIndex> Index { get; set; } = null!;

        /// <summary>Null while it's being built.</summary>
        public long? BuiltAt { get; set; }
    }
}
