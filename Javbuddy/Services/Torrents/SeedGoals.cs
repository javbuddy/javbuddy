using System.Globalization;
using Javbuddy.Models;

namespace Javbuddy.Services.Torrents;

/// <summary>How long a sorted download has to keep seeding (<see cref="TorrentDownload.SeedRatio"/>,
/// <see cref="TorrentDownload.SeedDays"/>), and how far it is.</summary>
public static class SeedGoals
{
    /// <summary>The rule for a download: by the indexer it was grabbed from, or by its tracker's host.</summary>
    public static SeedRule? Find(IEnumerable<SeedRule> rules, string? indexer, string? trackerHost) =>
        rules.FirstOrDefault(r => r.Tracker.Length > 0
            && (r.Tracker.Equals(indexer, StringComparison.OrdinalIgnoreCase)
                || r.Tracker.Equals(trackerHost, StringComparison.OrdinalIgnoreCase)
                || trackerHost?.EndsWith("." + r.Tracker, StringComparison.OrdinalIgnoreCase) == true));

    /// <summary>The rules by tracker that may be meant for a download whose tracker qBittorrent doesn't report.</summary>
    public static IReadOnlyList<SeedRule> FindUnclear(IReadOnlyList<SeedRule> rules, string? indexer, string? trackerHost) =>
        trackerHost is not null || Find(rules, indexer, null) is not null ? []
        : [.. rules.Where(r => r.Tracker.Contains('.') && !r.Tracker.Contains(' '))];

    /// <summary>Only the host: the rest of a private tracker's address identifies the user.</summary>
    public static string? HostOf(string? trackerUrl) =>
        Uri.TryCreate(trackerUrl, UriKind.Absolute, out var uri) && uri.Host.Length > 0 ? uri.Host : null;

    public static bool HasGoal(TorrentDownload download) => download.SeedRatio is not null || download.SeedDays is not null;

    /// <summary>With a ratio and days, the first one reached counts.</summary>
    public static bool IsReached(TorrentDownload download) => !HasGoal(download) || Progress(download) >= 1;

    /// <summary>Sorted, still in qBittorrent and not done: the goal isn't reached, or the download is about to be deleted, which
    /// one without a goal is when it couldn't be deleted right after its sort.</summary>
    public static bool IsSeeding(TorrentDownload download) =>
        download is { SortedAt: not null, RemovedFromClientAt: null } && (!IsReached(download) || download.DeleteWhenSeeded);

    /// <summary>From 0 to 1.</summary>
    public static double Progress(TorrentDownload download)
    {
        // qBittorrent reports a ratio that is too large to matter as -1.
        var ratio = download.SeedRatio is > 0 and var goal ? (download.Ratio < 0 ? 1 : (download.Ratio ?? 0) / goal) : 0;
        var days = download.SeedDays is > 0 and var wanted ? TimeSpan.FromSeconds(download.SeedingSeconds ?? 0).TotalDays / wanted : 0;
        return Math.Clamp(Math.Max(ratio, days), 0, 1);
    }

    /// <summary>For example "ratio 1.24 of 5, 12 of 30 days".</summary>
    public static string DescribeProgress(TorrentDownload download)
    {
        List<string> parts = [];
        if (download.SeedRatio is { } ratio) parts.Add($"ratio {(download.Ratio < 0 ? "∞" : Number(Math.Floor((download.Ratio ?? 0) * 100) / 100))} of {Number(ratio)}");
        if (download.SeedDays is { } days) parts.Add($"{(int)TimeSpan.FromSeconds(download.SeedingSeconds ?? 0).TotalDays} of {days} day{(days == 1 ? "" : "s")}");
        return string.Join(", ", parts);
    }

    /// <summary>For example "until ratio 5 or 30 days, whichever comes first".</summary>
    public static string Describe(SeedRule rule) => (rule.Ratio, rule.Days) switch
    {
        ({ } ratio, { } days) => $"until ratio {Number(ratio)} or {Days(days)}, whichever comes first",
        ({ } ratio, null) => $"until ratio {Number(ratio)}",
        (null, { } days) => $"for {Days(days)}",
        _ => "",
    };

    private static string Days(int days) => $"{days} day{(days == 1 ? "" : "s")}";

    private static string Number(double value) => value.ToString("0.##", CultureInfo.InvariantCulture);
}
