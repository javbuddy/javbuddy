using System.Globalization;
using Javbuddy.Services.Common;
using Javbuddy.Services.Movies;
using Javbuddy.Services.Prowlarr;
using Javbuddy.Services.QBittorrent;
using Javbuddy.Services.Torrents;

namespace Javbuddy.Services.Api;

/// <summary>The release and download operations shared by the REST routes and the MCP tools: Prowlarr search and grab
/// (through <see cref="ApiHandoffCache"/>), the queue, its history, the deleted-movie history and qBittorrent's torrent
/// list. An integration that isn't configured is <see cref="ApiErrorKind.Unavailable"/>, one that fails
/// <see cref="ApiErrorKind.BadGateway"/>. Nothing here deletes a file: removing a download takes the torrent out of
/// qBittorrent and keeps its data.</summary>
public static class ApiDownloadOperations
{
    public const int MaxRemoveIds = 500;

    public static ApiError ProwlarrUnavailable() => ApiError.Unavailable("Prowlarr isn't configured.");

    public static ApiError QBittorrentUnavailable() => ApiError.Unavailable("qBittorrent isn't configured.");

    public const string ReleaseIdRequired = "releaseId is required: one POST /movies/{id}/releases/search returned.";

    public const string ReleaseGoneMessage =
        "That releaseId is unknown, expired (search results are kept for 30 minutes, or until the movie is searched again), already grabbed or another movie's. Search again.";

    public const string HashRequired = "hash is required: the torrent's hash, as GET /torrents lists it.";

    public static ApiError ReleaseGone() => ApiError.Gone(ReleaseGoneMessage);

    private static async Task<bool> IsConfiguredAsync(IQBittorrentClient qBittorrent, CancellationToken ct) =>
        await qBittorrent.GetBaseUrlAsync(ct) is not null;

    /// <summary>Searches Prowlarr for the movie's code, as the movie page's search does, and holds each release in
    /// <paramref name="handoffs"/> for the movie under its <c>releaseId</c>, in place of those of its previous search.</summary>
    public static async Task<ApiOutcome<ReleaseSearch>> SearchReleasesAsync(
        int movieId,
        IMovieDetailQueryService details,
        IReleaseSearchService search,
        ApiHandoffCache handoffs,
        CancellationToken ct)
    {
        var outcome = await SearchReleasesAsync(movieId, int.MaxValue, details, search, handoffs, ct);
        return outcome.IsSuccess ? ApiOutcome.Ok(outcome.Value.Search) : outcome.Error;
    }

    /// <summary><see cref="SearchReleasesAsync(int, IMovieDetailQueryService, IReleaseSearchService, ApiHandoffCache, CancellationToken)"/>
    /// keeping only the <paramref name="max"/> releases with the most seeders: only those are held for a grab.
    /// <c>Total</c> is how many Prowlarr found.</summary>
    public static async Task<ApiOutcome<(ReleaseSearch Search, int Total)>> SearchReleasesAsync(
        int movieId,
        int max,
        IMovieDetailQueryService details,
        IReleaseSearchService search,
        ApiHandoffCache handoffs,
        CancellationToken ct)
    {
        if (await details.GetByIdAsync(movieId, ct) is not { } movie)
        {
            return ApiError.MovieNotFound(movieId);
        }
        if (string.IsNullOrWhiteSpace(movie.Code))
        {
            return ApiError.Unprocessable("The movie has no code to search for.");
        }
        if (!await search.IsConfiguredAsync(ct))
        {
            return ProwlarrUnavailable();
        }

        var result = await search.SearchAsync(movie.Code, ct);
        if (result.Releases is null)
        {
            return ApiError.BadGateway(result.ErrorMessage ?? "The Prowlarr search failed.");
        }

        var found = result.Releases.Take(max).ToList();
        var releases = handoffs.Replace(movieId, found).Zip(found, (handoff, release) => (Handoff: handoff, Release: release)).ToList();
        var answer = new ReleaseSearch(
            movieId,
            movie.Code,
            releases.Count == 0 ? null : releases.Min(r => r.Handoff.ExpiresAt).UtcDateTime,
            [.. releases.Select(r => ApiMappers.ToReleaseItem(r.Handoff, r.Release))],
            [.. result.DisabledIndexers.Select(ApiMappers.ToDisabledIndexer)]);
        return ApiOutcome.Ok((answer, result.Releases.Count));
    }

