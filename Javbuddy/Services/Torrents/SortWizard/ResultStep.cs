using Javbuddy.Models;
using Javbuddy.Services.Javinizer;
using Javbuddy.Services.Torrents.SortQueue;
using Javbuddy.Services.VrMerge;

namespace Javbuddy.Services.Torrents.SortWizard;

/// <summary>A planned merge as the user sees and changes it.</summary>
public sealed class ResultMerge(string outputPath, string chapterName, IReadOnlyList<VrFileEntry> parts, bool isMerged)
{
    /// <summary>Null when the user had named the merge before.</summary>
    private string? suggestedName = SortPlanService.HasDefaultName(outputPath, chapterName) ? chapterName : null;

    public string OutputPath { get; } = outputPath;
    public string ChapterName { get; set; } = chapterName;
    public IReadOnlyList<VrFileEntry> Parts { get; private set; } = parts;

    /// <summary>The merge was already made, by a sort that failed after it. Its name and order can't change any more.</summary>
    public bool IsMerged { get; } = isMerged;

    /// <summary>Null while the parts are being read.</summary>
    public SortMergeCheck? Check { get; set; }

    public double? DurationOf(VrFileEntry part) =>
        Check?.Parts.FirstOrDefault(p => p.Path == part.Path)?.DurationSeconds is > 0 and var seconds ? seconds : null;

    /// <summary>Names the merge after the movie that was found, unless the user has named it.</summary>
    public void SuggestName(string code)
    {
        if (IsMerged) return;
        if (ChapterName == suggestedName) ChapterName = code;
        suggestedName = code;
    }

    public void Move(int from, int to)
    {
        if (from < 0 || to < 0 || from >= Parts.Count || to >= Parts.Count) return;
        var parts = Parts.ToList();
        var part = parts[from];
        parts.RemoveAt(from);
        parts.Insert(to, part);
        Parts = parts;
    }
}

