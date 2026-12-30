using Javbuddy.Models;
using Javbuddy.Services.Javinizer;
using Javbuddy.Services.Monitoring;
using Javbuddy.Services.Movies;
using Javbuddy.Services.Torrents.SortQueue;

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

    /// <summary>What the movie is called in Javbuddy; null without a match.</summary>
    public string? Code => !IsMatched ? null : string.IsNullOrWhiteSpace(Movie?.Id) ? Movie?.Code : Movie.Id;

    public SortMovieRequest ToRequest() => new(Code, [.. Results.Select(r => r.FilePath).OfType<string>()]);

    /// <summary>The job's movies, each once however many files it has. Files without a match come first: they need the
    /// user.</summary>
    /// <param name="sortFailed">After a sort that failed, javinizer-go calls every file it couldn't organize "failed", also those
    /// whose movie it found.</param>
    public static IReadOnlyList<SortMatch> Of(BatchJobResponseDto? job, bool sortFailed)
    {
        bool IsMatched(BatchFileResultDto result) => result.IsMatched || (result.Movie is not null && sortFailed);

        return
        [
            .. (job?.Results?.Values ?? Enumerable.Empty<BatchFileResultDto>())
                .Where(r => !job!.IsExcluded(r))
                .OrderBy(r => r.PartNumber ?? 0).ThenBy(r => r.FilePath, StringComparer.Ordinal)
                .GroupBy(r => IsMatched(r) ? r.Movie!.Code ?? r.Movie.Id ?? r.ResultId : r.ResultId)
                .Select(g => new SortMatch([.. g], IsMatched(g.First())))
                .OrderBy(m => m.IsMatched),
        ];
    }
}

/// <summary>The data every part of the sort page shares — the torrent being sorted, its javinizer-go job and queue entry, and
/// the chosen destination — plus the single change notification the page re-renders on. Each part takes this instead of the
/// whole page state, so a part only sees what it can legitimately read or move.</summary>
public sealed class WizardSession(TaskActivityTracker activities, SortReadinessTracker readiness)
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

    /// <summary>The movies of the job that Javbuddy has, by code. Null until they are looked for.</summary>
    public IReadOnlyDictionary<string, TrackedMovieRef>? Tracked { get; set; }

    /// <summary>The user wants the movie added to Javbuddy, which doesn't have it, once it is sorted.</summary>
    public bool IsToAdd(SortMatch match) => match.Code is { } code && Tracked?.ContainsKey(code) == false && readiness.IsToAdd(TorrentDownloadId, code);

    public void SetToAdd(SortMatch match, bool add)
    {
        if (match.Code is { } code) readiness.SetToAdd(TorrentDownloadId, code, add);
        NotifyStateChanged();
    }

    /// <summary>The same for all of these movies at once.</summary>
    public void AddAll(IEnumerable<SortMatch> matches)
    {
        foreach (var code in matches.Select(m => m.Code).OfType<string>()) readiness.SetToAdd(TorrentDownloadId, code, add: true);
        NotifyStateChanged();
    }

    /// <summary>The movies of this download that are sorted already.</summary>
    public IReadOnlyList<TorrentDownloadMovie> SortedMovies { get; set; } = [];

    /// <summary>Javbuddy doesn't have the movie, and the user hasn't said yet whether to add it. The movie the download was
    /// grabbed for needs no question.</summary>
    public bool AsksToAdd(SortMatch match) => match.Code is { } code && Tracked?.ContainsKey(code) == false && !IsToAdd(match)
        && CodeNormalization.GetCanonicalKey(code) != CodeNormalization.GetCanonicalKey(Torrent?.MovieCode);

    public IEnumerable<SortActorConflict> ConflictsOf(SortMatch match) =>
        ActorConflicts.Where(c => string.Equals(c.ContentId, match.Movie?.Code, StringComparison.OrdinalIgnoreCase));

    public bool IsExcluded(BatchFileResultDto? result) => result is not null && JobData?.IsExcluded(result) == true;

    /// <summary>The job's movies and files without a match.</summary>
    public IReadOnlyList<SortMatch> Matches => SortMatch.Of(JobData, Queued?.Stage == SortStage.Failed);

    /// <summary>How many movies the download has, as far as they are known: those sorted already and those in the job.</summary>
    public int MovieCount => SortedMovies.Select(m => m.MovieCode).Concat(Matches.Select(m => m.Code ?? ""))
        .Where(code => code.Length > 0)
        .Select(CodeNormalization.GetCanonicalKey)
        .Distinct()
        .Count();

    /// <summary>Some of the download's movies are sorted already and others are left.</summary>
    public bool IsPartSorted => Phase == SortPhase.Matched && SortedMovies.Count > 0 && Matches.Count > 0;

    /// <summary>Some of the download's movies are sorted already, and everything else is left out.</summary>
    public bool IsNothingLeft => SortedMovies.Count > 0 && Matches.Count == 0 && JobData?.Results is { Count: > 0 };

    /// <summary>The codes of the movies the sort queue has for the download.</summary>
    public IReadOnlyCollection<string> QueuedCodes { get; set; } = [];

    /// <summary>While only some of the movies are being sorted, those; otherwise all.</summary>
    public IReadOnlyList<SortMatch> SortingMatches => IsLocked && QueuedCodes.Count > 0
        ? [.. Matches.Where(m => QueuedCodes.Contains(m.Code, StringComparer.OrdinalIgnoreCase))]
        : Matches;

    public long StartActivity(string message) =>
        activities.Start($"Sorting · {Torrent?.MovieCode ?? "movie sort"}", message, Torrent?.MovieCode);

    public void CompleteActivity(long activityId, string message, bool failed = false) =>
        activities.Complete(activityId, message, failed);
}
