using Javbuddy.Services.Javinizer;

namespace Javbuddy.Services.Torrents.SortWizard;

/// <summary>Step 5 of the TorrentSort wizard: validating the reviewed results and fetching the
/// organize preview for each active one.</summary>
public sealed class PreviewStep(WizardSession session, ITorrentSortService torrentSortService)
{
    public Dictionary<string, OrganizePreviewResponseDto> Previews { get; } = new();
    public bool Previewing { get; private set; }
    public string? PreviewError { get; private set; }

    /// <summary>The job used a profile that has been deleted, so javinizer-go's own settings apply.</summary>
    public bool ProfileMissing { get; private set; }
    public bool FixingLayout { get; private set; }
    public string? FixLayoutError { get; private set; }

    public void ClearError() => PreviewError = null;

    /// <summary>Fixes these javinizer-go settings for the job, then fetches the previews again.</summary>
    public async Task FixLayoutAsync(IReadOnlyCollection<string> settings, CancellationToken ct = default)
    {
        if (FixingLayout) return;

        FixingLayout = true;
        FixLayoutError = null;
        session.NotifyStateChanged();

        try
        {
            var result = await torrentSortService.FixLayoutAsync(session.TorrentDownloadId, settings, ct);
            if (result.Success)
            {
                await GoToPreviewAsync(ct);
            }
            else
            {
                FixLayoutError = result.ErrorMessage ?? "javinizer-go rejected the change.";
            }
        }
        finally
        {
            FixingLayout = false;
            session.NotifyStateChanged();
        }
    }

    public async Task GoToPreviewAsync(CancellationToken ct = default)
    {
        if (session.JobData?.Results is null) return;

        var activeResults = session.JobData.Results.Values.Where(r => !session.IsExcluded(r)).ToList();
        if (activeResults.Count == 0)
        {
            session.ReviewError = "No active files to preview. All files are excluded.";
            session.NotifyStateChanged();
            return;
        }

        var unresolvable = activeResults.FirstOrDefault(r => !r.IsMatched);
        if (unresolvable is not null)
        {
            session.ReviewError = $"The file \"{TorrentSortPreviewHelper.GetFileName(unresolvable.FilePath)}\" could not be matched. Please fix the match code or exclude it before continuing to preview.";
            session.NotifyStateChanged();
            return;
        }

        if (session.ActorConflicts.Count > 0)
        {
            session.ReviewError = $"Decide who {string.Join(", ", session.ActorConflicts.Select(c => $"\"{c.ScrapedName}\"").Distinct())} is before continuing. javinizer-go doesn't organize the movie until then.";
            session.NotifyStateChanged();
            return;
        }

        Previewing = true;
        session.ReviewError = null;
        PreviewError = null;
        FixLayoutError = null;
        Previews.Clear();
        session.NotifyStateChanged();

        var job = await torrentSortService.PollJobAsync(session.TorrentDownloadId, includeData: false, ct);
        ProfileMissing = job?.Data?.ProfileMissing == true;

        foreach (var r in activeResults)
        {
            var result = await torrentSortService.PreviewAsync(session.TorrentDownloadId, r.ResultId, session.Destination, ct);
            if (!result.Success || result.Data is null)
            {
                PreviewError = result.ErrorMessage ?? $"Preview failed for {TorrentSortPreviewHelper.GetFileName(r.FilePath)}.";
                Previewing = false;
                session.NotifyStateChanged();
                return;
            }

            Previews[r.ResultId] = result.Data;
        }

        Previewing = false;
        session.Step = WizardStep.Preview;
        session.NotifyStateChanged();
    }
}
