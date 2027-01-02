using Javbuddy.Data;
using Javbuddy.Models;
using Javbuddy.Services.Common;
using Javbuddy.Services.Javinizer;
using Javbuddy.Services.Movies;
using Javbuddy.Services.Torrents.SortWizard;
using Javbuddy.Services.VrMerge;
using Microsoft.EntityFrameworkCore;

namespace Javbuddy.Services.Torrents.SortQueue;

public interface ISortReadinessService
{
    /// <summary>Checks everything that could go wrong with sorting the download unseen. Moves nothing. The result also goes to
    /// the <see cref="SortReadinessTracker"/>.</summary>
    Task<SortReadiness> CheckAsync(int torrentDownloadId, CancellationToken ct = default);

    /// <summary><see cref="CheckAsync"/> after an actor's aliases changed. If the download can't be checked now, for example
    /// because javinizer-go is down, its last result stays with its question about a name, so the next change has it checked
    /// again.</summary>
    Task<SortReadiness> CheckNamesAsync(int torrentDownloadId, CancellationToken ct = default);

    /// <summary>Finds the download's movie and has javinizer-go look it up, unless it isn't clear which files belong to it.
    /// Returns once the lookup has started. If another call starts one meanwhile, that one counts.</summary>
    Task<SortReadiness> PrepareAsync(int torrentDownloadId, CancellationToken ct = default);

    /// <summary><see cref="PrepareAsync"/> for a download that is <see cref="SortReadinessState.NotLookedUp"/> as far as
    /// Javbuddy knows. Null for any other, which is left as it is.</summary>
    Task<SortReadiness?> PrepareIfNotLookedUpAsync(int torrentDownloadId, CancellationToken ct = default);

    /// <summary>Has the finished downloads checked again that wait for an answer about who an actor is, after an actor's aliases
    /// changed. The checks run in the background.</summary>
    Task RequestNameChecksAsync(CancellationToken ct = default);

    /// <summary>Checks the download again and adds it to the sort queue if it is ready. The settings say whether it is deleted
    /// afterwards. The result is a <see cref="SortAttempt"/>.</summary>
    Task<OperationResult> SortAsync(int torrentDownloadId, CancellationToken ct = default);

    /// <summary>Settles the download's <see cref="SortReadiness.ActorConflict"/>: both names are the same person.</summary>
    Task<OperationResult> ConfirmSamePersonAsync(int torrentDownloadId, SortActorConflict conflict, CancellationToken ct = default);
}

