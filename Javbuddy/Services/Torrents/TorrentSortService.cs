using Javbuddy.Data;
using Javbuddy.Models;
using Javbuddy.Services.Common;
using Javbuddy.Services.Images;
using Javbuddy.Services.Infrastructure;
using Javbuddy.Services.Javinizer;
using Javbuddy.Services.LocalLibrary;
using Javbuddy.Services.Movies;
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
/// was deleted because there is a warning the user hasn't seen; a new preview has it.</summary>
public sealed record TorrentCleanupResult(bool Success, string? ErrorMessage = null, bool NeedsAcknowledgement = false) : OperationResult(Success, ErrorMessage);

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

    /// <summary>Has javinizer-go organize the torrent's job, waits for it and marks the torrent as sorted. For a job that
    /// is already being organized, or already was, it only does the rest.</summary>
    Task<OperationResult> OrganizeAsync(int torrentDownloadId, string destination, CancellationToken ct = default);

    /// <summary>Marks every torrent in the queue as sorted whose javinizer-go job was organized without Javbuddy
    /// noticing (a restart, javinizer-go out of reach, or a wait that timed out).</summary>
    Task MarkOrganizedTorrentsSortedAsync(CancellationToken ct = default);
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
    /// files must not be the library's own (see <see cref="TorrentLibraryOverlap"/>). Success means it can; otherwise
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
    ILocalLibraryClient localLibraryClient,
    ILibraryFolderResolver folderResolver,
    IMovieLocalRefreshService localRefresh,
    IPathMappingService pathMappingService,
    IQBittorrentClient qBittorrentClient,
    IDbContextFactory<AppDbContext> dbFactory,
    TorrentChangeNotifier changeNotifier,
    MovieChangeNotifier movieChangeNotifier,
    DatabaseMaintenanceGate maintenanceGate,
    ILogger<TorrentSortService> logger,
    TimeProvider timeProvider) : ITorrentSortService
{
    private const string NoActiveJobMessage = "This torrent has no active sorting job.";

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

        await using (var db = await dbFactory.CreateDbContextAsync(ct))
        {
            var row = await db.TorrentDownloads.FindAsync(new object[] { torrentDownloadId }, ct);
            if (row is not null)
            {
                row.JavinizerBatchJobId = result.Data.JobId;
                await db.SaveChangesAsync(ct);
            }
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
                    && await IsStillOrganizedAsync(jobId, job.Data, ct) == true)
                {
                    await MarkSortedAsync(torrentDownloadId, ct);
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
        foreach (var torrent in pending)
        {
            bool organized;
            try
            {
                var job = await javinizerClient.GetBatchJobAsync(torrent.JobId, includeData: false, cts.Token);
                if (job.NotFound) continue;
                if (!job.Success) return; // out of reach: the others would fail too
                organized = job.Data?.Status == JavinizerJobStatus.Organized && await IsStillOrganizedAsync(torrent.JobId, job.Data, cts.Token) == true;
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                return;
            }

            if (organized) await MarkSortedAsync(torrent.Id, ct);
        }
    }

    /// <summary>Whether the files of a job in the state "organized" are still where organizing put them; null when
    /// javinizer-go couldn't say. Being sorted is what allows deleting the torrent's files, so one reverted file is enough
    /// for a no: reverting a single movie, or a revert that failed halfway, leaves the job "organized".</summary>
    private async Task<bool?> IsStillOrganizedAsync(string jobId, BatchJobResponseDto job, CancellationToken ct)
    {
        var result = await javinizerClient.GetJobOperationsAsync(jobId, ct);
        if (!result.Success || result.Data is null) return null;
        if (result.Data.JobStatus == JavinizerJobStatus.Reverted) return false;

        // Only each file's latest operation: an attempt to organize that failed is listed as "failed" too, and stays there
        // when a retry succeeded, or when the user excluded the file and organized the rest.
        return (result.Data.Operations ?? [])
            .GroupBy(o => o.OriginalPath, StringComparer.Ordinal)
            .All(file => file.MaxBy(o => o.Id)!.RevertStatus switch
            {
                JavinizerRevertStatus.Reverted => false,
                JavinizerRevertStatus.Failed => job.Excluded?.GetValueOrDefault(file.Key) == true,
                _ => true
            });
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
    /// with <c>copy_only</c> false meaning the files are moved.</summary>
    private static OrganizePreviewRequestDto NewOrganizeRequest(string destination, MovieViewDto? movie = null) => new()
    {
        Destination = destination,
        OperationMode = "organize",
        CopyOnly = false,
        LinkMode = "none",
        Movie = movie
    };

    public async Task<OperationResult> OrganizeAsync(int torrentDownloadId, string destination, CancellationToken ct = default)
    {
        // Refused before javinizer-go moves the files, and held until the torrent is marked as sorted.
        using var access = maintenanceGate.EnterSharedOrThrow();
        var jobId = await GetJobIdAsync(torrentDownloadId, ct);
        if (jobId is null)
        {
            return new OperationResult(false, NoActiveJobMessage);
        }

        var batchJob = await javinizerClient.GetBatchJobAsync(jobId, includeData: true, ct);
        if (!batchJob.Success || batchJob.Data is null)
        {
            return new OperationResult(false, batchJob.ErrorMessage ?? "Could not load poster settings before organizing.");
        }

        // An earlier attempt may have lost contact while javinizer-go went on: it refuses to organize such a job again.
        if (batchJob.Data.Status is not (JavinizerJobStatus.Running or JavinizerJobStatus.Organized))
        {
            var started = await StartOrganizeAsync(jobId, batchJob.Data, destination, ct);
            if (!started.Success) return started;
        }

        return await WaitUntilOrganizedAsync(torrentDownloadId, jobId, ct);
    }

    /// <summary>Saves the poster settings organizing needs, then starts it.</summary>
    private async Task<OperationResult> StartOrganizeAsync(string jobId, BatchJobResponseDto job, string destination, CancellationToken ct)
    {
        // javinizer-go saves an edit for every part of a movie at once, so each movie is edited once.
        // Grouped by the scraped id: movie_id is the file name's, which a fixed match doesn't change.
        var movies = (job.Results?.Values ?? Enumerable.Empty<BatchFileResultDto>())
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
        var conflicts = await actorConflicts.SettleAsync(job, ct);
        if (conflicts.Count > 0)
        {
            return new OperationResult(false, $"It isn't clear who {string.Join(", ", conflicts.Select(c => $"\"{c.ScrapedName}\" in {c.MovieId}").Distinct())} is. Open the download's sort page and decide there.");
        }

        var (retryPaths, error) = await GetRetryPathsAsync(jobId, job, ct);
        if (error is not null) return new OperationResult(false, error);

        var request = NewOrganizeRequest(destination);
        request.RetryFilePaths = retryPaths;
        return await javinizerClient.OrganizeAsync(jobId, request, ct);
    }

    /// <summary>The files another attempt has to name after one that failed, or null on the first. It lists every file that
    /// isn't organized yet, not only the failed ones: javinizer-go calls the job organized once the listed files are, and
    /// Javbuddy then offers to delete the torrent's files.</summary>
    private async Task<(List<string>? Paths, string? Error)> GetRetryPathsAsync(string jobId, BatchJobResponseDto job, CancellationToken ct)
    {
        var files = (job.Results?.Values ?? Enumerable.Empty<BatchFileResultDto>())
            .Where(r => r.Movie is not null && !string.IsNullOrEmpty(r.FilePath) && !job.IsExcluded(r))
            .ToList();
        if (files.All(r => r.Status != JavinizerJobStatus.Failed)) return (null, null);

        var operations = await javinizerClient.GetJobOperationsAsync(jobId, ct);
        if (!operations.Success || operations.Data is null)
        {
            return (null, operations.ErrorMessage ?? "Could not check in javinizer-go which files are already organized.");
        }

        var organized = (operations.Data.Operations ?? [])
            .GroupBy(o => o.OriginalPath, StringComparer.Ordinal)
            .Where(file => file.MaxBy(o => o.Id)!.RevertStatus is JavinizerRevertStatus.Applied or JavinizerRevertStatus.NoOp)
            .Select(file => file.Key)
            .ToHashSet(StringComparer.Ordinal);
        return (files.Where(r => r.Status == JavinizerJobStatus.Failed || !organized.Contains(r.FilePath!)).Select(r => r.FilePath!).ToList(), null);
    }

    private async Task<OperationResult> WaitUntilOrganizedAsync(int torrentDownloadId, string jobId, CancellationToken ct)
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
                var organized = job.Data?.Status == JavinizerJobStatus.Organized ? await IsStillOrganizedAsync(jobId, job.Data, cts.Token) : null;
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
                if (organized == false)
                {
                    return new OperationResult(false, "Files of this sorting job were moved back in javinizer-go, so the download isn't marked as sorted.");
                }

                if (organized == true)
                {
                    await MarkSortedAsync(torrentDownloadId, ct);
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
        var (allowed, files, savePath, warning) = await EvaluateCleanupAsync(torrentDownloadId, ct);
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

    public async Task<TorrentCleanupResult> CleanupSourceAsync(int torrentDownloadId, TorrentCleanupWarning? acknowledgedWarning = null, CancellationToken ct = default)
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

        var (allowed, _, _, warning) = await EvaluateCleanupAsync(torrentDownloadId, ct);
        if (!allowed.Success)
        {
            return new TorrentCleanupResult(false, allowed.ErrorMessage);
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
            return new TorrentCleanupResult(false, "qBittorrent failed to delete the torrent.");
        }

        row.RemovedFromClientAt = timeProvider.GetUtcNow().UtcDateTime;
        row.Status = TorrentDownloadStatus.Removed;
        await db.SaveChangesAsync(ct);
        changeNotifier.NotifyChanged();
        return new TorrentCleanupResult(true, null);
    }

    public async Task<OperationResult> CheckCleanupAllowedAsync(int torrentDownloadId, CancellationToken ct = default) =>
        (await EvaluateCleanupAsync(torrentDownloadId, ct)).Result;

    /// <summary><see cref="CheckCleanupAllowedAsync"/>, plus the qBittorrent file list it compared (when it got that
    /// far), the torrent's save path and what the user has to acknowledge before deleting.</summary>
    private async Task<(OperationResult Result, List<QBittorrentFileDto>? Files, string? SavePath, TorrentCleanupWarning? Warning)> EvaluateCleanupAsync(int torrentDownloadId, CancellationToken ct)
    {
        string? code;
        string? hash;
        string? savePath;
        await using (var db = await dbFactory.CreateDbContextAsync(ct))
        {
            var row = await db.TorrentDownloads.FindAsync(new object[] { torrentDownloadId }, ct);
            if (row is null) return (new OperationResult(false, "Torrent not found."), null, null, null);
            savePath = row.SavePath;
            if (row.SortedAt is null)
            {
                return (new OperationResult(false, "This torrent hasn't been organized into your library yet, so its files are still the only copy."), null, savePath, null);
            }

            hash = row.Hash;
            var movie = await db.Movies.FindAsync(new object[] { row.MovieId }, ct);
            code = movie?.Code ?? row.MovieCode;
        }

        if (string.IsNullOrWhiteSpace(hash))
        {
            return (new OperationResult(false, "qBittorrent doesn't know this torrent's hash."), null, savePath, null);
        }

        if (string.IsNullOrWhiteSpace(code))
        {
            return (new OperationResult(false, "Couldn't determine the movie's code to look for it in your library."), null, savePath, null);
        }

        var lookup = await localLibraryClient.TryGetMetadataAsync(code, ct, includeMediaInfo: false);
        if (!lookup.Found || lookup.FolderPath is null || lookup.Metadata is null || lookup.Metadata.VideoFiles.Count == 0)
        {
            return (new OperationResult(false, $"No video file for {code} was found in your library folder, so the torrent's files may be the only copy. Check that javinizer-go moved the video (operation mode \"organize\", not a link or in-place mode)."), null, savePath, null);
        }

        var libraryVideos = lookup.Metadata.VideoFiles
            .Select(v => new TorrentCleanupFile(v.FileName, v.FileSizeBytes, IsSymbolicLink(Path.Combine(lookup.FolderPath, v.FileName)), v.LastWriteUtc))
            .OrderBy(v => v.Name, StringComparer.Ordinal)
            .ToList();
        // A link may lead to the very files the delete removes.
        var storedVideos = libraryVideos.Where(v => !v.IsLink && v.Size > 0).ToList();
        if (storedVideos.Count == 0)
        {
            return (new OperationResult(false, $"Your library folder for {code} has no regular video file, only links or empty or unreadable files, so the torrent's files may be the only copy."), null, savePath, null);
        }

        var torrentFiles = await qBittorrentClient.GetTorrentFilesAsync(hash, ct);
        if (!torrentFiles.Success)
        {
            return (new OperationResult(false, torrentFiles.ErrorMessage ?? "qBittorrent couldn't list the torrent's files."), null, savePath, null);
        }

        var fileNames = torrentFiles.Files.Select(f => f.Name).OfType<string>().Where(name => !string.IsNullOrWhiteSpace(name)).ToList();
        if (fileNames.Count == 0)
        {
            return (new OperationResult(false, "qBittorrent lists no files for this torrent."), null, savePath, null);
        }

        // Asked now rather than read from the row: the torrent may have been moved in qBittorrent since the last sync.
        var torrents = await qBittorrentClient.GetTorrentsByHashAsync([hash], ct);
        var torrent = torrents.Torrents.FirstOrDefault(t => string.Equals(t.Hash, hash, StringComparison.OrdinalIgnoreCase));
        if (!torrents.Success || string.IsNullOrWhiteSpace(torrent?.SavePath))
        {
            return (new OperationResult(false, torrents.ErrorMessage ?? "qBittorrent didn't say where this torrent's files are, so Javbuddy can't check that they aren't your library's own."), null, savePath, null);
        }

        savePath = torrent.SavePath;
        var torrentFolders = TorrentLibraryOverlap.Folders(savePath, torrent.ContentPath, fileNames);
        var (problem, listings) = await FindLibraryOverlapAsync(torrentFolders, lookup.FolderPath, ct);
        if (problem is not null) return (new OperationResult(false, problem), null, savePath, null);

        // A video in the library isn't enough: it may be an older copy (javinizer-go then skips the new one as a duplicate
        // and leaves it in the torrent folder).
        var unmatched = TorrentCleanupSafety.FindFilesMissingFromLibrary(torrentFiles.Files, storedVideos.Select(v => v.Size));
        if (unmatched.Count == 0) return (new OperationResult(true, null), torrentFiles.Files, savePath, null);

        var recorded = await GetRecordedMergesAsync(torrentDownloadId, ct);
        var leftover = FindLeftoverMerge(listings, savePath, fileNames, storedVideos, recorded);
        if (leftover is null && TorrentCleanupSafety.AreAllMerged(unmatched, recorded, storedVideos))
        {
            return (new OperationResult(true, null), torrentFiles.Files, savePath, null);
        }

        var merge = TorrentCleanupSafety.FindMergedVideo(torrentFiles.Files, unmatched, storedVideos);
        var warning = new TorrentCleanupWarning(code, merge?.Parts ?? unmatched, lookup.FolderPath, libraryVideos, merge?.MergedVideo, leftover);
        return (new OperationResult(true, null), torrentFiles.Files, savePath, warning);
    }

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
    private async Task<(string? Problem, List<FolderListing> Listings)> FindLibraryOverlapAsync(List<string> torrentFolders, string movieFolder, CancellationToken ct)
    {
        var listings = new List<FolderListing>();
        var appFolders = new List<string>();
        foreach (var folder in torrentFolders) appFolders.Add(await pathMappingService.TranslateToAppPathAsync(folder, ct));
        if (TorrentLibraryOverlap.FindInLibrary(appFolders, await folderResolver.GetRootPathsAsync(ct)) is { } inLibrary)
        {
            return ($"The torrent's files are inside your library ({inLibrary}), so deleting them could delete the movie. To stop seeding, remove the torrent in qBittorrent without deleting its files. If qBittorrent uses that path for a different folder, add a path mapping with a Javbuddy prefix in Settings > Connections.", listings);
        }

        try
        {
            var movieFiles = TorrentLibraryOverlap.ListMovieFiles(movieFolder);
            foreach (var (folder, appFolder) in torrentFolders.Zip(appFolders))
            {
                var listing = await qBittorrentClient.GetFolderFilesAsync(folder, ct);
                if (!listing.Success)
                {
                    return ($"Javbuddy can't check that {folder} isn't your library's folder: {listing.ErrorMessage} Try again, or remove the torrent in qBittorrent.", listings);
                }

                listings.Add(new FolderListing(folder, appFolder, listing.FileNames));
            }

            // Only files that were there all along: one added or removed meanwhile would make the same folder look different.
            movieFiles.IntersectWith(TorrentLibraryOverlap.ListMovieFiles(movieFolder));
            var same = listings.FirstOrDefault(l => TorrentLibraryOverlap.CanBeMovieFolder(l.FileNames, movieFiles))?.Folder;
            return (same is null
                ? null
                : $"{same} in qBittorrent has all the files of the movie's library folder, so it is probably that same folder, and deleting the torrent's files would delete the movie. To stop seeding, remove the torrent in qBittorrent without deleting its files.", listings);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return ($"Javbuddy can't read the movie's library folder ({movieFolder}), so it can't check that the torrent's files aren't the library's own. Check the folder's permissions.", listings);
        }
    }

    private static bool IsSymbolicLink(string path)
    {
        try
        {
            return new FileInfo(path).LinkTarget is not null;
        }
        catch (IOException)
        {
            return true;
        }
        catch (UnauthorizedAccessException)
        {
            return true;
        }
    }

    private async Task MarkSortedAsync(int torrentDownloadId, CancellationToken ct)
    {
        await MarkingSorted.WaitAsync(ct);
        try
        {
            int movieId;
            await using (var db = await dbFactory.CreateDbContextAsync(ct))
            {
                var row = await db.TorrentDownloads.AsNoTracking()
                    .Where(d => d.Id == torrentDownloadId)
                    .Select(d => new { d.MovieId, d.SortedAt, MovieStatus = (MovieStatus?)d.Movie!.Status })
                    .FirstOrDefaultAsync(ct);
                // Already done by another caller. A sorted download whose movie is still Wanted goes on: Retry after the
                // library couldn't be read.
                if (row is null || (row.SortedAt is not null && row.MovieStatus == MovieStatus.Got)) return;
                movieId = row.MovieId;
            }

            // The movie first: if Javbuddy stops in between, the download isn't marked yet and the qBittorrent sync does both.
            // An error that stays doesn't keep the download from being marked, since its files were moved.
            try
            {
                await UpdateMovieFromLibraryAsync(movieId, ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                await SetSortedAtAsync(torrentDownloadId, ct);
                throw;
            }

            await SetSortedAtAsync(torrentDownloadId, ct);
        }
        finally
        {
            MarkingSorted.Release();
        }
    }

    private async Task SetSortedAtAsync(int torrentDownloadId, CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var now = timeProvider.GetUtcNow().UtcDateTime;
        await db.TorrentDownloads
            .Where(d => d.Id == torrentDownloadId && d.SortedAt == null)
            .ExecuteUpdateAsync(s => s.SetProperty(d => d.SortedAt, now), ct);
        // The queue had given up on it, but javinizer-go went on and finished.
        await db.QueuedSorts
            .Where(s => s.TorrentDownloadId == torrentDownloadId && s.Stage == SortStage.Failed)
            .ExecuteUpdateAsync(s => s
                .SetProperty(q => q.Stage, SortStage.Sorted)
                .SetProperty(q => q.Error, (string?)null)
                .SetProperty(q => q.KeptReason, q => q.DeleteAfterwards ? "Javbuddy lost contact with javinizer-go while the files were moved." : null)
                .SetProperty(q => q.FinishedAt, now), ct);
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
