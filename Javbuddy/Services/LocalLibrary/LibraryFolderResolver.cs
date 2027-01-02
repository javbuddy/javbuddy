using Javbuddy.Data;
using Javbuddy.Models;
using Javbuddy.Services.Infrastructure;
using Javbuddy.Services.Metrics;
using Javbuddy.Services.Movies;
using Microsoft.EntityFrameworkCore;

namespace Javbuddy.Services.LocalLibrary;

/// <summary>A movie's folder as the library scan found it. A movie's code finds the folder when it's either of these.</summary>
/// <param name="Name">The folder's whole name.</param>
/// <param name="Code">The code within a longer name ("ABCD-123" for "ABCD-123-F" or "ABCD-123 [Studio] - Title"). Null when
/// the name holds nothing more or no code, and when that code finds another folder.</param>
public sealed record LibraryMovieFolder(string Name, string? Code)
{
    /// <summary>The names this folder is found by.</summary>
    public IEnumerable<string> LookupCodes => Code is null ? [Name] : [Name, Code];
}

/// <summary>The configured library roots and which folder under them is a movie's.</summary>
public interface ILibraryFolderResolver
{
    Task<List<string>> GetRootPathsAsync(CancellationToken ct = default);

    /// <summary>True if at least one configured local-library root directory is currently reachable, i.e. not one
    /// <see cref="GetUnreachableFoldersAsync(CancellationToken)"/> lists. Used to guard automatic actions that treat an already-tracked movie's folder
    /// as gone (see LibraryRescanTask) against a false read caused by a temporarily unmounted
    /// network share rather than an actual on-disk deletion — if every configured root is
    /// unreachable, ListMovieFoldersAsync would otherwise return an empty list indistinguishable from
    /// "the whole library was deleted".</summary>
    Task<bool> AnyRootReachableAsync(CancellationToken ct = default);

    /// <summary>The library folders that can't be looked into now, whose movies therefore can't be judged missing:
    /// <list type="bullet">
    /// <item>Configured roots (as <see cref="Movie.LocalRootPath"/> stores them) that don't exist, or have no folders in
    /// them (or can't be listed) while a Got movie is recorded under them, e.g. an unmounted share, whose mount folder can
    /// stay behind empty. An empty root without such movies is reachable: a new library, or a root just pointed at another
    /// folder.</item>
    /// <item>Folders inside a reachable root that a Got movie is recorded in (<see cref="Movie.LocalGroupFolder"/>) and
    /// that have no folders in them or can't be listed: a drive mounted there. One that no longer exists was deleted or
    /// renamed, unless the folder above it is empty in turn. A movie recorded in a system folder is looked for in every
    /// root instead (<see cref="LibraryFolderRules.IsInSystemFolder"/>).</item>
    /// </list>
    /// Lists each folder that Got movies are recorded in, so not for use per movie: see the other overload.</summary>
    Task<List<string>> GetUnreachableFoldersAsync(CancellationToken ct = default);

    /// <summary>As <see cref="GetUnreachableFoldersAsync(CancellationToken)"/>, but inside the roots only looks at the
    /// folders <paramref name="movies"/> are recorded in.</summary>
    Task<List<string>> GetUnreachableFoldersAsync(IReadOnlyCollection<MovieLocation> movies, CancellationToken ct = default);

    /// <summary>Lists every movie folder across all configured root directories, once each. Of folders with the same
    /// name (ignoring case) only the first is listed, the one a lookup finds. Used by the Library Rescan task.</summary>
    Task<List<LibraryMovieFolder>> ListMovieFoldersAsync(CancellationToken ct = default);

    /// <summary>The paths of the folders <see cref="ListMovieFoldersAsync"/> couldn't look into (a permission problem, usually),
    /// so whatever they hold isn't in its list. A movie's own folder isn't looked into there, so it's never one.</summary>
    Task<List<string>> ListUnreadableFoldersAsync(CancellationToken ct = default);

