using Javbuddy.Models;
using Javbuddy.Services.Javinizer;
using Javbuddy.Services.Torrents;
using Javbuddy.Services.Torrents.SortQueue;

namespace Javbuddy.Services.Api;

/// <summary>Sorting a finished download into the library, as Quick sort on Activity &gt; Queue does. Only the MCP tool
/// <c>sort_download</c> uses it: the JSON API has no route that sorts. Where the files go, what keeps seeding and whether the
/// download is deleted is up to the user's settings.</summary>
public static class ApiSortOperations
{
    private const string NothingDone = "Nothing was moved or queued.";

    /// <summary>The most codes of a pack's movies a warning names.</summary>
    private const int MaxOwnedCodes = 10;

    /// <summary>Checks the download again and adds it to the sort queue if it is ready. Any other download is left as it is, and
    /// the error says what is going on and everything the user has to settle. Starts no lookup, except for the rest of a pack that
    /// javinizer-go has partly organized by itself (see <see cref="SortReadinessService"/>).</summary>
    public static async Task<ApiOutcome<DownloadSort>> SortAsync(
        int id,
        ITorrentQueueService queue,
        ISortQueueService sorts,
        ISortReadinessService readiness,
        SortReadinessTracker tracker,
        IReadOnlyList<DestinationAlias> destinations,
        CancellationToken ct)
    {
        // First: the check takes one that is being sorted for one that is being looked up.
        var (download, error) = await FindSortableAsync(id, queue, sorts, ct);
        if (download is null) return error!;

        var result = await readiness.SortAsync(id, ct);
        if (result is SortAttempt { Queued: { } request } attempt)
        {
            return ApiOutcome.Ok(new DownloadSort(
                id,
                download.MovieCode,
                DestinationName(request.Destination, destinations),
                request.DeleteAfterwards,
                request.KeepSeeding is not null,
                // Asked now: the check can take a while, in which the user may have opened the page.
                DescribeReservations(attempt, tracker.IsOpen(id))));
        }

        // Another call, the web UI or automatic sorting may have been faster.
        (download, error) = await FindSortableAsync(id, queue, sorts, ct);
        return download is null ? error! : WhyNotReady(download, result.ErrorMessage, (result as SortAttempt)?.Readiness);
    }

