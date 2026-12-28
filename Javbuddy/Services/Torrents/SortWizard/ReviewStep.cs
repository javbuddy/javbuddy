using Javbuddy.Services.Common;
using Javbuddy.Services.Javinizer;

namespace Javbuddy.Services.Torrents.SortWizard;

/// <summary>The Match section of the sort page: correcting a match, leaving a movie out and the poster/cover/screenshot
/// actions, plus re-pulling job data from javinizer-go.</summary>
/// <param name="onJobChanged">Works out the result again.</param>
public sealed class ReviewStep(WizardSession session, ITorrentSortService torrentSortService, Func<CancellationToken, Task> onJobChanged)
{
    public Dictionary<string, string> FixMatchInputs { get; } = new();
    public HashSet<string> Excluding { get; } = new();
    public HashSet<string> Rescraping { get; } = new();
    public HashSet<string> UpdatingScreenshots { get; } = new();
    public bool BulkExcluding { get; private set; }
    public bool ShowExcludedList { get; set; }
    public bool RefreshingJobData { get; private set; }
    public bool ResolvingActorConflict { get; private set; }

    public string GetFixMatchInput(string resultId) =>
        FixMatchInputs.GetValueOrDefault(resultId, "");

    public void SetFixMatchInput(string resultId, string val) =>
        FixMatchInputs[resultId] = val;

    /// <summary>Has javinizer-go look up the movie under the code entered for it, for every file of it.</summary>
    public Task FixMatchAsync(SortMatch match, CancellationToken ct = default)
    {
        var code = GetFixMatchInput(match.Id).Trim();
        return code.Length == 0 ? Task.CompletedTask : ForEachFileAsync(match, Rescraping, "Looking up the movie failed.",
            resultId => torrentSortService.RescrapeAsync(session.TorrentDownloadId, resultId, code, ct), ct);
    }

    /// <summary>Leaves the movie out of the sort. Its files stay in the download.</summary>
    public Task ExcludeAsync(SortMatch match, CancellationToken ct = default) =>
        ForEachFileAsync(match, Excluding, "Leaving it out failed.",
            resultId => torrentSortService.ExcludeResultAsync(session.TorrentDownloadId, resultId, ct), ct);

    private async Task ForEachFileAsync(SortMatch match, HashSet<string> busy, string failure, Func<string, Task<OperationResult>> action, CancellationToken ct)
    {
        if (!busy.Add(match.Id)) return;
        session.ReviewError = null;
        session.NotifyStateChanged();

        string? error = null;
        foreach (var result in match.Results)
        {
            var outcome = await action(result.ResultId);
            if (outcome.Success) continue;
            error = outcome.ErrorMessage ?? failure;
            break;
        }

        // Also after an error: some of the files may have been changed.
        await RefreshJobDataAsync(ct);
        session.ReviewError = error;
        busy.Remove(match.Id);
        session.NotifyStateChanged();
    }

    public async Task ExcludeAllFailedAsync(CancellationToken ct = default)
    {
        if (session.JobData?.Results is null) return;
        BulkExcluding = true;
        session.ReviewError = null;
        session.NotifyStateChanged();

        var failedResults = session.Matches.Where(m => !m.IsMatched).SelectMany(m => m.Results).ToList();

        foreach (var r in failedResults)
        {
            await torrentSortService.ExcludeResultAsync(session.TorrentDownloadId, r.ResultId, ct);
        }

        await RefreshJobDataAsync(ct);
        BulkExcluding = false;
        session.NotifyStateChanged();
    }

    /// <summary>Sets the poster via javinizer-go's own dedicated poster-from-url endpoint rather
    /// than the generic whole-movie PATCH used by the other screenshot actions. Confirmed directly
    /// against a real javinizer-go instance: the generic PATCH updates PosterUrl but leaves
    /// CroppedPosterUrl stale, and javinizer-go's own review UI displays CroppedPosterUrl in
    /// preference to PosterUrl — so a poster picked via the generic PATCH looked unchanged there even
    /// though PosterUrl itself was correct. The dedicated endpoint downloads the image server-side and
    /// regenerates CroppedPosterUrl (and clears ShouldCropPoster/crop geometry itself), matching what
    /// javinizer-go's own "set poster from URL" UI action does.</summary>
    public async Task SetPosterFromScreenshotAsync(string resultId, string screenshotUrl, CancellationToken ct = default)
    {
        var movie = session.JobData?.Results?.Values.FirstOrDefault(r => r.ResultId == resultId)?.Movie;
        if (movie is null) return;

        var busyKey = $"{resultId}:{screenshotUrl}";
        UpdatingScreenshots.Add(busyKey);
        session.ReviewError = null;
        session.NotifyStateChanged();

        var result = await torrentSortService.SetPosterFromUrlAsync(session.TorrentDownloadId, resultId, screenshotUrl, ct);
        if (!result.Success)
        {
            session.ReviewError = result.ErrorMessage ?? "Failed to update poster.";
        }
        else
        {
            await RefreshJobDataAsync(ct);
        }

        UpdatingScreenshots.Remove(busyKey);
        session.NotifyStateChanged();
    }