    /// <summary>Resolves which configured root path (see GetRootPathsAsync) a code's local folder
    /// lives under — the root half of <see cref="ResolveMovieFolderWithRootAsync"/>, so callers can
    /// show the user which Javbuddy-side root a code
    /// resolves to (e.g. as a hint next to a destination field whose value must be typed in a
    /// different filesystem's terms — see TorrentSort.razor). Null if no configured root
    /// contains a matching folder for code.</summary>
    Task<string?> ResolveRootForCodeAsync(string code, CancellationToken ct = default);

    /// <summary>Resolves the absolute path to the movie's local folder — for a caller that needs to act on the whole folder,
    /// e.g. Movie Cleanup deleting it entirely. Null if no configured root contains
    /// a matching folder for code.</summary>
    Task<string?> ResolveMovieFolderPathAsync(string code, CancellationToken ct = default);

    /// <summary>The movie's local folder and the configured root it was found under: by exact name, then case-insensitively,
    /// then by the code within a longer name ("ABCD-123" for "ABCD-123-F"), then zero-padding tolerant.
    /// Both null when no root has one, or when the code isn't a single safe path segment.</summary>
    Task<(string? Root, string? Folder)> ResolveMovieFolderWithRootAsync(string code, CancellationToken ct = default);

    /// <summary>Until the result is disposed, this resolver keeps each root's folder index from its first lookup instead
    /// of walking the root again every <see cref="LibraryFolderIndexCache.Lifetime"/>. For a run over the whole library
    /// that lasts much longer than that (the Image Cache task): most of its lookups are of movies without a folder,
    /// which always go to the index. A folder named exactly after its code is still found the moment it appears; one
    /// with a longer name that appears during the run is found by the next run.</summary>
    IDisposable HoldFolderIndexes();

    /// <summary>Makes the next lookup walk the roots again, for a caller about to act on a folder's absence: the kept
    /// index can be older than a drive's mount.</summary>
    void ForgetFolderIndexes();
}

/// <summary>Reads local library root paths from environment variables / appsettings.
/// Supports standard .NET array configuration:
/// - Environment variables: LocalLibrary__RootPaths__0, LocalLibrary__RootPaths__1
/// - appsettings.json: "LocalLibrary": { "RootPaths": ["path1", "path2"] }
/// - Single string (JSON array, newline-separated, or comma-separated): LocalLibrary__RootPaths
/// Takes precedence over the Connections page when configured.</summary>
public static class LocalLibraryEnvConfig
{
    public static List<string> GetRootPaths(IConfiguration configuration) =>
        EnvConfig.GetList(configuration, "LocalLibrary:RootPaths", LibraryFolderResolver.ParseRootPaths);

    public static bool IsSet(IConfiguration configuration) => GetRootPaths(configuration).Count > 0;
}