    /// <summary>The download if only the checks can still keep it from being sorted, else why it can't be.</summary>
    private static async Task<(TorrentDownload? Download, ApiError? Error)> FindSortableAsync(int id, ITorrentQueueService queue, ISortQueueService sorts, CancellationToken ct)
    {
        if (await queue.FindAsync(id, ct) is not { } download) return (null, ApiError.NotFound($"No download has the id {id}."));

        var name = NameOf(download);
        if (download.SortedAt is not null) return (null, ApiError.Conflict($"{name} was already sorted and is in the download history. {NothingDone}"));
        if (download.RemovedFromClientAt is not null) return (null, ApiError.Conflict($"{name} was removed from the queue, so Javbuddy can't sort it. {NothingDone}"));

        var sort = await sorts.FindAsync(id, ct);
        return sort?.Stage switch
        {
            SortStage.Waiting => (null, ApiError.Conflict($"{name} is already in the sort queue, waiting for its turn. It wasn't added again.")),
            SortStage.Merging or SortStage.Organizing or SortStage.Deleting => (null, ApiError.Conflict($"{name} is being sorted right now. It wasn't added again.")),
            SortStage.Failed => (null, ApiError.Unprocessable(
                $"{name} needs the user: sorting it failed. {Sentences([sort.Error ?? ApiMappers.SortFailed], download, sort.Destination)} Activity > Queue in the web UI has Try again and Review for it. {NothingDone}")),
            _ when SortQueueRow.IsFinished(download) => (download, null),
            _ when download.Status == TorrentDownloadStatus.Error => (null, ApiError.Unprocessable(
                $"{name} has an error, so it can't be sorted: {Sentences([download.ErrorMessage ?? "qBittorrent doesn't say which."], download, null)} {NothingDone}")),
            _ => (null, ApiError.Conflict($"{name} hasn't finished downloading, so it can't be sorted yet. {NothingDone}")),
        };
    }

    private static ApiError WhyNotReady(TorrentDownload download, string? refusal, SortReadiness? readiness)
    {
        var name = NameOf(download);
        var questions = Sentences(readiness?.Questions ?? [], download, readiness?.Destination);
        return readiness?.State switch
        {
            SortReadinessState.NotLookedUp => NotLookedUp("isn't looked up, so Javbuddy can't check whether it can be sorted."),
            // The lookup never started, so there is nothing to check later either.
            SortReadinessState.Unavailable when readiness.JobId is null => NotLookedUp($"isn't looked up: the last try failed. {questions}"),
            SortReadinessState.LookingUp => ApiError.Conflict($"{name} is still being looked up in javinizer-go. Try again in a minute. {NothingDone}"),
            SortReadinessState.NeedsYou => ApiError.Unprocessable($"{name} needs the user: {questions}{(readiness.Questions is [SortReadinessService.NoDestination] ? "" : " The user can review it in the web UI, under Activity > Queue.")} {NothingDone}"),
            SortReadinessState.Unavailable => ApiError.BadGateway($"{name} couldn't be checked, so it wasn't sorted. {questions} Try again later, or look at it in the web UI, under Activity > Queue. {NothingDone}"),
            // It passed, but changed before it was queued.
            _ => ApiError.Conflict($"{name} wasn't sorted: {Sentences([refusal ?? "It changed in the meantime."], download, readiness?.Destination)} {NothingDone}"),
        };

        ApiError NotLookedUp(string why) => ApiError.Conflict(
            $"The movie of {char.ToLowerInvariant(name[0])}{name[1..]} {why} \"Get finished downloads ready\" in Settings > Automatic sorting looks finished downloads up"
            + $"{(download.AddedOutsideJavbuddy ? ", but not a torrent the user added to qBittorrent, like this one. For it, press Look up in Activity > Queue." : "; the user can also press Look up in Activity > Queue.")} {NothingDone}");
    }

    /// <summary>Another program's message may have no full stop.</summary>
    private static string Sentences(IReadOnlyList<string> questions, TorrentDownload download, string? destination) =>
        string.Join(" ", ApiMappers.ToSortQuestions(questions, download, destination).Select(q => q.TrimEnd() is { Length: > 0 } text && !".?!…".Contains(text[^1]) ? $"{text}." : q.TrimEnd()));

    private static string NameOf(TorrentDownload download) => $"Download {download.Id} ({download.MovieCode})";

    /// <summary>What the user calls the destination. Its path is the server's and stays out.</summary>
    private static string DestinationName(string destination, IReadOnlyList<DestinationAlias> aliases)
    {
        static string Trimmed(string path) => path.Trim().TrimEnd('/', '\\');

        var path = Trimmed(destination);
        return aliases.FirstOrDefault(a => Trimmed(a.Path) == path)?.Name
            ?? path.Split('/', '\\').LastOrDefault(part => part.Length > 0)
            ?? "Other";
    }

    /// <summary>What keeps Javbuddy from sorting such a download by itself. The caller asked for it, so it is sorted all the
    /// same.</summary>
    private static string? DescribeReservations(SortAttempt attempt, bool isOpen)
    {
        List<string> sentences = [];
        if (attempt.Reservations.Contains(SortReservation.Owned))
        {
            var codes = attempt.Readiness.OwnedCodes;
            var named = string.Join(", ", codes.Take(MaxOwnedCodes));
            // javinizer-go refuses to replace a video unless the request says so, and Javbuddy's never does (docs/video-collision-policy.md
            // in javinizer-go). The poster is Javbuddy's own doing, right after the sort (docs/local-library-format.md, Landscape posters).
            sentences.Add($"{(codes.Count > MaxOwnedCodes ? $"{named} and {codes.Count - MaxOwnedCodes} more" : named)} {(codes.Count == 1 ? "is" : "are")} in the library already. "
                + "No video there is replaced: the new one is added next to it, or the sort fails if its file name is taken. The .nfo file there may be rewritten, and a landscape poster.jpg replaced with a portrait crop.");
        }

        var byHand = attempt.Reservations.Contains(SortReservation.AddedByHand);
        var excluded = attempt.Reservations.Contains(SortReservation.ExcludedIndexer);
        if (byHand) sentences.Add("The user added this torrent to qBittorrent, and Javbuddy leaves sorting those to them.");
        if (excluded) sentences.Add("In Settings > Automatic sorting, downloads from its indexer are left to the user.");
        if ((byHand || excluded) && attempt.Queued?.KeepSeeding is null)
        {
            sentences.Add("If it has to keep seeding, it can't once its files are moved.");
        }

        if (attempt.Reservations.Contains(SortReservation.TakenOut)) sentences.Add("It was taken out of the sort queue before.");
        if (isOpen) sentences.Add("Its sort page is open in the web UI, so the user may be working on it.");
        return sentences.Count > 0 ? string.Join(" ", sentences) : null;
    }
}
