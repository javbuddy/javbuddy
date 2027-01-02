using Javbuddy.Models;
using Javbuddy.Services.Prowlarr;
using Javbuddy.Services.Torrents;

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

    public static QueueItem ToQueueItem(TorrentDownload row) => new(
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

    public static TorrentTakeover ToTorrentTakeover(TorrentDownload row, bool added, string? warning) => new(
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
