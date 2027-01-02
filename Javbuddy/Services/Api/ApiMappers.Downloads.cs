using Javbuddy.Models;
using Javbuddy.Services.Common;
using Javbuddy.Services.Prowlarr;
using Javbuddy.Services.Torrents;
using Javbuddy.Services.Torrents.SortQueue;

namespace Javbuddy.Services.Api;

// Release and download mapping (see ApiDownloadContracts.cs). No URL a release or download carries and no server path
// is copied into a contract.
public static partial class ApiMappers
{
    /// <summary>qBittorrent's ETA for "no estimate" (100 days, its MAX_ETA): finished, stalled or stopped.</summary>
    public const long NoEta = 8_640_000;

    public static DownloadStatus ToDownloadStatus(TorrentDownloadStatus status) => status switch
    {
        TorrentDownloadStatus.Queued => DownloadStatus.Queued,
        TorrentDownloadStatus.Downloading => DownloadStatus.Downloading,
        TorrentDownloadStatus.Seeding => DownloadStatus.Seeding,
        TorrentDownloadStatus.Completed => DownloadStatus.Completed,
        TorrentDownloadStatus.Removed => DownloadStatus.Removed,
        TorrentDownloadStatus.Error => DownloadStatus.Error,
        _ => throw new ArgumentOutOfRangeException(nameof(status), status, null),
    };

    public static ClientTorrentState ToClientTorrentState(string? state) => ClientTorrentQuery.StatusOf(state) switch
    {
        ClientTorrentStatus.Downloading => ClientTorrentState.Downloading,
        ClientTorrentStatus.Finished => ClientTorrentState.Finished,
        ClientTorrentStatus.Paused => ClientTorrentState.Paused,
        ClientTorrentStatus.Error => ClientTorrentState.Error,
        _ => ClientTorrentState.Other,
    };

    /// <summary>An ETA in seconds, or null for none (negative, or qBittorrent's <see cref="NoEta"/>).</summary>
    public static long? ToEta(long? seconds) => seconds is >= 0 and < NoEta ? seconds : null;

    /// <summary>A qBittorrent Unix time, or null for its "never" (0, or -1 for a torrent that hasn't finished).</summary>
    public static DateTime? FromUnixSeconds(long seconds) =>
        seconds > 0 ? DateTimeOffset.FromUnixTimeSeconds(seconds).UtcDateTime : null;

    /// <summary>The most characters of one sort question. What javinizer-go answers can be much longer.</summary>
    public const int MaxSortQuestionLength = 500;

    /// <summary>A failed sort without a reason.</summary>
    public const string SortFailed = "Sorting failed.";

    /// <summary>For a download whose lookup Javbuddy hasn't checked, as after a restart.</summary>
    public const string SortNotChecked = "Looked up, but not checked since. Opening Activity > Queue in the web UI has it checked.";

    /// <summary>Comes after the reason why a download's lookup didn't start. Nothing checks such a download again.</summary>
    public const string SortLookupFailed = "So its movie isn't looked up. Look up in Activity > Queue in the web UI tries again.";

    /// <summary>Whether the download can be sorted, from what is known already: its sort, else the last check. Null for one that
    /// hasn't finished and isn't in the sort queue.</summary>
    public static (DownloadSortState State, IReadOnlyList<string> Questions)? ToSortState(TorrentDownload row, QueuedSort? sort, SortReadiness? readiness)
    {
        switch (sort?.Stage)
        {
            case SortStage.Waiting:
                return (DownloadSortState.Queued, []);
            case SortStage.Merging or SortStage.Organizing or SortStage.Deleting:
                return (DownloadSortState.Sorting, []);
            case SortStage.Failed:
                return (DownloadSortState.NeedsYou, ToSortQuestions([sort.Error ?? SortFailed], row, sort.Destination));
        }

        if (!SortQueueRow.IsFinished(row)) return null;
        // One that couldn't be looked up has a result too.
        if (readiness is null) return string.IsNullOrEmpty(row.JavinizerBatchJobId) ? (DownloadSortState.NotLookedUp, []) : (DownloadSortState.Unavailable, [SortNotChecked]);
        var questions = ToSortQuestions(readiness.Questions, row, readiness.Destination);
        return (ToDownloadSortState(readiness.State), readiness is { State: SortReadinessState.Unavailable, JobId: null } ? [.. questions, SortLookupFailed] : questions);
    }

    private static DownloadSortState ToDownloadSortState(SortReadinessState state) => state switch
    {
        SortReadinessState.NotLookedUp => DownloadSortState.NotLookedUp,
        SortReadinessState.LookingUp => DownloadSortState.LookingUp,
        SortReadinessState.Ready => DownloadSortState.Ready,
        SortReadinessState.NeedsYou => DownloadSortState.NeedsYou,
        SortReadinessState.Unavailable => DownloadSortState.Unavailable,
        _ => throw new ArgumentOutOfRangeException(nameof(state), state, null),
    };

