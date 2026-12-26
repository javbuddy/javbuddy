using Javbuddy.Models;
using Javbuddy.Services.Javinizer;
using Javbuddy.Services.Monitoring;

namespace Javbuddy.Services.Torrents.SortWizard;

/// <summary>How far the download's javinizer-go job is.</summary>
public enum SortPhase
{
    /// <summary>Nothing has been looked up yet.</summary>
    Files,
    LookingUp,

    /// <summary>The movie is looked up; its match and result can be checked.</summary>
    Matched,
    Organized,
}

/// <summary>One movie of the job with every file that belongs to it, or one file without a match.</summary>
/// <param name="Results">Never empty. The first one stands for the movie: javinizer-go keeps the metadata of a movie's files in
/// step.</param>
public sealed record SortMatch(IReadOnlyList<BatchFileResultDto> Results, bool IsMatched)
{
    public BatchFileResultDto First => Results[0];
    public string Id => First.ResultId;
    public MovieViewDto? Movie => First.Movie;
}

/// <summary>The data every part of the sort page shares — the torrent being sorted, its javinizer-go job and queue entry, and
/// the chosen destination — plus the single change notification the page re-renders on. Each part takes this instead of the
/// whole page state, so a part only sees what it can legitimately read or move.</summary>
public sealed class WizardSession(TaskActivityTracker activities)
{
    public event Action? Changed;

    public void NotifyStateChanged() => Changed?.Invoke();

    public int TorrentDownloadId { get; set; }
    public TorrentDownload? Torrent { get; set; }
    public SortPhase Phase { get; set; } = SortPhase.Files;

    /// <summary>The files are being chosen. With a job already there, that one stays until the new files are looked up.</summary>
    public bool ChoosingFiles { get; set; }

    public BatchJobResponseDto? JobData { get; set; }

    /// <summary>The last reload of <see cref="JobData"/> after an action failed, so it misses what that action changed.</summary>
    public bool JobDataOutdated { get; set; }

    public string Destination { get; set; } = "";

    /// <summary>The download's place in the sort queue; null when it isn't in it.</summary>
    public QueuedSort? Queued { get; set; }

    /// <summary>Waiting or being sorted, so nothing about it can be changed.</summary>
    public bool IsLocked => Queued is { Stage: not (SortStage.Failed or SortStage.Sorted) };

    /// <summary>Written by the review actions and shown with the match.</summary>
    public string? ReviewError { get; set; }

    /// <summary>The cast members the user has to decide on before the job can be organized.</summary>
    public IReadOnlyList<SortActorConflict> ActorConflicts { get; set; } = [];

    public bool IsExcluded(BatchFileResultDto? result) => result is not null && JobData?.IsExcluded(result) == true;

    /// <summary>After a sort that failed, javinizer-go calls every file it couldn't organize "failed", also those whose movie it
    /// found.</summary>
    private bool IsMatched(BatchFileResultDto result) =>
        result.IsMatched || (result.Movie is not null && Queued?.Stage == SortStage.Failed);

    /// <summary>The job's movies, each once however many files it has. Files without a match come first: they need the user.</summary>
    public IReadOnlyList<SortMatch> Matches =>
    [
        .. (JobData?.Results?.Values ?? Enumerable.Empty<BatchFileResultDto>())
            .Where(r => !IsExcluded(r))
            .OrderBy(r => r.PartNumber ?? 0).ThenBy(r => r.FilePath, StringComparer.Ordinal)
            .GroupBy(r => IsMatched(r) ? r.Movie!.Code ?? r.Movie.Id ?? r.ResultId : r.ResultId)
            .Select(g => new SortMatch([.. g], IsMatched(g.First())))
            .OrderBy(m => m.IsMatched),
    ];

    public long StartActivity(string message) =>
        activities.Start($"Sorting · {Torrent?.MovieCode ?? "movie sort"}", message);

    public void CompleteActivity(long activityId, string message, bool failed = false) =>
        activities.Complete(activityId, message, failed);
}