/// <summary>The Result section of the sort page: where the movies go, the folders that come out of it and the merges needed
/// before, and handing it all to the sort queue. The folders are worked out by themselves once nothing is left to settle.</summary>
public sealed class ResultStep(
    WizardSession session,
    ITorrentSortService torrentSortService,
    ISortPlanService planService,
    ISortQueueService sortQueue,
    IConfiguration configuration,
    IAutomaticSortSettingsService automaticSort,
    Func<CancellationToken, Task> refresh)
{
    private int load;

    public IReadOnlyList<DestinationAlias> Destinations { get; private set; } = [];

    public Dictionary<string, OrganizePreviewResponseDto> Previews { get; private set; } = [];
    public bool Loading { get; private set; }
    public string? PreviewError { get; private set; }

    /// <summary>The job used a profile that has been deleted, so javinizer-go's own settings apply.</summary>
    public bool ProfileMissing { get; private set; }
    public bool FixingLayout { get; private set; }
    public string? FixLayoutError { get; private set; }

    /// <summary>The planned merges, by the result's file path.</summary>
    public IReadOnlyDictionary<string, ResultMerge> Merges { get; private set; } = new Dictionary<string, ResultMerge>();

    public bool DeleteAfterwards { get; set; }

    /// <summary>How long the download keeps seeding after it is sorted; null when it doesn't have to.</summary>
    public SeedRule? KeepSeeding { get; private set; }

    /// <summary>The seeding goals to choose from, when the torrent's tracker isn't known.</summary>
    public IReadOnlyList<SeedRule> SeedRuleChoices { get; private set; } = [];

    private bool seedingChosen;

    /// <summary>The user still has to say whether the torrent has to keep seeding.</summary>
    public bool AsksToKeepSeeding => SeedRuleChoices.Count > 0 && !seedingChosen && MovedFiles > 0;

    /// <summary>How many of the download's own files are sorted. A merged video is an extra one, so the torrent keeps its
    /// parts.</summary>
    public int MovedFiles => session.Matches.Where(m => m.IsMatched).SelectMany(m => m.Results).Count(r => MergeFor(r) is null);
    public bool Adding { get; private set; }
    public string? AddError { get; private set; }

    /// <summary>What the user still has to decide before the download can be sorted.</summary>
    public int OpenQuestions => session.Matches.Count(m => !m.IsMatched)
        + session.Matches.Count(session.AsksToAdd)
        + session.ActorConflicts.Select(c => c.ScrapedName).Distinct().Count()
        + ActiveMerges.Count(m => string.IsNullOrWhiteSpace(m.ChapterName))
        + session.Matches.Count(m => NameClashOf(m) is not null)
        + (AsksToKeepSeeding ? 1 : 0);

    public bool CanSort => session is { Phase: SortPhase.Matched, IsLocked: false } && !Loading && !FixingLayout && !Adding
        && PreviewError is null && !AsksToKeepSeeding && ReadyMatches.Any();

    /// <summary>Every movie is sorted or left out, so the download can be called sorted.</summary>
    public bool CanFinish => session is { Phase: SortPhase.Matched, IsLocked: false, IsNothingLeft: true } && !Loading && !Adding;

    /// <summary>The movies with nothing left to settle. They can be sorted while others wait.</summary>
    public IEnumerable<SortMatch> ReadyMatches => session.Matches.Where(m => CanBePreviewed(m) && !session.AsksToAdd(m)
        && m.Results.All(r => Previews.ContainsKey(r.ResultId)) && NameClashOf(m) is null
        && MergesOf(m).All(merge => !string.IsNullOrWhiteSpace(merge.ChapterName)));

    public IReadOnlyList<OrganizePreviewResponseDto> PreviewsOf(SortMatch match) =>
        [.. match.Results.Select(r => Previews.GetValueOrDefault(r.ResultId)).OfType<OrganizePreviewResponseDto>()];

    /// <summary>Why the movie's files can't all be moved: some would get the same name. Null when they can.</summary>
    public string? NameClashOf(SortMatch match) => TorrentSortPreviewHelper.DescribeNameClash(PreviewsOf(match));

    /// <summary>javinizer-go doesn't say where a movie goes while its cast is open.</summary>
    private bool CanBePreviewed(SortMatch match) => match.IsMatched && !session.ConflictsOf(match).Any();

    /// <summary>The merges of movies that weren't left out.</summary>
    public IEnumerable<ResultMerge> ActiveMerges => session.Matches.SelectMany(MergesOf);

    private IEnumerable<ResultMerge> MergesOf(SortMatch match) => match.Results.Select(MergeFor).OfType<ResultMerge>();

    /// <summary>The files that were left out, by result.</summary>
    public IReadOnlyList<BatchFileResultDto> LeftOut => [.. (session.JobData?.Results?.Values ?? Enumerable.Empty<BatchFileResultDto>()).Where(r => session.IsExcluded(r))];

    public ResultMerge? MergeFor(BatchFileResultDto result) => result.FilePath is { } path ? Merges.GetValueOrDefault(path) : null;

    public async Task LoadDefaultsAsync(TorrentDownload torrent, CancellationToken ct = default)
    {
        Destinations = JavinizerEnvConfig.GetDestinationAliases(configuration);
        if (string.IsNullOrWhiteSpace(session.Destination)) session.Destination = await automaticSort.GetDestinationAsync(ct);
        DeleteAfterwards = await automaticSort.DeletesAfterSortingAsync(torrent, ct);
        KeepSeeding = await automaticSort.FindSeedRuleAsync(torrent, ct);
        SeedRuleChoices = await automaticSort.FindUnclearSeedRulesAsync(torrent, ct);
    }

    /// <summary>Answers <see cref="AsksToKeepSeeding"/>.</summary>
    /// <param name="rule">Null when the torrent doesn't have to keep seeding.</param>
    public void ChooseSeeding(SeedRule? rule)
    {
        (KeepSeeding, seedingChosen) = (rule, true);
        session.NotifyStateChanged();
    }

    public async Task SelectDestinationAsync(string path, CancellationToken ct = default)
    {
        if (session.IsLocked || path == session.Destination) return;
        session.Destination = path;
        session.NotifyStateChanged();
        await ReloadAsync(ct);
    }

    /// <summary>Works out the result again after the match, the metadata or the destination changed.</summary>
    public async Task ReloadAsync(CancellationToken ct = default)
    {
        var turn = ++load;
        PreviewError = null;
        AddError = null;
        await LoadMergesAsync(ct);
        if (turn != load) return;
        SuggestMergeNames();

        session.Tracked = await planService.FindTrackedAsync([.. session.Matches.Select(m => m.Code).OfType<string>()], ct);
        if (turn != load) return;

        var matches = session.Matches.Where(CanBePreviewed).ToList();
        if (matches.Count == 0 || string.IsNullOrWhiteSpace(session.Destination))
        {
            Previews = [];
            Loading = false;
            session.NotifyStateChanged();
            return;
        }

        Loading = true;
        session.NotifyStateChanged();

        var job = await torrentSortService.PollJobAsync(session.TorrentDownloadId, includeData: false, ct);
        if (turn != load) return;
        ProfileMissing = job?.Data?.ProfileMissing == true;

        var previews = new Dictionary<string, OrganizePreviewResponseDto>();
        foreach (var result in matches.SelectMany(m => m.Results))
        {
            var preview = await torrentSortService.PreviewAsync(session.TorrentDownloadId, result.ResultId, session.Destination, ct);
            if (turn != load) return;
            if (!preview.Success || preview.Data is null)
            {
                PreviewError = preview.ErrorMessage ?? $"javinizer-go couldn't tell where {TorrentSortPreviewHelper.GetFileName(result.FilePath)} goes.";
                break;
            }

            previews[result.ResultId] = preview.Data;
        }

        Previews = previews;
        Loading = false;
        session.NotifyStateChanged();
    }

    /// <summary>Fixes these javinizer-go settings for the job, then works out the result again.</summary>
    public async Task FixLayoutAsync(IReadOnlyCollection<string> settings, CancellationToken ct = default)
    {
        if (FixingLayout) return;

        FixingLayout = true;
        FixLayoutError = null;
        session.NotifyStateChanged();
        try
        {
            var result = await torrentSortService.FixLayoutAsync(session.TorrentDownloadId, settings, ct);
            if (result.Success) await ReloadAsync(ct);
            else FixLayoutError = result.ErrorMessage ?? "javinizer-go rejected the change.";
        }
        finally
        {
            FixingLayout = false;
            session.NotifyStateChanged();
        }
    }

    public void MovePart(ResultMerge merge, int from, int to)
    {
        if (merge.IsMerged) return;
        merge.Move(from, to);
        session.NotifyStateChanged();
    }

    public void SetChapterName(ResultMerge merge, string name)
    {
        if (merge.IsMerged) return;
        merge.ChapterName = name;
        session.NotifyStateChanged();
    }

    /// <summary>Adds the movies that are ready to the sort queue, which works it off in the background.</summary>
    public async Task SortAsync(CancellationToken ct = default)
    {
        if (!CanSort) return;

        Adding = true;
        AddError = null;
        session.NotifyStateChanged();
        try
        {
            var ready = ReadyMatches.ToList();
            var later = session.Matches.Where(m => ready.All(r => r.Id != m.Id));
            var result = await sortQueue.AddAsync(new SortRequest(session.TorrentDownloadId, session.JobData?.Id, session.Destination, DeleteAfterwards, [.. ready.SelectMany(MergeRequests)])
            {
                Movies = [.. ready.Select(m => m.ToRequest())],
                KeepSeeding = KeepSeeding,
                LaterMerges = [.. later.SelectMany(MergeRequests)],
                LeftOut = LeftOutRequests(),
            }, ct);
            if (result.Success) session.QueuedCodes = [.. ready.Select(m => m.Code).OfType<string>()];
            session.Queued = await sortQueue.FindAsync(session.TorrentDownloadId, ct);
            if (!result.Success)
            {
                // Another tab may have queued it or looked it up again.
                await refresh(ct);
                AddError = result.ErrorMessage;
            }
        }
        finally
        {
            Adding = false;
            session.NotifyStateChanged();
        }
    }

    /// <summary>Calls the download sorted, without what was left out.</summary>
    public async Task FinishAsync(CancellationToken ct = default)
    {
        if (!CanFinish) return;

        Adding = true;
        AddError = null;
        session.NotifyStateChanged();
        try
        {
            var result = await sortQueue.FinishAsync(new SortRequest(session.TorrentDownloadId, session.JobData?.Id, session.Destination, DeleteAfterwards, [])
            {
                KeepSeeding = KeepSeeding,
                LeftOut = LeftOutRequests(),
            }, ct);
            await refresh(ct);
            if (!result.Success) AddError = result.ErrorMessage;
        }
        finally
        {
            Adding = false;
            session.NotifyStateChanged();
        }
    }

    private List<SortMovieRequest> LeftOutRequests() =>
        [.. LeftOut.Select(r => new SortMovieRequest(r.Movie?.Id, MergeFor(r) is { } merge ? [.. merge.Parts.Select(p => p.Path)] : [r.FilePath ?? ""]))];

    private IEnumerable<SortMergeRequest> MergeRequests(SortMatch match) => MergesOf(match).Select(m =>
        new SortMergeRequest(m.OutputPath, string.IsNullOrWhiteSpace(m.ChapterName) ? match.Code ?? Path.GetFileNameWithoutExtension(m.OutputPath) : m.ChapterName.Trim(), m.Parts));

    private void SuggestMergeNames()
    {
        foreach (var match in session.Matches)
        {
            if (match.Code is not { } code) continue;
            foreach (var merge in MergesOf(match)) merge.SuggestName(code);
        }
    }

    private async Task LoadMergesAsync(CancellationToken ct)
    {
        // Also of files that were left out, whose parts then don't keep the download from being deleted.
        var paths = (session.JobData?.Results?.Values ?? Enumerable.Empty<BatchFileResultDto>()).Select(r => r.FilePath).OfType<string>().ToList();
        // Kept as they are while the job stays: the user may have changed the order or the name.
        var sameJob = loadedForJob == session.JobData?.Id;
        if (paths.Count > 0 && Merges.Count > 0 && sameJob && !mergesOutdated) return;

        var planned = await planService.GetPlannedMergesAsync(session.TorrentDownloadId, paths, ct);
        // Those of files that were left out aren't saved with a sort.
        var unsaved = sameJob ? Merges.Where(m => !planned.ContainsKey(m.Key)).ToList() : [];
        (loadedForJob, mergesOutdated) = (session.JobData?.Id, false);
        Merges = planned.ToDictionary(p => p.Key, p => new ResultMerge(p.Value.OutputPath, p.Value.ChapterName,
            [.. p.Value.Parts.OrderBy(part => part.Position).Select(part => new VrFileEntry(part.Path, Path.GetFileName(part.Path), part.Size))],
            p.Value.MergedAt is not null && File.Exists(p.Value.OutputPath))).Concat(unsaved).ToDictionary();
        SuggestMergeNames();
        session.NotifyStateChanged();

        foreach (var merge in Merges.Values.Where(m => !m.IsMerged))
        {
            merge.Check = await planService.CheckMergeAsync(merge.OutputPath, merge.ChapterName, merge.Parts, ct);
            session.NotifyStateChanged();
        }
    }

    private string? loadedForJob;
    private bool mergesOutdated;

    /// <summary>The sort has ended or was taken out of the queue. It may have made some of the merges, so they are read again.
    /// What the user changed about them was saved with the sort.</summary>
    public void OnSortEnded()
    {
        mergesOutdated = true;
        TakeOverChoices();
    }

    /// <summary>A sort that failed is tried again with what the user chose for it.</summary>
    public void TakeOverChoices()
    {
        if (session.Queued is { Stage: SortStage.Failed } failed) DeleteAfterwards = failed.DeleteAfterwards;
    }
}
