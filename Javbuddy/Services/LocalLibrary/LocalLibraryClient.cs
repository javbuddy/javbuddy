using Javbuddy.Services.Images;
using Javbuddy.Services.Infrastructure;
using Javbuddy.Services.MediaInfo;
using Javbuddy.Services.Metrics;
using Javbuddy.Services.Movies;

namespace Javbuddy.Services.LocalLibrary;

/// <summary>Reads what a movie's local folder holds: its metadata and video files, artwork and cast images. Writes nothing:
/// <see cref="IMovieLocalRefreshService"/> applies what it finds.</summary>
public interface ILocalLibraryClient
{
    /// <summary>Finds the movie's local folder (by exact then case-insensitive name match against
    /// each configured root) and, if found, parses its .nfo and checks for poster/fanart/video files.
    /// An .nfo that can't be read is logged and reported in <see cref="LocalMovieMetadata.NfoReadError"/>.</summary>
    Task<LocalLookupResult> TryGetMetadataAsync(string code, CancellationToken ct = default, bool includeMediaInfo = true);

    /// <summary>Resolves the absolute path to a movie's local poster/folder/fanart image from the
    /// real library folder. Null if not found. fileName must be one of poster/folder/fanart
    /// combined with a supported extension (.jpg, .jpeg, .png, .webp) — anything else returns
    /// null without touching the filesystem.</summary>
    Task<string?> ResolveLiveLocalFilePathAsync(string code, string fileName, CancellationToken ct = default);

    /// <summary>ResolveLiveLocalFilePathAsync for a whole preference-ordered candidate list,
    /// resolving the movie's folder once for the lot instead of once per name. Callers that try
    /// several file names for the same image (poster.jpg, then poster.png, then folder.jpg, …)
    /// must use this: the per-name form repeats the folder lookup — including, when nothing
    /// matches by exact name, a directory enumeration of every configured root — for every
    /// candidate, which over a network share is the difference between one round-trip and eight
    /// per image request.</summary>
    Task<string?> ResolveFirstExistingLocalFilePathAsync(string code, IReadOnlyList<string> fileNames, CancellationToken ct = default);

    /// <summary>Lists image file names in the movie's local "extrafanart" subfolder, naturally
    /// sorted (fanart1, fanart2, ... fanart10 — not the ASCII "fanart1, fanart10, fanart2" order
    /// the filesystem returns). Empty if no local folder/extrafanart subfolder was found.</summary>
    Task<List<string>> ListExtraFanartFileNamesAsync(string code, CancellationToken ct = default);

    /// <summary>Resolves the absolute path to one image inside the movie's local "extrafanart"
    /// subfolder from the real library folder. Null if not found. fileName is matched against the
    /// live subfolder's actual contents, case included (on Linux, "fanart1.jpg" and "Fanart1.jpg" can be two
    /// images) — it never touches the filesystem with an unvalidated path.</summary>
    Task<string?> ResolveLiveExtraFanartFilePathAsync(string code, string fileName, CancellationToken ct = default);

    /// <summary>The absolute path of the image at this position in <see cref="ListExtraFanartFileNamesAsync"/>'s order, from
    /// a single listing of the folder. Null if there is none.</summary>
    Task<string?> ResolveExtraFanartFilePathAsync(string code, int index, CancellationToken ct = default);

    /// <summary>Resolves the absolute path to an actor's image inside the movie's local ".actors"
    /// subfolder (e.g. ".actors\Nagase Yui.jpg"), matched case-insensitively against actorName by
    /// file stem, any of the supported image extensions. Null if no local folder/".actors"
    /// subfolder/matching file was found.</summary>
    Task<string?> ResolveActorImagePathAsync(string code, string actorName, CancellationToken ct = default);

    /// <summary>Resolves the absolute path to an actor's image inside the movie's local ".actors"
    /// subfolder, matching case-insensitively against any of the candidate names by file stem (or underscore variant).</summary>
    Task<string?> ResolveActorImagePathAsync(string code, IReadOnlyList<string> candidateNames, CancellationToken ct = default);
}

