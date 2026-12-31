using System.Runtime.ExceptionServices;
using Javbuddy.Data;
using Javbuddy.Models;
using Javbuddy.Services.Common;
using Javbuddy.Services.Images;
using Javbuddy.Services.Infrastructure;
using Javbuddy.Services.Javinizer;
using Javbuddy.Services.LocalLibrary;
using Javbuddy.Services.Movies;
using Javbuddy.Services.Nfo;
using Javbuddy.Services.QBittorrent;
using Microsoft.EntityFrameworkCore;
using SkiaSharp;

namespace Javbuddy.Services.Torrents;

/// <summary><paramref name="AccessIssue"/>: the scan failed because javinizer-go isn't allowed to open the folder.</summary>
public sealed record TorrentScanResult(bool Success, List<FileInfoDto>? Files, string? ErrorMessage, DestinationAccessIssue? AccessIssue = null);
public sealed record TorrentBatchScrapeStartResult(bool Success, string? JobId, string? ErrorMessage);

/// <summary>The poster to crop, with its pixel size (crop bounds are measured on it). Normally
/// javinizer-go's full-size <c>{id}-full.jpg</c>; <paramref name="IsFullSize"/> is false when only
/// the already-cropped <c>{id}.jpg</c> exists (a legacy envelope), which javinizer-go's crop
/// endpoint then crops itself but stores no crop geometry for.</summary>
public sealed record PosterCropSource(byte[] Bytes, string ContentType, int Width, int Height, bool IsFullSize = true);

/// <summary>Preview of what <see cref="ITorrentSortService.CleanupSourceAsync"/> would delete, read from
/// qBittorrent's own file list for the torrent: <paramref name="EntryPaths"/> are its files relative to
/// <paramref name="ResolvedPath"/>, the torrent's save path as qBittorrent sees it, each including the torrent's own
/// folder when it has one. Read-only; the delete itself goes through qBittorrent's API too. <paramref name="Warning"/> is
/// what the user has to acknowledge first, if anything.</summary>
public sealed record TorrentCleanupPreviewResult(bool Success, string? ResolvedPath, List<string>? EntryPaths, string? ErrorMessage, TorrentCleanupWarning? Warning = null);

/// <summary>The outcome of <see cref="ITorrentSortService.CleanupSourceAsync"/>. <paramref name="NeedsAcknowledgement"/>: nothing
/// was deleted because there is a warning the user hasn't seen; a new preview has it. <paramref name="CanRetry"/>: qBittorrent
/// or the library couldn't be checked, or qBittorrent didn't delete it. Nothing says that deleting is unsafe, so it may work
/// later.</summary>
public sealed record TorrentCleanupResult(bool Success, string? ErrorMessage = null, bool NeedsAcknowledgement = false, bool CanRetry = false) : OperationResult(Success, ErrorMessage)
{
    public const string UnexpectedErrorMessage = "Something went wrong while checking or deleting it. The server log has the details.";

    public static TorrentCleanupResult NotNow(string message) => new(false, message, CanRetry: true);
}

public interface ITorrentSortService
{
    /// <summary>The videos in a folder with the movie javinizer-go takes each for.</summary>
    Task<TorrentScanResult> ScanAsync(int torrentDownloadId, string path, bool recursive = true, CancellationToken ct = default);

    /// <summary>What is directly in a folder, for the file browser.</summary>
    Task<JavinizerBrowseResult> BrowseAsync(string path, CancellationToken ct = default);

    /// <summary>Lets javinizer-go open the folder of a <see cref="TorrentScanResult.AccessIssue"/>.</summary>
    Task<OperationResult> AllowScanFolderAsync(string folder, CancellationToken ct = default);

    /// <summary>Starts the scrape, with Javbuddy's layout profile when javinizer-go has it.</summary>
    Task<TorrentBatchScrapeStartResult> StartBatchScrapeAsync(int torrentDownloadId, List<string> filePaths, string destination, IReadOnlyDictionary<string, string>? codes = null, CancellationToken ct = default);

    /// <summary>The torrent's javinizer-go job. Also marks the torrent as sorted when the job turns out to be organized
    /// and that was missed, e.g. because Javbuddy restarted meanwhile.</summary>
    Task<JavinizerBatchJobResult> PollJobAsync(int torrentDownloadId, bool includeData = false, CancellationToken ct = default);
    Task<JavinizerOrganizePreviewResult> PreviewAsync(int torrentDownloadId, string resultId, string destination, CancellationToken ct = default);

    /// <summary>Sets these <c>output:</c> settings in Javbuddy's layout profile and has the torrent's job use it, keeping the
    /// reviewed metadata. The previews have to be fetched again afterwards.</summary>
    Task<OperationResult> FixLayoutAsync(int torrentDownloadId, IReadOnlyCollection<string> settings, CancellationToken ct = default);

    /// <summary>Organize preview of unsaved edits: the metadata editor's live rename preview.</summary>
    Task<JavinizerOrganizePreviewResult> PreviewWithEditsAsync(int torrentDownloadId, string resultId, string destination, MovieViewDto movie, CancellationToken ct = default);

    /// <summary>Has javinizer-go organize the movies the sort queue has for the torrent (with no movies recorded at all, its
    /// whole job), waits for it and marks them as sorted. The torrent is sorted too unless movies are left, which get a new
    /// job. For a job that is already being organized, or already was, it only does the rest.</summary>
    /// <param name="expectedJobId">The job the user reviewed. When the download has another one by now, nothing is done and the
    /// result is a conflict (<see cref="OperationResult.IsConflict"/>).</param>
    Task<OperationResult> OrganizeAsync(int torrentDownloadId, string destination, string expectedJobId, CancellationToken ct = default);

    /// <summary>Marks every torrent in the queue as sorted whose javinizer-go job was organized without Javbuddy
    /// noticing (a restart, javinizer-go out of reach, or a wait that timed out). Goes on where the last pass ended.</summary>
    Task MarkOrganizedTorrentsSortedAsync(CancellationToken ct = default);

    /// <summary>Deletes the downloads that were to be deleted after sorting and have reached their seeding goal by now, or have
    /// none and couldn't be deleted right after their sort. One that
    /// can't be deleted safely is kept, with the reason. One that couldn't be checked is tried again later, after a growing
    /// delay (<see cref="TorrentSyncMemory"/>).</summary>
    Task DeleteSeededTorrentsAsync(CancellationToken ct = default);
    Task<OperationResult> RescrapeAsync(int torrentDownloadId, string resultId, string manualSearchInput, CancellationToken ct = default);
    Task<OperationResult> ExcludeResultAsync(int torrentDownloadId, string resultId, CancellationToken ct = default);
    /// <summary>PATCHes the whole movie, for all its parts. <paramref name="expectedResultRevisions"/> (from
    /// <see cref="TorrentSortEditingHelper.MovieRevisions"/>) makes javinizer-go refuse the save when the
    /// movie was edited elsewhere, and is required when the cast changes.</summary>
    Task<OperationResult> UpdateResultAsync(int torrentDownloadId, string resultId, MovieViewDto movie, CancellationToken ct = default, IReadOnlyDictionary<string, ulong>? expectedResultRevisions = null);
    Task<OperationResult> SetPosterFromUrlAsync(int torrentDownloadId, string resultId, string url, CancellationToken ct = default);

    /// <summary>Re-scrape limited to <paramref name="scrapers"/> (the editor's "Re-scrape with").</summary>
    Task<OperationResult> RescrapeWithScrapersAsync(int torrentDownloadId, string resultId, string manualSearchInput, IReadOnlyList<string> scrapers, CancellationToken ct = default);

    /// <summary>Each scraper's raw values for a result, for the editor's source viewer.</summary>
    Task<JavinizerSourcesResult> GetResultSourcesAsync(int torrentDownloadId, string resultId, CancellationToken ct = default);

    /// <summary>Takes one field's value from another source; javinizer-go persists it immediately.</summary>
    Task<JavinizerFieldOverrideResult> OverrideFieldAsync(int torrentDownloadId, string resultId, string field, string source, CancellationToken ct = default);

    Task<JavinizerScrapersResult> GetScrapersAsync(CancellationToken ct = default);

    /// <summary>Settles the job's actor conflicts Javbuddy knows the answer to; returns the ones the user has to decide
    /// (see <see cref="ISortActorConflictService"/>).</summary>
    Task<IReadOnlyList<SortActorConflict>> SettleActorConflictsAsync(int torrentDownloadId, CancellationToken ct = default);

    /// <summary>Applies the user's decision, a <see cref="JavinizerConflictResolution"/>.</summary>
    Task<OperationResult> ResolveActorConflictAsync(long conflictId, string resolution, int? targetActressId = null, CancellationToken ct = default);

    /// <summary>The verified actresses in javinizer-go a conflict can be reassigned to.</summary>
    Task<JavinizerActressSearchResult> SearchActressesAsync(string query, CancellationToken ct = default);

    /// <summary>Loads the full-size poster javinizer-go crops from, for the editor's crop dialog.</summary>
    Task<(PosterCropSource? Source, string? Error)> GetPosterCropSourceAsync(int torrentDownloadId, string movieId, CancellationToken ct = default);

    /// <summary>Applies a manual crop drawn as a normalized rectangle on a source of the given pixel size.</summary>
    Task<JavinizerPosterCropResult> CropPosterAsync(int torrentDownloadId, string resultId, NormalizedCropRect rect, int sourceWidth, int sourceHeight, CancellationToken ct = default);
    Task<string?> GetJavinizerBaseUrlAsync(CancellationToken ct = default);

    /// <summary>Resolves the torrent's source folder (or single file) and lists everything under
    /// it, so the Done step can show the user exactly what a cleanup would delete before they
    /// confirm it.</summary>
    Task<TorrentCleanupPreviewResult> PreviewCleanupAsync(int torrentDownloadId, CancellationToken ct = default);

    /// <summary>Deletes the torrent and its files through qBittorrent's own API (requires the row
    /// to have a known qBittorrent hash) — the only cleanup mechanism offered, since qBittorrent
    /// itself is the only thing that reliably knows which files belong to this specific torrent
    /// as opposed to a directly-deleted filesystem path, which risks removing a folder shared with
    /// other torrents when this one has no dedicated subfolder. Also marks the row removed from
    /// the client, matching ActivityQueue's own Remove flow. When some of the files may be the only copy
    /// (<see cref="TorrentCleanupPreviewResult.Warning"/>), it refuses unless <paramref name="acknowledgedWarning"/> is the
    /// warning the user agreed to and still names the same files. No acknowledgement overrides a refusal of
    /// <see cref="CheckCleanupAllowedAsync"/>.</summary>
    Task<TorrentCleanupResult> CleanupSourceAsync(int torrentDownloadId, TorrentCleanupWarning? acknowledgedWarning = null, CancellationToken ct = default);

