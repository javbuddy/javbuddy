using Javbuddy.Services.Infrastructure;

namespace Javbuddy.Services.Torrents.SortWizard;

/// <summary>The Result section once the movie is sorted: previewing and confirming deletion of the
/// source download folder after a successful organize.</summary>
public sealed class CleanupStep(WizardSession session, ITorrentSortService torrentSortService, ILogger logger)
{
    /// <summary>Set once the Done step has asked the service whether deleting is safe.</summary>
    public bool EligibilityChecked { get; private set; }

    /// <summary>Why deleting the torrent's files isn't offered (not yet sorted / no video in the library folder);
    /// null when it is allowed or not yet checked.</summary>
    public string? CleanupBlockedReason { get; private set; }

    public bool CleanupAllowed => EligibilityChecked && CleanupBlockedReason is null;

    public async Task EnsureEligibilityCheckedAsync(CancellationToken ct = default)
    {
        if (EligibilityChecked || checking) return;
        checking = true;
        try
        {
            var result = await torrentSortService.CheckCleanupAllowedAsync(session.TorrentDownloadId, ct);
            CleanupBlockedReason = result.Success ? null : result.ErrorMessage ?? "Deleting isn't safe yet.";
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError(ex, "Checking whether the files of torrent download {TorrentDownloadId} can be deleted failed", session.TorrentDownloadId);
            CleanupBlockedReason = $"Couldn't verify the movie is in your library: {ex.Message}";
        }
        finally
        {
            checking = false;
        }

        EligibilityChecked = true;
        session.NotifyStateChanged();
    }

    private bool checking;

    /// <summary>Asks again after a refusal, e.g. once the user has fixed up the library folder by hand.</summary>
    public Task RecheckEligibilityAsync(CancellationToken ct = default)
    {
        if (checking) return Task.CompletedTask;
        EligibilityChecked = false;
        CleanupBlockedReason = null;
        session.NotifyStateChanged();
        return EnsureEligibilityCheckedAsync(ct);
    }

    public bool CleanupPreviewActive { get; private set; }
    public bool PreviewingCleanup { get; private set; }
    public string? CleanupPreviewError { get; private set; }
    public string? CleanupPreviewResolvedPath { get; private set; }
    public List<string>? CleanupPreviewEntries { get; private set; }
    public bool CleaningUp { get; private set; }
    public string? CleanupError { get; private set; }
    public bool CleanupSucceeded { get; private set; }

    /// <summary>True for a torrent added to qBittorrent outside Javbuddy (taken over from Activity &gt; Torrents): the
    /// user may still be seeding it by hand, so deleting it needs <see cref="ExternalTorrentAcknowledged"/> as well.</summary>
    public bool RequiresExternalAcknowledgement => session.Torrent?.AddedOutsideJavbuddy == true;

    /// <summary>The extra confirmation for a torrent added outside Javbuddy; reset whenever the preview is cancelled.</summary>
    public bool ExternalTorrentAcknowledged { get; set; }

    /// <summary>What the preview warned about: files that may be the only copy. Deleting them needs
    /// <see cref="WarningAcknowledged"/>.</summary>
    public TorrentCleanupWarning? CleanupWarning { get; private set; }

    /// <summary>The user's confirmation of <see cref="CleanupWarning"/>; reset with every new preview.</summary>
    public bool WarningAcknowledged { get; set; }

    public bool CanConfirmCleanup => !CleaningUp
        && (!RequiresExternalAcknowledgement || ExternalTorrentAcknowledged)
        && (CleanupWarning is null || WarningAcknowledged);

    public async Task StartCleanupPreviewAsync(CancellationToken ct = default)
    {
        CleanupPreviewActive = true;
        PreviewingCleanup = true;
        CleanupPreviewError = null;
        CleanupError = null;
        CleanupPreviewResolvedPath = null;
        CleanupPreviewEntries = null;
        CleanupWarning = null;
        WarningAcknowledged = false;
        session.NotifyStateChanged();

        var result = await torrentSortService.PreviewCleanupAsync(session.TorrentDownloadId, ct);

        PreviewingCleanup = false;
        if (!result.Success)
        {
            CleanupPreviewError = result.ErrorMessage ?? "Could not list the files to delete.";
            session.NotifyStateChanged();
            return;
        }

        CleanupPreviewResolvedPath = result.ResolvedPath;
        CleanupPreviewEntries = result.EntryPaths;
        CleanupWarning = result.Warning;
        session.NotifyStateChanged();
    }

    public void CancelCleanupPreview()
    {
        CleanupPreviewActive = false;
        PreviewingCleanup = false;
        CleanupPreviewError = null;
        CleanupPreviewResolvedPath = null;
        CleanupPreviewEntries = null;
        CleanupWarning = null;
        WarningAcknowledged = false;
        ExternalTorrentAcknowledged = false;
        session.NotifyStateChanged();
    }

    public async Task ConfirmCleanupAsync(CancellationToken ct = default)
    {
        if (!CleanupPreviewActive || !CanConfirmCleanup) return;

        CleaningUp = true;
        CleanupError = null;
        session.NotifyStateChanged();

        TorrentCleanupResult result;
        try
        {
            result = await torrentSortService.CleanupSourceAsync(session.TorrentDownloadId, WarningAcknowledged ? CleanupWarning : null, ct);
        }
        catch (DatabaseMaintenanceException ex)
        {
            result = new TorrentCleanupResult(false, ex.Message);
        }

        CleaningUp = false;
        if (!result.Success)
        {
            // The files on show are out of date: list them again, with the warning as it is now.
            if (result.NeedsAcknowledgement) await StartCleanupPreviewAsync(ct);
            CleanupError = result.ErrorMessage ?? "Cleanup failed.";
            session.NotifyStateChanged();
            return;
        }

        CleanupPreviewActive = false;
        CleanupPreviewResolvedPath = null;
        CleanupPreviewEntries = null;
        CleanupWarning = null;
        WarningAcknowledged = false;
        CleanupSucceeded = true;
        session.NotifyStateChanged();
    }
}
