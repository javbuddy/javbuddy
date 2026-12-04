using Javbuddy.Data;
using Javbuddy.Services.Infrastructure;
using Javbuddy.Services.QBittorrent;
using Javbuddy.Services.Torrents;
using Microsoft.EntityFrameworkCore;

namespace Javbuddy.Services.Tasks;

/// <summary>Reconciles TorrentDownload rows against qBittorrent's live torrent list: fills in
/// the Hash for freshly-grabbed rows (correlated by the movie-code tag set at grab time — see
/// TorrentGrabService), updates progress/speed/ETA/status for already-matched rows, and marks a
/// row RemovedFromClientAt once qBittorrent no longer reports it (in the configured category or, for a torrent taken
/// over from Activity &gt; Torrents, looked up by hash outside it) — which is what keeps Activity
/// &gt; History accurate even after a torrent is removed or the app restarts. Runs on the
/// existing shared 1-minute ScheduledTaskHostedService loop, so — regardless of GetInterval below
/// — this effectively runs at most once a minute automatically; the Activity &gt; Queue page also
/// triggers it on demand via its Refresh button (same "run now" pattern as System &gt; Tasks),
/// and separately live-polls qBittorrent directly for sub-minute progress while it's open.</summary>
public class QBittorrentSyncTask(IQBittorrentClient qBittorrentClient, IDbContextFactory<AppDbContext> dbFactory, IConfiguration configuration, TorrentChangeNotifier changeNotifier) : IScheduledTask
{
    private static readonly TimeSpan DefaultInterval = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan MinimumInterval = TimeSpan.FromSeconds(10);

    private readonly IQBittorrentClient qBittorrentClient = qBittorrentClient;
    private readonly IDbContextFactory<AppDbContext> dbFactory = dbFactory;
    private readonly IConfiguration configuration = configuration;
    private readonly TorrentChangeNotifier changeNotifier = changeNotifier;

    public const string TaskName = "qBittorrent Sync";

    public string Name => TaskName;

    public string Description =>
        "Reconciles tracked torrent downloads against qBittorrent's live torrent list — fills in hashes, " +
        "progress, and removal status for Activity > Queue.";

    // Runs every ~10-30s rather than the hours/minutes-scale interval System > Tasks is meant
    // for — keep it off that page (Activity > Queue is where its effects actually show up).
    public bool ShowInTasksUi => false;

    // Runs on essentially every tick of the shared 1-minute scheduler loop — a ScheduledTaskRun
    // row and a "Running scheduled task" log line for every single run would just be noise.
    public bool RecordRunHistory => false;

    public TimeSpan GetInterval() =>
        EnvConfig.GetInterval(configuration, "QBittorrent:SyncIntervalSeconds", TimeSpan.FromSeconds, DefaultInterval, MinimumInterval);

    public async Task<string?> RunAsync(CancellationToken ct, IProgress<TaskProgress> progress)
    {
        var liveResult = await qBittorrentClient.GetTorrentsAsync(ct);
        if (!liveResult.Success)
        {
            // An unreachable/failing qBittorrent says nothing about which torrents exist — reconciling
            // against an empty list would mark every tracked row removed, permanently.
            return $"skipped: {liveResult.ErrorMessage ?? "qBittorrent unreachable"}";
        }
        var liveTorrents = liveResult.Torrents;
        var byHash = liveTorrents
            .Where(t => t.Hash is not null)
            .ToDictionary(t => t.Hash!, t => t, StringComparer.OrdinalIgnoreCase);

        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var tracked = await db.TorrentDownloads.Where(d => d.RemovedFromClientAt == null).ToListAsync(ct);

        // The list above is scoped to the configured category, but a torrent taken over from Activity > Torrents can
        // sit outside it: look those up by hash before calling any of them removed. A grabbed torrent moved out of
        // the category still counts as removed, as before.
        var missingHashes = tracked
            .Where(r => r.AddedOutsideJavbuddy && r.Hash is not null && !byHash.ContainsKey(r.Hash))
            .Select(r => r.Hash!)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (missingHashes.Count > 0)
        {
            var byHashResult = await qBittorrentClient.GetTorrentsByHashAsync(missingHashes, ct);
            if (!byHashResult.Success)
            {
                return $"skipped: {byHashResult.ErrorMessage ?? "qBittorrent unreachable"}";
            }
            foreach (var torrent in byHashResult.Torrents.Where(t => t.Hash is not null))
            {
                byHash[torrent.Hash!] = torrent;
            }
        }

        var correlated = 0;
        var updated = 0;
        var removed = 0;
        var meaningfulChange = false;

        foreach (var row in tracked)
        {
            if (row.Hash is null)
            {
                // Freshly grabbed — correlate by the movie-code tag set at grab time.
                var match = liveTorrents.FirstOrDefault(t =>
                    t.Tags is not null
                    && t.Tags.Split(',', StringSplitOptions.TrimEntries).Contains(row.MovieCode, StringComparer.OrdinalIgnoreCase));
                if (match is not null)
                {
                    row.Hash = match.Hash;
                    TorrentLiveProgress.ApplyLiveState(row, match);
                    correlated++;
                    meaningfulChange = true;
                }
                continue;
            }

            if (byHash.TryGetValue(row.Hash, out var live))
            {
                // Only a status/completion change is worth waking other pages; pure progress/speed/ETA
                // ticks are covered by the Queue page's own live polling.
                meaningfulChange |= TorrentLiveProgress.ApplyLiveState(row, live);
                updated++;
            }
            else
            {
                row.RemovedFromClientAt = DateTime.UtcNow;
                removed++;
                meaningfulChange = true;
            }
        }

        await db.SaveChangesAsync(ct);
        if (meaningfulChange)
        {
            changeNotifier.NotifyChanged();
        }
        return $"correlated {correlated}, updated {updated}, removed {removed}";
    }
}