    /// <summary>Whether deleting the torrent's files can be offered: the row must be sorted (<c>SortedAt</c>), the
    /// movie's library folder, re-resolved on disk, must hold a video file that isn't a symbolic link, and the torrent's
    /// files must be neither the library's own (see <see cref="TorrentLibraryOverlap"/>) nor another torrent's too (see
    /// <see cref="TorrentSharedFiles"/>). Success means it can; otherwise
    /// <see cref="OperationResult.ErrorMessage"/> says why not. It can still take an acknowledgement: files without a
    /// same-size video in the library (see <see cref="TorrentCleanupSafety"/>) are a warning in
    /// <see cref="PreviewCleanupAsync"/>.</summary>
    Task<OperationResult> CheckCleanupAllowedAsync(int torrentDownloadId, CancellationToken ct = default);
}

/// <summary>Orchestrates sorting a download (TorrentSort.razor, the sort queue) against javinizer-go's
/// batch-job API: resolves a TorrentDownload row to its javinizer-go job id, calls the external
/// API, and writes the row/Movie back — the same "resolve state → call external API → write DB"
/// shape TorrentGrabService already uses for grabbing.</summary>
public sealed class TorrentSortService(
    IJavinizerClient javinizerClient,
    IJavinizerLayoutProfileService layoutProfile,
    IJavinizerDestinationAccessService destinationAccess,
    ISortActorConflictService actorConflicts,
    IMovieAddService movieAdd,
    ILibraryCodeMatcher codeMatcher,
    ILocalLibraryClient localLibraryClient,
    ILibraryFolderResolver folderResolver,
    IMovieLocalRefreshService localRefresh,
    INfoSyncService nfoSync,
    IPathMappingService pathMappingService,
    IQBittorrentClient qBittorrentClient,
    IDbContextFactory<AppDbContext> dbFactory,
    TorrentChangeNotifier changeNotifier,
    TorrentSyncMemory syncMemory,
    MovieChangeNotifier movieChangeNotifier,
    DatabaseMaintenanceGate maintenanceGate,
    ILogger<TorrentSortService> logger,
    TimeProvider timeProvider) : ITorrentSortService
{
    private const string NoActiveJobMessage = "This torrent has no active sorting job.";

    internal const string LookedUpAgainMessage = "The movie was looked up again after this sort was queued. Check the result and add it to the queue again.";

    private static readonly TimeSpan OrganizePollInterval = TimeSpan.FromSeconds(2);

    /// <summary>Only for a job that hangs: moving a VR movie to a slow network drive can take hours, and the sort queue must not
    /// start the next one meanwhile. A javinizer-go that is gone or stopped is noticed much sooner.</summary>
    private static readonly TimeSpan OrganizePollTimeout = TimeSpan.FromHours(12);

    /// <summary>How many status checks in a row may fail while waiting for an organize before giving up.</summary>
    private const int MaxFailedOrganizeChecks = 5;

    /// <summary>For all the background checks of one pass together, so that a slow javinizer-go doesn't hold up the task that
    /// asks, however many downloads are waiting. The rest follows in the next pass.</summary>
    private static readonly TimeSpan BackgroundCheckTimeout = TimeSpan.FromSeconds(10);

    /// <summary>How often reading the library folder is tried after organizing, before the movie is left to the next rescan.</summary>
    private const int LibraryRefreshAttempts = 3;
    private static readonly TimeSpan LibraryRefreshRetryDelay = TimeSpan.FromSeconds(1);

    /// <summary>Lets a sort's wait, the qBittorrent sync and Retry mark a download one after the other, so only the
    /// first reads the library and changes the movie. Static: the service is scoped.</summary>
    private static readonly SemaphoreSlim MarkingSorted = new(1, 1);

    public Task<JavinizerBrowseResult> BrowseAsync(string path, CancellationToken ct = default) =>
        javinizerClient.BrowseAsync(path, ct);

    public async Task<TorrentScanResult> ScanAsync(int torrentDownloadId, string path, bool recursive = true, CancellationToken ct = default)
    {
        var result = await javinizerClient.ScanAsync(path, recursive, ct);
        if (result.Success) return new TorrentScanResult(true, result.Data?.Files, null);

        string? savePath;
        await using (var db = await dbFactory.CreateDbContextAsync(ct))
        {
            savePath = await db.TorrentDownloads.Where(d => d.Id == torrentDownloadId).Select(d => d.SavePath).FirstOrDefaultAsync(ct);
        }
        if (!string.IsNullOrWhiteSpace(savePath)) savePath = await pathMappingService.TranslateAsync(savePath, ct);

        var issue = await destinationAccess.CheckScanPathAsync(path, savePath, ct);
        return new TorrentScanResult(false, null, result.ErrorMessage, issue);
    }

    public Task<OperationResult> AllowScanFolderAsync(string folder, CancellationToken ct = default) =>
        destinationAccess.AllowDirectoryAsync(folder, ct);

    public async Task<TorrentBatchScrapeStartResult> StartBatchScrapeAsync(int torrentDownloadId, List<string> filePaths, string destination, IReadOnlyDictionary<string, string>? codes = null, CancellationToken ct = default)
    {
        var started = await RequestScrapeAsync(filePaths, destination, codes, ct);
        if (!started.Success) return started;

        await using (var db = await dbFactory.CreateDbContextAsync(ct))
        {
            var row = await db.TorrentDownloads.FindAsync(new object[] { torrentDownloadId }, ct);
            if (row is not null)
            {
                row.JavinizerBatchJobId = started.JobId;
                await db.SaveChangesAsync(ct);
            }
        }

        changeNotifier.NotifyChanged();
        return started;
    }

    private async Task<TorrentBatchScrapeStartResult> RequestScrapeAsync(List<string> filePaths, string destination, IReadOnlyDictionary<string, string>? codes, CancellationToken ct)
    {
        var profile = await layoutProfile.GetStatusAsync(ct);
        if (profile.Error is not null)
        {
            // Going on without knowing could sort into a layout Javbuddy can't read.
            return new TorrentBatchScrapeStartResult(false, null, $"Couldn't check javinizer-go's sorting layout: {profile.Error}");
        }

        var request = new BatchScrapeRequestDto
        {
            ProfileId = profile.IsSetUp ? JavinizerLayoutProfileService.Slug : null,
            Files = filePaths,
            Destination = destination,
            Update = true,
            ManualInputs = codes is { Count: > 0 } ? new Dictionary<string, string>(codes) : null
        };

        var result = await javinizerClient.BatchScrapeAsync(request, ct);
        if (!result.Success || result.Data is null)
        {
            return new TorrentBatchScrapeStartResult(false, null, result.ErrorMessage ?? "javinizer-go did not return a job id.");
        }

        return new TorrentBatchScrapeStartResult(true, result.Data.JobId, null);
    }

    public async Task<JavinizerBatchJobResult> PollJobAsync(int torrentDownloadId, bool includeData = false, CancellationToken ct = default)
    {
        var jobId = await GetJobIdAsync(torrentDownloadId, ct);
        if (jobId is null)
        {
            return new JavinizerBatchJobResult(false, null, NoActiveJobMessage);
        }

        var job = await javinizerClient.GetBatchJobAsync(jobId, includeData, ct);
        if (job.Data?.Status == JavinizerJobStatus.Organized && !maintenanceGate.IsExclusive)
        {
            try
            {
                await using var db = await dbFactory.CreateDbContextAsync(ct);
                if (await db.TorrentDownloads.AnyAsync(d => d.Id == torrentDownloadId && d.SortedAt == null, ct)
                    && await IsStillOrganizedAsync(jobId, job.Data, await GetWaitingFilesAsync(torrentDownloadId, ct), ct) == OrganizedState.Organized)
                {
                    await MarkSortedAsync(torrentDownloadId, jobId, ct);
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // The job itself was read fine, and the qBittorrent sync tries to mark it again.
                logger.LogWarning(ex, "Could not mark torrent download {TorrentDownloadId} as sorted", torrentDownloadId);
            }
        }

        return job;
    }

    public async Task MarkOrganizedTorrentsSortedAsync(CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var pending = await db.TorrentDownloads
            .Where(d => d.SortedAt == null && d.RemovedFromClientAt == null && d.JavinizerBatchJobId != null && d.JavinizerBatchJobId != "")
            .OrderBy(d => d.Id)
            .Select(d => new { d.Id, JobId = d.JavinizerBatchJobId! })
            .ToListAsync(ct);

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(BackgroundCheckTimeout);
        // After the one the last pass ended with, so that one that takes all the time, or can't be asked for, doesn't keep the
        // later ones from their turn.
        var last = syncMemory.LastJobCheck;
        foreach (var torrent in pending.Where(d => d.Id > last).Concat(pending.Where(d => d.Id <= last)))
        {
            syncMemory.LastJobCheck = torrent.Id;
            bool organized;
            try
            {
                var job = await javinizerClient.GetBatchJobAsync(torrent.JobId, includeData: false, cts.Token);
                if (job.Unreachable) return;
                if (!job.Success) continue; // deleted, or one javinizer-go can't return
                organized = job.Data?.Status == JavinizerJobStatus.Organized && await IsStillOrganizedAsync(torrent.JobId, job.Data, await GetWaitingFilesAsync(torrent.Id, cts.Token), cts.Token) == OrganizedState.Organized;
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                return;
            }

            if (!organized) continue;
            try
            {
                await MarkSortedAsync(torrent.Id, torrent.JobId, ct);
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                // One movie that can't be read doesn't keep the other downloads from being marked.
                logger.LogWarning(ex, "Could not mark torrent download {TorrentDownloadId} as sorted", torrent.Id);
            }
        }
    }

    private enum OrganizedState
    {
        Organized,

        /// <summary>A file was moved back, or was never moved.</summary>
        MovedBack,

        /// <summary>javinizer-go lists nothing at all that it did, so nothing shows that the files were moved.</summary>
        NotRecorded,
    }

    /// <summary>Whether the files of a job in the state "organized" are still where organizing put them; null when
    /// javinizer-go couldn't be asked. Being sorted is what allows deleting the torrent's files, so one reverted file is enough
    /// for a no: reverting a single movie, or a revert that failed halfway, leaves the job "organized".</summary>
    /// <param name="files">Only these files matter, and javinizer-go must have moved each of them: a job organized for other files
    /// says nothing about them. All of the job's when empty.</param>
    private async Task<OrganizedState?> IsStillOrganizedAsync(string jobId, BatchJobResponseDto job, IReadOnlySet<string> files, CancellationToken ct)
    {
        var result = await javinizerClient.GetJobOperationsAsync(jobId, ct);
        if (!result.Success || result.Data is null) return null;
        if (result.Data.JobStatus == JavinizerJobStatus.Reverted) return OrganizedState.MovedBack;
        if (result.Data.Operations is null or []) return OrganizedState.NotRecorded;

        // Only each file's latest operation: an attempt to organize that failed is listed as "failed" too, and stays there
        // when a retry succeeded, or when the user excluded the file and organized the rest.
        var operations = (result.Data.Operations ?? [])
            .Where(o => files.Count == 0 || files.Contains(o.OriginalPath))
            .GroupBy(o => o.OriginalPath, StringComparer.Ordinal)
            .ToList();
        return operations.Count >= files.Count
            && operations.All(file => file.MaxBy(o => o.Id)!.RevertStatus switch
            {
                JavinizerRevertStatus.Reverted => false,
                JavinizerRevertStatus.Failed => job.Excluded?.GetValueOrDefault(file.Key) == true,
                _ => true
            })
            ? OrganizedState.Organized
            : OrganizedState.MovedBack;
    }

    public async Task<JavinizerOrganizePreviewResult> PreviewAsync(int torrentDownloadId, string resultId, string destination, CancellationToken ct = default)
    {
        var jobId = await GetJobIdAsync(torrentDownloadId, ct);
        if (jobId is null)
        {
            return new JavinizerOrganizePreviewResult(false, null, NoActiveJobMessage);
        }

        var request = NewOrganizeRequest(destination);
        return await javinizerClient.PreviewOrganizeAsync(jobId, resultId, request, ct);
    }

    public Task<OperationResult> FixLayoutAsync(int torrentDownloadId, IReadOnlyCollection<string> settings, CancellationToken ct = default) =>
        WithJobAsync(torrentDownloadId, jobId => layoutProfile.FixAsync(jobId, settings, ct), ct);

    public async Task<JavinizerOrganizePreviewResult> PreviewWithEditsAsync(int torrentDownloadId, string resultId, string destination, MovieViewDto movie, CancellationToken ct = default)
    {
        var jobId = await GetJobIdAsync(torrentDownloadId, ct);
        if (jobId is null)
        {
            return new JavinizerOrganizePreviewResult(false, null, NoActiveJobMessage);
        }

        var request = NewOrganizeRequest(destination, movie);
        return await javinizerClient.PreviewOrganizeAsync(jobId, resultId, request, ct);
    }

    /// <summary>Organize/preview body that doesn't depend on javinizer-go's server-side defaults: the configured
    /// default operation mode may be in-place/metadata-artwork (video stays in the torrent folder) and a link mode
    /// may be set (library entry points at the torrent's files) — both would make a later delete-with-files lose
    /// the movie. Values per javinizer-go's operationmode and organizer.ParseLinkMode: <c>organize</c> / <c>none</c>,
    /// with <c>copy_only</c> false meaning the files are moved; organizing sets it for a download that keeps seeding.</summary>
    private static OrganizePreviewRequestDto NewOrganizeRequest(string destination, MovieViewDto? movie = null) => new()
    {
        Destination = destination,
        OperationMode = "organize",
        CopyOnly = false,
        LinkMode = "none",
        Movie = movie
    };

    public async Task<OperationResult> OrganizeAsync(int torrentDownloadId, string destination, string expectedJobId, CancellationToken ct = default)
    {
        // Refused before javinizer-go moves the files, and held until the torrent is marked as sorted.
        using var access = maintenanceGate.EnterSharedOrThrow();
        // Before the job id: marking a part as sorted changes both at once, so with the job unchanged these are its files.
        var files = await GetWaitingFilesAsync(torrentDownloadId, ct);
        TorrentDownload? download;
        List<string> sortedFiles;
        await using (var db = await dbFactory.CreateDbContextAsync(ct))
        {
            download = await db.TorrentDownloads.AsNoTracking().FirstOrDefaultAsync(d => d.Id == torrentDownloadId, ct);
            var sortedMovies = await db.TorrentDownloadMovies.AsNoTracking().Where(m => m.TorrentDownloadId == torrentDownloadId && m.SortedAt != null).Select(m => m.Files).ToListAsync(ct);
            sortedFiles = [.. sortedMovies.SelectMany(f => f)];
        }

        if (download is null || download.JavinizerBatchJobId != expectedJobId) return OperationResult.ChangedElsewhere(LookedUpAgainMessage);

        var jobId = expectedJobId;
        var batchJob = await javinizerClient.GetBatchJobAsync(jobId, includeData: true, ct);
        if (!batchJob.Success || batchJob.Data is null)
        {
            return new OperationResult(false, batchJob.ErrorMessage ?? "Could not load poster settings before organizing.");
        }

        // An earlier attempt may have lost contact while javinizer-go went on: it refuses to organize such a job again.
        if (batchJob.Data.Status is not (JavinizerJobStatus.Running or JavinizerJobStatus.Organized))
        {
            // No files means all of the job's, but here it means that the movies of this sort are done.
            if (files.Count == 0 && sortedFiles.Count > 0) return await ConfirmSortedAsync(download, batchJob.Data, sortedFiles, ct);

            var started = await StartOrganizeAsync(torrentDownloadId, jobId, batchJob.Data, destination, files, ct);
            if (!started.Success) return started;
        }

        var result = await WaitUntilOrganizedAsync(torrentDownloadId, jobId, files, ct);
        if (result.Success) await RemoveCopiedMergesAsync(torrentDownloadId, ct);
        return result;
    }

    /// <summary>For a sort whose movies are all marked as sorted already, e.g. because Javbuddy stopped just before it finished the
    /// sort. Moves nothing, and is only a success when the files are still where they were moved to.</summary>
    private async Task<OperationResult> ConfirmSortedAsync(TorrentDownload download, BatchJobResponseDto job, List<string> sortedFiles, CancellationToken ct)
    {
        if (download.SortedAt is null) return OperationResult.Fail(ChangedMeanwhileMessage);

        // An earlier job's movies aren't in this one's operations.
        var inJob = (job.Results?.Values ?? Enumerable.Empty<BatchFileResultDto>()).Select(r => r.FilePath).OfType<string>().ToHashSet(StringComparer.Ordinal);
        inJob.IntersectWith(sortedFiles);
        if (inJob.Count == 0) return OperationResult.Fail(ChangedMeanwhileMessage);

        switch (await IsStillOrganizedAsync(download.JavinizerBatchJobId!, job, inJob, ct))
        {
            case null:
                return OperationResult.Fail("Could not check in javinizer-go which files are already organized.");
            case OrganizedState.MovedBack:
                return OperationResult.Fail(MovedBackMessage);
            case OrganizedState.NotRecorded:
                return OperationResult.Fail(NotRecordedMessage);
            default:
                await RemoveCopiedMergesAsync(download.Id, ct);
                return OperationResult.Ok();
        }
    }

    /// <summary>Whether the files have to stay in the download, so that the library gets copies. Not when all of them are merged
    /// videos, which the torrent doesn't know.</summary>
    private async Task<bool> KeepsFilesAsync(int torrentDownloadId, IEnumerable<string> files, CancellationToken ct)
    {
        await using (var db = await dbFactory.CreateDbContextAsync(ct))
        {
            if (await db.TorrentDownloads.AsNoTracking().FirstOrDefaultAsync(d => d.Id == torrentDownloadId, ct) is not { } download || !SeedGoals.HasGoal(download)) return false;
        }

        var merged = (await GetRecordedMergesAsync(torrentDownloadId, ct)).Select(m => m.OutputPath).ToHashSet(StringComparer.Ordinal);
        foreach (var file in files)
        {
            if (!merged.Contains(await pathMappingService.TranslateFromJavinizerAsync(file, ct))) return true;
        }

        return false;
    }

    /// <summary>Copying a pack also copies its merged videos, whose originals nobody needs in the download's folder. Removes
    /// those that are in the library.</summary>
    private async Task RemoveCopiedMergesAsync(int torrentDownloadId, CancellationToken ct)
    {
        foreach (var merge in (await GetRecordedMergesAsync(torrentDownloadId, ct)).Where(m => new FileInfo(m.OutputPath) is { Exists: true } file && file.Length == m.MergedSize))
        {
            try
            {
                if (await IsInLibraryAsync(torrentDownloadId, merge, ct)) File.Delete(merge.OutputPath);
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                // The movie is sorted; this only leaves a file behind.
                logger.LogWarning(ex, "Could not remove {File} after copying it into the library", Path.GetFileName(merge.OutputPath));
            }
        }
    }

    private async Task<bool> IsInLibraryAsync(int torrentDownloadId, TorrentMerge merge, CancellationToken ct)
    {
        List<string> codes;
        await using (var db = await dbFactory.CreateDbContextAsync(ct))
        {
            codes = await db.TorrentDownloadMovies.Where(m => m.TorrentDownloadId == torrentDownloadId && m.SortedAt != null && m.MovieCode != "").Select(m => m.MovieCode).ToListAsync(ct);
        }

        var folderFiles = Directory.EnumerateFiles(Path.GetDirectoryName(merge.OutputPath)!).Select(path => Path.GetFileName(path)).ToList();
        foreach (var code in codes)
        {
            var lookup = await localLibraryClient.TryGetMetadataAsync(code, ct, includeMediaInfo: false);
            if (lookup is not { Found: true, FolderPath: { } folder, Metadata: { } metadata }) continue;
            // The merged video itself, when the download's folder is the movie's, by whatever path.
            if (TorrentLibraryOverlap.CanBeMovieFolder(folderFiles, TorrentLibraryOverlap.ListMovieFiles(folder))) continue;
            if (metadata.VideoFiles.Any(v => v.FileSizeBytes == merge.MergedSize && !LibraryFile.IsSymbolicLink(Path.Combine(folder, v.FileName)))) return true;
        }

        return false;
    }

    public async Task DeleteSeededTorrentsAsync(CancellationToken ct = default)
    {
        List<TorrentDownload> waiting;
        await using (var db = await dbFactory.CreateDbContextAsync(ct))
        {
            waiting = await db.TorrentDownloads.AsNoTracking().Where(d => d.DeleteWhenSeeded && d.SortedAt != null && d.RemovedFromClientAt == null).ToListAsync(ct);
        }

        var seeded = waiting.Where(SeedGoals.IsReached).ToList();
        syncMemory.KeepPostponedDeletions(seeded.Select(d => d.Id).ToHashSet());
        var sharedFiles = CreateSharedFilesCheck();
        foreach (var download in seeded)
        {
            if (syncMemory.GetPostponedDeletion(download.Id)?.NextAttempt > timeProvider.GetUtcNow().UtcDateTime) continue;
            if (!await IsStillToBeDeletedAsync(download.Id, ct)) continue;

            TorrentCleanupResult result;
            try
            {
                result = await CleanupSourceAsync(download.Id, acknowledgedWarning: null, sharedFiles, ct);
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                logger.LogWarning(ex, "Deleting torrent download {TorrentDownloadId} after seeding failed", download.Id);
                result = TorrentCleanupResult.NotNow(TorrentCleanupResult.UnexpectedErrorMessage);
            }

            if (result.Success) continue;

            var reason = result.ErrorMessage ?? "The download couldn't be deleted.";
            if (result.CanRetry)
            {
                if (syncMemory.PostponeDeletion(download.Id, reason, timeProvider.GetUtcNow().UtcDateTime)) changeNotifier.NotifyChanged();
                continue;
            }

            // It isn't safe, which waiting doesn't change: left to the user.
            await using var db = await dbFactory.CreateDbContextAsync(ct);
            await db.TorrentDownloads.Where(d => d.Id == download.Id).ExecuteUpdateAsync(s => s.SetProperty(d => d.DeleteWhenSeeded, false), ct);
            await db.QueuedSorts.Where(s => s.TorrentDownloadId == download.Id && s.Stage == SortStage.Sorted).ExecuteUpdateAsync(s => s
                .SetProperty(q => q.KeptReason, reason)
                .SetProperty(q => q.FinishedAt, timeProvider.GetUtcNow().UtcDateTime), ct);
            changeNotifier.NotifyChanged();
        }
    }

    /// <summary>Asked right before each delete: checking the downloads before it can take minutes, in which the user may have
    /// changed their mind.</summary>
    private async Task<bool> IsStillToBeDeletedAsync(int torrentDownloadId, CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var download = await db.TorrentDownloads.AsNoTracking().FirstOrDefaultAsync(d => d.Id == torrentDownloadId, ct);
        return download is { DeleteWhenSeeded: true, SortedAt: not null, RemovedFromClientAt: null } && SeedGoals.IsReached(download);
    }

    /// <summary>The files of the movies the sort queue has for the download. Empty means all of its job's, unless
    /// movies are recorded as sorted already.</summary>
    private async Task<IReadOnlySet<string>> GetWaitingFilesAsync(int torrentDownloadId, CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var files = await WaitingMovies(db, torrentDownloadId).AsNoTracking().Select(m => m.Files).ToListAsync(ct);
        return files.SelectMany(f => f).ToHashSet(StringComparer.Ordinal);
    }

    private static IQueryable<TorrentDownloadMovie> WaitingMovies(AppDbContext db, int torrentDownloadId) =>
        db.TorrentDownloadMovies.Where(m => m.TorrentDownloadId == torrentDownloadId && !m.LeftOut && m.SortedAt == null).OrderBy(m => m.Id);

    private const string ChangedMeanwhileMessage = "A movie of this sort was left out or changed in javinizer-go after you added it to the queue, so nothing was moved. Check the result and sort it again.";

    private const string MovedBackMessage = "Files of this sorting job were moved back in javinizer-go or never moved, so the download isn't marked as sorted.";

    private const string NotRecordedMessage = "javinizer-go finished this sorting job but has no record of moving any file, so Javbuddy can't tell whether the files are in your library and doesn't mark the download as sorted. Trying again won't help. Look in your library folder: if the movie is there, rescan it on its page and remove this download from the queue.";

    /// <summary>Saves the poster settings organizing needs, then starts it.</summary>
    private async Task<OperationResult> StartOrganizeAsync(int torrentDownloadId, string jobId, BatchJobResponseDto job, string destination, IReadOnlySet<string> files, CancellationToken ct)
    {
        bool IsChosen(BatchFileResultDto result) => files.Count == 0 || (result.FilePath is { } path && files.Contains(path));

        var inJob = (job.Results?.Values ?? Enumerable.Empty<BatchFileResultDto>()).Where(r => !job.IsExcluded(r)).Select(r => r.FilePath).ToHashSet();
        if (files.Any(f => !inJob.Contains(f))) return new OperationResult(false, ChangedMeanwhileMessage);

        // javinizer-go saves an edit for every part of a movie at once, so each movie is edited once.
        // Grouped by the scraped id: movie_id is the file name's, which a fixed match doesn't change.
        var movies = (job.Results?.Values ?? Enumerable.Empty<BatchFileResultDto>())
            .Where(IsChosen)
            .GroupBy(r => new[] { r.Movie?.Id, r.MovieId }.FirstOrDefault(id => !string.IsNullOrWhiteSpace(id)) ?? r.ResultId, StringComparer.OrdinalIgnoreCase);
        foreach (var movieParts in movies)
        {
            var parts = movieParts
                .Where(r => !string.IsNullOrWhiteSpace(r.Movie?.PosterUrl)
                    && job.Excluded?.GetValueOrDefault(r.ResultId) != true
                    && (r.FilePath is null || job.Excluded?.GetValueOrDefault(r.FilePath) != true))
                .ToList();

            // A manual crop (javinizer-go poster-crop) stores PosterCropBounds and clears the
            // auto-crop flag on purpose; forcing the flag back on would re-crop over it.
            if (parts.Any(r => r.Movie!.PosterCropBounds is not null))
            {
                continue;
            }

            if (parts.All(r => r.Movie!.ShouldCropPoster == !TorrentSortEditingHelper.HasCustomPoster(r.Movie)))
            {
                continue;
            }

            // Save the part with the most edits: a source override changes one part only, and would be lost
            // if another part's metadata were saved over it. When a part's movie_id is the scraped id,
            // javinizer-go only accepts the save through such a part.
            bool IsNamedAfterMovie(BatchFileResultDto r) => string.Equals(r.MovieId, movieParts.Key, StringComparison.OrdinalIgnoreCase);
            var source = parts.OrderByDescending(IsNamedAfterMovie).ThenByDescending(r => r.Revision).First();
            var target = IsNamedAfterMovie(source) ? source : movieParts.FirstOrDefault(IsNamedAfterMovie) ?? source;
            var movie = source.Movie!;
            movie.ShouldCropPoster = !TorrentSortEditingHelper.HasCustomPoster(movie);
            // javinizer-go (1.6.4+) rejects a PATCH it reads as a cast change with 409 unless it
            // carries both the echoed cast_version and the result revisions fetched above.
            var update = await javinizerClient.UpdateResultAsync(jobId, target.ResultId, movie, ct,
                TorrentSortEditingHelper.MovieRevisions(job, target));
            if (!update.Success)
            {
                return new OperationResult(false, update.ErrorMessage ?? "Could not save poster settings before organizing.");
            }
        }

        // After the edits above, since saving a movie matches its cast again.
        var chosen = (job.Results?.Values ?? Enumerable.Empty<BatchFileResultDto>()).Where(IsChosen).Select(r => r.Movie?.Code).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var conflicts = (await actorConflicts.SettleAsync(job, ct)).Where(c => files.Count == 0 || chosen.Contains(c.ContentId)).ToList();
        if (conflicts.Count > 0)
        {
            return new OperationResult(false, $"It isn't clear who {string.Join(", ", conflicts.Select(c => $"\"{c.ScrapedName}\" in {c.MovieId}").Distinct())} is. Open the download's sort page and decide there.");
        }

        var (retryPaths, error) = await GetFilesToNameAsync(jobId, job, IsChosen, ct);
        if (error is not null) return new OperationResult(false, error);
        // javinizer-go takes an empty list for all of the job's files, also those of movies the user hasn't decided on.
        if (retryPaths is []) return new OperationResult(false, ChangedMeanwhileMessage);

        var request = NewOrganizeRequest(destination);
        request.RetryFilePaths = retryPaths;
        request.CopyOnly = await KeepsFilesAsync(torrentDownloadId, retryPaths ?? [.. (job.Results?.Values ?? Enumerable.Empty<BatchFileResultDto>()).Where(r => !job.IsExcluded(r)).Select(r => r.FilePath).OfType<string>()], ct);
        return await javinizerClient.OrganizeAsync(jobId, request, ct);
    }

    /// <summary>The files the request has to name: when only some of the job's movies are sorted, and on another attempt after
    /// one that failed; otherwise null, for all. It lists every chosen file that isn't organized yet, not only the failed ones:
    /// javinizer-go calls the job organized once the listed files are, and Javbuddy then offers to delete the torrent's
    /// files.</summary>
    private async Task<(List<string>? Paths, string? Error)> GetFilesToNameAsync(string jobId, BatchJobResponseDto job, Func<BatchFileResultDto, bool> isChosen, CancellationToken ct)
    {
        var all = (job.Results?.Values ?? Enumerable.Empty<BatchFileResultDto>())
            .Where(r => r.Movie is not null && !string.IsNullOrEmpty(r.FilePath) && !job.IsExcluded(r))
            .ToList();
        var files = all.Where(isChosen).ToList();
        if (files.All(r => r.Status != JavinizerJobStatus.Failed)) return (files.Count == all.Count ? null : [.. files.Select(r => r.FilePath!)], null);

        var operations = await javinizerClient.GetJobOperationsAsync(jobId, ct);
        if (!operations.Success || operations.Data is null)
        {
            return (null, operations.ErrorMessage ?? "Could not check in javinizer-go which files are already organized.");
        }

        var organized = OrganizedFiles(operations.Data);
        return (files.Where(r => r.Status == JavinizerJobStatus.Failed || !organized.Contains(r.FilePath!)).Select(r => r.FilePath!).ToList(), null);
    }

    private static HashSet<string> OrganizedFiles(JobOperationsResponseDto? operations) => (operations?.Operations ?? [])
        .GroupBy(o => o.OriginalPath, StringComparer.Ordinal)
        .Where(file => file.MaxBy(o => o.Id)!.RevertStatus is JavinizerRevertStatus.Applied or JavinizerRevertStatus.NoOp)
        .Select(file => file.Key)
        .ToHashSet(StringComparer.Ordinal);

    private async Task<OperationResult> WaitUntilOrganizedAsync(int torrentDownloadId, string jobId, IReadOnlySet<string> files, CancellationToken ct)
    {
        var failedChecks = 0;
        using var timeout = new CancellationTokenSource(OrganizePollTimeout, timeProvider);
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct, timeout.Token);

        try
        {
            using var timer = new PeriodicTimer(OrganizePollInterval, timeProvider);
            while (await timer.WaitForNextTickAsync(cts.Token))
            {
                var job = await javinizerClient.GetBatchJobAsync(jobId, includeData: false, cts.Token);
                var organized = job.Data?.Status == JavinizerJobStatus.Organized ? await IsStillOrganizedAsync(jobId, job.Data, files, cts.Token) : null;
                if (!job.Success || job.Data is null || (job.Data.Status == JavinizerJobStatus.Organized && organized is null))
                {
                    if (job.NotFound)
                    {
                        return new OperationResult(false, "javinizer-go no longer has this sorting job. Check whether the files were moved before you sort the download again.");
                    }

                    if (++failedChecks < MaxFailedOrganizeChecks) continue;
                    return new OperationResult(false, $"{job.ErrorMessage ?? "Lost contact with javinizer-go while organizing."} javinizer-go may still be moving the files; Javbuddy marks the download as sorted once it sees that they were organized.");
                }

                failedChecks = 0;
                if (organized is OrganizedState.MovedBack or OrganizedState.NotRecorded)
                {
                    return new OperationResult(false, organized == OrganizedState.MovedBack ? MovedBackMessage : NotRecordedMessage);
                }

                if (organized == OrganizedState.Organized)
                {
                    await MarkSortedAsync(torrentDownloadId, jobId, ct, wholeJob: files.Count == 0);
                    return new OperationResult(true, null);
                }

                if (job.Data.Status == JavinizerJobStatus.Failed)
                {
                    return new OperationResult(false, job.Data.PersistError ?? "javinizer-go reported the organize job failed.");
                }

                if (job.Data.Status == JavinizerJobStatus.Cancelled)
                {
                    return new OperationResult(false, "javinizer-go cancelled the organize job.");
                }

                // javinizer-go flips the job to running before the organize call returns, and an
                // apply phase with any per-file failure ends back in completed rather than failed —
                // so completed here means the organize finished without success.
                if (job.Data.Status == JavinizerJobStatus.Completed)
                {
                    // Also when a movie that isn't sorted now failed in an earlier attempt.
                    if (files.Count > 0 && OrganizedFiles((await javinizerClient.GetJobOperationsAsync(jobId, cts.Token)).Data).IsSupersetOf(files))
                    {
                        await MarkSortedAsync(torrentDownloadId, jobId, ct);
                        return new OperationResult(true, null);
                    }

                    return new OperationResult(false, await DescribeOrganizeFailureAsync(jobId, cts.Token));
                }
            }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return new OperationResult(false, "Timed out waiting for javinizer-go to finish organizing.");
        }

        return new OperationResult(false, "Timed out waiting for javinizer-go to finish organizing.");
    }

    /// <summary>Collects the per-file errors javinizer-go wrote back for an organize that ended
    /// without reaching organized, for the sort's error.</summary>
    private async Task<string> DescribeOrganizeFailureAsync(string jobId, CancellationToken ct)
    {
        const string fallback = "javinizer-go could not organize one or more files.";
        var job = await javinizerClient.GetBatchJobAsync(jobId, includeData: true, ct);
        if (!job.Success || job.Data is null)
        {
            return fallback;
        }

        var errors = (job.Data.Results?.Values ?? Enumerable.Empty<BatchFileResultDto>())
            .Where(r => r.Status == JavinizerJobStatus.Failed && r.Movie is not null && !string.IsNullOrWhiteSpace(r.Error)
                && job.Data.Excluded?.GetValueOrDefault(r.ResultId) != true
                && (r.FilePath is null || job.Data.Excluded?.GetValueOrDefault(r.FilePath) != true))
            .Select(r => (r.FilePath, Error: r.ErrorCode == JavinizerFileErrorCode.ActorConflict ? "javinizer-go isn't sure who is in this movie. Open the download's sort page and decide there." : r.Error!))
            .Select(r => r.FilePath is null ? r.Error : $"{Path.GetFileName(r.FilePath)}: {r.Error}")
            .Distinct()
            .ToList();

        return errors.Count == 0 ? fallback : $"{fallback} {string.Join("; ", errors)}";
    }

    public Task<OperationResult> RescrapeAsync(int torrentDownloadId, string resultId, string manualSearchInput, CancellationToken ct = default) =>
        WithJobAsync(torrentDownloadId, jobId => javinizerClient.RescrapeAsync(jobId, resultId,
            new BatchRescrapeRequestDto { ManualSearchInput = manualSearchInput, Force = true }, ct), ct);

    public Task<OperationResult> ExcludeResultAsync(int torrentDownloadId, string resultId, CancellationToken ct = default) =>
        WithJobAsync(torrentDownloadId, jobId => javinizerClient.ExcludeResultAsync(jobId, resultId, ct), ct);

    public Task<OperationResult> UpdateResultAsync(int torrentDownloadId, string resultId, MovieViewDto movie, CancellationToken ct = default, IReadOnlyDictionary<string, ulong>? expectedResultRevisions = null) =>
        WithJobAsync(torrentDownloadId, jobId => javinizerClient.UpdateResultAsync(jobId, resultId, movie, ct, expectedResultRevisions), ct);

    public Task<OperationResult> SetPosterFromUrlAsync(int torrentDownloadId, string resultId, string url, CancellationToken ct = default) =>
        WithJobAsync(torrentDownloadId, jobId => javinizerClient.SetPosterFromUrlAsync(jobId, resultId, url, ct), ct);

    public Task<OperationResult> RescrapeWithScrapersAsync(int torrentDownloadId, string resultId, string manualSearchInput, IReadOnlyList<string> scrapers, CancellationToken ct = default) =>
        WithJobAsync(torrentDownloadId, jobId => javinizerClient.RescrapeAsync(jobId, resultId,
            new BatchRescrapeRequestDto { ManualSearchInput = manualSearchInput, Force = true, SelectedScrapers = scrapers.ToList() }, ct), ct);

    public async Task<JavinizerSourcesResult> GetResultSourcesAsync(int torrentDownloadId, string resultId, CancellationToken ct = default)
    {
        var jobId = await GetJobIdAsync(torrentDownloadId, ct);
        if (jobId is null)
        {
            return new JavinizerSourcesResult(false, null, NoActiveJobMessage);
        }

        return await javinizerClient.GetResultSourcesAsync(jobId, resultId, ct);
    }

    public async Task<JavinizerFieldOverrideResult> OverrideFieldAsync(int torrentDownloadId, string resultId, string field, string source, CancellationToken ct = default)
    {
        var jobId = await GetJobIdAsync(torrentDownloadId, ct);
        if (jobId is null)
        {
            return new JavinizerFieldOverrideResult(false, null, NoActiveJobMessage);
        }

        return await javinizerClient.OverrideFieldAsync(jobId, resultId, field, source, ct);
    }

    public Task<JavinizerScrapersResult> GetScrapersAsync(CancellationToken ct = default) =>
        javinizerClient.GetScrapersAsync(ct);

    public async Task<IReadOnlyList<SortActorConflict>> SettleActorConflictsAsync(int torrentDownloadId, CancellationToken ct = default)
    {
        if (await GetJobIdAsync(torrentDownloadId, ct) is not { } jobId) return [];
        var job = await javinizerClient.GetBatchJobAsync(jobId, includeData: true, ct);
        return job.Data is null ? [] : await actorConflicts.SettleAsync(job.Data, ct);
    }

    public Task<OperationResult> ResolveActorConflictAsync(long conflictId, string resolution, int? targetActressId = null, CancellationToken ct = default) =>
        javinizerClient.ResolveActressConflictAsync(conflictId, resolution, targetActressId, ct);

    public async Task<JavinizerActressSearchResult> SearchActressesAsync(string query, CancellationToken ct = default)
    {
        var result = await javinizerClient.SearchActressesAsync(query, ct);
        return result with { Actresses = result.Actresses?.Where(a => a is { Verified: true, Id: > 0 }).ToList() };
    }

    public async Task<(PosterCropSource? Source, string? Error)> GetPosterCropSourceAsync(int torrentDownloadId, string movieId, CancellationToken ct = default)
    {
        var jobId = await GetJobIdAsync(torrentDownloadId, ct);
        if (jobId is null)
        {
            return (null, NoActiveJobMessage);
        }

        var fetched = await javinizerClient.GetTempPosterAsync(jobId, movieId, fullSize: true, ct);
        var isFullSize = true;
        if (fetched.NotFound)
        {
            // A legacy envelope has no -full.jpg: crop the cropped poster instead, as javinizer-go's
            // own review UI and crop endpoint both fall back to (poster-crop-controller.ts).
            fetched = await javinizerClient.GetTempPosterAsync(jobId, movieId, fullSize: false, ct);
            isFullSize = false;
        }

        if (!fetched.Success || fetched.Bytes is null)
        {
            return (null, fetched.ErrorMessage ?? "Could not load the poster.");
        }

        using var codec = SKCodec.Create(new MemoryStream(fetched.Bytes));
        if (codec is null)
        {
            return (null, "javinizer-go returned an image Javbuddy can't read.");
        }

        return (new PosterCropSource(fetched.Bytes, fetched.ContentType ?? "image/jpeg", codec.Info.Width, codec.Info.Height, isFullSize), null);
    }

    /// <summary>Pixel bounds on the same bytes the user cropped (javinizer-go measures
    /// <c>{movieId}-full.jpg</c>, or <c>{movieId}.jpg</c> when there is none), clamped inside the image.</summary>
    public async Task<JavinizerPosterCropResult> CropPosterAsync(int torrentDownloadId, string resultId, NormalizedCropRect rect, int sourceWidth, int sourceHeight, CancellationToken ct = default)
    {
        var jobId = await GetJobIdAsync(torrentDownloadId, ct);
        if (jobId is null)
        {
            return new JavinizerPosterCropResult(false, null, NoActiveJobMessage);
        }

        var x = Math.Clamp((int)Math.Round(rect.X * sourceWidth), 0, sourceWidth - 1);
        var y = Math.Clamp((int)Math.Round(rect.Y * sourceHeight), 0, sourceHeight - 1);
        var request = new PosterCropRequestDto
        {
            X = x,
            Y = y,
            Width = Math.Max(1, Math.Min((int)Math.Round(rect.Width * sourceWidth), sourceWidth - x)),
            Height = Math.Max(1, Math.Min((int)Math.Round(rect.Height * sourceHeight), sourceHeight - y))
        };
        return await javinizerClient.CropPosterAsync(jobId, resultId, request, ct);
    }

    public async Task<string?> GetJavinizerBaseUrlAsync(CancellationToken ct = default)
    {
        return await javinizerClient.GetExternalUrlAsync(ct);
    }

    public async Task<TorrentCleanupPreviewResult> PreviewCleanupAsync(int torrentDownloadId, CancellationToken ct = default)
    {
        // The safety check already asked qBittorrent for the torrent's file list, which is exactly what the delete
        // removes and needs no path mapping: the files may sit where Javbuddy can't see them (a torrent taken over
        // from another category).
        var (allowed, files, savePath, warning) = await EvaluateCleanupAsync(torrentDownloadId, CreateSharedFilesCheck(), ct);
        if (!allowed.Success || files is null)
        {
            return new TorrentCleanupPreviewResult(false, savePath, null, allowed.ErrorMessage);
        }

        var entries = files
            .Select(f => f.Name)
            .Where(name => !string.IsNullOrWhiteSpace(name))
            .Select(name => name!)
            .OrderBy(name => name, StringComparer.OrdinalIgnoreCase)
            .ToList();
        return new TorrentCleanupPreviewResult(true, savePath, entries, null, warning);
    }

    public Task<TorrentCleanupResult> CleanupSourceAsync(int torrentDownloadId, TorrentCleanupWarning? acknowledgedWarning = null, CancellationToken ct = default) =>
        CleanupSourceAsync(torrentDownloadId, acknowledgedWarning, CreateSharedFilesCheck(), ct);

    private TorrentSharedFiles CreateSharedFilesCheck() => new(qBittorrentClient, pathMappingService, syncMemory);

    private async Task<TorrentCleanupResult> CleanupSourceAsync(int torrentDownloadId, TorrentCleanupWarning? acknowledgedWarning, TorrentSharedFiles sharedFiles, CancellationToken ct)
    {
        // Refused before qBittorrent deletes the files when that couldn't be recorded.
        using var access = maintenanceGate.EnterSharedOrThrow();
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var row = await db.TorrentDownloads.FindAsync(new object[] { torrentDownloadId }, ct);
        if (row is null)
        {
            return new TorrentCleanupResult(false, "Torrent not found.");
        }

        if (string.IsNullOrWhiteSpace(row.Hash))
        {
            return new TorrentCleanupResult(false, "qBittorrent doesn't know this torrent's hash.");
        }

        var (allowed, _, _, warning) = await EvaluateCleanupAsync(torrentDownloadId, sharedFiles, ct);
        if (!allowed.Success)
        {
            return allowed;
        }

        if (warning is not null && !warning.NamesSameFilesAs(acknowledgedWarning))
        {
            return new TorrentCleanupResult(
                false,
                acknowledgedWarning is null
                    ? "Nothing was deleted: some of the torrent's files may be the only copy, so deleting them has to be confirmed first."
                    : "Nothing was deleted: the files changed since you confirmed. Check the list again.",
                NeedsAcknowledgement: true);
        }

        var deleted = (await qBittorrentClient.DeleteTorrentAsync(row.Hash, deleteFiles: true, ct)).Success;
        if (!deleted)
        {
            return TorrentCleanupResult.NotNow("qBittorrent failed to delete the torrent.");
        }

        row.RemovedFromClientAt = timeProvider.GetUtcNow().UtcDateTime;
        row.Status = TorrentDownloadStatus.Removed;
        await db.SaveChangesAsync(ct);
        changeNotifier.NotifyChanged();
        return new TorrentCleanupResult(true, null);
    }

    public async Task<OperationResult> CheckCleanupAllowedAsync(int torrentDownloadId, CancellationToken ct = default) =>
        (await EvaluateCleanupAsync(torrentDownloadId, CreateSharedFilesCheck(), ct)).Result;

    /// <summary><see cref="CheckCleanupAllowedAsync"/>, plus the qBittorrent file list it compared (when it got that
    /// far), the torrent's save path and what the user has to acknowledge before deleting.</summary>
    private async Task<(TorrentCleanupResult Result, List<QBittorrentFileDto>? Files, string? SavePath, TorrentCleanupWarning? Warning)> EvaluateCleanupAsync(int torrentDownloadId, TorrentSharedFiles sharedFiles, CancellationToken ct)
    {
        List<string> codes;
        List<string> leftOut;
        string? hash;
        string? savePath;
        await using (var db = await dbFactory.CreateDbContextAsync(ct))
        {
            var row = await db.TorrentDownloads.FindAsync(new object[] { torrentDownloadId }, ct);
            if (row is null) return (new TorrentCleanupResult(false, "Torrent not found."), null, null, null);
            savePath = row.SavePath;
            if (row.SortedAt is null)
            {
                return (new TorrentCleanupResult(false, "This torrent hasn't been organized into your library yet, so its files are still the only copy."), null, savePath, null);
            }

            hash = row.Hash;
            var movie = await db.Movies.FindAsync(new object[] { row.MovieId }, ct);
            var movies = await db.TorrentDownloadMovies.AsNoTracking().Where(m => m.TorrentDownloadId == torrentDownloadId)
                .Select(m => new { m.LeftOut, m.Files, Code = m.Movie != null ? m.Movie.Code : m.MovieCode })
                .ToListAsync(ct);
            codes = [.. movies.Where(m => !m.LeftOut && m.Code.Length > 0).Select(m => m.Code).Distinct()];
            if (codes.Count == 0 && (movie?.Code ?? row.MovieCode) is { } grabbed && !string.IsNullOrWhiteSpace(grabbed)) codes.Add(grabbed);
            leftOut = [.. movies.Where(m => m.LeftOut).SelectMany(m => m.Files)];
        }

        if (string.IsNullOrWhiteSpace(hash))
        {
            return (new TorrentCleanupResult(false, "qBittorrent doesn't know this torrent's hash."), null, savePath, null);
        }

        if (codes.Count == 0)
        {
            return (new TorrentCleanupResult(false, "Couldn't determine the movie's code to look for it in your library."), null, savePath, null);
        }

        List<string> movieFolders = [];
        List<TorrentCleanupFile> libraryVideos = [];
        foreach (var code in codes)
        {
            var (lookup, unreadable) = await FindLibraryVideosAsync(code, ct);
            if (unreadable is not null) return (TorrentCleanupResult.NotNow(unreadable), null, savePath, null);
            if (!lookup.Found || lookup.FolderPath is null || lookup.Metadata is null || lookup.Metadata.VideoFiles.Count == 0)
            {
                return (new TorrentCleanupResult(false, $"No video file for {code} was found in your library folder, so the torrent's files may be the only copy. Check that javinizer-go moved the video (operation mode \"organize\", not a link or in-place mode)."), null, savePath, null);
            }

            var videos = lookup.Metadata.VideoFiles
                .Select(v => new TorrentCleanupFile(v.FileName, v.FileSizeBytes, LibraryFile.IsSymbolicLink(Path.Combine(lookup.FolderPath, v.FileName)), v.LastWriteUtc))
                .OrderBy(v => v.Name, StringComparer.Ordinal)
                .ToList();
            // A link may lead to the very files the delete removes.
            if (!videos.Any(IsStored))
            {
                return (new TorrentCleanupResult(false, $"Your library folder for {code} has no regular video file, only links or empty or unreadable files, so the torrent's files may be the only copy."), null, savePath, null);
            }

            movieFolders.Add(lookup.FolderPath);
            libraryVideos.AddRange(videos);
        }

        static bool IsStored(TorrentCleanupFile video) => !video.IsLink && video.Size > 0;
        var storedVideos = libraryVideos.Where(IsStored).ToList();

        var torrentFiles = await qBittorrentClient.GetTorrentFilesAsync(hash, ct);
        if (!torrentFiles.Success)
        {
            return (TorrentCleanupResult.NotNow(torrentFiles.ErrorMessage ?? "qBittorrent couldn't list the torrent's files."), null, savePath, null);
        }

        var fileNames = torrentFiles.Files.Select(f => f.Name).OfType<string>().Where(name => !string.IsNullOrWhiteSpace(name)).ToList();
        if (fileNames.Count == 0)
        {
            return (TorrentCleanupResult.NotNow("qBittorrent lists no files for this torrent."), null, savePath, null);
        }

        // Asked now rather than read from the row: the torrent may have been moved in qBittorrent since the last sync.
        var torrents = await qBittorrentClient.GetTorrentsByHashAsync([hash], ct);
        var torrent = torrents.Torrents.FirstOrDefault(t => string.Equals(t.Hash, hash, StringComparison.OrdinalIgnoreCase));
        if (!torrents.Success || string.IsNullOrWhiteSpace(torrent?.SavePath))
        {
            return (TorrentCleanupResult.NotNow(torrents.ErrorMessage ?? "qBittorrent didn't say where this torrent's files are, so Javbuddy can't check that they aren't your library's own."), null, savePath, null);
        }

        savePath = torrent.SavePath;
        var torrentFolders = TorrentLibraryOverlap.Folders(savePath, torrent.ContentPath, fileNames);
        List<FolderListing> listings = [];
        foreach (var folder in movieFolders)
        {
            (var problem, listings) = await FindLibraryOverlapAsync(torrentFolders, folder, ct);
            if (problem is not null) return (problem, null, savePath, null);
        }

        if (await sharedFiles.FindProblemAsync(torrent, torrentFiles.Files, ct) is { } shared)
        {
            return (shared, null, savePath, null);
        }

        // A video in the library isn't enough: it may be an older copy (javinizer-go then skips the new one as a duplicate
        // and leaves it in the torrent folder).
        var unmatched = TorrentCleanupSafety.FindFilesMissingFromLibrary(torrentFiles.Files, storedVideos.Select(v => v.Size))
            .Where(f => !TorrentCleanupSafety.IsAmong(f.Name, leftOut)).ToList();
        if (unmatched.Count == 0) return (new TorrentCleanupResult(true, null), torrentFiles.Files, savePath, null);

        var recorded = await GetRecordedMergesAsync(torrentDownloadId, ct);
        var leftover = FindLeftoverMerge(listings, savePath, fileNames, storedVideos, recorded);
        if (leftover is null && TorrentCleanupSafety.AreAllMerged(unmatched, recorded, storedVideos))
        {
            return (new TorrentCleanupResult(true, null), torrentFiles.Files, savePath, null);
        }

        var merge = TorrentCleanupSafety.FindMergedVideo(torrentFiles.Files, unmatched, storedVideos);
        var warning = new TorrentCleanupWarning(string.Join(", ", codes), merge?.Parts ?? unmatched, string.Join(", ", movieFolders), libraryVideos, merge?.MergedVideo, leftover);
        return (new TorrentCleanupResult(true, null), torrentFiles.Files, savePath, warning);
    }

    /// <summary>The movie's library folder and its videos. When there are none, <c>Unreadable</c> says so if they may only be
    /// out of reach, e.g. on a share that is offline.</summary>
    private async Task<(LocalLookupResult Lookup, string? Unreadable)> FindLibraryVideosAsync(string code, CancellationToken ct)
    {
        var lookup = await localLibraryClient.TryGetMetadataAsync(code, ct, includeMediaInfo: false);
        if (lookup is { Found: true, Metadata.VideoFiles.Count: > 0 }) return (lookup, null);

        MovieLocation? location;
        await using (var db = await dbFactory.CreateDbContextAsync(ct))
        {
            location = await db.Movies.Where(m => m.Code == code).Select(m => new MovieLocation(m.Code, m.LocalRootPath, m.LocalGroupFolder)).FirstOrDefaultAsync(ct);
        }

        var unreachable = await folderResolver.GetUnreachableFoldersAsync([location ?? new MovieLocation(code, null, null)], ct);
        if (new UnreachableFolders(unreachable).MayHide(location?.Root, location?.GroupFolder))
        {
            return (lookup, $"Javbuddy can't look for {code} in your library: {string.Join(", ", unreachable)} can't be reached ({UnreachableFolders.Reason}).");
        }

        // The folder list can be older than the mount of a share that has just come back.
        folderResolver.ForgetFolderIndexes();
        lookup = await localLibraryClient.TryGetMetadataAsync(code, ct, includeMediaInfo: false);
        return (lookup, lookup.FolderUnreadable ? UnreadableFolderMessage(await folderResolver.ResolveMovieFolderPathAsync(code, ct) ?? code) : null);
    }

    private static string UnreadableFolderMessage(string folder) =>
        $"Javbuddy can't read the movie's library folder ({folder}), so it can't check that the torrent's files aren't the library's own. Check the folder's permissions.";

    private async Task<List<TorrentMerge>> GetRecordedMergesAsync(int torrentDownloadId, CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        return await db.TorrentMerges.AsNoTracking().Include(m => m.Parts).AsSingleQuery()
            .Where(m => m.TorrentDownloadId == torrentDownloadId && m.MergedAt != null)
            .ToListAsync(ct);
    }

    /// <summary>A video that a merge wrote into one of the torrent's folders (named after the folder or the movie) and that has no
    /// library video of its size, or null. This only informs: the library's file may have been changed since it was sorted, or
    /// Javbuddy may not see the torrent's folder, and qBittorrent doesn't delete a file that isn't the torrent's.</summary>
    private static TorrentCleanupFile? FindLeftoverMerge(List<FolderListing> listings, string savePath, List<string> torrentFileNames, List<TorrentCleanupFile> storedVideos, List<TorrentMerge> recorded)
    {
        var own = torrentFileNames.Select(name => $"{savePath.TrimEnd('/', '\\')}/{name}").ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var listing in listings)
        {
            // The merge names the file after the folder as Javbuddy sees it, which a path mapping may call something else.
            string[] mergedNames = [$"{FolderName(listing.Folder)}.mp4", $"{FolderName(listing.AppFolder)}.mp4", .. recorded.Select(m => FolderName(m.OutputPath))];
            foreach (var name in listing.FileNames.Where(f => mergedNames.Contains(f, StringComparer.OrdinalIgnoreCase)))
            {
                var path = $"{listing.Folder.TrimEnd('/', '\\')}/{name}";
                if (own.Contains(path)) continue;
                var file = DescribeFile(path, Path.Combine(listing.AppFolder, name));
                // Sorting by copy or hard link leaves the merged file here as well.
                if (file.Size == 0 || storedVideos.All(v => v.Size != file.Size)) return file;
            }
        }

        return null;
    }

    private static string FolderName(string path) => path.TrimEnd('/', '\\').Split('/', '\\')[^1];

    /// <summary>The file under the given name, with the size and time Javbuddy reads at <paramref name="appPath"/>, or size 0
    /// when it can't.</summary>
    private static TorrentCleanupFile DescribeFile(string name, string appPath)
    {
        try
        {
            var file = new FileInfo(appPath);
            if (file.Exists) return new TorrentCleanupFile(name, file.Length, LastWriteUtc: file.LastWriteTimeUtc);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Described without a size.
        }

        return new TorrentCleanupFile(name, 0);
    }

    /// <summary>What qBittorrent finds in one of the torrent's folders, with the folder as qBittorrent and as Javbuddy see it.</summary>
    private sealed record FolderListing(string Folder, string AppFolder, List<string> FileNames);

    /// <summary>Why deleting the files in these folders (as qBittorrent sees them) could delete library files, or null when
    /// it can't. Path mappings are optional, so a path alone doesn't show that a folder isn't the library's; what
    /// qBittorrent finds in it does. Also returns those listings.</summary>
    private async Task<(TorrentCleanupResult? Problem, List<FolderListing> Listings)> FindLibraryOverlapAsync(List<string> torrentFolders, string movieFolder, CancellationToken ct)
    {
        var listings = new List<FolderListing>();
        var appFolders = new List<string>();
        foreach (var folder in torrentFolders) appFolders.Add(await pathMappingService.TranslateToAppPathAsync(folder, ct));
        if (TorrentLibraryOverlap.FindInLibrary(appFolders, await folderResolver.GetRootPathsAsync(ct)) is { } inLibrary)
        {
            return (new TorrentCleanupResult(false, $"The torrent's files are inside your library ({inLibrary}), so deleting them could delete the movie. To stop seeding, remove the torrent in qBittorrent without deleting its files. If qBittorrent uses that path for a different folder, add a path mapping with a Javbuddy prefix in Settings > Connections."), listings);
        }

        try
        {
            var movieFiles = TorrentLibraryOverlap.ListMovieFiles(movieFolder);
            foreach (var (folder, appFolder) in torrentFolders.Zip(appFolders))
            {
                var listing = await qBittorrentClient.GetFolderFilesAsync(folder, ct);
                if (!listing.Success)
                {
                    return (TorrentCleanupResult.NotNow($"Javbuddy can't check that {folder} isn't your library's folder: {listing.ErrorMessage} You can also remove the torrent in qBittorrent."), listings);
                }

                listings.Add(new FolderListing(folder, appFolder, listing.FileNames));
            }

            // Only files that were there all along: one added or removed meanwhile would make the same folder look different.
            movieFiles.IntersectWith(TorrentLibraryOverlap.ListMovieFiles(movieFolder));
            var same = listings.FirstOrDefault(l => TorrentLibraryOverlap.CanBeMovieFolder(l.FileNames, movieFiles))?.Folder;
            return (same is null
                ? null
                : new TorrentCleanupResult(false, $"{same} in qBittorrent has all the files of the movie's library folder, so it is probably that same folder, and deleting the torrent's files would delete the movie. To stop seeding, remove the torrent in qBittorrent without deleting its files."), listings);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return (TorrentCleanupResult.NotNow(UnreadableFolderMessage(movieFolder)), listings);
        }
    }

    /// <summary>Marks the movies the sort queue had for the download as sorted, and the download with them unless movies are
    /// left in the job.</summary>
    /// <param name="wholeJob">Javbuddy had all of the job organized, so no movie is left.</param>
    private async Task MarkSortedAsync(int torrentDownloadId, string jobId, CancellationToken ct, bool wholeJob = false)
    {
        await MarkingSorted.WaitAsync(ct);
        try
        {
            int movieId;
            List<TorrentDownloadMovie> movies;
            bool partSorted;
            await using (var db = await dbFactory.CreateDbContextAsync(ct))
            {
                var row = await db.TorrentDownloads.AsNoTracking()
                    .Where(d => d.Id == torrentDownloadId)
                    .Select(d => new { d.MovieId, d.SortedAt, d.JavinizerBatchJobId, MovieStatus = (MovieStatus?)d.Movie!.Status })
                    .FirstOrDefaultAsync(ct);
                // Another job: another caller did this already and the movies that are left were looked up again.
                if (row is null || row.JavinizerBatchJobId != jobId) return;
                movies = await WaitingMovies(db, torrentDownloadId).AsNoTracking().ToListAsync(ct);
                // Already done by another caller. A sorted download whose movie is still Wanted goes on: Retry after the
                // library couldn't be read.
                if (row.SortedAt is not null && movies.Count == 0 && row.MovieStatus == MovieStatus.Got) return;
                movieId = row.MovieId;
                // Its other movies may still be in this job, after one of these couldn't be read and was taken out of the queue.
                partSorted = row.SortedAt is null && await db.TorrentDownloadMovies.AnyAsync(m => m.TorrentDownloadId == torrentDownloadId && m.SortedAt != null, ct);
            }

            // The movies first: if Javbuddy stops in between, the download isn't marked yet and the qBittorrent sync does both.
            // An error that stays doesn't keep the download from being marked, since its files were moved. A movie of the queue
            // that had one isn't marked itself, so that trying again reads it.
            Exception? failure = null;
            List<TorrentDownloadMovie> read = [];
            async Task TryAsync(Func<Task> update)
            {
                try
                {
                    await update();
                }
                catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
                {
                    failure ??= ex;
                }
            }

            if (movies.Count == 0) await TryAsync(() => UpdateMovieFromLibraryAsync(movieId, ct));
            foreach (var movie in movies)
            {
                await TryAsync(async () =>
                {
                    if (movie.MovieCode.Length > 0)
                    {
                        // One Javbuddy doesn't have reads its metadata from the new folder.
                        folderResolver.ForgetFolderIndexes();
                        var outcome = await movieAdd.AddIfNotTrackedAsync(movie.MovieCode, ct);
                        var sorted = outcome.Existing ?? outcome.Added!.Movie;
                        (movie.MovieId, movie.MovieCode) = (sorted.Id, sorted.Code);
                    }

                    await UpdateMovieFromLibraryAsync(movie.MovieId ?? movieId, ct);
                    read.Add(movie);
                });
            }

            var (rest, codes, destination, organized) = wholeJob && !partSorted ? ([], [], "", []) : await FindRestAsync(jobId, movies, organizedElsewhere: movies.Count == 0 && !partSorted, ct);
            if (movies.Count == 0 && (rest.Count > 0 || partSorted))
            {
                // Organized in javinizer-go. Without them the rest would look like all there is.
                movies = await RecordOrganizedAsync(torrentDownloadId, organized, ct);
                read = movies;
                foreach (var id in movies.Select(m => m.MovieId).OfType<int>().Where(id => id != movieId).Distinct())
                {
                    await TryAsync(() => UpdateMovieFromLibraryAsync(id, ct));
                }

                // The qBittorrent sync tries all of it again.
                if (failure is not null && rest.Count > 0) movies = read = [];
            }

            if (failure is not null && rest.Count > 0)
            {
                // A new job for the rest would leave nobody to try the failed ones again.
                await SaveMoviesAsync(movies, read, ct);
            }
            else
            {
                var started = rest.Count == 0 ? null : await LookUpRestAsync(jobId, rest, codes, destination, ct);
                await SaveSortedAsync(torrentDownloadId, movies, read, started, failed: failure is not null, ct);
            }

            if (failure is not null) ExceptionDispatchInfo.Throw(failure);
        }
        finally
        {
            MarkingSorted.Release();
        }
    }

    /// <summary>The movies javinizer-go organized that the download doesn't have as sorted yet. One Javbuddy doesn't have isn't
    /// added: nobody asked for that here.</summary>
    private async Task<List<TorrentDownloadMovie>> RecordOrganizedAsync(int torrentDownloadId, List<BatchFileResultDto> organized, CancellationToken ct)
    {
        List<TorrentDownloadMovie> known;
        await using (var db = await dbFactory.CreateDbContextAsync(ct))
        {
            known = await db.TorrentDownloadMovies.AsNoTracking().Where(m => m.TorrentDownloadId == torrentDownloadId && m.SortedAt != null).ToListAsync(ct);
        }

        var recorded = known.SelectMany(m => m.Files).ToHashSet(StringComparer.Ordinal);
        var movies = organized.Where(r => !recorded.Contains(r.FilePath!)).GroupBy(r => r.Movie!.Id!, StringComparer.OrdinalIgnoreCase).ToList();
        var matches = await codeMatcher.MatchAsync([.. movies.Select(g => g.Key)], ct);
        return
        [
            .. movies.Zip(matches, (movie, match) => new TorrentDownloadMovie
            {
                TorrentDownloadId = torrentDownloadId,
                MovieId = match.Tracked?.Id,
                MovieCode = match.Tracked?.Code ?? movie.Key,
                Files = [.. movie.Select(r => r.FilePath!)],
            }),
        ];
    }

    /// <summary>The job's files that are neither sorted nor left out, with the codes the user settled on, and the results
    /// javinizer-go did organize.</summary>
    /// <param name="organizedElsewhere">The job was organized in javinizer-go, so only its operations tell which files were. It
    /// doesn't always record them.</param>
    private async Task<(List<string> Files, Dictionary<string, string> Codes, string Destination, List<BatchFileResultDto> Organized)> FindRestAsync(string jobId, List<TorrentDownloadMovie> sorted, bool organizedElsewhere, CancellationToken ct)
    {
        var job = await javinizerClient.GetBatchJobAsync(jobId, includeData: true, ct);
        // Guessing that nothing is left would allow deleting files that aren't sorted. Trying again comes back here.
        if (job.Data is null) throw UnknownRest(job.ErrorMessage);
        var operations = await javinizerClient.GetJobOperationsAsync(jobId, ct);
        if (!operations.Success || operations.Data is null) throw UnknownRest(operations.ErrorMessage);

        var done = OrganizedFiles(operations.Data);
        if (organizedElsewhere && done.Count == 0) return ([], [], "", []);
        var organized = (job.Data.Results?.Values ?? Enumerable.Empty<BatchFileResultDto>())
            .Where(r => r.FilePath is { } path && done.Contains(path) && !string.IsNullOrWhiteSpace(r.Movie?.Id))
            .ToList();
        done.UnionWith(sorted.SelectMany(m => m.Files));
        var rest = (job.Data.Results?.Values ?? Enumerable.Empty<BatchFileResultDto>())
            .Where(r => r.FilePath is { Length: > 0 } path && !done.Contains(path) && !job.Data.IsExcluded(r) && !r.IsSkipped)
            // Nobody has said anything about a file without a movie there; it was left in the download.
            .Where(r => !organizedElsewhere || r.Movie is not null)
            .ToList();
        return ([.. rest.Select(r => r.FilePath!)],
            rest.Where(r => !string.IsNullOrWhiteSpace(r.Movie?.Id)).ToDictionary(r => r.FilePath!, r => r.Movie!.Id!),
            job.Data.Destination ?? "",
            organized);

        static InvalidOperationException UnknownRest(string? error) =>
            new($"The files were moved, but javinizer-go didn't say whether movies are left to sort. {error}".TrimEnd());
    }

    /// <summary>javinizer-go organizes a job only once, so the movies that are left get a new one. Their edited metadata is what
    /// javinizer-go finds under their codes.</summary>
    private async Task<TorrentBatchScrapeStartResult> LookUpRestAsync(string jobId, List<string> files, Dictionary<string, string> codes, string destination, CancellationToken ct)
    {
        var started = await RequestScrapeAsync(files, destination, codes, ct);
        // Without a job the download is as good as new: whoever sorts it next finds the files that are still there.
        if (!started.Success) logger.LogWarning("Looking up the movies left of job {JobId} failed: {Error}", jobId, started.ErrorMessage);
        return started;
    }

    /// <summary>Saves which movies are sorted while the download has to be tried again.</summary>
    private async Task SaveMoviesAsync(List<TorrentDownloadMovie> movies, List<TorrentDownloadMovie> read, CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        foreach (var movie in read) movie.SortedAt = timeProvider.GetUtcNow().UtcDateTime;
        db.TorrentDownloadMovies.UpdateRange(movies);
        await db.SaveChangesAsync(ct);
        changeNotifier.NotifyChanged();
    }

    /// <param name="read">Those of <paramref name="movies"/> that Javbuddy has read from the library.</param>
    /// <param name="rest">The new job of the movies that are left; null when the download is done.</param>
    /// <param name="failed">Something couldn't be read, so a sort that failed stays that way and can be tried again.</param>
    private async Task SaveSortedAsync(int torrentDownloadId, List<TorrentDownloadMovie> movies, List<TorrentDownloadMovie> read, TorrentBatchScrapeStartResult? rest, bool failed, CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var now = timeProvider.GetUtcNow().UtcDateTime;
        foreach (var movie in read) movie.SortedAt = now;
        db.TorrentDownloadMovies.UpdateRange(movies);

        var download = await db.TorrentDownloads.FirstOrDefaultAsync(d => d.Id == torrentDownloadId, ct);
        var sort = await db.QueuedSorts.FirstOrDefaultAsync(s => s.TorrentDownloadId == torrentDownloadId, ct);
        if (download is null) return;
        if (rest is not null)
        {
            download.JavinizerBatchJobId = rest.JobId;
            download.SortedAt = null;
            download.DeleteWhenSorted = sort?.DeleteAfterwards;
            // It is about the movies that are sorted. The others are waiting to be looked at.
            if (sort is not null) db.QueuedSorts.Remove(sort);
        }
        else
        {
            download.SortedAt ??= now;
            download.DeleteWhenSorted = null;
            // The queue had given up on it, but javinizer-go went on and finished.
            if (!failed && sort is { Stage: SortStage.Failed })
            {
                sort.Stage = SortStage.Sorted;
                sort.Error = null;
                sort.KeptReason = sort.DeleteAfterwards ? "Javbuddy lost contact with javinizer-go while the files were moved." : null;
                sort.FinishedAt = now;
            }
        }

        await db.SaveChangesAsync(ct);
        changeNotifier.NotifyChanged();
    }

    /// <summary>Reads the organized movie's library folder and sets the movie to Got when it is there. An error (a network
    /// drive that hiccups, the movie being edited at the same moment) is tried again a few times.</summary>
    private async Task UpdateMovieFromLibraryAsync(int movieId, CancellationToken ct)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                // The movie's folder is new: an index from just before (the previous sort's, a poster's) doesn't have it.
                folderResolver.ForgetFolderIndexes();
                var refreshResult = await localRefresh.RefreshLocalMetadataAsync(movieId, ct);
                if (refreshResult.IsConflict && attempt < LibraryRefreshAttempts)
                {
                    await Task.Delay(LibraryRefreshRetryDelay, timeProvider, ct);
                    continue;
                }
                if (!refreshResult.Success) return;

                await MovieConcurrency.RetryAsync(async () =>
                {
                    await using var db = await dbFactory.CreateDbContextAsync(ct);
                    var movie = await db.Movies.FindAsync(new object[] { movieId }, ct);
                    if (movie is null) return;

                    movie.Status = MovieStatus.Got;
                    await db.SaveChangesAsync(ct);
                    movieChangeNotifier.NotifyChanged();
                });
                await nfoSync.CheckMovieNfoConflictAsync(movieId, ct);
                return;
            }
            catch (Exception ex) when (attempt < LibraryRefreshAttempts && !ct.IsCancellationRequested)
            {
                logger.LogDebug(ex, "Reading the library folder of movie {MovieId} failed, trying again", movieId);
                await Task.Delay(LibraryRefreshRetryDelay, timeProvider, ct);
            }
        }
    }

    /// <summary>Runs <paramref name="operation"/> on the torrent's javinizer-go job, or fails when it has none.</summary>
    private async Task<OperationResult> WithJobAsync(int torrentDownloadId, Func<string, Task<OperationResult>> operation, CancellationToken ct)
    {
        var jobId = await GetJobIdAsync(torrentDownloadId, ct);
        return jobId is null ? new OperationResult(false, NoActiveJobMessage) : await operation(jobId);
    }

    private async Task<string?> GetJobIdAsync(int torrentDownloadId, CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var row = await db.TorrentDownloads.FindAsync(new object[] { torrentDownloadId }, ct);
        return row?.JavinizerBatchJobId;
    }
}
