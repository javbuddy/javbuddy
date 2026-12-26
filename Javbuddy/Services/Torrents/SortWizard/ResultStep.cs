using Javbuddy.Models;
using Javbuddy.Services.Javinizer;
using Javbuddy.Services.Torrents.SortQueue;
using Javbuddy.Services.VrMerge;

namespace Javbuddy.Services.Torrents.SortWizard;

/// <summary>A planned merge as the user sees and changes it.</summary>
public sealed class ResultMerge(string outputPath, string chapterName, IReadOnlyList<VrFileEntry> parts, bool isMerged)
{
    public string OutputPath { get; } = outputPath;
    public string ChapterName { get; set; } = chapterName;
    public IReadOnlyList<VrFileEntry> Parts { get; private set; } = parts;

    /// <summary>The merge was already made, by a sort that failed after it. Its name and order can't change any more.</summary>
    public bool IsMerged { get; } = isMerged;

    /// <summary>Null while the parts are being read.</summary>
    public SortMergeCheck? Check { get; set; }

    public double? DurationOf(VrFileEntry part) =>
        Check?.Parts.FirstOrDefault(p => p.Path == part.Path)?.DurationSeconds is > 0 and var seconds ? seconds : null;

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
    IAutomaticSortSettingsService automaticSort)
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
    public bool Adding { get; private set; }
    public string? AddError { get; private set; }

    /// <summary>What the user still has to decide before the download can be sorted.</summary>
    public int OpenQuestions => session.Matches.Count(m => !m.IsMatched)
        + session.ActorConflicts.Select(c => c.ScrapedName).Distinct().Count()
        + ActiveMerges.Count(m => string.IsNullOrWhiteSpace(m.ChapterName));

    public bool CanSort => session is { Phase: SortPhase.Matched, IsLocked: false } && !Loading && !FixingLayout && !Adding
        && PreviewError is null && session.Matches.Count > 0 && OpenQuestions == 0 && Previews.Count > 0;

    /// <summary>The merges of movies that weren't left out.</summary>
    public IEnumerable<ResultMerge> ActiveMerges => session.Matches.SelectMany(m => m.Results).Select(MergeFor).OfType<ResultMerge>();

    public ResultMerge? MergeFor(BatchFileResultDto result) => result.FilePath is { } path ? Merges.GetValueOrDefault(path) : null;

    public async Task LoadDefaultsAsync(TorrentDownload torrent, CancellationToken ct = default)
    {
        Destinations = JavinizerEnvConfig.GetDestinationAliases(configuration);
        if (string.IsNullOrWhiteSpace(session.Destination)) session.Destination = await automaticSort.GetDestinationAsync(ct);
        DeleteAfterwards = await automaticSort.DeletesAfterSortingAsync(torrent, ct);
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

        var matches = session.Matches;
        if (matches.Count == 0 || matches.Any(m => !m.IsMatched) || session.ActorConflicts.Count > 0 || string.IsNullOrWhiteSpace(session.Destination))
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

    /// <summary>Adds the download to the sort queue, which works it off in the background.</summary>
    public async Task SortAsync(CancellationToken ct = default)
    {
        if (!CanSort) return;

        Adding = true;
        AddError = null;
        session.NotifyStateChanged();
        try
        {
            var result = await sortQueue.AddAsync(new SortRequest(session.TorrentDownloadId, session.Destination, DeleteAfterwards,
                [.. ActiveMerges.Select(m => new SortMergeRequest(m.OutputPath, m.ChapterName.Trim(), m.Parts))]), ct);
            if (!result.Success) AddError = result.ErrorMessage;
            session.Queued = await sortQueue.FindAsync(session.TorrentDownloadId, ct);
        }
        finally
        {
            Adding = false;
            session.NotifyStateChanged();
        }
    }

    private async Task LoadMergesAsync(CancellationToken ct)
    {
        var paths = session.Matches.SelectMany(m => m.Results).Select(r => r.FilePath).OfType<string>().ToList();
        // Kept as they are while the job stays: the user may have changed the order or the name.
        if (paths.Count > 0 && Merges.Count > 0 && loadedForJob == session.JobData?.Id) return;

        var planned = await planService.GetPlannedMergesAsync(session.TorrentDownloadId, paths, ct);
        loadedForJob = session.JobData?.Id;
        Merges = planned.ToDictionary(p => p.Key, p => new ResultMerge(p.Value.OutputPath, p.Value.ChapterName,
            [.. p.Value.Parts.OrderBy(part => part.Position).Select(part => new VrFileEntry(part.Path, Path.GetFileName(part.Path), part.Size))],
            p.Value.MergedAt is not null && File.Exists(p.Value.OutputPath)));
        session.NotifyStateChanged();

        foreach (var merge in Merges.Values.Where(m => !m.IsMerged))
        {
            merge.Check = await planService.CheckMergeAsync(merge.OutputPath, merge.ChapterName, merge.Parts, ct);
            session.NotifyStateChanged();
        }
    }

    private string? loadedForJob;
}
