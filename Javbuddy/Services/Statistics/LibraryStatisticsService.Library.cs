using Javbuddy.Data;
using Javbuddy.Models;
using Microsoft.EntityFrameworkCore;

namespace Javbuddy.Services.Statistics;

/// <summary>What the Library tab shows.</summary>
/// <param name="LocalMovies">The movies with a file, which all but <paramref name="Makers"/> and <paramref name="ReleaseYears"/> are
/// about: those two count every movie, as the Movies page does.</param>
/// <param name="Subtitles">How many movies have a subtitle file, subtitles inside the video, or neither.</param>
public sealed record LibraryTabStatistics(
    IReadOnlyList<StatRow> ByResolution,
    IReadOnlyList<StatRow> ByCodec,
    IReadOnlyList<MonthStat> AddedPerMonth,
    int LocalMovies,
    TopMakers Makers,
    ReleaseYears ReleaseYears,
    ExtraVersions ExtraVersions,
    IReadOnlyList<StatRow> Subtitles);

public sealed record TopMakers(
    IReadOnlyList<StatRow> Studios,
    IReadOnlyList<StatRow> Labels,
    IReadOnlyList<StatRow> Series,
    IReadOnlyList<StatRow> Directors);

/// <param name="PerYear">Every year from the oldest to the newest movie's.</param>
public sealed record ReleaseYears(IReadOnlyList<StatRow> PerYear, ReleasedMovie? Oldest, ReleasedMovie? Newest);

public sealed record ReleasedMovie(string Code, DateTime ReleaseDate);

/// <summary>The movies with several versions, and the space all but their main ones take.</summary>
public sealed record ExtraVersions(int Movies, long Bytes);

public sealed partial class LibraryStatisticsService
{
    /// <summary>The movies without a known resolution or codec, which no filter finds.</summary>
    public const string UnknownGroup = "Unknown";

    private async Task<LibraryTabStatistics> ComputeLibraryAsync(AppDbContext db, CancellationToken ct)
    {
        var local = db.Movies.AsNoTracking().Where(m => m.LocalFileSizeBytes != null);

        var byResolution = (await local
                .GroupBy(m => new { m.MediaWidth, m.MediaHeight })
                .Select(g => new { g.Key.MediaWidth, g.Key.MediaHeight, Count = g.Count() })
                .ToListAsync(ct))
            .GroupBy(r => ResolutionBucket(r.MediaWidth, r.MediaHeight))
            .Select(g => new StatRow(g.Key, g.Sum(r => r.Count)))
            .OrderByDescending(r => ResolutionOrder(r.Label))
            .ToList();

        var byCodec = (await local
                .GroupBy(m => m.MediaVideoCodec ?? "")
                .Select(g => new { Codec = g.Key, Count = g.Count() })
                .ToListAsync(ct))
            .GroupBy(r => CodecLabel(r.Codec))
            .Select(g => new StatRow(g.Key, g.Sum(r => r.Count)))
            .OrderByDescending(r => r.Count).ThenBy(r => r.Label, StringComparer.Ordinal)
            .ToList();

        var since = MonthStat.Since(timeProvider.GetUtcNow().UtcDateTime);
        var until = since.AddMonths(MonthStat.Months); // a file with a future creation time must not add a 13th month
        // By the movie's own date, as in Library growth: replacing its file or adding a version adds no movie.
        var addedPerMonth = (await local
                .Where(m => m.FileAddedAt != null && m.FileAddedAt >= since && m.FileAddedAt < until)
                .GroupBy(m => new { m.FileAddedAt!.Value.Year, m.FileAddedAt!.Value.Month })
                .Select(g => new { g.Key.Year, g.Key.Month, Count = g.Count() })
                .ToListAsync(ct))
            .Select(r => new MonthStat(new DateTime(r.Year, r.Month, 1), r.Count));

        var movies = db.Movies.AsNoTracking();
        return new LibraryTabStatistics(
            byResolution,
            byCodec,
            MonthStat.FillGaps(since, addedPerMonth),
            await local.CountAsync(ct),
            new TopMakers(
                await TopNamesAsync(movies.Select(m => m.MetaStudio), ct),
                await TopNamesAsync(movies.Select(m => m.MetaLabel), ct),
                await TopNamesAsync(movies.Select(m => m.MetaSeries), ct),
                await TopNamesAsync(movies.Select(m => m.MetaDirector), ct)),
            await ComputeReleaseYearsAsync(movies, ct),
            // Both as the "Multiple versions" filter and Movie Detail see it: each video file is a version.
            new ExtraVersions(
                await local.CountAsync(m => m.FileCount > 1, ct),
                await db.MovieFiles.Where(f => !f.IsPrimary && f.Movie.LocalFileSizeBytes != null && f.Movie.FileCount > 1).SumAsync(f => f.FileSizeBytes, ct)),
            // The two halves of the "Has subtitles" filter; a movie can have both.
            [
                new("Subtitle file", await local.CountAsync(m => m.MediaHasSubtitleFile, ct)),
                new("Inside the video", await local.CountAsync(m => m.MediaSubtitleCount > 0, ct)),
                new("None", await local.CountAsync(m => !m.MediaHasSubtitleFile && (m.MediaSubtitleCount ?? 0) <= 0, ct)),
            ]);
    }

