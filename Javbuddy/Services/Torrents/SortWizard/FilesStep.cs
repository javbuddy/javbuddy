using Javbuddy.Services.Common;
using Javbuddy.Services.Javinizer;

namespace Javbuddy.Services.Torrents.SortWizard;

/// <summary>The Files section of the sort page: finds the download's movies, and lets the user browse folders and choose
/// others. All paths are as javinizer-go sees them.</summary>
public sealed class FilesStep(
    WizardSession session,
    ITorrentSortService torrentSortService,
    ISortPlanService planService,
    Action onLookupStarted)
{
    private readonly List<string> history = [];
    private readonly HashSet<string> scannedFolders = [];
    private readonly HashSet<string> scannedTrees = [];
    private int navigation;

    public SortSelection Selection { get; } = new();

    /// <summary>The download's own folder, or its only file.</summary>
    public string DownloadPath { get; private set; } = "";

    /// <summary>The path was translated with a configured path mapping.</summary>
    public bool PathMapped { get; private set; }

    public bool Scanning { get; private set; }

    /// <summary>The download was scanned, so the selection says something about it.</summary>
    public bool Scanned { get; private set; }
    public string? Error { get; private set; }

    /// <summary>Set when a folder couldn't be opened because javinizer-go isn't allowed to.</summary>
    public DestinationAccessIssue? AccessIssue { get; private set; }
    public bool AllowingFolder { get; private set; }
    public string? AllowError { get; private set; }

    public string CurrentFolder { get; private set; } = "";
    public string? ParentFolder { get; private set; }
    public IReadOnlyList<FileInfoDto> Items { get; private set; } = [];
    public bool Browsing { get; private set; }
    public bool CanGoBack => history.Count > 0;
    public string Filter { get; set; } = "";
    public bool GridView { get; set; }

    public bool StartingLookup { get; private set; }
    public string? LookupError { get; private set; }

    /// <summary>The current folder's entries that match the filter, folders first.</summary>
    public IEnumerable<FileInfoDto> VisibleItems => Items
        .Where(i => (i.Name ?? "").Contains(Filter.Trim(), StringComparison.OrdinalIgnoreCase))
        .OrderByDescending(i => i.IsDir)
        .ThenBy(i => i.Name, StringComparer.OrdinalIgnoreCase);

    /// <summary>The download's videos that won't be sorted.</summary>
    public IReadOnlyList<FileInfoDto> LeftOut => [.. Selection.LeftOut.Where(f => IsInDownload(f.Path!))];

    public bool CanLookUp => Selection.Count > 0 && !StartingLookup && !Scanning && !string.IsNullOrWhiteSpace(session.Destination)
        && Selection.Movies.All(m => m.Merge is not null && (m.Merge == false || !string.IsNullOrWhiteSpace(m.ChapterName)));

    public void SetDownloadPath(string path, bool mapped)
    {
        DownloadPath = path;
        PathMapped = mapped;
    }

    /// <summary>Scans the download and suggests its movies. Then looks them up right away if nothing is open and
    /// <paramref name="lookUpWhenClear"/>, otherwise shows the files.</summary>
    public async Task OpenDownloadAsync(bool lookUpWhenClear, CancellationToken ct = default)
    {
        if (await ScanDownloadAsync(ct))
        {
            SelectJobFiles();
            if (lookUpWhenClear && Selection.IsClear && !string.IsNullOrWhiteSpace(session.Destination))
            {
                await LookUpAsync(ct);
                if (LookupError is null) return;
            }
        }

        session.ChoosingFiles = true;
        session.NotifyStateChanged();
        if (Error is null) await BrowseAsync(FolderOfDownload, ct);
    }

    /// <summary>Opens the files again to choose others.</summary>
    public async Task ChangeAsync(CancellationToken ct = default)
    {
        if (session.IsLocked) return;
        session.ChoosingFiles = true;
        LookupError = null;
        session.NotifyStateChanged();
        if (!Scanned) await OpenDownloadAsync(lookUpWhenClear: false, ct);
        else if (CurrentFolder.Length == 0) await BrowseAsync(FolderOfDownload, ct);
    }

    /// <summary>Back to the movies that are already looked up.</summary>
    public void CancelChange()
    {
        session.ChoosingFiles = false;
        Selection.Clear();
        SelectJobFiles();
        session.NotifyStateChanged();
    }

    /// <summary>Opens a path the user typed. As long as nothing could be scanned, it is taken for the download's own.</summary>
    public async Task OpenPathAsync(string path, CancellationToken ct = default)
    {
        path = path.Trim();
        if (path.Length > 1) path = path.TrimEnd('/', '\\');
        if (path.Length == 0) return;

        if (Scanned)
        {
            await OpenFolderAsync(path, ct);
            return;
        }

        DownloadPath = path;
        await OpenDownloadAsync(lookUpWhenClear: false, ct);
    }

    public async Task OpenFolderAsync(string path, CancellationToken ct = default)
    {
        if (path == CurrentFolder) return;
        var from = CurrentFolder;
        if (await BrowseAsync(path, ct) && from.Length > 0) history.Add(from);
        session.NotifyStateChanged();
    }

    public async Task GoBackAsync(CancellationToken ct = default)
    {
        if (history.Count == 0) return;
        var folder = history[^1];
        history.RemoveAt(history.Count - 1);
        await BrowseAsync(folder, ct);
    }

    public Task GoUpAsync(CancellationToken ct = default) =>
        string.IsNullOrEmpty(ParentFolder) ? Task.CompletedTask : OpenFolderAsync(ParentFolder, ct);

    /// <summary>Reads the current folder again, with what javinizer-go makes of its files now.</summary>
    public async Task RefreshAsync(CancellationToken ct = default)
    {
        if (!Scanned || CurrentFolder.Length == 0)
        {
            await OpenDownloadAsync(lookUpWhenClear: false, ct);
            return;
        }

        scannedFolders.Remove(CurrentFolder);
        scannedTrees.RemoveWhere(f => PathMappingService.IsUnderPrefix(CurrentFolder, f));
        await BrowseAsync(CurrentFolder, ct);
    }

    public void ToggleFile(string path)
    {
        Selection.Set(path, !Selection.IsSelected(path));
        session.NotifyStateChanged();
    }

    /// <summary>Selects a folder's videos, also those further down, except for the small ones left out. Deselects them when all are selected.</summary>
    public async Task ToggleFolderAsync(string folder, CancellationToken ct = default)
    {
        if (!await ScanTreeAsync(folder, ct)) return;

        var select = FolderSelected(folder) != true;
        foreach (var video in Selection.Videos.Where(v => IsIn(v.Path!, folder)).ToList())
        {
            if (!select || !IsLeftOutAsSmall(video)) Selection.Set(video.Path!, select);
        }

        session.NotifyStateChanged();
    }

    /// <summary>True when every video in the folder is selected, null when only some are. Small ones that were left out don't count.</summary>
    public bool? FolderSelected(string folder)
    {
        var videos = Selection.Videos.Where(v => IsIn(v.Path!, folder)).ToList();
        var selected = videos.Count(v => Selection.IsSelected(v.Path!));
        if (selected == 0) return false;
        return videos.All(v => IsLeftOutAsSmall(v) || Selection.IsSelected(v.Path!)) ? true : null;
    }

    /// <summary>How many of the folder's videos, also those further down, the user has to look at.</summary>
    public int CountToCheck(string folder) => Selection.Videos.Count(v => IsIn(v.Path!, folder) && Selection.NeedsCheck(v.Path!));

    /// <summary>Adds every movie in the current folder and below it.</summary>
    public async Task AutoSelectAsync(CancellationToken ct = default)
    {
        var folder = CurrentFolder;
        if (!await ScanTreeAsync(folder, ct)) return;
        Selection.Suggest(p => IsIn(p, folder));
        session.NotifyStateChanged();
    }

    public void ClearSelection()
    {
        Selection.Clear();
        session.NotifyStateChanged();
    }

    /// <summary>Changes the selection and shows it.</summary>
    public void Change(Action<SortSelection> change)
    {
        change(Selection);
        session.NotifyStateChanged();
    }

    public async Task LookUpAsync(CancellationToken ct = default)
    {
        if (StartingLookup || Selection.Count == 0) return;

        StartingLookup = true;
        LookupError = null;
        session.NotifyStateChanged();
        OperationResult result;
        try
        {
            result = await planService.LookUpAsync(session.TorrentDownloadId, Selection.ToPlan(), session.Destination, ct);
        }
        finally
        {
            StartingLookup = false;
        }

        if (result.Success) FollowLookup();
        else LookupError = result.ErrorMessage;

        session.NotifyStateChanged();
    }

    /// <summary>Puts back everything that was left out under Match, by looking up the job's files again.</summary>
    public async Task PutBackAsync(CancellationToken ct = default)
    {
        if (StartingLookup || session.IsLocked) return;

        StartingLookup = true;
        session.ReviewError = null;
        session.NotifyStateChanged();
        OperationResult result;
        try
        {
            result = await planService.PutBackAsync(session.TorrentDownloadId, session.Destination, ct);
        }
        finally
        {
            StartingLookup = false;
        }

        if (result.Success) FollowLookup();
        else session.ReviewError = result.ErrorMessage;

        session.NotifyStateChanged();
    }

    private void FollowLookup()
    {
        session.JobData = null;
        session.Queued = null;
        session.ReviewError = null;
        session.ActorConflicts = [];
        session.ChoosingFiles = false;
        session.Phase = SortPhase.LookingUp;
        onLookupStarted();
    }

    /// <summary>Lets javinizer-go open the folder of <see cref="AccessIssue"/>, then tries again.</summary>
    public async Task AllowFolderAsync(CancellationToken ct = default)
    {
        if (AccessIssue is not { Problem: DestinationAccessProblem.NotAllowed } issue || AllowingFolder) return;

        AllowingFolder = true;
        AllowError = null;
        session.NotifyStateChanged();
        try
        {
            var result = await torrentSortService.AllowScanFolderAsync(issue.Path.Path, ct);
            if (!result.Success)
            {
                AllowError = result.ErrorMessage ?? "javinizer-go rejected the change.";
                return;
            }
        }
        finally
        {
            AllowingFolder = false;
            session.NotifyStateChanged();
        }

        if (Scanned) await RefreshAsync(ct);
        else await OpenDownloadAsync(lookUpWhenClear: false, ct);
    }

    private bool IsSingleFile => MediaFileTypes.IsReleaseVideo(DownloadPath);

    private string FolderOfDownload => SortSelection.FolderToScan(DownloadPath);

    private bool IsInDownload(string path) => PathMappingService.IsUnderPrefix(path, DownloadPath);

    private static bool IsIn(string path, string folder) => PathMappingService.IsUnderPrefix(path, folder.TrimEnd('/', '\\'));

    private bool IsLeftOutAsSmall(FileInfoDto video) => Selection.VerdictFor(video.Path!)?.Kind == ScanFileKind.Small;

    private async Task<bool> ScanDownloadAsync(CancellationToken ct)
    {
        Scanned = false;
        Selection.Forget();
        scannedFolders.Clear();
        scannedTrees.Clear();
        history.Clear();
        (CurrentFolder, ParentFolder, Items) = ("", null, []);

        var folder = FolderOfDownload;
        var files = await ScanAsync(folder, recursive: !IsSingleFile, ct);
        if (files is null) return false;

        Selection.MergeUnavailableReason = await planService.GetMergeUnavailableReasonAsync(folder, ct);
        Selection.DownloadCode = session.Torrent?.MovieCode;
        Selection.SuggestDownload(DownloadPath, files);
        if (!IsSingleFile) scannedTrees.Add(folder);
        Scanned = true;
        return true;
    }

    /// <summary>Shows what the looked-up job was made from, when that is still there.</summary>
    private void SelectJobFiles()
    {
        var paths = session.JobData?.Results?.Values.Where(r => !session.IsExcluded(r)).Select(r => r.FilePath).OfType<string>().ToList() ?? [];
        if (paths.Count == 0 || !paths.All(p => Selection.Find(p) is not null))
        {
            // A job with a planned merge doesn't name its parts; the suggestion finds them again.
            if (Selection.Count == 0) Selection.Suggest(IsInDownload);
            return;
        }

        Selection.Clear();
        foreach (var path in paths) Selection.Set(path, true);
    }

    private async Task<bool> BrowseAsync(string folder, CancellationToken ct)
    {
        var turn = ++navigation;
        Browsing = true;
        Error = null;
        AccessIssue = null;
        session.NotifyStateChanged();

        var result = await torrentSortService.BrowseAsync(folder, ct);
        if (turn != navigation) return false;

        if (!result.Success || result.Data is null)
        {
            Error = result.ErrorMessage ?? "The folder couldn't be opened.";
            Browsing = false;
            session.NotifyStateChanged();
            return false;
        }

        (CurrentFolder, ParentFolder, Items, Filter) = (result.Data.CurrentPath, result.Data.ParentPath, result.Data.Items, "");
        session.NotifyStateChanged();

        // Only this folder: outside the download it can hold a whole disk.
        if (!IsScanned(CurrentFolder) && await ScanAsync(CurrentFolder, recursive: false, ct) is { } files)
        {
            Selection.AddScanned(files);
            scannedFolders.Add(CurrentFolder);
        }

        if (turn != navigation) return false;
        Browsing = false;
        session.NotifyStateChanged();
        return true;
    }

    private bool IsScanned(string folder) => scannedFolders.Contains(folder) || IsTreeScanned(folder);

    private bool IsTreeScanned(string folder) => scannedTrees.Any(tree => IsIn(folder, tree));

    private async Task<bool> ScanTreeAsync(string folder, CancellationToken ct)
    {
        if (IsTreeScanned(folder)) return true;
        if (await ScanAsync(folder, recursive: true, ct) is not { } files) return false;

        Selection.AddScanned(files);
        scannedTrees.Add(folder);
        return true;
    }

    /// <summary>Null when the scan failed, which <see cref="Error"/> then tells.</summary>
    private async Task<List<FileInfoDto>?> ScanAsync(string folder, bool recursive, CancellationToken ct)
    {
        Scanning = true;
        Error = null;
        AccessIssue = null;
        AllowError = null;
        session.NotifyStateChanged();
        try
        {
            var result = await torrentSortService.ScanAsync(session.TorrentDownloadId, folder, recursive, ct);
            if (result.Success) return result.Files ?? [];

            Error = result.ErrorMessage ?? "Scan failed.";
            AccessIssue = result.AccessIssue;
            return null;
        }
        finally
        {
            Scanning = false;
            session.NotifyStateChanged();
        }
    }
}
