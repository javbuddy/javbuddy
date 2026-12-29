using System.Collections.Concurrent;
using System.IO.Enumeration;
using Javbuddy.Services.Common;
using Javbuddy.Services.Infrastructure;
using Javbuddy.Services.QBittorrent;

namespace Javbuddy.Services.Torrents;

/// <summary>Whether another torrent in qBittorrent uses a torrent's files (cross-seeding). qBittorrent doesn't look at that
/// itself: deleting one torrent with its files takes them from the other. Paths are compared ignoring case, since a wrong match
/// only keeps files.
/// <para>There can be thousands of torrents, so only those that can share a file are asked for theirs, one request each: by where
/// their content is, by the links Javbuddy finds in it, and where it can't look, by size. An instance keeps those answers, so it
/// is for one check, or for one run over several downloads.</para></summary>
public sealed class TorrentSharedFiles(IQBittorrentClient qBittorrentClient, IPathMappingService pathMappingService, TorrentSyncMemory memory)
{
    /// <summary>What qBittorrent adds to the name of an unfinished file, when set to.</summary>
    private const string UnfinishedExtension = ".!qB";

    private const int ParallelRequests = 8;

    /// <summary>From this size on a video counts as a movie, however large the others in the download are. A smaller one is an ad
    /// that many releases share.</summary>
    public long SmallestMovieSize { get; init; } = 50 * 1024 * 1024;

    private static readonly EnumerationOptions EveryEntry = new() { RecurseSubdirectories = true, IgnoreInaccessible = false, AttributesToSkip = 0 };

    private readonly Dictionary<string, string> appFolders = new(StringComparer.Ordinal);
    private readonly Dictionary<string, List<string>?> linksByFolder = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<TorrentPlace, List<QBittorrentFileDto>> fileLists = [];

    /// <summary>A torrent and where its files are.</summary>
    private sealed record TorrentPlace(string Hash, string? SavePath, string? ContentPath, bool Settled)
    {
        public static TorrentPlace Of(QBittorrentTorrentDto torrent) => new(torrent.Hash ?? "", torrent.SavePath, torrent.ContentPath, IsSettled(torrent));
    }

    /// <summary>The files to delete.</summary>
    /// <param name="Paths">Every form of their paths.</param>
    /// <param name="PathsAndParents">Those, and the folders they are in.</param>
    /// <param name="Sizes">The sizes of all of them.</param>
    /// <param name="MainSizes">Of the movies among them, and of what is large next to the largest file. Without samples, ads and other
    /// extras.</param>
    private sealed record OwnFiles(HashSet<string> Paths, HashSet<string> PathsAndParents, HashSet<long> Sizes, HashSet<long> MainSizes);

    /// <summary>Why the torrent's files can't be deleted because of another torrent, or null when they can.</summary>
    public async Task<TorrentCleanupResult?> FindProblemAsync(QBittorrentTorrentDto torrent, IReadOnlyCollection<QBittorrentFileDto> files, CancellationToken ct)
    {
        var own = await DescribeAsync(torrent, files, ct);
        var examined = new HashSet<TorrentPlace>();
        // The check can take a while, so it ends only with a list that has nothing new: a torrent added or moved meanwhile is
        // examined too.
        while (true)
        {
            // Of every category: a cross-seeding tool uses its own.
            var all = await qBittorrentClient.GetAllTorrentsAsync(ct);
            if (!all.Success || !all.Torrents.Any(IsSelf))
            {
                return TorrentCleanupResult.NotNow($"Javbuddy can't check that no other torrent uses the same files: {all.ErrorMessage ?? "qBittorrent's list of torrents isn't complete."}");
            }

            memory.KeepFileSizes(all.Torrents.Select(t => t.Hash).OfType<string>());
            var unexamined = all.Torrents.Where(t => !IsSelf(t) && examined.Add(TorrentPlace.Of(t))).ToList();
            if (unexamined.Count == 0) return null;
            if (await FindProblemAsync(own, unexamined, ct) is { } problem) return problem;
        }

        bool IsSelf(QBittorrentTorrentDto other) => string.Equals(other.Hash, torrent.Hash, StringComparison.OrdinalIgnoreCase);
    }