    /// <summary>Sends the release held under <paramref name="releaseId"/> for the movie to qBittorrent, as the movie
    /// page's Grab does, and uses the id up. The release is claimed (taken out of the cache) before the grab, so two
    /// concurrent calls with one id can't both send it. A grab that fails puts it back, so the id can be tried
    /// again. One that throws (a database vacuum, a cancelled request) does so only when qBittorrent wasn't asked yet, as it
    /// may already have the torrent otherwise. qBittorrent or the indexer failing is
    /// <see cref="ApiErrorKind.BadGateway"/>, something wrong with the release <see cref="ApiErrorKind.Unprocessable"/>.</summary>
    public static async Task<ApiOutcome<ReleaseGrab>> GrabAsync(
        int movieId,
        string? releaseId,
        IMovieDetailQueryService details,
        IQBittorrentClient qBittorrent,
        ITorrentGrabService grabs,
        ApiHandoffCache handoffs,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(releaseId))
        {
            return ApiError.Invalid("releaseId", ReleaseIdRequired);
        }
        if (await details.GetByIdAsync(movieId, ct) is not { } movie)
        {
            return ApiError.MovieNotFound(movieId);
        }
        if (handoffs.Find<ReleaseResourceDto>(releaseId, movieId) is not { } release)
        {
            return ReleaseGone();
        }
        // Before the grab, which would fetch a .torrent file from the indexer first.
        if (!await IsConfiguredAsync(qBittorrent, ct))
        {
            return QBittorrentUnavailable();
        }