    // Spelled exactly, as the studio filter matches them. Ranked here and not in SQL, where text sorts differently per provider.
    private static async Task<IReadOnlyList<StatRow>> TopNamesAsync(IQueryable<string?> names, CancellationToken ct) =>
        [.. (await names
                .Where(n => n != null)
                .GroupBy(n => n)
                .Select(g => new { Name = g.Key!, Count = g.Count() })
                .ToListAsync(ct))
            .Where(r => !string.IsNullOrWhiteSpace(r.Name))
            .OrderByDescending(r => r.Count).ThenBy(r => r.Name, StringComparer.Ordinal)
            .Take(TopCount)
            .Select(r => new StatRow(r.Name, r.Count))];

    /// <summary>The movies with a usable release date. One outside these years is a mistake (year 1 is a scraper's empty date),
    /// and would stretch a chart to thousands of years.</summary>
    private IQueryable<Movie> Released(IQueryable<Movie> movies)
    {
        var from = new DateTime(1950, 1, 1);
        var before = new DateTime(timeProvider.GetUtcNow().Year + 2, 1, 1);
        return movies.Where(m => m.MetaReleaseDate >= from && m.MetaReleaseDate < before);
    }

    private async Task<ReleaseYears> ComputeReleaseYearsAsync(IQueryable<Movie> movies, CancellationToken ct)
    {
        var released = Released(movies);

        var counts = await released
            .GroupBy(m => m.MetaReleaseDate!.Value.Year)
            .Select(g => new { Year = g.Key, Count = g.Count() })
            .ToDictionaryAsync(r => r.Year, r => r.Count, ct);
        if (counts.Count == 0) return new ReleaseYears([], null, null);

        var first = counts.Keys.Min();
        return new ReleaseYears(
            [.. Enumerable.Range(first, counts.Keys.Max() - first + 1).Select(year => new StatRow($"{year}", counts.GetValueOrDefault(year)))],
            await released.OrderBy(m => m.MetaReleaseDate).ThenBy(m => m.Id).Select(m => new ReleasedMovie(m.Code, m.MetaReleaseDate!.Value)).FirstOrDefaultAsync(ct),
            await released.OrderByDescending(m => m.MetaReleaseDate).ThenBy(m => m.Id).Select(m => new ReleasedMovie(m.Code, m.MetaReleaseDate!.Value)).FirstOrDefaultAsync(ct));
    }

    /// <summary>By width, as the Movies page's filter has it, so its links open the same movies. That filter has one HD
    /// group, which the height splits here.</summary>
    public static string ResolutionBucket(int? width, int? height) => width switch
    {
        null => UnknownGroup,
        >= 7680 => "8K+",
        >= 3840 => "4K",
        >= 1280 => height >= 1000 ? "1080p" : "720p",
        _ => "SD",
    };

    private static string CodecLabel(string codec) => string.IsNullOrWhiteSpace(codec) ? UnknownGroup : codec;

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
