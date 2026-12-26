using Javbuddy.Services.Common;
using Javbuddy.Services.Javinizer;

namespace Javbuddy.Services.Torrents.SortWizard;

/// <summary>Step 1 of the TorrentSort wizard: scanning the download folder and choosing which
/// files to send to the batch scrape.</summary>
public sealed class ScanStep(WizardSession session, ITorrentSortService torrentSortService)
{
    public string ScanPath { get; set; } = "";
    public bool ScanPathMapped { get; private set; }
    public bool Scanning { get; private set; }
    public string? ScanError { get; private set; }

    /// <summary>Set when the scan failed because javinizer-go isn't allowed to open the folder.</summary>
    public DestinationAccessIssue? AccessIssue { get; private set; }
    public bool AllowingFolder { get; private set; }
    public string? AllowError { get; private set; }

    public string ScanFileFilter { get; set; } = "";
    public List<FileInfoDto>? ScannedFiles { get; private set; }

    /// <summary>What each scanned file is taken for, by path.</summary>
    public IReadOnlyDictionary<string, ScanFileVerdict> Verdicts { get; private set; } = new Dictionary<string, ScanFileVerdict>();

    public HashSet<string> SelectedFilePaths { get; } = new();

    public void SetSourcePath(string path, bool mapped)
    {
        ScanPath = path;
        ScanPathMapped = mapped;
    }

    public async Task ScanAsync(CancellationToken ct = default)
    {
        Scanning = true;
        ScanError = null;
        AccessIssue = null;
        AllowError = null;
        ScannedFiles = null;
        SelectedFilePaths.Clear();
        session.NotifyStateChanged();

        var pathToScan = ScanPath.Trim();
        var targetSingleFile = "";

        // If user entered a direct file path, scan the parent folder and auto-select that file
        if (MediaFileTypes.IsReleaseVideo(pathToScan))
        {
            targetSingleFile = pathToScan;
            pathToScan = Path.GetDirectoryName(pathToScan)?.Replace('\\', '/') ?? pathToScan;
        }

        var result = await torrentSortService.ScanAsync(session.TorrentDownloadId, pathToScan, ct);
        if (!result.Success)
        {
            ScanError = result.ErrorMessage ?? "Scan failed.";
            AccessIssue = result.AccessIssue;
            Scanning = false;
            session.NotifyStateChanged();
            return;
        }

        ScannedFiles = result.Files ?? new List<FileInfoDto>();
        Verdicts = ScanFileClassifier.Classify(ScannedFiles);

        var nonDirs = ScannedFiles.Where(f => !f.IsDir && f.Path is not null).ToList();
        if (!string.IsNullOrEmpty(targetSingleFile))
        {
            var exactMatch = nonDirs.FirstOrDefault(f => string.Equals(f.Path, targetSingleFile, StringComparison.OrdinalIgnoreCase));
            if (exactMatch?.Path is not null)
            {
                SelectedFilePaths.Add(exactMatch.Path);
            }
            else
            {
                SelectMatchedFiles();
            }
        }
        else
        {
            SelectMatchedFiles();
            if (!nonDirs.Any(f => f.Matched))
            {
                SelectUnmatchedVideos();
            }
        }

        Scanning = false;
        session.NotifyStateChanged();
    }

    /// <summary>Lets javinizer-go open the folder of <see cref="AccessIssue"/>, then scans again.</summary>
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

        await ScanAsync(ct);
    }

    public void ToggleFileSelection(string path, bool isSelected)
    {
        if (isSelected) SelectedFilePaths.Add(path);
        else SelectedFilePaths.Remove(path);
        session.NotifyStateChanged();
    }

    /// <summary>Selects the files taken for the movie, which leaves out matched files that look like an ad or are unclear.</summary>
    public void SelectMatchedFiles()
    {
        SelectedFilePaths.Clear();
        if (ScannedFiles is not null)
        {
            foreach (var f in ScannedFiles.Where(f => VerdictFor(f).Kind == ScanFileKind.Movie))
            {
                SelectedFilePaths.Add(f.Path!);
            }
        }
        session.NotifyStateChanged();
    }

    public void SelectVideoFiles()
    {
        SelectedFilePaths.Clear();
        if (ScannedFiles is not null)
        {
            foreach (var f in ScannedFiles.Where(f => !f.IsDir && f.Path is not null && IsVideoFile(f.Name)))
            {
                SelectedFilePaths.Add(f.Path!);
            }
        }
        session.NotifyStateChanged();
    }

    public void SelectAllFiles()
    {
        SelectedFilePaths.Clear();
        if (ScannedFiles is not null)
        {
            foreach (var f in ScannedFiles.Where(f => !f.IsDir && f.Path is not null))
            {
                SelectedFilePaths.Add(f.Path!);
            }
        }
        session.NotifyStateChanged();
    }

    public void DeselectAllFiles()
    {
        SelectedFilePaths.Clear();
        session.NotifyStateChanged();
    }

    public void GoToDestination()
    {
        session.Step = WizardStep.Destination;
        session.NotifyStateChanged();
    }

    public ScanFileVerdict VerdictFor(FileInfoDto file) =>
        file.Path is not null && Verdicts.TryGetValue(file.Path, out var verdict) ? verdict : new ScanFileVerdict(ScanFileKind.Unmatched);

    /// <summary>For a download javinizer-go found no code in at all: every video that doesn't look like an ad.</summary>
    private void SelectUnmatchedVideos()
    {
        foreach (var f in ScannedFiles!.Where(f => !f.IsDir && f.Path is not null && IsVideoFile(f.Name) && VerdictFor(f).Kind == ScanFileKind.Unmatched))
        {
            SelectedFilePaths.Add(f.Path!);
        }
    }

    public static bool IsVideoFile(string? name) => MediaFileTypes.IsReleaseVideo(name);
}
