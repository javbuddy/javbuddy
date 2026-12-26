using Javbuddy.Data;
using Javbuddy.Models;
using Javbuddy.Services.Common;
using Javbuddy.Services.Ffmpeg;
using Javbuddy.Services.Infrastructure;
using Javbuddy.Services.Movies;
using Javbuddy.Services.VrMerge;
using Microsoft.EntityFrameworkCore;

namespace Javbuddy.Services.Torrents.SortWizard;

/// <summary>What probing a planned merge's parts showed.</summary>
/// <param name="Warnings">Why the merged video may turn out broken, or the merge fail.</param>
public sealed record SortMergeCheck(IReadOnlyList<VrMergeCandidatePart> Parts, IReadOnlyList<string> Warnings);

public interface ISortPlanService
{
    /// <summary>Why Javbuddy can't merge videos in this folder (as javinizer-go sees it); null when it can.</summary>
    Task<string?> GetMergeUnavailableReasonAsync(string folder, CancellationToken ct = default);

    /// <summary>Has javinizer-go look up the movies. Files to merge aren't merged yet: javinizer-go is given the path the merged
    /// video will have, and the parts are saved for the sort queue. Refused while the download is being sorted.</summary>
    Task<OperationResult> LookUpAsync(int torrentDownloadId, IReadOnlyList<SortPlanMovie> movies, string destination, CancellationToken ct = default);

    /// <summary>The planned merges among a job's files, by the file's path as javinizer-go sees it.</summary>
    Task<IReadOnlyDictionary<string, TorrentMerge>> GetPlannedMergesAsync(int torrentDownloadId, IEnumerable<string> filePaths, CancellationToken ct = default);

    /// <summary>Why the destination can't take this much from where the file is (both as javinizer-go sees them); null when
    /// there is room, when both are on one volume, so nothing is copied, or when Javbuddy can't open the destination.</summary>
    Task<string?> CheckDestinationSpaceAsync(string filePath, string destination, long size, bool copies, CancellationToken ct = default);

    /// <summary>The movies among these codes that Javbuddy has, by the code asked for.</summary>
    Task<IReadOnlyDictionary<string, TrackedMovieRef>> FindTrackedAsync(IReadOnlyCollection<string> codes, CancellationToken ct = default);

    Task<SortMergeCheck> CheckMergeAsync(string outputPath, string chapterName, IReadOnlyList<VrFileEntry> parts, CancellationToken ct = default);
}

