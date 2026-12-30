using Javbuddy.Services.Common;
using Javbuddy.Services.Javinizer;
using Javbuddy.Services.Movies;
using Javbuddy.Services.VrMerge;

namespace Javbuddy.Services.Torrents.SortWizard;

/// <param name="CodeIsUsers">The user entered the code, so javinizer-go can't tell it from the file.</param>
/// <param name="Files">The videos, in merge order when they are merged.</param>
/// <param name="ChapterName">What the merged video's chapters are named after; null when the files aren't merged.</param>
public sealed record SortPlanMovie(string? Code, bool CodeIsUsers, IReadOnlyList<FileInfoDto> Files, string? ChapterName);

/// <summary>The chosen files of one movie, as the user sees and changes them.</summary>
/// <param name="Merge">Whether to merge the files into one video. Null when Javbuddy can't tell whether they are parts of one
/// video or versions of the same movie, so the user has to say. False for a single file.</param>
public sealed record SelectedMovie(string? Code, IReadOnlyList<FileInfoDto> Files, bool? Merge, string ChapterName);

/// <summary>Which of a download's videos are sorted and how they belong together. Javbuddy suggests both, from what a scan
/// found, and the user can change everything. Holds no page state, so sorting unattended can use the same suggestion.</summary>
public sealed class SortSelection
{
    private readonly Dictionary<string, FileInfoDto> videos = [];
    private readonly Dictionary<string, ScanFileVerdict> verdicts = [];
    private readonly List<string> selected = [];
    private readonly Dictionary<string, string> usersCodes = [];
    private readonly HashSet<string> usersOrder = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, bool> mergeChoices = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> chapterNames = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Why Javbuddy can't merge these files; null when it can.</summary>
    public string? MergeUnavailableReason { get; set; }

    /// <summary>The code of the movie that was downloaded, which names its merge even when the files write it differently.</summary>
    public string? DownloadCode { get; set; }

    public IReadOnlyCollection<FileInfoDto> Videos => videos.Values;
    public int Count => selected.Count;
    public long Size => selected.Sum(p => videos[p].Size);

    /// <summary>The videos that would stay in the download.</summary>
    public IReadOnlyList<FileInfoDto> LeftOut => [.. videos.Values.Where(v => !selected.Contains(v.Path!))];

    /// <summary>Adds what a scan of one folder found. Whether a video is an ad depends on the ones next to it, so each folder's
    /// result is judged on its own.</summary>
    public void AddScanned(IEnumerable<FileInfoDto> files)
    {
        var all = files.Where(f => !f.IsDir && f.Path is not null).ToList();
        var judged = ScanFileClassifier.Classify(all);
        foreach (var file in all.Where(f => f.Matched || MediaFileTypes.IsReleaseVideo(f.Name)))
        {
            // Judged before along with a whole download, which says more than a single folder of it.
            if (!videos.TryAdd(file.Path!, file)) continue;
            verdicts[file.Path!] = judged[file.Path!];
        }
    }

    public void Forget()
    {
        videos.Clear();
        verdicts.Clear();
        Clear();
        usersCodes.Clear();
        mergeChoices.Clear();
        chapterNames.Clear();
    }

    public FileInfoDto? Find(string path) => videos.GetValueOrDefault(path);

    public ScanFileVerdict? VerdictFor(string path) => verdicts.GetValueOrDefault(path);

    /// <summary>The video isn't selected and could be a movie, so the user has to look at it.</summary>
    public bool NeedsCheck(string path) => !IsSelected(path)
        && VerdictFor(path) is { Kind: ScanFileKind.Unclear } or { Kind: ScanFileKind.Unmatched, Reason: not null };

    public bool IsSelected(string path) => selected.Contains(path);

    public string? CodeOf(FileInfoDto file) =>
        usersCodes.GetValueOrDefault(file.Path!) ?? (file.Matched && !string.IsNullOrWhiteSpace(file.MovieId) ? file.MovieId : null);

    /// <summary>Selects the movies among these videos, or without any video that has a code, every one that isn't left out as small.</summary>
    public void Suggest(Func<string, bool> isInScope)
    {
        var inScope = videos.Keys.Where(isInScope).ToList();
        var movies = inScope.Where(p => verdicts[p].Kind == ScanFileKind.Movie).ToList();
        if (movies.Count == 0 && !inScope.Any(p => videos[p].Matched))
        {
            movies = [.. inScope.Where(p => verdicts[p].Kind == ScanFileKind.Unmatched)];
        }

        foreach (var movie in movies.GroupBy(p => CodeOf(videos[p])?.ToUpperInvariant()))
        {
            // Parts that were merged before, by an earlier sort or another program: the merged video is the movie.
            var merged = movie.Key is null ? null : VrPartDetector.FindMergedVideo([.. movie.Select(p => Entry(videos[p]))]);
            foreach (var path in movie)
            {
                if (merged is null || merged.Path == path) Set(path, true);
            }
        }
    }