        if (handoffs.Claim<ReleaseResourceDto>(releaseId, movieId) is not { } claim)
        {
            return ReleaseGone();
        }
        var sending = false;
        OperationResult result;
        try
        {
            result = await grabs.GrabAsync(movie, claim.Value, ct, () => sending = true);
        }
        catch
        {
            if (sending) claim.End(HandoffClaimState.Unknown);
            else claim.Restore();
            throw;
        }
        if (!result.Success)
        {
            claim.Restore();
            return ApiError.Refused(result);
        }
        claim.End(HandoffClaimState.Used);
        return ApiOutcome.Ok(new ReleaseGrab(movie.Id, movie.Code, release.Title, release.Indexer, release.Size));
    }

    /// <summary>The queue with qBittorrent's live progress copied on when it answers.</summary>
    public static async Task<QueueList> GetQueueAsync(ITorrentQueueService queue, CancellationToken ct)
    {
        var rows = await queue.GetActiveAsync(ct);
        var live = await queue.ApplyLiveProgressAsync(rows, ct);
        return new QueueList([.. rows.Select(r => ApiMappers.ToQueueItem(r))], live);
    }

    public static async Task<QueueStatus> GetQueueStatusAsync(ITorrentQueueService queue, CancellationToken ct) =>
        ApiMappers.ToQueueStatus(await queue.GetStatusAsync(ct));

    /// <summary>Takes up to <paramref name="maxIds"/> downloads out of the queue, as Activity &gt; Queue's Remove does:
    /// the torrent leaves qBittorrent with its downloaded data kept, and a taken-over torrent is only no longer
    /// tracked. Every id must be in the queue (a sorted or already removed download isn't), or nothing is
    /// removed. When qBittorrent doesn't remove some of them, or the torrent of a fresh grab hasn't shown up there yet, the others
    /// are still removed, and the <see cref="ApiErrorKind.BadGateway"/> lists both (<c>removed</c>, <c>unfollowed</c>,
    /// <c>failed</c>).</summary>
    public static async Task<ApiOutcome<QueueRemoval>> RemoveAsync(
        IReadOnlyList<int>? ids,
        int maxIds,
        ITorrentQueueService queue,
        IQBittorrentClient qBittorrent,
        CancellationToken ct)
    {
        if (ids is not { Count: > 0 } || ids.Count > maxIds)
        {
            return ApiError.Invalid("ids", $"ids must hold between 1 and {maxIds} queue ids.");
        }
        var distinct = ids.Distinct().ToList();
        var active = (await queue.GetActiveAsync(ct)).Select(r => r.Id).ToHashSet();
        var missing = distinct.Where(id => !active.Contains(id)).ToList();
        if (missing.Count > 0)
        {
            return ApiError.NotFound($"Not in the queue: {string.Join(", ", missing)}. Nothing was removed.");
        }
        if (!await IsConfiguredAsync(qBittorrent, ct))
        {
            return QBittorrentUnavailable();
        }

        var removal = await queue.RemoveAsync(distinct, ct);
        return removal.Success ? ApiOutcome.Ok(new QueueRemoval(removal.Removed, removal.Unfollowed)) : PartlyRemoved(removal);
    }

    /// <summary>The message names every id too, for the MCP tool error, which is text only.</summary>
    private static ApiError PartlyRemoved(TorrentQueueRemovalResult removal)
    {
        var failed = removal.Failed
            .Select(f => new QueueRemovalFailure(f.Id, ApiMappers.RedactPaths(f.Reason) ?? "qBittorrent didn't remove the torrent."))
            .ToList();
        var message = $"qBittorrent didn't remove {failed.Count} of {removal.Removed.Count + failed.Count} downloads; they are still in the queue: "
            + string.Join(" ", failed.GroupBy(f => f.Error).Select(g => $"{string.Join(", ", g.Select(f => f.Id))} ({g.Key})"));
        if (removal.Removed.Count > 0)
        {
            message += $" Removed: {string.Join(", ", removal.Removed)}.";
        }
        if (removal.Unfollowed.Count > 0)
        {
            message += $" Of these, taken over and so still in qBittorrent, only no longer followed: {string.Join(", ", removal.Unfollowed)}.";
        }
        return ApiError.BadGateway(message, new Dictionary<string, object?> { ["removed"] = removal.Removed, ["unfollowed"] = removal.Unfollowed, ["failed"] = failed });
    }

    /// <summary>Runs the qBittorrent sync now and answers the queue afterwards. <see cref="ApiErrorKind.BadGateway"/> when
    /// the sync didn't get through; the live progress, read separately after it, doesn't decide that.</summary>
    public static async Task<ApiOutcome<QueueList>> RefreshAsync(ITorrentQueueService queue, IQBittorrentClient qBittorrent, CancellationToken ct)
    {
        if (!await IsConfiguredAsync(qBittorrent, ct))
        {
            return QBittorrentUnavailable();
        }
        return await queue.RefreshAsync(ct)
            ? ApiOutcome.Ok(await GetQueueAsync(queue, ct))
            : ApiError.BadGateway("The sync with qBittorrent failed, so the queue wasn't refreshed.");
    }

    /// <summary>An ISO-8601 time as UTC (one without an offset is taken as UTC), null for none, or why it isn't
    /// one.</summary>
    public static ApiOutcome<DateTime?> ParseSince(string? since)
    {
        if (string.IsNullOrWhiteSpace(since))
        {
            return ApiOutcome.Ok<DateTime?>(null);
        }
        return DateTimeOffset.TryParse(since.Trim(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var parsed)
            ? ApiOutcome.Ok<DateTime?>(parsed.UtcDateTime)
            : ApiError.Invalid("since", "since must be an ISO-8601 date and time, e.g. 2024-05-01T12:00:00Z.");
    }

    /// <summary>The download history, newest grab first; with <paramref name="since"/>, only downloads that left the
    /// queue (were sorted or removed) after it.</summary>
    public static async Task<ApiOutcome<Page<HistoryItem>>> GetHistoryAsync(
        string? since,
        int? skip,
        int? take,
        ITorrentHistoryService history,
        CancellationToken ct)
    {
        var after = ParseSince(since);
        var pagingValid = ApiPaging.TryResolve(skip, take, out var resolvedSkip, out var resolvedTake, out var errors);
        if (after.Error is { FieldErrors: { } sinceErrors })
        {
            foreach (var (field, messages) in sinceErrors)
            {
                errors[field] = messages;
            }
        }
        if (!pagingValid || after.Error is not null)
        {
            return ApiError.Invalid(errors);
        }

        var range = await history.GetRangeAsync(resolvedSkip, resolvedTake, after.Value, ct);
        return ApiOutcome.Ok(new Page<HistoryItem>([.. range.Rows.Select(r => ApiMappers.ToHistoryItem(r))], range.TotalCount, resolvedSkip, resolvedTake));
    }

    /// <summary>The movies removed from the library, newest first.</summary>
    public static async Task<ApiOutcome<Page<DeletedMovieItem>>> GetDeletedAsync(int? skip, int? take, IDeletedMovieService deleted, CancellationToken ct)
    {
        if (!ApiPaging.TryResolve(skip, take, out var resolvedSkip, out var resolvedTake, out var errors))
        {
            return ApiError.Invalid(errors);
        }
        var range = await deleted.GetRangeAsync(resolvedSkip, resolvedTake, ct);
        return ApiOutcome.Ok(new Page<DeletedMovieItem>([.. range.Movies.Select(m => ApiMappers.ToDeletedMovieItem(m))], range.TotalCount, resolvedSkip, resolvedTake));
    }

    public const string DefaultTorrentStatus = "all";

    /// <summary>The status filter names <see cref="ListTorrentsAsync"/> takes.</summary>
    public static readonly IReadOnlyDictionary<string, ClientTorrentStatus> TorrentStatuses =
        new Dictionary<string, ClientTorrentStatus>(StringComparer.OrdinalIgnoreCase)
        {
            ["all"] = ClientTorrentStatus.All,
            ["downloading"] = ClientTorrentStatus.Downloading,
            ["finished"] = ClientTorrentStatus.Finished,
            ["paused"] = ClientTorrentStatus.Paused,
            ["error"] = ClientTorrentStatus.Error,
        };

    /// <summary>Every torrent in qBittorrent, newest added first, as Activity &gt; Torrents lists them:
    /// <paramref name="status"/> filters by state group, <paramref name="tracked"/> by whether a queue download follows
    /// the torrent.</summary>
    public static async Task<ApiOutcome<Page<ClientTorrentItem>>> ListTorrentsAsync(
        string? status,
        bool? tracked,
        int? skip,
        int? take,
        ITorrentTakeoverService takeover,
        IQBittorrentClient qBittorrent,
        CancellationToken ct)
    {
        var pagingValid = ApiPaging.TryResolve(skip, take, out var resolvedSkip, out var resolvedTake, out var errors);
        if (!TorrentStatuses.TryGetValue(string.IsNullOrWhiteSpace(status) ? DefaultTorrentStatus : status.Trim(), out var statusFilter))
        {
            errors["status"] = [$"status must be one of {string.Join(", ", TorrentStatuses.Keys)}."];
        }
        if (!pagingValid || errors.Count > 0)
        {
            return ApiError.Invalid(errors);
        }
        if (!await IsConfiguredAsync(qBittorrent, ct))
        {
            return QBittorrentUnavailable();
        }

        var list = await takeover.ListAsync(ct);
        if (!list.Success)
        {
            return ApiError.BadGateway(list.ErrorMessage ?? "qBittorrent couldn't be reached.");
        }

        var query = new ClientTorrentQuery(
            Status: statusFilter,
            Tracking: tracked switch
            {
                true => ClientTorrentTracking.Tracked,
                false => ClientTorrentTracking.NotTracked,
                null => ClientTorrentTracking.All,
            });
        var matching = query.Apply(list.Torrents);
        return ApiOutcome.Ok(new Page<ClientTorrentItem>(
            [.. matching.Skip(resolvedSkip).Take(resolvedTake).Select(ApiMappers.ToClientTorrentItem)],
            matching.Count,
            resolvedSkip,
            resolvedTake));
    }

    /// <summary>Takes a finished qBittorrent torrent over for the movie <paramref name="code"/> names (matched as in
    /// /movies/status; an untracked code is added as wanted, as add_movie does), so it can be sorted.
    /// qBittorrent is only read. A torrent already followed answers its existing download.</summary>
    public static async Task<ApiOutcome<QueueItem>> TakeOverAsync(
        string? hash,
        string? code,
        ILibraryCodeMatcher matcher,
        ITorrentTakeoverService takeover,
        IQBittorrentClient qBittorrent,
        ITorrentQueueService queue,
        CancellationToken ct)
    {
        var errors = new Dictionary<string, string[]>();
        if (string.IsNullOrWhiteSpace(hash))
        {
            errors["hash"] = [HashRequired];
        }
        var validCode = await ApiMovieWriteOperations.ValidateCodeAsync(code, matcher, ct);
        if (validCode.Error is { FieldErrors: { } codeErrors })
        {
            foreach (var (field, messages) in codeErrors)
            {
                errors[field] = messages;
            }
        }
        if (errors.Count > 0 || !validCode.IsSuccess)
        {
            return ApiError.Invalid(errors);
        }
        if (!await IsConfiguredAsync(qBittorrent, ct))
        {
            return QBittorrentUnavailable();
        }

        var result = await takeover.TakeOverAsync(hash!.Trim(), validCode.Value, ct);
        if (!result.Success || result.TorrentDownloadId is not { } downloadId)
        {
            var message = ApiMappers.RedactPaths(result.ErrorMessage) ?? "The torrent couldn't be taken over.";
            return result.FailureKind switch
            {
                TorrentTakeoverFailure.Unreachable => ApiError.BadGateway(message),
                TorrentTakeoverFailure.NotFound => ApiError.NotFound(message),
                TorrentTakeoverFailure.Invalid => ApiError.Invalid("", message),
                _ => ApiError.Unprocessable(message),
            };
        }

        return (await queue.GetActiveAsync(ct)).FirstOrDefault(r => r.Id == downloadId) is { } row
            ? ApiOutcome.Ok(ApiMappers.ToQueueItem(row))
            : ApiError.NotFound($"Download {downloadId} is no longer in the queue.");
    }
}