/// <summary>Turns the chosen files into a javinizer-go job and the merges it needs first.</summary>
public sealed class SortPlanService(
    IDbContextFactory<AppDbContext> dbFactory,
    ITorrentSortService torrentSortService,
    IPathMappingService pathMapping,
    IVrMergeService mergeService,
    IFfmpegBinaryResolver ffmpeg,
    ILibraryCodeMatcher codeMatcher) : ISortPlanService
{
    public async Task<string?> GetMergeUnavailableReasonAsync(string folder, CancellationToken ct = default)
    {
        if (!ffmpeg.IsAvailable) return "ffmpeg isn't available, so Javbuddy can't merge videos.";

        var appFolder = await ToAppFolderAsync(folder, ct);
        return Directory.Exists(appFolder)
            ? null
            : $"Javbuddy can't open this folder, so it can't merge videos in it. It looked for \"{appFolder}\".";
    }

    public async Task<OperationResult> LookUpAsync(int torrentDownloadId, IReadOnlyList<SortPlanMovie> movies, string destination, CancellationToken ct = default)
    {
        await using (var db = await dbFactory.CreateDbContextAsync(ct))
        {
            if (await db.QueuedSorts.AnyAsync(s => s.TorrentDownloadId == torrentDownloadId && s.Stage != SortStage.Failed && s.Stage != SortStage.Sorted, ct))
            {
                return OperationResult.Fail("This download is in the sort queue. Take it out of the queue to change it.");
            }
        }

        List<string> files = [];
        Dictionary<string, string> codes = [];
        List<TorrentMerge> merges = [];
        foreach (var movie in movies)
        {
            if (movie.ChapterName is null || movie.Code is null)
            {
                foreach (var file in movie.Files)
                {
                    files.Add(file.Path!);
                    if (movie is { CodeIsUsers: true, Code: not null }) codes[file.Path!] = movie.Code;
                }

                continue;
            }

            if (movie.Code.AsSpan().ContainsAny(Path.GetInvalidFileNameChars()) || movie.Code.Contains('\\'))
            {
                return OperationResult.Fail($"\"{movie.Code}\" can't be used as a file name.");
            }

            var (merge, error) = await PlanMergeAsync(torrentDownloadId, movie, ct);
            if (merge is null) return OperationResult.Fail(error!);

            var outputPath = FolderOf(movie.Files[0].Path!) + "/" + Path.GetFileName(merge.OutputPath);
            files.Add(outputPath);
            codes[outputPath] = movie.Code;
            merges.Add(merge);
        }

        var started = await torrentSortService.StartBatchScrapeAsync(torrentDownloadId, files, destination, codes, ct);
        if (!started.Success) return OperationResult.Fail(started.ErrorMessage ?? "Could not start looking up the movie.");

        await SaveMergesAsync(torrentDownloadId, merges);
        return OperationResult.Ok();
    }

    private async Task<(TorrentMerge? Merge, string? Error)> PlanMergeAsync(int torrentDownloadId, SortPlanMovie movie, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(movie.ChapterName)) return (null, $"Enter a merge name for {movie.Code}.");

        var parts = new List<TorrentMergePart>();
        foreach (var file in movie.Files)
        {
            var path = Path.Combine(await ToAppFolderAsync(FolderOf(file.Path!), ct), file.Path![(FolderOf(file.Path!).Length + 1)..]);
            var info = new FileInfo(path);
            if (!info.Exists) return (null, $"Javbuddy can't open \"{file.Name}\" to merge it. It looked for \"{path}\". Check the path mapping, or sort without merging.");
            parts.Add(new TorrentMergePart { Position = parts.Count, Path = path, Size = info.Length });
        }

        var outputPath = Path.Combine(Path.GetDirectoryName(parts[0].Path)!, movie.Code + ".mp4");
        // The first part can be called that, next to "ABCD-123-2.mp4".
        if (parts.Any(p => p.Path == outputPath)) outputPath = Path.Combine(Path.GetDirectoryName(outputPath)!, movie.Code + "-merged.mp4");
        return File.Exists(outputPath)
            ? (null, $"\"{Path.GetFileName(outputPath)}\" already exists in the download's folder. Select it instead of the parts, or remove or rename it.")
            : (new TorrentMerge { TorrentDownloadId = torrentDownloadId, OutputPath = outputPath, ChapterName = movie.ChapterName, Parts = parts }, null);
    }

    /// <summary>Without the caller's token: javinizer-go has the job by now, and without its merges it could never be sorted.</summary>
    private async Task SaveMergesAsync(int torrentDownloadId, List<TorrentMerge> merges)
    {
        await using var db = await dbFactory.CreateDbContextAsync(CancellationToken.None);
        db.TorrentMerges.RemoveRange(await db.TorrentMerges.Where(m => m.TorrentDownloadId == torrentDownloadId && m.MergedAt == null).ToListAsync(CancellationToken.None));
        // A failed sort's error is about the job this one replaces.
        db.QueuedSorts.RemoveRange(await db.QueuedSorts.Where(s => s.TorrentDownloadId == torrentDownloadId && s.Stage == SortStage.Failed).ToListAsync(CancellationToken.None));
        db.TorrentDownloadMovies.RemoveRange(await db.TorrentDownloadMovies.Where(m => m.TorrentDownloadId == torrentDownloadId && m.SortedAt == null).ToListAsync(CancellationToken.None));
        db.TorrentMerges.AddRange(merges);
        await db.SaveChangesAsync(CancellationToken.None);
    }

    public async Task<IReadOnlyDictionary<string, TorrentMerge>> GetPlannedMergesAsync(int torrentDownloadId, IEnumerable<string> filePaths, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var merges = await db.TorrentMerges.AsNoTracking().Include(m => m.Parts.OrderBy(p => p.Position)).AsSingleQuery()
            .Where(m => m.TorrentDownloadId == torrentDownloadId)
            .ToListAsync(ct);

        var byFile = new Dictionary<string, TorrentMerge>();
        if (merges.Count == 0) return byFile;

        foreach (var path in filePaths)
        {
            var folder = FolderOf(path);
            var appPath = Path.Combine(await ToAppFolderAsync(folder, ct), path[(folder.Length + 1)..]);
            // One already made is still planned as long as its sort isn't done: the organize after it may have failed.
            if (merges.Where(m => m.OutputPath == appPath).MaxBy(m => m.Id) is { } merge) byFile[path] = merge;
        }

        return byFile;
    }

    public async Task<string?> CheckDestinationSpaceAsync(string filePath, string destination, long size, bool copies, CancellationToken ct = default)
    {
        var target = await ToAppFolderAsync(destination, ct);
        if (!Directory.Exists(target)) return null;

        var source = await ToAppFolderAsync(FolderOf(filePath), ct);
        return !copies && Directory.Exists(source) && DiskSpaceGuard.VolumeOf(source).Root == DiskSpaceGuard.VolumeOf(target).Root
            ? null
            : DiskSpaceGuard.CheckFreeSpace(target, size, $"The library needs {ByteSizeFormatter.Format(size)} for this movie, and there isn't enough free space.");
    }

    public async Task<IReadOnlyDictionary<string, TrackedMovieRef>> FindTrackedAsync(IReadOnlyCollection<string> codes, CancellationToken ct = default)
    {
        List<string> asked = [.. codes.Distinct(StringComparer.OrdinalIgnoreCase)];
        var matches = await codeMatcher.MatchAsync(asked, ct);
        return asked.Zip(matches).Where(m => m.Second.Tracked is not null)
            .ToDictionary(m => m.First, m => m.Second.Tracked!, StringComparer.OrdinalIgnoreCase);
    }

    public async Task<SortMergeCheck> CheckMergeAsync(string outputPath, string chapterName, IReadOnlyList<VrFileEntry> parts, CancellationToken ct = default)
    {
        var folder = Path.GetDirectoryName(outputPath)!;
        if (parts.FirstOrDefault(p => !File.Exists(p.Path)) is { } missing)
        {
            return new SortMergeCheck([], [$"\"{missing.Name}\" is no longer in the download's folder."]);
        }

        var candidate = await mergeService.ProbeAsync(folder, chapterName, parts, ct);
        List<string> warnings = [.. candidate.Warnings];
        var size = parts.Sum(p => p.SizeBytes);
        if (!File.Exists(outputPath)
            && DiskSpaceGuard.CheckFreeSpace(folder, size, $"The merged video needs {ByteSizeFormatter.Format(size)} next to the parts, and there isn't enough free space.") is { } full)
        {
            warnings.Add(full);
        }

        return new SortMergeCheck(candidate.Parts, warnings);
    }

    /// <summary>The folder as Javbuddy sees it. Where the mapping leads nowhere, the path may be the same on both sides.</summary>
    private async Task<string> ToAppFolderAsync(string folder, CancellationToken ct)
    {
        var mapped = await pathMapping.TranslateFromJavinizerAsync(folder, ct);
        return !Directory.Exists(mapped) && Directory.Exists(folder) ? folder : mapped;
    }

    private static string FolderOf(string path) => path[..Math.Max(0, path.LastIndexOfAny(['/', '\\']))];
}
