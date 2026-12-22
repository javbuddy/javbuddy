using Javbuddy.Data;
using Javbuddy.Models;
using Javbuddy.Services.Infrastructure;
using Javbuddy.Services.Metrics;
using Javbuddy.Services.Movies;
using Microsoft.EntityFrameworkCore;

namespace Javbuddy.Services.LocalLibrary;

/// <summary>The configured library roots and which folder under them is a movie's.</summary>
public interface ILibraryFolderResolver
{
    Task<List<string>> GetRootPathsAsync(CancellationToken ct = default);

    /// <summary>True if at least one configured local-library root directory currently exists and
    /// is reachable. Used to guard automatic actions that treat an already-tracked movie's folder
    /// as gone (see LibraryRescanTask) against a false read caused by a temporarily unmounted
    /// network share rather than an actual on-disk deletion — if every configured root is
    /// unreachable, ListMovieCodesAsync would otherwise return an empty list indistinguishable from
    /// "the whole library was deleted".</summary>
    Task<bool> AnyRootReachableAsync(CancellationToken ct = default);

    /// <summary>Configured root paths (exactly as <see cref="Movie.LocalRootPath"/> stores them) whose
    /// folder doesn't currently exist — e.g. an unmounted share. Movies under these can't be judged
    /// missing from a scan that never looked inside them.</summary>
    Task<List<string>> GetUnreachableRootPathsAsync(CancellationToken ct = default);

    /// <summary>Lists every top-level folder name (i.e. candidate release code) across all
    /// configured root directories, deduplicated case-insensitively. Used by the Library Import
    /// page's local library scan — the only place this app enumerates directories in bulk.</summary>
    Task<List<string>> ListMovieCodesAsync(CancellationToken ct = default);

    /// <summary>Resolves which configured root path (see GetRootPathsAsync) a code's local folder
    /// lives under — the root half of <see cref="ResolveMovieFolderWithRootAsync"/>, so callers can
    /// show the user which Javbuddy-side root a code
    /// resolves to (e.g. as a hint next to a destination field whose value must be typed in a
    /// different filesystem's terms — see the torrent sorting wizard). Null if no configured root
    /// contains a matching folder for code.</summary>
    Task<string?> ResolveRootForCodeAsync(string code, CancellationToken ct = default);

    /// <summary>Resolves the absolute path to the movie's local folder — for a caller that needs to act on the whole folder,
    /// e.g. Movie Cleanup deleting it entirely. Null if no configured root contains
    /// a matching folder for code.</summary>
    Task<string?> ResolveMovieFolderPathAsync(string code, CancellationToken ct = default);

    /// <summary>The movie's local folder and the configured root it was found under: by exact name, then case-insensitively,
    /// then zero-padding tolerant. Both null when no root has one, or when the code isn't a single safe path segment.</summary>
    Task<(string? Root, string? Folder)> ResolveMovieFolderWithRootAsync(string code, CancellationToken ct = default);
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

public class LibraryFolderResolver(
    IDbContextFactory<AppDbContext> dbFactory,
    IConfiguration configuration,
    LibraryFolderIndexCache folderIndexes,
    LocalLibraryRootPathsCache? rootPathsCache = null) : ILibraryFolderResolver
{
    private static readonly HashSet<string> IgnoredDirectoryNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "extrafanart", "extrathumbs", "sample", "samples", "proof", "subs", "subtitles", "featurettes", ".actors", "actors", ".actor", "actor"
    };

    public async Task<List<string>> GetRootPathsAsync(CancellationToken ct = default)
    {
        var envPaths = LocalLibraryEnvConfig.GetRootPaths(configuration);
        if (envPaths.Count > 0)
        {
            return envPaths;
        }

        return rootPathsCache is null ? await ReadRootPathsAsync(ct) : await rootPathsCache.GetAsync(() => ReadRootPathsAsync(ct));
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
        return roots.Any(root => !string.IsNullOrWhiteSpace(root) && Directory.Exists(root));
    }