    private async Task<TorrentCleanupResult?> FindProblemAsync(OwnFiles own, List<QBittorrentTorrentDto> others, CancellationToken ct)
    {
        List<QBittorrentTorrentDto> suspects = [], unknown = [];
        foreach (var other in others)
        {
            var leadsHere = await MayUsePathAsync(other, own, ct) ? true : await HasLinkToAsync(other, own, ct);
            if (leadsHere == true) suspects.Add(other);
            // One that is being moved can end up at these paths, but only with a file of the same size.
            else if ((leadsHere == false && !IsMoving(other)) || !CanHoldMainFile(other, own)) continue;
            else if (memory.GetFileSizes(other.Hash) is not { } sizes) unknown.Add(other);
            else if (sizes.Any(own.MainSizes.Contains)) suspects.Add(other);
        }

        TorrentCleanupResult? failure = null;
        await Parallel.ForEachAsync(unknown, new ParallelOptions { MaxDegreeOfParallelism = ParallelRequests, CancellationToken = ct }, async (other, token) =>
        {
            // One failure is enough to keep the files. What was read until then isn't asked for again.
            if (Volatile.Read(ref failure) is not null) return;
            if ((await GetFilesAsync(other, token)).Problem is { } problem) Volatile.Write(ref failure, problem);
        });
        if (failure is not null) return failure;

        foreach (var other in unknown)
        {
            if ((await GetFilesAsync(other, ct)).Files.Any(f => own.MainSizes.Contains(f.Size))) suspects.Add(other);
        }

        foreach (var other in suspects)
        {
            if (await CompareAsync(other, own, ct) is { } problem) return problem;
        }

        return null;
    }

    /// <summary>Compares the other torrent's files with these.</summary>
    private async Task<TorrentCleanupResult?> CompareAsync(QBittorrentTorrentDto other, OwnFiles own, CancellationToken ct)
    {
        var (otherFiles, failure) = await GetFilesAsync(other, ct);
        if (failure is not null) return failure;

        TorrentCleanupResult? unclear = null;
        foreach (var (file, paths) in PathsOf(other, otherFiles))
        {
            var isVisible = false;
            var isLink = false;
            foreach (var path in paths)
            {
                if ((await FormsAsync(path, ct)).Any(own.Paths.Contains))
                {
                    return new TorrentCleanupResult(false, $"{NameOf(other)}, another torrent in qBittorrent, uses the same files ({file.Name}), so deleting them would break it. To stop seeding this one, remove the torrent in qBittorrent without deleting its files.");
                }

                var appPath = await ToAppPathAsync(path, ct);
                isVisible |= LeadsToFile(appPath);
                isLink |= IsLink(appPath);
            }

            if (unclear is not null) continue;
            if (IsMoving(other))
            {
                // qBittorrent doesn't say where to.
                if (own.MainSizes.Contains(file.Size))
                {
                    unclear = TorrentCleanupResult.NotNow($"{NameOf(other)}, another torrent in qBittorrent, has a file of the same size ({file.Name}) and is being moved, so Javbuddy can't tell yet whether both will use the same files.");
                }

                continue;
            }

            // The same video under another path is a copy or a hard link, which survives the delete, unless a symbolic link or a
            // second mount leads there. Only Javbuddy's own view of the file can tell. A link that leads nowhere here may do so
            // for qBittorrent.
            if (isVisible || !(own.MainSizes.Contains(file.Size) || (isLink && own.Sizes.Contains(file.Size)))) continue;
            var (exists, unknown) = await ExistsForQBittorrentAsync(paths, ct);
            if (unknown is not null)
            {
                unclear = TorrentCleanupResult.NotNow($"Javbuddy can't check that {NameOf(other)}, another torrent in qBittorrent, doesn't use the same files: {unknown}");
            }
            else if (exists)
            {
                unclear = TorrentCleanupResult.NotNow($"{NameOf(other)}, another torrent in qBittorrent, has a file of the same size ({file.Name}), and Javbuddy can't see whether it is the same file. For that, Javbuddy has to reach the folder {FolderOf(paths[0])} of qBittorrent: it must be mounted in Javbuddy's container, and if its path is a different one there, it needs a path mapping with an app prefix in Settings > Connections. You can also delete the download in qBittorrent yourself.");
            }
        }

        return unclear;
    }