public sealed class LocalLibraryClient(
    ILibraryFolderResolver folderResolver,
    ILocalNfoStore nfoStore,
    IMediaInfoProber mediaInfoProber,
    ILogger<LocalLibraryClient> logger) : ILocalLibraryClient
{
    private static readonly string[] AllowedServeFileNames = MovieFolderFiles.PosterFileNames.Concat(MovieFolderFiles.FanartFileNames).ToArray();

    public async Task<LocalLookupResult> TryGetMetadataAsync(string code, CancellationToken ct = default, bool includeMediaInfo = true)
    {
        // Finding the folder, reading the .nfo and probing the files: the file-system half of a movie's rescan.
        using var span = JavbuddyTracing.Source.StartActivity("library metadata lookup");
        span?.SetTag("javbuddy.movie.code", code);
        var (root, folder) = await folderResolver.ResolveMovieFolderWithRootAsync(code, ct);
        if (folder is null)
        {
            return new LocalLookupResult(false, null, null, "No local folder found for this code.");
        }

        try
        {
            MovieFolderFiles.EnsureReadable(folder);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Read on, it would be a folder without an .nfo, images or videos.
            return new LocalLookupResult(false, null, null, MovieFolderFiles.UnreadableMessage, FolderUnreadable: true);
        }

        var nfoPath = MovieFolderFiles.FindNfoFile(folder, code);
        LocalMovieMetadata metadata;
        if (nfoPath is null)
        {
            metadata = new LocalMovieMetadata { IsGenerated = true };
        }
        else
        {
            var nfo = await LocalNfoParser.ParseAsync(nfoPath, ct);
            metadata = nfo.Metadata ?? new LocalMovieMetadata { NfoReadError = nfo.Error };
            if (nfo.Error is not null)
            {
                logger.LogWarning("Couldn't read the .nfo of {Code} ({Path}): {Error}. Nothing is taken from it", code, nfoPath, nfo.Error);
            }
        }
        metadata.LocalRootPath = root;
        metadata.LocalGroupFolder = LibraryFolderResolver.GetGroupFolder(root, folder);

        metadata.LocalPosterFileName = MovieFolderFiles.PosterFileNames.FirstOrDefault(name => File.Exists(Path.Combine(folder, name)));
        metadata.HasLocalFanart = MovieFolderFiles.FanartFileNames.Any(name => File.Exists(Path.Combine(folder, name)));
        metadata.HasSubtitleFile = MovieFolderFiles.HasSubtitleFile(folder);
        metadata.HasTrailerFile = MovieFolderFiles.HasTrailerFile(folder);

        var videoPaths = MovieVersionParser.FindVideoFiles(folder);
        if (videoPaths.Count > 0)
        {
            var primaryPath = videoPaths.FirstOrDefault(f => string.Equals(Path.GetFileNameWithoutExtension(f), code, StringComparison.OrdinalIgnoreCase))
                ?? videoPaths[0];

            foreach (var vPath in videoPaths)
            {
                var entry = new FileInfo(vPath);
                var fInfo = LibraryFile.Resolve(entry);
                var fName = Path.GetFileName(vPath);
                var isPrimary = vPath == primaryPath;
                var vTag = MovieVersionParser.ExtractVersionTag(fName, code);
                metadata.VideoFiles.Add(new LocalVideoFileMetadata
                {
                    FileName = fName,
                    VersionTag = vTag,
                    FileSizeBytes = fInfo.Length,
                    // When it came into the library, so of a symbolic link the link's own.
                    FileAddedAt = entry.CreationTimeUtc,
                    LastWriteUtc = fInfo.LastWriteTimeUtc,
                    IsPrimary = isPrimary,
                    MediaProbe = includeMediaInfo ? await mediaInfoProber.ProbeAsync(vPath, ct) : null,
                });
            }

            var primaryMeta = metadata.VideoFiles.FirstOrDefault(f => f.IsPrimary) ?? metadata.VideoFiles[0];
            metadata.VideoFileSizeBytes = metadata.VideoFiles.Sum(f => f.FileSizeBytes);
            metadata.VideoFileName = primaryMeta.FileName;
            metadata.MediaProbe = primaryMeta.MediaProbe;
        }

        return new LocalLookupResult(true, folder, metadata, null);
    }

    public Task<string?> ResolveLiveLocalFilePathAsync(string code, string fileName, CancellationToken ct = default) =>
        ResolveFirstExistingLocalFilePathAsync(code, new[] { fileName }, ct);

    public async Task<string?> ResolveFirstExistingLocalFilePathAsync(string code, IReadOnlyList<string> fileNames, CancellationToken ct = default)
    {
        if (!fileNames.Any(AllowedServeFileNames.Contains)) return null;

        var folder = await folderResolver.ResolveMovieFolderPathAsync(code, ct);
        if (folder is null) return null;

        foreach (var fileName in fileNames)
        {
            if (!AllowedServeFileNames.Contains(fileName)) continue;

            var path = Path.Combine(folder, fileName);
            if (File.Exists(path)) return path;
        }

        return null;
    }

    public async Task<List<string>> ListExtraFanartFileNamesAsync(string code, CancellationToken ct = default) =>
        (await ListExtraFanartFilesAsync(code, ct)).Select(path => Path.GetFileName(path)).ToList();

    public async Task<string?> ResolveExtraFanartFilePathAsync(string code, int index, CancellationToken ct = default) =>
        index < 0 ? null : (await ListExtraFanartFilesAsync(code, ct)).ElementAtOrDefault(index);

    private async Task<List<string>> ListExtraFanartFilesAsync(string code, CancellationToken ct)
    {
        var folder = await folderResolver.ResolveMovieFolderPathAsync(code, ct);
        if (folder is null) return [];

        var extraFanartFolder = Path.Combine(folder, MovieFolderFiles.ExtraFanartFolderName);
        if (!Directory.Exists(extraFanartFolder)) return [];

        return MovieFolderFiles.EnumerateExtraFanartFiles(extraFanartFolder)
            .OrderBy(path => Path.GetFileName(path), Comparer<string>.Create(NaturalCompare))
            .ToList();
    }

    public async Task<string?> ResolveLiveExtraFanartFilePathAsync(string code, string fileName, CancellationToken ct = default)
    {
        if (!IsSafePathSegment(fileName)) return null;

        var folder = await folderResolver.ResolveMovieFolderPathAsync(code, ct);
        if (folder is null) return null;

        var extraFanartFolder = Path.Combine(folder, MovieFolderFiles.ExtraFanartFolderName);
        if (!Directory.Exists(extraFanartFolder)) return null;

        return MovieFolderFiles.EnumerateExtraFanartFiles(extraFanartFolder)
            .FirstOrDefault(f => string.Equals(Path.GetFileName(f), fileName, StringComparison.Ordinal));
    }

    public Task<string?> ResolveActorImagePathAsync(string code, string actorName, CancellationToken ct = default) =>
        string.IsNullOrWhiteSpace(actorName)
            ? Task.FromResult<string?>(null)
            : ResolveActorImagePathAsync(code, new[] { actorName }, ct);

    public async Task<string?> ResolveActorImagePathAsync(string code, IReadOnlyList<string> candidateNames, CancellationToken ct = default)
    {
        if (candidateNames is null || candidateNames.Count == 0) return null;

        var folder = await folderResolver.ResolveMovieFolderPathAsync(code, ct);
        if (folder is null)
        {
            logger.LogDebug("Cannot resolve actor image for [{CandidateNames}] in movie {Code}: movie folder not found",
                string.Join(", ", candidateNames), code);
            return null;
        }

        var actorsFolder = FindActorsFolder(folder);

        // Check explicit relative candidate paths first (e.g. from <thumb> if it's a relative path)
        foreach (var candidate in candidateNames)
        {
            if (string.IsNullOrWhiteSpace(candidate) || candidate.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || candidate.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var normalizedCandidate = candidate.Replace('\\', '/').TrimStart('/');
            if (normalizedCandidate.Contains('/'))
            {
                var directPath = Path.GetFullPath(Path.Combine(folder, normalizedCandidate));
                if (IsImageFileInside(folder, directPath))
                {
                    logger.LogDebug("Resolved actor image via direct candidate path for {Code}: {Path}", code, directPath);
                    return directPath;
                }
            }
            else if (actorsFolder is not null)
            {
                var inActors = Path.Combine(actorsFolder, normalizedCandidate);
                if (IsImageFileInside(actorsFolder, inActors))
                {
                    logger.LogDebug("Resolved actor image via direct actor folder file for {Code}: {Path}", code, inActors);
                    return inActors;
                }
            }
        }

        if (actorsFolder is null)
        {
            logger.LogDebug("No actors folder found in movie folder {Folder} for {Code}", folder, code);
            return null;
        }

        var filePaths = EnumerateActorFolderFiles(actorsFolder);
        if (filePaths.Count == 0)
        {
            logger.LogDebug("Actors folder {ActorsFolder} for {Code} contains no supported image files", actorsFolder, code);
            return null;
        }

        var match = ActorImageMatching.FindBestMatch(filePaths, candidateNames);
        if (match is not null)
        {
            logger.LogDebug("Resolved actor image for [{CandidateNames}] in movie {Code} to {Match}",
                string.Join(", ", candidateNames), code, match);
            return match;
        }

        // Secondary attempt: inspect the movie's NFO for rich actor metadata (alternate names, Japanese names, aliases)
        var movieActors = await nfoStore.GetMovieActorsAsync(code, ct);
        if (movieActors.Count > 0)
        {
            var matchingNfoActor = movieActors.FirstOrDefault(nfoActor =>
                ActorImageMatching.MatchesAny(nfoActor.Name, candidateNames)
                || (!string.IsNullOrWhiteSpace(nfoActor.AltName) && ActorImageMatching.MatchesAny(nfoActor.AltName, candidateNames))
                || nfoActor.Aliases.Any(alias => ActorImageMatching.MatchesAny(alias, candidateNames)));

            if (matchingNfoActor is not null)
            {
                var enrichedNames = new List<string>(candidateNames);
                if (!string.IsNullOrWhiteSpace(matchingNfoActor.Name)) enrichedNames.Add(matchingNfoActor.Name);
                if (!string.IsNullOrWhiteSpace(matchingNfoActor.AltName)) enrichedNames.Add(matchingNfoActor.AltName);
                foreach (var alias in matchingNfoActor.Aliases)
                {
                    if (!string.IsNullOrWhiteSpace(alias)) enrichedNames.Add(alias);
                }

                if (!string.IsNullOrWhiteSpace(matchingNfoActor.Thumb)
                    && !matchingNfoActor.Thumb.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
                    && !matchingNfoActor.Thumb.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                {
                    var thumbRel = matchingNfoActor.Thumb.Replace('\\', '/').TrimStart('/');
                    var thumbDirect = Path.GetFullPath(Path.Combine(folder, thumbRel));
                    if (IsImageFileInside(folder, thumbDirect))
                    {
                        logger.LogDebug("Resolved actor image via NFO thumb path for {Code}: {Path}", code, thumbDirect);
                        return thumbDirect;
                    }
                }

                match = ActorImageMatching.FindBestMatch(filePaths, enrichedNames);
                if (match is not null)
                {
                    logger.LogDebug("Resolved actor image for [{CandidateNames}] in movie {Code} to {Match} via NFO metadata enrichment",
                        string.Join(", ", candidateNames), code, match);
                    return match;
                }
            }
        }

        var availableNames = filePaths.Select(Path.GetFileName).ToList();
        logger.LogDebug("No actor image matched for [{CandidateNames}] in movie {Code} ({ActorsFolder}). Available files: [{AvailableFiles}]",
            string.Join(", ", candidateNames), code, actorsFolder, string.Join(", ", availableNames));
        return null;
    }

    private static string? FindActorsFolder(string movieFolder)
    {
        if (string.IsNullOrWhiteSpace(movieFolder) || !Directory.Exists(movieFolder)) return null;

        var dotActors = Path.Combine(movieFolder, ".actors");
        if (Directory.Exists(dotActors)) return dotActors;

        try
        {
            var dirs = Directory.GetDirectories(movieFolder);
            foreach (var dir in dirs)
            {
                var name = Path.GetFileName(dir);
                if (string.Equals(name, ".actors", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(name, "actors", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(name, ".actor", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(name, "actor", StringComparison.OrdinalIgnoreCase))
                {
                    return dir;
                }
            }
        }
        catch (IOException)
        {
            return null;
        }
        catch (UnauthorizedAccessException)
        {
            return null;
        }

        return null;
    }

    private static List<string> EnumerateActorFolderFiles(string actorsFolder)
    {
        var results = new List<string>();
        try
        {
            var topFiles = Directory.EnumerateFiles(actorsFolder)
                .Where(f => ActorImageMatching.IsSupportedImageExtension(Path.GetExtension(f)));
            results.AddRange(topFiles);

            foreach (var subDir in Directory.GetDirectories(actorsFolder))
            {
                var subFiles = Directory.EnumerateFiles(subDir)
                    .Where(f => ActorImageMatching.IsSupportedImageExtension(Path.GetExtension(f)));
                results.AddRange(subFiles);
            }
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
        return results;
    }

    /// <summary>Whether path is an existing supported image file strictly inside folder. Both are
    /// normalized and folder gets a trailing separator, so ".." segments and a sibling folder sharing
    /// the folder's name prefix ("ABC-1234" against "ABC-123") don't pass.</summary>
    public static bool IsImageFileInside(string folder, string path)
    {
        var fullPath = Path.GetFullPath(path);
        return PathContainment.IsInside(folder, fullPath)
            && ActorImageMatching.IsSupportedImageExtension(Path.GetExtension(fullPath))
            && File.Exists(fullPath);
    }

    private static bool IsSafePathSegment(string? value) =>
        !string.IsNullOrWhiteSpace(value)
        && value.IndexOfAny(new[] { '/', '\\' }) < 0
        && value is not ("." or "..");


    /// <summary>Sorts digit runs by numeric value instead of ASCII order, so "fanart2" sorts
    /// before "fanart10" (the filesystem/ASCII order is fanart1, fanart10, fanart11, ..., fanart2).</summary>
    private static int NaturalCompare(string a, string b)
    {
        int ai = 0, bi = 0;
        while (ai < a.Length && bi < b.Length)
        {
            if (char.IsDigit(a[ai]) && char.IsDigit(b[bi]))
            {
                var aStart = ai;
                while (ai < a.Length && char.IsDigit(a[ai])) ai++;
                var bStart = bi;
                while (bi < b.Length && char.IsDigit(b[bi])) bi++;

                var aNum = a[aStart..ai].TrimStart('0');
                var bNum = b[bStart..bi].TrimStart('0');

                if (aNum.Length != bNum.Length) return aNum.Length - bNum.Length;
                var numCmp = string.CompareOrdinal(aNum, bNum);
                if (numCmp != 0) return numCmp;
            }
            else
            {
                var cmp = char.ToLowerInvariant(a[ai]).CompareTo(char.ToLowerInvariant(b[bi]));
                if (cmp != 0) return cmp;
                ai++;
                bi++;
            }
        }
        return (a.Length - ai) - (b.Length - bi);
    }
}