    public async Task<List<string>> GetUnreachableRootPathsAsync(CancellationToken ct = default)
    {
        var roots = await GetRootPathsAsync(ct);
        return roots.Where(root => !string.IsNullOrWhiteSpace(root) && !Directory.Exists(root)).ToList();
    }

    public async Task<List<string>> ListMovieCodesAsync(CancellationToken ct = default)
    {
        using var span = JavbuddyTracing.Source.StartActivity("library list movies");
        var roots = await GetRootPathsAsync(ct);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var codes = new List<string>();

        foreach (var root in roots)
        {
            if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root)) continue;

            foreach (var (code, _) in await GetRootFolderIndexAsync(root, ct))
            {
                if (seen.Add(code))
                {
                    codes.Add(code);
                }
            }
        }

        return codes;
    }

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
            || code is "." or "..")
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

        // Fallback: case-insensitive lookup in each root's (cached) top-level folder listing.
        foreach (var root in roots)
        {
            if (string.IsNullOrWhiteSpace(root)) continue;
            if ((await GetRootFolderIndexAsync(root, ct)).TryGetValue(code, out var match)) return (root, match);
        }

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
            foreach (var (folderName, folderPath) in await GetRootFolderIndexAsync(root, ct))
            {
                if (CodeNormalization.GetZeroPaddingToleranceKey(folderName) == paddingKey) return (root, folderPath);
            }
        }

        return (null, null);
    }

    // The fallback above used to enumerate a whole root per lookup, and a miss enumerated *every*
    // root — which is the normal outcome for a Missing movie, since it has no local folder at all.
    // The Movies grid asks for one poster per visible card, so over a network share that turned a
    // single screenful of thumbnails into hundreds of directory listings. Caching the listing for
    // a few seconds collapses a burst of thumbnail requests into one enumeration per root. The
    // exact-name Directory.Exists fast path above is deliberately left uncached, so a folder that
    // was just created (by the torrent sorter, which names them exactly after the code) is still
    // picked up immediately rather than after the TTL.
    private Task<IReadOnlyDictionary<string, string>> GetRootFolderIndexAsync(string root, CancellationToken ct) =>
        folderIndexes.GetAsync(root, BuildRootFolderIndex, ct);

    private static Dictionary<string, string> BuildRootFolderIndex(string root)
    {
        var index = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (!Directory.Exists(root)) return index;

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
            catch (IOException)
            {
                continue;
            }
            catch (UnauthorizedAccessException)
            {
                continue;
            }

            foreach (var dir in dirs)
            {
                var name = Path.GetFileName(dir);
                if (string.IsNullOrWhiteSpace(name)) continue;
                if (name.StartsWith('.') || IgnoredDirectoryNames.Contains(name)) continue;

                var isMovieFolder = LooksLikeMovieFolder(dir, name);
                if (isMovieFolder)
                {
                    index.TryAdd(name, dir);
                    var extracted = CodeNormalization.ExtractMovieCode(name);
                    if (extracted is not null)
                    {
                        index.TryAdd(extracted, dir);
                    }
                    continue;
                }

                if (depth < 2)
                {
                    queue.Enqueue((dir, depth + 1));
                }
                else
                {
                    index.TryAdd(name, dir);
                }
            }
        }

        return index;
    }

    private static bool LooksLikeMovieFolder(string folder, string name)
    {
        if (CodeNormalization.ExtractMovieCode(name) is { Length: > 0 } extracted
            && string.Equals(extracted, name, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        try
        {
            var files = Directory.EnumerateFiles(folder);
            foreach (var f in files)
            {
                var ext = Path.GetExtension(f);
                if (string.Equals(ext, ".nfo", StringComparison.OrdinalIgnoreCase)
                    || MovieVersionParser.VideoExtensions.Contains(ext, StringComparer.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
        }
        catch (IOException)
        {
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }

        return false;
    }
}