    private async Task<OwnFiles> DescribeAsync(QBittorrentTorrentDto torrent, IReadOnlyCollection<QBittorrentFileDto> files, CancellationToken ct)
    {
        var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var path in PathsOf(torrent, files).SelectMany(f => f.Paths)) paths.UnionWith(await FormsAsync(path, ct));
        var sizes = files.Select(f => f.Size).Where(s => s > 0).ToHashSet();
        var largest = sizes.Count == 0 ? 0 : sizes.Max();
        return new OwnFiles(paths, paths.SelectMany(WithParents).ToHashSet(StringComparer.OrdinalIgnoreCase), sizes, files.Where(f => f.Size > 0 && (!ReleaseFileRules.IsSmall(f.Size, largest) || IsMovie(f))).Select(f => f.Size).ToHashSet());
    }

    private bool IsMovie(QBittorrentFileDto file) =>
        file.Size >= SmallestMovieSize && MediaFileTypes.IsReleaseVideo(file.Name) && !ReleaseFileRules.IsSampleName(Split(file.Name!).Name);

    private async Task<(List<QBittorrentFileDto> Files, TorrentCleanupResult? Problem)> GetFilesAsync(QBittorrentTorrentDto torrent, CancellationToken ct)
    {
        var place = TorrentPlace.Of(torrent);
        if (fileLists.TryGetValue(place, out var known)) return (known, null);

        var result = await qBittorrentClient.GetTorrentFilesAsync(place.Hash, ct);
        if (!result.Success)
        {
            return ([], TorrentCleanupResult.NotNow($"Javbuddy can't check that {NameOf(torrent)}, another torrent in qBittorrent, doesn't use the same files: {result.ErrorMessage}"));
        }

        // Empty for a magnet link without its metadata, which has no files yet.
        if (result.Files.Count > 0) memory.SetFileSizes(place.Hash, [.. result.Files.Select(f => f.Size).Distinct()]);
        fileLists[place] = result.Files;
        return (result.Files, null);
    }

    /// <summary>Whether one of these files can be the other torrent's, going by where its content is and will be.</summary>
    private async Task<bool> MayUsePathAsync(QBittorrentTorrentDto other, OwnFiles own, CancellationToken ct)
    {
        foreach (var content in ContentPathsOf(other))
        {
            if ((await FormsAsync(content, ct)).Any(own.PathsAndParents.Contains)) return true;
        }

        return false;
    }

    /// <summary>Whether there is a link in the other torrent's content that leads to these files, or may do so. Null when Javbuddy
    /// can't see the content.</summary>
    private async Task<bool?> HasLinkToAsync(QBittorrentTorrentDto other, OwnFiles own, CancellationToken ct)
    {
        // Without a folder of its own, its content is in one that other downloads use too, and that may be a different one in
        // Javbuddy's container.
        if (string.IsNullOrWhiteSpace(other.ContentPath) || IsSamePath(other.ContentPath, other.SavePath)) return null;

        var content = await ToAppPathAsync(other.ContentPath, ct);
        // Its path, links followed, was compared already.
        if (LeadsToFile(content)) return false;
        // A linked folder can have more links in it, and what leads nowhere here may lead somewhere for qBittorrent.
        return LinksIn(content)?.Any(link => !LeadsToFile(link) || TorrentLibraryOverlap.PathForms(link).Any(own.Paths.Contains));
    }

    /// <summary>The symbolic links in a folder and those below it, or null when it isn't there or can't be read.</summary>
    private List<string>? LinksIn(string folder)
    {
        if (linksByFolder.TryGetValue(folder, out var known)) return known;
        List<string>? links = null;
        try
        {
            links = [.. new FileSystemEnumerable<string>(folder, (ref entry) => entry.ToFullPath(), EveryEntry)
            {
                ShouldIncludePredicate = (ref entry) => entry.Attributes.HasFlag(FileAttributes.ReparsePoint),
                ShouldRecursePredicate = (ref entry) => !entry.Attributes.HasFlag(FileAttributes.ReparsePoint)
            }];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            // Not visible.
        }

        return linksByFolder[folder] = links;
    }

    /// <summary>File.Exists alone is also true for a link that leads nowhere.</summary>
    private static bool LeadsToFile(string path) => File.Exists(path) && (!IsLink(path) || File.Exists(PathContainment.ResolveLinks(path)));

    private static bool IsLink(string path)
    {
        try
        {
            return new FileInfo(path).LinkTarget is not null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>By its size alone. For a single file outside a folder of its own or in one, that is the file's.</summary>
    private static bool CanHoldMainFile(QBittorrentTorrentDto other, OwnFiles own)
    {
        if (own.MainSizes.Count == 0) return false;
        var isSingleFile = other is { TotalSize: > 0, RootPath: not null } && !string.IsNullOrWhiteSpace(other.ContentPath) && IsSettled(other)
            && !IsSamePath(other.ContentPath, other.RootPath) && !IsSamePath(other.ContentPath, other.SavePath);
        return isSingleFile ? own.MainSizes.Contains(other.TotalSize) : Math.Max(other.Size, other.TotalSize) >= own.MainSizes.Min();
    }

    /// <summary>Whether qBittorrent finds a file at one of these paths. A torrent that never downloaded anything has none.</summary>
    private async Task<(bool Exists, string? Problem)> ExistsForQBittorrentAsync(List<string> paths, CancellationToken ct)
    {
        foreach (var path in paths)
        {
            var (folder, name) = Split(path);
            var listing = await qBittorrentClient.GetFolderFilesAsync(folder.Length == 0 ? "/" : folder, ct);
            if (!listing.Success) return (false, listing.ErrorMessage ?? "qBittorrent couldn't list its folder.");
            // It leaves out hidden files. The name on disk can have its accents and kana decomposed.
            if (name.StartsWith('.') || listing.FileNames.Any(f => IsSamePath(f, name))) return (true, null);
        }

        return (false, null);
    }

    private static bool IsMoving(QBittorrentTorrentDto torrent) => torrent.State == "moving";

    private static bool UsesDownloadPath(QBittorrentTorrentDto torrent) =>
        !string.IsNullOrWhiteSpace(torrent.DownloadPath) && (torrent.Progress < 1 || IsMoving(torrent));

    /// <summary>Whether the files are where they stay: not in the folder for unfinished downloads, nor on their way from it.</summary>
    private static bool IsSettled(QBittorrentTorrentDto torrent) =>
        !IsMoving(torrent) && !UsesDownloadPath(torrent)
        && (string.IsNullOrWhiteSpace(torrent.ContentPath) || string.IsNullOrWhiteSpace(torrent.SavePath) || PathBelow(torrent.ContentPath, torrent.SavePath) is not null);

    /// <summary>Where the torrent's content is, and where it goes when it isn't there yet. qBittorrent's content path is where it
    /// is now, so the folder for unfinished downloads doesn't have to be looked at itself.</summary>
    private static IEnumerable<string> ContentPathsOf(QBittorrentTorrentDto torrent)
    {
        var hasContentPath = !string.IsNullOrWhiteSpace(torrent.ContentPath);
        if (hasContentPath) yield return torrent.ContentPath!;
        if (string.IsNullOrWhiteSpace(torrent.SavePath) || (hasContentPath && IsSettled(torrent))) yield break;
        yield return hasContentPath && UsesDownloadPath(torrent) && PathBelow(torrent.ContentPath!, torrent.DownloadPath!) is { } below
            ? $"{Trim(torrent.SavePath)}{below}"
            : torrent.SavePath;
    }

    /// <summary>A torrent's files, each with the paths it may have on qBittorrent's side: in the save path, and where the content
    /// is now, which differs until the torrent is finished and moved.</summary>
    private static IEnumerable<(QBittorrentFileDto File, List<string> Paths)> PathsOf(QBittorrentTorrentDto torrent, IReadOnlyCollection<QBittorrentFileDto> files)
    {
        var named = files.Where(f => !string.IsNullOrWhiteSpace(f.Name)).ToList();
        // The content is the file itself, the torrent's own folder, or the folder its files are in without one of their own.
        var content = string.IsNullOrWhiteSpace(torrent.ContentPath) ? null : Trim(torrent.ContentPath);
        var (parent, contentName) = Split(content ?? "");
        var isOwnFolder = named.All(f => f.Name!.StartsWith(contentName + "/", StringComparison.OrdinalIgnoreCase));
        foreach (var file in named)
        {
            List<string> paths = [];
            if (!string.IsNullOrWhiteSpace(torrent.SavePath)) paths.Add($"{Trim(torrent.SavePath)}/{file.Name}");
            if (content is not null) paths.Add(files.Count == 1 ? content : isOwnFolder ? $"{parent}/{file.Name}" : $"{content}/{file.Name}");
            if (torrent.Progress < 1) paths.AddRange(paths.Select(p => p + UnfinishedExtension).ToList());
            yield return (file, [.. paths.Distinct()]);
        }
    }

    /// <summary>The path in every form it can be compared in: as qBittorrent and as Javbuddy see it, and with symbolic links
    /// followed.</summary>
    private async Task<IEnumerable<string>> FormsAsync(string path, CancellationToken ct) =>
        new[] { path, await ToAppPathAsync(path, ct) }.Distinct().SelectMany(TorrentLibraryOverlap.PathForms);

    /// <summary>Translates by folder, and each folder once: every translation reads the mappings from the database.</summary>
    private async Task<string> ToAppPathAsync(string path, CancellationToken ct)
    {
        var (folder, name) = Split(Trim(path));
        if (folder.Length == 0) return await pathMappingService.TranslateToAppPathAsync(path, ct);
        if (!appFolders.TryGetValue(folder, out var appFolder))
        {
            appFolders[folder] = appFolder = await pathMappingService.TranslateToAppPathAsync(folder, ct);
        }

        return $"{Trim(appFolder)}/{name}";
    }

    /// <summary>With its tracker or category when known, since a cross-seeded torrent often has the same name.</summary>
    private static string NameOf(QBittorrentTorrentDto torrent)
    {
        var detail = SeedGoals.HostOf(torrent.Tracker) ?? torrent.Category;
        return string.IsNullOrWhiteSpace(detail) ? $"\"{torrent.Name}\"" : $"\"{torrent.Name}\" ({detail})";
    }

    private static string Trim(string path) => path.TrimEnd('/', '\\');

    private static bool IsSamePath(string path, string? other) =>
        !string.IsNullOrWhiteSpace(other) && string.Equals(TorrentLibraryOverlap.Comparable(path), TorrentLibraryOverlap.Comparable(other), StringComparison.OrdinalIgnoreCase);

    /// <summary>What follows the folder in the path, from its separator on, or null when the path isn't below it.</summary>
    private static string? PathBelow(string path, string folder)
    {
        var (whole, start) = (TorrentLibraryOverlap.Comparable(path), TorrentLibraryOverlap.Comparable(folder));
        return IsSamePath(path, folder) ? "" : whole.StartsWith(start + "/", StringComparison.OrdinalIgnoreCase) ? whole[start.Length..] : null;
    }

    private static string FolderOf(string path) => Split(path).Folder is { Length: > 0 } folder ? folder : "/";

    private static (string Folder, string Name) Split(string path)
    {
        var separator = path.LastIndexOfAny(['/', '\\']);
        return separator < 0 ? ("", path) : (path[..separator], path[(separator + 1)..]);
    }

    private static IEnumerable<string> WithParents(string path)
    {
        yield return path;
        for (var end = path.LastIndexOf('/'); end >= 0; end = end == 0 ? -1 : path.LastIndexOf('/', end - 1)) yield return path[..end];
    }
}