    /// <summary>The folder to scan for a download, which can be a single file.</summary>
    public static string FolderToScan(string downloadPath) =>
        MediaFileTypes.IsReleaseVideo(downloadPath) ? downloadPath[..Math.Max(0, downloadPath.LastIndexOfAny(['/', '\\']))] : downloadPath;

    /// <summary>Adds what the scan of a download found and selects its movies. The folder of a single file is shared with other
    /// downloads, which neither get suggested nor say what this file is.</summary>
    public void SuggestDownload(string downloadPath, IReadOnlyList<FileInfoDto> files)
    {
        if (MediaFileTypes.IsReleaseVideo(downloadPath))
        {
            AddScanned(files.Where(f => f.Path == downloadPath));
            Set(downloadPath, true);
        }
        else
        {
            AddScanned(files);
            Suggest(_ => true);
        }
    }

    public void Set(string path, bool isSelected)
    {
        if (!videos.ContainsKey(path)) return;
        if (!isSelected) selected.Remove(path);
        else if (!selected.Contains(path)) selected.Add(path);
    }

    public void Clear()
    {
        selected.Clear();
        usersOrder.Clear();
    }

    /// <summary>The selected files by movie, those without a code last.</summary>
    public IReadOnlyList<SelectedMovie> Movies =>
    [
        .. selected.Select(p => videos[p])
            .GroupBy(f => CodeOf(f)?.ToUpperInvariant())
            .OrderBy(g => g.Key is null)
            .ThenBy(g => g.Key, StringComparer.Ordinal)
            .Select(g => ToMovie(g.Key, [.. g])),
    ];

    /// <summary>Set when a selected video is of a type the library wouldn't recognize. Merged ones become a new video, so they
    /// don't count.</summary>
    public string? LibraryWarning => Movies.Where(m => m.Merge != true)
        .SelectMany(m => m.Files)
        .Select(f => ScanFileClassifier.LibraryWarning(f.Name))
        .FirstOrDefault(w => w is not null);

    /// <summary>Nothing left for the user to decide: the movie can be looked up without asking. A video without a code that isn't
    /// small could be a movie too, so leaving it out is up to the user.</summary>
    public bool IsClear => selected.Count > 0
        && LibraryWarning is null
        && LeftOut.All(v => verdicts[v.Path!].Kind != ScanFileKind.Unmatched)
        && verdicts.Values.All(v => v.Kind != ScanFileKind.Unclear)
        && Movies.All(m => m.Code is not null && m.Merge is not null && (m.Files.Count == 1 || m.Merge == true));

    public void SetCode(IEnumerable<string> paths, string code)
    {
        foreach (var path in paths) usersCodes[path] = code.Trim().ToUpperInvariant();
    }

    public void SetMerge(string code, bool merge) => mergeChoices[code] = merge;

    public void SetChapterName(string code, string name) => chapterNames[code] = name;

    /// <summary>Moves a file up (negative) or down within its movie, which sets the merge order.</summary>
    public void Move(string path, int places)
    {
        if (!videos.TryGetValue(path, out var file) || CodeOf(file) is not { } code) return;

        var files = Movies.First(m => string.Equals(m.Code, code, StringComparison.OrdinalIgnoreCase)).Files.Select(f => f.Path!).ToList();
        var from = files.IndexOf(path);
        var to = from + places;
        if (from < 0 || to < 0 || to >= files.Count) return;

        files.RemoveAt(from);
        files.Insert(to, path);
        selected.RemoveAll(files.Contains);
        selected.AddRange(files);
        usersOrder.Add(code);
    }

    public IReadOnlyList<SortPlanMovie> ToPlan() =>
    [
        .. Movies.Select(m => new SortPlanMovie(m.Code, m.Files.Any(f => usersCodes.ContainsKey(f.Path!)), m.Files,
            // Without a name from the user it stays the scanned code, which the lookup replaces with the code it finds.
            m.Merge == true ? chapterNames.GetValueOrDefault(m.Code!, m.Code!).Trim() : null)),
    ];

    private SelectedMovie ToMovie(string? code, List<FileInfoDto> files)
    {
        if (code is null || files.Count == 1) return new SelectedMovie(code, files, false, code ?? "");

        var numbered = VrPartDetector.OrderNumberedParts([.. files.Select(Entry)]);
        if (numbered is not null && !usersOrder.Contains(code)) files = [.. numbered.Select(p => videos[p.Path])];

        bool? merge = mergeChoices.TryGetValue(code, out var choice) ? choice : numbered is not null ? true : null;
        if (MergeUnavailableReason is not null) merge = false;
        return new SelectedMovie(code, files, merge, chapterNames.GetValueOrDefault(code, SuggestedName(code)));
    }

    private string SuggestedName(string code) =>
        !string.IsNullOrWhiteSpace(DownloadCode) && CodeNormalization.GetCanonicalKey(DownloadCode) == CodeNormalization.GetCanonicalKey(code) ? DownloadCode : code;

    private static VrFileEntry Entry(FileInfoDto file) => new(file.Path!, file.Name ?? "", file.Size);
}