/// <summary>Decides whether a download can go to the sort queue without a visit to its sort page.</summary>
public sealed class SortReadinessService(
    IDbContextFactory<AppDbContext> dbFactory,
    ITorrentSortService torrentSortService,
    ISortPlanService planService,
    ISortQueueService sortQueue,
    IPathMappingService pathMapping,
    SortReadinessTracker tracker,
    TorrentChangeNotifier changeNotifier,
    IAutomaticSortSettingsService settings) : ISortReadinessService
{
    public Task<SortReadiness> CheckAsync(int torrentDownloadId, CancellationToken ct = default) => CheckAsync(torrentDownloadId, forNames: false, ct);

    public Task<SortReadiness> CheckNamesAsync(int torrentDownloadId, CancellationToken ct = default) => CheckAsync(torrentDownloadId, forNames: true, ct);

    private async Task<SortReadiness> CheckAsync(int torrentDownloadId, bool forNames, CancellationToken ct)
    {
        var aliases = tracker.AliasVersion;
        var result = await EvaluateAsync(torrentDownloadId, ct);
        if (forNames && result.State == SortReadinessState.Unavailable
            && tracker.Get(torrentDownloadId, result.JobId) is { ActorConflicts.Count: > 0 } asking) return asking;

        Publish(torrentDownloadId, result);
        // The question may be from before the alias, and wasn't there yet to be found by RequestNameChecksAsync.
        if (result.ActorConflicts.Count > 0 && tracker.AliasVersion != aliases) tracker.RequestNameChecks();
        return result;
    }

    private SortReadiness Publish(int torrentDownloadId, SortReadiness result)
    {
        tracker.Set(torrentDownloadId, result);
        return result;
    }

    private async Task<SortReadiness> EvaluateAsync(int id, CancellationToken ct)
    {
        TorrentDownload? download;
        bool sortFailed;
        List<TorrentDownloadMovie> known;
        await using (var db = await dbFactory.CreateDbContextAsync(ct))
        {
            download = await db.TorrentDownloads.AsNoTracking().FirstOrDefaultAsync(d => d.Id == id, ct);
            sortFailed = await db.QueuedSorts.AnyAsync(s => s.TorrentDownloadId == id && s.Stage == SortStage.Failed, ct);
            known = await db.TorrentDownloadMovies.AsNoTracking().Where(m => m.TorrentDownloadId == id && m.SortedAt != null).ToListAsync(ct);
        }

        // Why it couldn't be looked up still stands: a visit to its sort page asks for this check without changing anything.
        if (download?.JavinizerBatchJobId is not { Length: > 0 } jobId) return tracker.Get(id, null) ?? new SortReadiness(null, SortReadinessState.NotLookedUp, []);

        var poll = await torrentSortService.PollJobAsync(id, includeData: false, ct);
        if (poll.NotFound) return new SortReadiness(jobId, SortReadinessState.NotLookedUp, []);
        if (poll.Data?.Status is JavinizerJobStatus.Pending or JavinizerJobStatus.Running) return new SortReadiness(jobId, SortReadinessState.LookingUp, []);

        // The poll above and the one below don't only look: when javinizer-go has organized part of a pack by itself, they mark that
        // part as sorted and have the rest looked up (TorrentSortService.PollJobAsync), as the qBittorrent sync does. That is the
        // only way a check starts a lookup.
        // Settled before reading the results, whose cast this can change.
        var conflicts = poll.Success ? await torrentSortService.SettleActorConflictsAsync(id, ct) : [];
        var full = poll.Success ? await torrentSortService.PollJobAsync(id, includeData: true, ct) : poll;
        if (!full.Success || full.Data is not { } job)
        {
            return new SortReadiness(jobId, SortReadinessState.Unavailable, [full.ErrorMessage ?? "javinizer-go can't be reached."]);
        }

        // The new job of such a rest. It has nothing chosen yet. Nobody follows it if this check wasn't the background worker's;
        // the worker's next one stops at the first poll, so it doesn't ask again at once.
        if (job.Status is JavinizerJobStatus.Pending or JavinizerJobStatus.Running)
        {
            tracker.Request(id);
            return new SortReadiness((await FindAsync(id, ct))?.JavinizerBatchJobId, SortReadinessState.LookingUp, []);
        }

        if (job.Status is JavinizerJobStatus.Organized or JavinizerJobStatus.Reverted)
        {
            return SortReadiness.NeedsYou(jobId, job.Status == JavinizerJobStatus.Organized
                ? "javinizer-go has already moved this movie's files."
                : "This sort was undone in javinizer-go.");
        }

        var destination = !string.IsNullOrWhiteSpace(job.Destination) ? job.Destination : await settings.GetDestinationAsync(ct);
        if (destination.Length == 0) return SortReadiness.NeedsYou(jobId, NoDestination);

        var matches = SortMatch.Of(job, sortFailed);
        var tracked = await planService.FindTrackedAsync([.. matches.Select(m => m.Code).OfType<string>()], ct);
        var questions = CheckMatches(download, matches, tracked, partSorted: known.Count > 0);
        if (matches.Count == 0 && known.Count > 0 && job.Results is { Count: > 0 }) questions = ["The other movies are left out, so nothing is left to sort. Press Review to finish."];
        // javinizer-go tells nothing about the result while something about the match is open.
        List<SortMergeRequest> merges = [];
        if (questions.Count == 0)
        {
            questions.AddRange(matches.SelectMany(m => SortMetadataQuality.Check(m.Movie!)).Distinct().Select(i => SortMetadataQuality.Describe(i) + "."));
            if (conflicts.Count == 0) questions.AddRange(await CheckLayoutAsync(id, matches, destination, ct));
            questions.AddRange(await CheckFilesAsync(download, matches, destination, merges, ct));
        }

        var names = conflicts.DistinctBy(c => c.ScrapedName).ToList();
        var onlyConflict = questions.Count == 0 && names.Count == 1 ? names[0] : null;
        questions.AddRange(names.Select(c => c.IsIdentity
            ? $"javinizer-go isn't sure which actor {c.ScrapedName} is."
            : $"Is {c.ScrapedName} the same person as {c.KnownName}?"));

        return new SortReadiness(jobId, questions.Count == 0 ? SortReadinessState.Ready : SortReadinessState.NeedsYou, questions)
        {
            ActorConflict = onlyConflict,
            ActorConflicts = conflicts,
            Destination = destination,
            Merges = merges,
            Movies = [.. matches.Select(m => m.ToRequest())],
            // Without its merge, which isn't planned any more: the parts then keep the download from being deleted.
            LeftOut = [.. (job.Results?.Values ?? Enumerable.Empty<BatchFileResultDto>()).Where(r => job.IsExcluded(r) && r.FilePath is not null).Select(r => new SortMovieRequest(r.Movie?.Id, [r.FilePath!]))],
            KeepsSeeding = await settings.FindSeedRuleAsync(download, ct) is not null,
            OwnedCodes = [.. tracked.Values.Where(m => m.Status == MovieStatus.Got).Select(m => m.Code).Distinct()],
        };
    }

    /// <param name="partSorted">Other movies of the download were sorted before.</param>
    private List<string> CheckMatches(TorrentDownload download, IReadOnlyList<SortMatch> matches, IReadOnlyDictionary<string, TrackedMovieRef> tracked, bool partSorted)
    {
        if (matches.Count == 0) return ["No file of this download is chosen for sorting."];

        List<string> questions = [];
        var unmatched = matches.Where(m => !m.IsMatched).SelectMany(m => m.Results).ToList();
        if (unmatched.Count > 0)
        {
            questions.Add(unmatched.Count == 1
                ? $"No movie found for {TorrentSortPreviewHelper.GetFileName(unmatched[0].FilePath)}."
                : $"No movie found for {unmatched.Count} files.");
        }

        var grabbed = CodeNormalization.GetCanonicalKey(download.MovieCode);
        var codes = matches.Select(m => m.Code).OfType<string>().Distinct().ToList();
        if (codes.Count > 0 && !partSorted && codes.All(code => CodeNormalization.GetCanonicalKey(code) != grabbed))
        {
            questions.Add($"The files belong to {string.Join(", ", codes)}, but {download.MovieCode} was downloaded.");
        }
        else if (codes.Where(code => !tracked.ContainsKey(code) && !tracker.IsToAdd(download.Id, code) && CodeNormalization.GetCanonicalKey(code) != grabbed).ToList() is { Count: > 0 } unknown)
        {
            questions.Add($"Javbuddy doesn't have {string.Join(", ", unknown)} yet.");
        }

        return questions;
    }

    private async Task<List<string>> CheckLayoutAsync(int id, IReadOnlyList<SortMatch> matches, string destination, CancellationToken ct)
    {
        List<(OrganizePreviewResponseDto, string?)> previews = [];
        List<string> clashes = [];
        foreach (var match in matches)
        {
            List<OrganizePreviewResponseDto> ofMovie = [];
            foreach (var result in match.Results)
            {
                var preview = await torrentSortService.PreviewAsync(id, result.ResultId, destination, ct);
                if (!preview.Success || preview.Data is null)
                {
                    return [preview.ErrorMessage ?? $"javinizer-go couldn't tell where {TorrentSortPreviewHelper.GetFileName(result.FilePath)} goes."];
                }

                previews.Add((preview.Data, result.Movie?.Id));
                ofMovie.Add(preview.Data);
            }

            if (TorrentSortPreviewHelper.DescribeNameClash(ofMovie) is { } clash) clashes.Add(clash);
        }

        return [.. clashes, .. SortLayoutCheck.Check(previews).Select(p => $"{p.Planned} {p.Effect}")];
    }

    /// <summary>Checks the planned merges and the space, and fills <paramref name="merges"/>.</summary>
    private async Task<List<string>> CheckFilesAsync(TorrentDownload download, IReadOnlyList<SortMatch> matches, string destination, List<SortMergeRequest> merges, CancellationToken ct)
    {
        List<string> questions = [];
        var files = matches.SelectMany(m => m.Results).Select(r => r.FilePath).OfType<string>().ToList();
        foreach (var (file, merge) in await planService.GetPlannedMergesAsync(download.Id, files, ct))
        {
            List<VrFileEntry> parts = [.. merge.Parts.OrderBy(p => p.Position).Select(p => new VrFileEntry(p.Path, Path.GetFileName(p.Path), p.Size))];
            var planned = new ResultMerge(merge.OutputPath, merge.ChapterName, parts, merge.MergedAt is not null && File.Exists(merge.OutputPath));
            if (matches.First(m => m.Results.Any(r => r.FilePath == file)).Code is { } code) planned.SuggestName(code);
            merges.Add(new SortMergeRequest(planned.OutputPath, planned.ChapterName, parts));
            if (planned.IsMerged) continue;
            questions.AddRange((await planService.CheckMergeAsync(planned.OutputPath, planned.ChapterName, parts, ct)).Warnings);
        }

        // The movies that aren't merged are known only by the size of the whole download, which has the parts too.
        var mergedSize = merges.Sum(m => m.Parts.Sum(p => p.SizeBytes));
        var size = files.Count > merges.Count ? Math.Max(mergedSize, download.Size ?? 0) : mergedSize;
        // Merged videos are moved, unless other files of the download are copied with them.
        var copies = files.Count > merges.Count && await settings.FindSeedRuleAsync(download, ct) is not null;
        if (files.Count > 0 && await planService.CheckDestinationSpaceAsync(files[0], destination, size, copies, ct) is { } full) questions.Add(full);
        if (files.Count > merges.Count && (await settings.FindUnclearSeedRulesAsync(download, ct)).Count > 0)
        {
            questions.Add("qBittorrent doesn't say which tracker this torrent uses. Choose on its page whether it has to keep seeding.");
        }

        return questions;
    }

    public async Task<SortReadiness> PrepareAsync(int torrentDownloadId, CancellationToken ct = default)
    {
        // Read before waiting for the turn: a job that is there afterwards is the other call's.
        var jobId = (await FindAsync(torrentDownloadId, ct))?.JavinizerBatchJobId;
        using var turn = await tracker.LockLookupAsync(torrentDownloadId, ct);
        return await StartLookupAsync(torrentDownloadId, jobId, ct);
    }

    public async Task<SortReadiness?> PrepareIfNotLookedUpAsync(int torrentDownloadId, CancellationToken ct = default)
    {
        using var turn = await tracker.LockLookupAsync(torrentDownloadId, ct);
        if (await FindAsync(torrentDownloadId, ct) is not { } download) return null;

        var known = tracker.Get(download.Id, download.JavinizerBatchJobId);
        var notLookedUp = known is null ? string.IsNullOrEmpty(download.JavinizerBatchJobId) : known.State == SortReadinessState.NotLookedUp;
        return notLookedUp ? await StartLookupAsync(torrentDownloadId, download.JavinizerBatchJobId, ct) : null;
    }

    /// <param name="replaces">The job the download had when this was asked for.</param>
    private async Task<SortReadiness> StartLookupAsync(int torrentDownloadId, string? replaces, CancellationToken ct)
    {
        var result = Publish(torrentDownloadId, await LookUpAsync(torrentDownloadId, replaces, ct));
        // The download has a new job, without which an open page takes the result for outdated.
        if (result.State == SortReadinessState.LookingUp) changeNotifier.NotifyChanged();
        return result;
    }

    private async Task<SortReadiness> LookUpAsync(int id, string? replaces, CancellationToken ct)
    {
        var download = await FindAsync(id, ct);
        var jobId = download?.JavinizerBatchJobId;
        if (jobId != replaces) return StartedElsewhere(id, jobId);
        var path = download is null ? "" : await pathMapping.TranslateAsync(TorrentSourcePath.Resolve(download.ContentPath, download.SavePath), ct);
        if (path.Length == 0) return SortReadiness.NeedsYou(jobId, "Javbuddy doesn't know where this download's files are.");

        var destination = await settings.GetDestinationAsync(ct);
        if (destination.Length == 0) return SortReadiness.NeedsYou(jobId, NoDestination);

        var folder = SortSelection.FolderToScan(path);
        var scan = await torrentSortService.ScanAsync(id, folder, recursive: folder == path, ct);
        if (!scan.Success)
        {
            // Trying again later only helps when it wasn't about this folder.
            var reachable = (await torrentSortService.GetScrapersAsync(ct)).Success;
            return new SortReadiness(jobId, reachable ? SortReadinessState.NeedsYou : SortReadinessState.Unavailable, [scan.ErrorMessage ?? "Scan failed."]);
        }

        var selection = new SortSelection { MergeUnavailableReason = await planService.GetMergeUnavailableReasonAsync(folder, ct) };
        selection.SuggestDownload(path, scan.Files ?? []);
        if (selection.Videos.Count == 0) return SortReadiness.NeedsYou(jobId, "No video found in this download.");
        if (selection.LibraryWarning is { } warning) return SortReadiness.NeedsYou(jobId, warning);
        if (!selection.IsClear) return SortReadiness.NeedsYou(jobId, "It isn't clear which files belong to the movie.");

        // The scan can take a while, in which the user may have started a lookup on the sort page, with the files they chose.
        var current = (await FindAsync(id, ct))?.JavinizerBatchJobId;
        if (current != jobId) return StartedElsewhere(id, current);

        var started = await planService.LookUpAsync(id, selection.ToPlan(), destination, ct);
        if (!started.Success) return SortReadiness.NeedsYou(jobId, started.ErrorMessage ?? "Could not start looking up the movie.");

        tracker.Request(id);
        return new SortReadiness((await FindAsync(id, ct))?.JavinizerBatchJobId, SortReadinessState.LookingUp, []);
    }

    /// <summary>What is known about a lookup somebody else started, which is then followed to its end.</summary>
    private SortReadiness StartedElsewhere(int id, string? jobId)
    {
        if (tracker.Get(id, jobId) is { } known) return known;
        tracker.Request(id);
        return new SortReadiness(jobId, SortReadinessState.LookingUp, []);
    }

    public async Task RequestNameChecksAsync(CancellationToken ct = default)
    {
        var ids = tracker.WaitingOnNames;
        if (ids.Count == 0) return;

        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var downloads = await TorrentQueueService.Active(db.TorrentDownloads)
            .Where(d => ids.Contains(d.Id) && (d.Status == TorrentDownloadStatus.Completed || d.Status == TorrentDownloadStatus.Seeding)
                && !db.QueuedSorts.Any(s => s.TorrentDownloadId == d.Id && s.Stage != SortStage.Sorted))
            .OrderBy(d => d.Id)
            .Select(d => new { d.Id, d.JavinizerBatchJobId })
            .ToListAsync(ct);
        // The question of one looked up again since is outdated anyway.
        foreach (var download in downloads.Where(d => tracker.Get(d.Id, d.JavinizerBatchJobId) is { ActorConflicts.Count: > 0 }))
        {
            tracker.RequestNameCheck(download.Id);
        }
    }

    public async Task<OperationResult> SortAsync(int torrentDownloadId, CancellationToken ct = default)
    {
        // What was shown can be hours old.
        var readiness = await CheckAsync(torrentDownloadId, ct);
        if (readiness.State != SortReadinessState.Ready || await FindAsync(torrentDownloadId, ct) is not { } download)
        {
            return new SortAttempt(false, readiness.Questions.FirstOrDefault() ?? "This download isn't ready to be sorted yet.", readiness);
        }

        var delete = await settings.DeletesAfterSortingAsync(download, ct);
        var request = new SortRequest(torrentDownloadId, readiness.JobId, readiness.Destination, delete, readiness.Merges)
        {
            Movies = readiness.Movies,
            LeftOut = readiness.LeftOut,
            KeepSeeding = await settings.FindSeedRuleAsync(download, ct),
            Unseen = true,
        };
        var reservations = AutomaticSortSettingsService.FindReservations(download, readiness.HasMovie, await settings.GetEffectiveAsync(ct));
        var added = await sortQueue.AddAsync(request, ct);
        return new SortAttempt(added.Success, added.ErrorMessage, readiness)
        {
            Queued = added.Success ? request : null,
            Reservations = reservations,
        };
    }

    public async Task<OperationResult> ConfirmSamePersonAsync(int torrentDownloadId, SortActorConflict conflict, CancellationToken ct = default)
    {
        var result = await torrentSortService.ResolveActorConflictAsync(conflict.Id, JavinizerConflictResolution.AddAlias, ct: ct);
        // Also after an error: the conflict may have been settled elsewhere.
        await CheckAsync(torrentDownloadId, ct);
        return result;
    }

    /// <summary>The one question that isn't settled in the web UI.</summary>
    internal const string NoDestination = "Javbuddy doesn't know where to sort to. Set the Javinizer__DestinationAliases environment variables first.";

    private async Task<TorrentDownload?> FindAsync(int id, CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        return await db.TorrentDownloads.AsNoTracking().FirstOrDefaultAsync(d => d.Id == id, ct);
    }
}
