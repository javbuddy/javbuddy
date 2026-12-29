using System.Text.RegularExpressions;
using Javbuddy.Models;
using Javbuddy.Services.Images;
using Javbuddy.Tests.TestSupport;

namespace Javbuddy.Tests.Services.Images;

public class PosterVersionTests
{
    private static readonly DateTime Older = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime Newer = new(2026, 2, 1, 0, 0, 0, DateTimeKind.Utc);

    [Fact]
    public async Task ApplyAsync_TakesTheLatestPosterTime_AndTheThumbnailsBlurHash()
    {
        using var factory = new TestDbContextFactory();
        await using var db = await factory.CreateDbContextAsync();
        db.CachedImages.AddRange(
            Poster("AAA-001", "thumb", Older, "thumb-a"),
            Poster("AAA-001", "full", Newer, "full-a"),
            Poster("BBB-002", "full", Older, "full-b"),
            Poster("BBB-002", "thumb", Newer, "thumb-b"),
            Poster("CCC-003", "full", Newer, "full-c"),
            // Neither of these is the movie's poster.
            new CachedImage { Code = "DDD-004", Role = "fanart", Variant = "thumb", StorageId = Guid.NewGuid(), UpdatedAt = Newer, BlurHash = "fanart-d" },
            new CachedImage { Code = "DDD-004", Role = "poster", Index = 1, Variant = "thumb", StorageId = Guid.NewGuid(), UpdatedAt = Newer, BlurHash = "second-d" });
        await db.SaveChangesAsync();
        Movie[] movies =
        [
            new() { Code = "AAA-001", MetaCoverUrl = "https://example.com/a.jpg" },
            new() { Code = "BBB-002" },
            new() { Code = "CCC-003" },
            new() { Code = "DDD-004" },
        ];

        await PosterVersion.ApplyAsync(db, movies);

        Assert.Equal(
            [
                (PosterVersion.Compute(Newer, "https://example.com/a.jpg"), "thumb-a"),
                (PosterVersion.Compute(Newer, null), "thumb-b"),
                (PosterVersion.Compute(Newer, null), null),
                (PosterVersion.Compute(null, null), null),
            ],
            movies.Select(m => (m.PosterVersion, m.PosterBlurHash)));
    }

    // Postgres runs a subquery per code, and each run goes through the whole list of codes again: 0.6 s for 500 movies.
    [Fact]
    public async Task ApplyAsync_ReadsAllPostersInOneQuery_WithoutASubqueryPerMovie()
    {
        var recorder = new SqliteSelectRecorder();
        using var factory = new TestDbContextFactory(recorder);
        await using var db = await factory.CreateDbContextAsync();
        recorder.Selects.Clear();

        await PosterVersion.ApplyAsync(db, [new Movie { Code = "AAA-001" }, new Movie { Code = "BBB-002" }]);

        var (sql, _) = Assert.Single(recorder.Selects);
        Assert.Single(Regex.Matches(sql, "\"CachedImages\""));
    }

    private static CachedImage Poster(string code, string variant, DateTime updatedAt, string blurHash) =>
        new() { Code = code, Role = "poster", Variant = variant, StorageId = Guid.NewGuid(), UpdatedAt = updatedAt, BlurHash = blurHash };
}