    /// <summary>The questions without server paths and cut to <see cref="MaxSortQuestionLength"/>.</summary>
    public static IReadOnlyList<string> ToSortQuestions(IReadOnlyList<string> questions, TorrentDownload row, string? destination)
    {
        string[] folders = [.. new[] { destination, row.ContentPath, row.SavePath }.OfType<string>().Select(f => f.Trim().TrimEnd('/', '\\')).Where(f => f.Length > 1).OrderByDescending(f => f.Length)];
        return [.. questions.Select(q => TextCut.To(RedactPaths(q, folders), MaxSortQuestionLength))];
    }

    public static QueueItem ToQueueItem(TorrentDownload row, QueuedSort? sort, SortReadiness? readiness)
    {
        var sorting = ToSortState(row, sort, readiness);
        return ToQueueItem(row) with { SortState = sorting?.State, SortQuestions = sorting?.Questions };
    }

    private static QueueItem ToQueueItem(TorrentDownload row) => new(
        row.Id,
        row.MovieId,
        row.MovieCode,
        row.ReleaseTitle,
        row.Indexer,
        row.Size,
        ToDownloadStatus(row.Status),
        row.Progress,
        row.DownloadSpeedBytesPerSec,
        ToEta(row.EtaSeconds),
        Utc(row.GrabbedAt),
        Utc(row.CompletedAt),
        row.Hash,
        row.AddedOutsideJavbuddy,
        RedactPaths(row.ErrorMessage),
        MovieWebUrl(row.MovieCode));

    public static TorrentTakeover ToTorrentTakeover(TorrentDownload row, bool added, DateTime? deletedAt, string? warning) => new(
        row.Id,
        row.MovieId,
        row.MovieCode,
        row.ReleaseTitle,
        row.Indexer,
        row.Size,
        ToDownloadStatus(row.Status),
        row.Progress,
        row.DownloadSpeedBytesPerSec,
        ToEta(row.EtaSeconds),
        Utc(row.GrabbedAt),
        Utc(row.CompletedAt),
        Utc(row.SortedAt),
        row.Hash,
        row.AddedOutsideJavbuddy,
        RedactPaths(row.ErrorMessage),
        MovieWebUrl(row.MovieCode),
        added,
        Utc(deletedAt),
        warning);

    public static HistoryItem ToHistoryItem(TorrentDownload row) => new(
        row.Id,
        row.MovieId,
        row.MovieCode,
        row.ReleaseTitle,
        row.Indexer,
        row.Size,
        ToDownloadStatus(row.Status),
        Utc(row.GrabbedAt),
        Utc(row.CompletedAt),
        Utc(row.SortedAt),
        Utc(row.RemovedFromClientAt),
        row.AddedOutsideJavbuddy,
        RedactPaths(row.ErrorMessage),
        MovieWebUrl(row.MovieCode));

    public static QueueStatus ToQueueStatus(TorrentQueueStatus status) =>
        new(status.Count, status.Queued, status.Downloading, status.Seeding, status.Completed, status.Errors);

    public static DeletedMovieItem ToDeletedMovieItem(DeletedMovie movie) => new(
        movie.Id,
        movie.Code,
        movie.MetaTitle ?? movie.Title,
        ToApiMovieStatus(movie.PreviousStatus),
        Utc(movie.DeletedAt),
        MovieWebUrl(movie.Code));

    /// <summary>The release as the API lists it for the movie <paramref name="movieCode"/>, under the id <paramref name="handoff"/>
    /// holds it by.</summary>
    public static ReleaseItem ToReleaseItem(ApiHandoff handoff, ReleaseResourceDto release, string movieCode)
    {
        var (parsedCode, matchesMovie) = ReleaseTitle.ReadCode(release.Title, movieCode);
        return new ReleaseItem(
            handoff.Id,
            release.Title,
            release.Indexer,
            release.IndexerId,
            release.Size,
            release.Seeders,
            release.Leechers,
            release.Grabs,
            release.Age,
            release.PublishDate == default ? null : Utc(release.PublishDate),
            release.Protocol,
            parsedCode,
            matchesMovie,
            ToReleaseResolution(ReleaseTitle.ReadResolution(release.Title)));
    }

    public static ReleaseResolution? ToReleaseResolution(int? lines) => lines switch
    {
        2160 => ReleaseResolution.P2160,
        1080 => ReleaseResolution.P1080,
        720 => ReleaseResolution.P720,
        480 => ReleaseResolution.P480,
        null => null,
        _ => throw new ArgumentOutOfRangeException(nameof(lines), lines, null),
    };

    public static DisabledIndexer ToDisabledIndexer(ProwlarrDisabledIndexer indexer) =>
        new(indexer.Id, indexer.Name, indexer.Reason, Utc(indexer.DisabledTill));

    public static ClientTorrentItem ToClientTorrentItem(ClientTorrent torrent)
    {
        var live = torrent.Torrent;
        return new ClientTorrentItem(
            live.Hash ?? "",
            live.Name,
            live.Size,
            live.Progress,
            live.State,
            ToClientTorrentState(live.State),
            string.IsNullOrEmpty(live.Category) ? null : live.Category,
            ClientTorrentQuery.SplitTags(live.Tags),
            live.DlSpeed,
            ToEta(live.Eta),
            FromUnixSeconds(live.AddedOn),
            torrent.IsComplete ? FromUnixSeconds(live.CompletionOn) : null,
            torrent.TrackedDownloadId,
            torrent.TrackedMovieCode,
            torrent.SuggestedCode);
    }
}