    public async Task SetCoverFromScreenshotAsync(string resultId, string screenshotUrl, CancellationToken ct = default) =>
        await ApplyScreenshotActionAsync(resultId, screenshotUrl, clone => clone.CoverUrl = screenshotUrl, ct);

    public async Task RemoveScreenshotAsync(string resultId, string screenshotUrl, CancellationToken ct = default) =>
        await ApplyScreenshotActionAsync(resultId, screenshotUrl, clone => clone.ScreenshotUrls?.Remove(screenshotUrl), ct);

    private async Task ApplyScreenshotActionAsync(string resultId, string screenshotUrl, Action<MovieViewDto> mutate, CancellationToken ct)
    {
        var live = session.JobData?.Results?.Values.FirstOrDefault(r => r.ResultId == resultId);
        if (live?.Movie is not { } movie) return;

        var busyKey = $"{resultId}:{screenshotUrl}";
        UpdatingScreenshots.Add(busyKey);
        session.ReviewError = null;
        session.NotifyStateChanged();

        var clone = TorrentSortEditingHelper.Clone(movie);
        mutate(clone);

        var result = await torrentSortService.UpdateResultAsync(session.TorrentDownloadId, resultId, clone, ct,
            TorrentSortEditingHelper.MovieRevisions(session.JobData, live));
        if (!result.Success)
        {
            session.ReviewError = result.ErrorMessage ?? "Failed to update screenshot.";
        }
        else
        {
            await RefreshJobDataAsync(ct);
        }

        UpdatingScreenshots.Remove(busyKey);
        session.NotifyStateChanged();
    }

    /// <summary>Applies the user's decision on a conflict, a <see cref="JavinizerConflictResolution"/>.</summary>
    public async Task ResolveActorConflictAsync(SortActorConflict conflict, string resolution, int? targetActressId = null, CancellationToken ct = default)
    {
        if (ResolvingActorConflict) return;
        ResolvingActorConflict = true;
        session.ReviewError = null;
        session.NotifyStateChanged();

        var result = await torrentSortService.ResolveActorConflictAsync(conflict.Id, resolution, targetActressId, ct);
        // Also after a refusal: the conflict may have been settled in javinizer-go meanwhile.
        await RefreshJobDataAsync(ct);
        if (!result.Success && session.ActorConflicts.Any(c => c.Id == conflict.Id))
        {
            session.ReviewError = result.ErrorMessage ?? "javinizer-go didn't accept the decision.";
        }

        ResolvingActorConflict = false;
        session.NotifyStateChanged();
    }

    public Task<JavinizerActressSearchResult> SearchActressesAsync(string query, CancellationToken ct = default) =>
        torrentSortService.SearchActressesAsync(query, ct);

    public async Task RefreshJobDataAsync(CancellationToken ct = default)
    {
        session.ActorConflicts = await torrentSortService.SettleActorConflictsAsync(session.TorrentDownloadId, ct);
        var poll = await torrentSortService.PollJobAsync(session.TorrentDownloadId, includeData: true, ct);
        session.JobDataOutdated = !poll.Success || poll.Data is null;
        if (poll.Success && poll.Data is not null)
        {
            session.JobData = poll.Data;
            session.NotifyStateChanged();
            await onJobChanged(ct);
        }
    }

    /// <summary>Manually re-pulls job data from javinizer-go for the page's "Refresh" button,
    /// so external edits made via "Edit in javinizer-go" show up without starting over.
    /// Unlike RefreshJobDataAsync, this reports failures via ReviewError since it isn't chained after
    /// another action that already surfaces its own error.</summary>
    public async Task RefreshReviewAsync(CancellationToken ct = default)
    {
        RefreshingJobData = true;
        session.ReviewError = null;
        session.NotifyStateChanged();

        session.ActorConflicts = await torrentSortService.SettleActorConflictsAsync(session.TorrentDownloadId, ct);

        var poll = await torrentSortService.PollJobAsync(session.TorrentDownloadId, includeData: true, ct);
        if (poll.Success && poll.Data is not null)
        {
            session.JobData = poll.Data;
            session.JobDataOutdated = false;
            await onJobChanged(ct);
        }
        else
        {
            session.ReviewError = poll.ErrorMessage ?? "Could not refresh from javinizer-go.";
        }

        RefreshingJobData = false;
        session.NotifyStateChanged();
    }
}
