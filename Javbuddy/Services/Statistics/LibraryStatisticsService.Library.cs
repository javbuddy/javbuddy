using Javbuddy.Data;
using Microsoft.EntityFrameworkCore;

namespace Javbuddy.Services.Statistics;

/// <summary>What the Library tab shows.</summary>
public sealed record LibraryTabStatistics(
    IReadOnlyList<StatRow> ByResolution,
    IReadOnlyList<StatRow> ByCodec,
    IReadOnlyList<MonthStat> AddedPerMonth);

public sealed partial class LibraryStatisticsService
{
    private async Task<LibraryTabStatistics> ComputeLibraryAsync(AppDbContext db, CancellationToken ct)
    {
        var local = db.Movies.AsNoTracking().Where(m => m.LocalFileSizeBytes != null);

        var byResolution = (await local
                .GroupBy(m => m.MediaHeight)
                .Select(g => new { Height = g.Key, Count = g.Count() })
                .ToListAsync(ct))
            .GroupBy(r => ResolutionBucket(r.Height))
            .Select(g => new StatRow(g.Key, g.Sum(r => r.Count)))
            .OrderByDescending(r => ResolutionOrder(r.Label))
            .ToList();

        var byCodec = (await local
                .GroupBy(m => m.MediaVideoCodec ?? "")
                .Select(g => new { Codec = g.Key, Count = g.Count() })
                .ToListAsync(ct))
            .GroupBy(r => string.IsNullOrWhiteSpace(r.Codec) ? "Unknown" : r.Codec)
            .Select(g => new StatRow(g.Key, g.Sum(r => r.Count)))
            .OrderByDescending(r => r.Count).ThenBy(r => r.Label, StringComparer.Ordinal)
            .ToList();

        var since = MonthStat.Since(timeProvider.GetUtcNow().UtcDateTime);
        var until = since.AddMonths(MonthStat.Months); // a file with a future creation time must not add a 13th month
        var addedPerMonth = (await db.MovieFiles.AsNoTracking()
                .Where(f => f.FileAddedAt != null && f.FileAddedAt >= since && f.FileAddedAt < until)
                .GroupBy(f => new { f.FileAddedAt!.Value.Year, f.FileAddedAt!.Value.Month })
                .Select(g => new { g.Key.Year, g.Key.Month, Count = g.Count() })
                .ToListAsync(ct))
            .Select(r => new MonthStat(new DateTime(r.Year, r.Month, 1), r.Count));

        return new LibraryTabStatistics(byResolution, byCodec, MonthStat.FillGaps(since, addedPerMonth));
    }

    public static string ResolutionBucket(int? height) => height switch
    {
        null => "Unknown",
        >= 4000 => "8K+",
        >= 2000 => "4K",
        >= 1000 => "1080p",
        >= 700 => "720p",
        _ => "SD",
    };

    private static int ResolutionOrder(string label) => label switch
    {
        "8K+" => 5,
        "4K" => 4,
        "1080p" => 3,
        "720p" => 2,
        "SD" => 1,
        _ => 0,
    };
}