public sealed class LibraryFolderResolver(
    IDbContextFactory<AppDbContext> dbFactory,
    IConfiguration configuration,
    LibraryFolderIndexCache folderIndexes,
    LocalLibraryRootPathsCache rootPathsCache) : ILibraryFolderResolver
{
    // Set while HoldFolderIndexes is in effect. This resolver is scoped, so only the run that asked for it sees them.
    private Dictionary<string, Task<LibraryFolderIndex>>? heldIndexes;

    public async Task<List<string>> GetRootPathsAsync(CancellationToken ct = default)
    {
        var envPaths = LocalLibraryEnvConfig.GetRootPaths(configuration);
        if (envPaths.Count > 0)
        {
            return envPaths;
        }

        return await rootPathsCache.GetAsync(() => ReadRootPathsAsync(ct));
    }

    private async Task<List<string>> ReadRootPathsAsync(CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var settings = await db.LocalLibrarySettings.ReadSingleRowAsync(ct);
        return ParseRootPaths(settings?.RootPaths);
    }

    public static List<string> ParseRootPaths(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return [];

        var trimmed = raw.Trim();
        if (trimmed.StartsWith('[') && trimmed.EndsWith(']'))
        {
            try
            {
                var parsed = System.Text.Json.JsonSerializer.Deserialize<List<string>>(trimmed);
                if (parsed is { Count: > 0 })
                {
                    return parsed.Where(p => !string.IsNullOrWhiteSpace(p)).Select(p => p.Trim()).ToList();
                }
            }
            catch (System.Text.Json.JsonException)
            {
                // Fall back to delimiter splitting
            }
        }

        return trimmed.Split([',', '\n', '\r', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
    }

    public async Task<bool> AnyRootReachableAsync(CancellationToken ct = default)
    {
        var roots = await GetRootPathsAsync(ct);
        var unreachable = await FindUnreachableRootsAsync(roots, ct);
        return roots.Any(root => !string.IsNullOrWhiteSpace(root) && !unreachable.Contains(root));
    }

    public async Task<List<string>> GetUnreachableFoldersAsync(CancellationToken ct = default)
    {
        List<MovieLocation> movies;
        await using (var db = await dbFactory.CreateDbContextAsync(ct))
        {
            var got = db.Movies.Where(m => m.Status == MovieStatus.Got && m.LocalRootPath != null);
            var folders = await got.Where(m => m.LocalGroupFolder != null)
                .Select(m => new { m.LocalRootPath, m.LocalGroupFolder })
                .Distinct()
                .ToListAsync(ct);
            // Not rescanned since the column was added, or recorded in a system folder, so these are looked for by code.
            var systemFolders = folders.Select(f => f.LocalGroupFolder!).Where(LibraryFolderRules.IsInSystemFolder).Distinct().ToList();
            var unrecorded = await got.Where(m => m.LocalGroupFolder == null || systemFolders.Contains(m.LocalGroupFolder))
                .Select(m => new MovieLocation(m.Code, m.LocalRootPath, m.LocalGroupFolder))
                .ToListAsync(ct);
            movies =
            [
                .. folders.Where(f => !systemFolders.Contains(f.LocalGroupFolder!)).Select(f => new MovieLocation("", f.LocalRootPath, f.LocalGroupFolder)),
                .. unrecorded,
            ];
        }
        return await FindUnreachableAsync(movies, ct);
    }

    public Task<List<string>> GetUnreachableFoldersAsync(IReadOnlyCollection<MovieLocation> movies, CancellationToken ct = default) =>
        // One without a recorded root could be in any folder.
        movies.Any(m => m.Root is null) ? GetUnreachableFoldersAsync(ct) : FindUnreachableAsync(movies, ct);

    private async Task<List<string>> FindUnreachableAsync(IReadOnlyCollection<MovieLocation> movies, CancellationToken ct)
    {
        var roots = await GetRootPathsAsync(ct);
        var unreachable = await FindUnreachableRootsAsync(roots, ct);
        var contents = new Dictionary<string, FolderContents>(StringComparer.Ordinal);
        foreach (var root in roots.Where(root => !string.IsNullOrWhiteSpace(root)).Except(unreachable).ToList())
        {
            var groups = new SortedSet<string>(StringComparer.Ordinal);
            LibraryFolderIndex? index = null;
            var anyNotFound = false;
            foreach (var movie in movies)
            {
                // One recorded in a system folder could be in any root.
                var isInSystemFolder = movie.GroupFolder is not null && LibraryFolderRules.IsInSystemFolder(movie.GroupFolder);
                if (!isInSystemFolder && !UnreachableFolders.IsSameFolder(movie.Root!, root)) continue;

                if (!isInSystemFolder && movie.GroupFolder is { } recorded)
                {
                    groups.Add(recorded);
                    continue;
                }

                // The index can be older than an unmount, but then it still has the movie, and the folder is looked at below.
                index ??= await GetRootFolderIndexAsync(root, ct);
                if (index.Find(movie.Code) is { } folder) groups.Add(GetGroupFolder(root, folder)!);
                else anyNotFound = true;
            }
            if (anyNotFound) groups.UnionWith(index!.GroupFolders);

            unreachable.AddRange(groups.Select(group => FindUnreachableGroup(root, group, contents)).OfType<string>().Distinct().Except(unreachable).ToList());
        }
        return unreachable;
    }

    private async Task<List<string>> FindUnreachableRootsAsync(List<string> roots, CancellationToken ct)
    {
        var suspects = roots.Where(root => !string.IsNullOrWhiteSpace(root) && ReadContents(root) != FolderContents.Folders).ToList();
        if (!suspects.Any(Directory.Exists)) return suspects;

        await using var db = await dbFactory.CreateDbContextAsync(ct);
        // Got only: a movie the user marked as Wanted no longer claims to have files there.
        var recorded = await db.Movies
            .Where(m => m.Status == MovieStatus.Got && m.LocalRootPath != null)
            .Select(m => m.LocalRootPath!)
            .Distinct()
            .ToListAsync(ct);
        return suspects.Where(root => !Directory.Exists(root) || recorded.Any(r => UnreachableFolders.IsSameFolder(r, root))).ToList();
    }

    /// <summary>The folder that hides what was in <paramref name="group"/>, or null when nothing does. A drive takes the
    /// folders on it along, so for a group folder that is gone the one above it decides: "vr/Studio" on a drive mounted at
    /// "vr". The root itself was judged before.</summary>
    private static string? FindUnreachableGroup(string root, string group, Dictionary<string, FolderContents> known)
    {
        for (var folder = group; !string.IsNullOrEmpty(folder); folder = Path.GetDirectoryName(folder))
        {
            var path = Path.Combine(root, folder);
            if (!known.TryGetValue(path, out var contents)) known[path] = contents = ReadContents(path);
            if (contents != FolderContents.Missing) return contents == FolderContents.Nothing ? path : null;
        }
        return null;
    }

    private enum FolderContents
    {
        Missing,

        /// <summary>No folder the scan would look at, or it can't be listed.</summary>
        Nothing,

        Folders
    }

    /// <summary>Always read from disk, never from the folder index, which can be older than the mount.</summary>
    private static FolderContents ReadContents(string folder)
    {
        try
        {
            return Directory.EnumerateDirectories(folder)
                .Any(dir => LibraryFolderRules.Classify(Path.GetFileName(dir), 0, () => true) != LibraryFolderKind.Ignored)
                ? FolderContents.Folders
                : FolderContents.Nothing;
        }
        catch (DirectoryNotFoundException)
        {
            return FolderContents.Missing;
        }
        catch (IOException)
        {
            return FolderContents.Nothing;
        }
        catch (UnauthorizedAccessException)
        {
            return FolderContents.Nothing;
        }
    }

    /// <summary>What <see cref="Movie.LocalGroupFolder"/> stores for a movie's folder found under a root.</summary>
    public static string? GetGroupFolder(string? root, string movieFolder) =>
        root is null || Path.GetDirectoryName(movieFolder) is not { } parent ? null : GetRelativeFolder(root, parent);

    private static string GetRelativeFolder(string root, string folder) =>
        Path.GetRelativePath(root, folder) is var relative && relative == "." ? "" : relative.Replace(Path.DirectorySeparatorChar, '/');

    public async Task<List<LibraryMovieFolder>> ListMovieFoldersAsync(CancellationToken ct = default)
    {
        using var span = JavbuddyTracing.Source.StartActivity("library list movies");
        var indexes = new List<IReadOnlyDictionary<string, string>>();
        foreach (var root in await GetRootPathsAsync(ct))
        {
            if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root)) continue;
            indexes.Add((await GetRootFolderIndexAsync(root, ct)).Folders);
        }

        var names = indexes.SelectMany(index => index.Where(IsFolderName)).Select(e => e.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var listed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var folders = new List<LibraryMovieFolder>();
        foreach (var index in indexes)
        {
            var codes = index.Where(e => !IsFolderName(e)).ToDictionary(e => e.Value, e => e.Key, StringComparer.Ordinal);
            foreach (var (name, path) in index.Where(IsFolderName))
            {
                if (!listed.Add(name)) continue;

                // As in ResolveMovieFolderWithRootAsync: a folder named after the code comes first, then the first root's.
                var code = codes.GetValueOrDefault(path);
                if (code is not null && (names.Contains(code) || !listed.Add(code))) code = null;
                folders.Add(new LibraryMovieFolder(name, code));
            }
        }

        return folders;
    }

    public async Task<List<string>> ListUnreadableFoldersAsync(CancellationToken ct = default)
    {
        var unreadable = new List<string>();
        foreach (var root in await GetRootPathsAsync(ct))
        {
            if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root)) continue;
            unreadable.AddRange((await GetRootFolderIndexAsync(root, ct)).UnreadableFolders);
        }
        return unreadable;
    }

    private static bool IsFolderName(KeyValuePair<string, string> entry) => LibraryFolderIndex.IsFolderName(entry);

    public async Task<string?> ResolveRootForCodeAsync(string code, CancellationToken ct = default)
    {
        var (root, _) = await ResolveMovieFolderWithRootAsync(code, ct);
        return root;
    }

    public async Task<string?> ResolveMovieFolderPathAsync(string code, CancellationToken ct = default)
    {
        var (_, folder) = await ResolveMovieFolderWithRootAsync(code, ct);
        return folder;
    }

    public async Task<(string? Root, string? Folder)> ResolveMovieFolderWithRootAsync(string code, CancellationToken ct = default)
    {
        // code ends up in Path.Combine() below — reject anything that isn't a single, safe
        // path segment before it ever touches the filesystem (no traversal via "..", no
        // absolute paths, no separators).
        if (string.IsNullOrWhiteSpace(code)
            || code.IndexOfAny(new[] { '/', '\\' }) >= 0
            || code is "." or ".."
            // Imported by an earlier version, which took a recycle bin with a video in it for a movie.
            || LibraryFolderRules.IsSystemFolder(code))
        {
            return (null, null);
        }

        var roots = await GetRootPathsAsync(ct);

        // Fast path: exact-case match, no directory enumeration.
        foreach (var root in roots)
        {
            if (string.IsNullOrWhiteSpace(root)) continue;
            var exact = Path.Combine(root, code);
            if (Directory.Exists(exact)) return (root, exact);
        }

        // Fallback: case-insensitive lookup in each root's (cached) folder index. A folder named after the code in a later
        // root comes before one that only has the code in a longer name.
        (string Root, string Folder)? withinName = null;
        foreach (var root in roots)
        {
            if (string.IsNullOrWhiteSpace(root)) continue;
            if (!(await GetRootFolderIndexAsync(root, ct)).Folders.TryGetValue(code, out var match)) continue;
            // The index can be older than an unmount or a delete, and a folder that is gone would read as one without files.
            if (!Directory.Exists(match)) continue;
            if (IsFolderName(new(code, match))) return (root, match);
            withinName ??= (root, match);
        }
        if (withinName is { } found) return found;

        // Last resort: the folder's name and the movie's code can be the same release with
        // different zero-padding (e.g. movie.Code "SAVR-1195" vs a folder named "SAVR-01195") —
        // compare zero-padding-tolerant keys instead of the literal name. Deliberately narrower
        // than CodeNormalization.GetCanonicalKey (used for r18.dev dedup): that method's
        // distributor prefix/suffix stripping is too permissive here and can collapse two
        // unrelated folder names to the same key.
        var paddingKey = CodeNormalization.GetZeroPaddingToleranceKey(code);
        if (paddingKey is null) return (null, null);
        foreach (var root in roots)
        {
            if (string.IsNullOrWhiteSpace(root)) continue;
            if (!(await GetRootFolderIndexAsync(root, ct)).ByPaddingKey.TryGetValue(paddingKey, out var entry)) continue;
            if (!Directory.Exists(entry.Value)) continue;
            // As above, and as LibraryRescanTask.FindClaimedFolders decides whose folder it is.
            if (IsFolderName(entry)) return (root, entry.Value);
            withinName ??= (root, entry.Value);
        }

        return withinName is { } padded ? padded : (null, null);
    }

    // The fallback above used to enumerate a whole root per lookup, and a miss enumerated *every*
    // root — which is the normal outcome for a Missing movie, since it has no local folder at all.
    // The Movies grid asks for one poster per visible card, so over a network share that turned a
    // single screenful of thumbnails into hundreds of directory listings. Caching the listing for
    // a few seconds collapses a burst of thumbnail requests into one enumeration per root. The
    // exact-name Directory.Exists fast path above is deliberately left uncached, so a folder that
    // was just created (by the torrent sorter, which names them exactly after the code) is still
    // picked up immediately rather than after the TTL.
    private Task<LibraryFolderIndex> GetRootFolderIndexAsync(string root, CancellationToken ct)
    {
        if (heldIndexes is not { } held) return folderIndexes.GetAsync(root, BuildRootFolderIndex, ct);

        lock (held)
        {
            // One that failed (the root went offline mid-walk) is asked for again rather than kept.
            if (!held.TryGetValue(root, out var index) || index.IsFaulted || index.IsCanceled)
            {
                held[root] = index = folderIndexes.GetAsync(root, BuildRootFolderIndex, CancellationToken.None);
            }
            return index.WaitAsync(ct);
        }
    }

    public IDisposable HoldFolderIndexes()
    {
        heldIndexes ??= new Dictionary<string, Task<LibraryFolderIndex>>(StringComparer.Ordinal);
        return new HeldIndexes(this);
    }

    public void ForgetFolderIndexes() => folderIndexes.Invalidate();

    private sealed class HeldIndexes(LibraryFolderResolver resolver) : IDisposable
    {
        public void Dispose() => resolver.heldIndexes = null;
    }

    private static LibraryFolderIndex BuildRootFolderIndex(string root)
    {
        var groupFolders = new List<string>();
        var unreadableFolders = new SortedSet<string>(StringComparer.Ordinal);
        return new LibraryFolderIndex(ListRootFolders(root, groupFolders, unreadableFolders), groupFolders, unreadableFolders);
    }

    private static Dictionary<string, string> ListRootFolders(string root, List<string> groupFolders, SortedSet<string> unreadableFolders)
    {
        var index = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (!Directory.Exists(root)) return index;

        var movieFolders = new List<string>();
        var queue = new Queue<(string DirPath, int Depth)>();
        queue.Enqueue((root, 0));

        while (queue.Count > 0)
        {
            var (currentDir, depth) = queue.Dequeue();

            string[] dirs;
            try
            {
                dirs = Directory.GetDirectories(currentDir);
            }
            // Deleted since the folder above it was listed.
            catch (DirectoryNotFoundException)
            {
                continue;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                unreadableFolders.Add(currentDir);
                continue;
            }

            // Listed but not to be entered (mode r--): its folders have names here, but none can be found by its path. They
            // stay in the index, so a movie in one isn't taken for deleted.
            if (dirs.Length > 0 && !dirs.Any(Directory.Exists)) unreadableFolders.Add(currentDir);

            // The file system's own order can change between scans, and with it which of two folders a code finds.
            Array.Sort(dirs, StringComparer.Ordinal);
            foreach (var dir in dirs)
            {
                var name = Path.GetFileName(dir);
                if (string.IsNullOrWhiteSpace(name)) continue;
                switch (LibraryFolderRules.Classify(name, depth, () => HoldsMovieFiles(dir, unreadableFolders)))
                {
                    case LibraryFolderKind.Movie:
                        index.TryAdd(name, dir);
                        movieFolders.Add(dir);
                        break;
                    case LibraryFolderKind.Group:
                        queue.Enqueue((dir, depth + 1));
                        groupFolders.Add(GetRelativeFolder(root, dir));
                        break;
                    case LibraryFolderKind.DepthLimit:
                        index.TryAdd(name, dir);
                        break;
                }
            }
        }

        // After every name, so "ABCD-123" finds the folder named that rather than "ABCD-123-F", whichever was seen first.
        foreach (var dir in movieFolders)
        {
            if (CodeNormalization.ExtractFolderCode(Path.GetFileName(dir)) is { } extracted) index.TryAdd(extracted, dir);
        }

        return index;
    }

    private static bool HoldsMovieFiles(string folder, SortedSet<string> unreadableFolders)
    {
        try
        {
            return Directory.EnumerateFiles(folder).Any(LibraryFolderRules.IsMovieFile);
        }
        catch (DirectoryNotFoundException)
        {
            return false;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            unreadableFolders.Add(folder);
            return false;
        }
    }
}
