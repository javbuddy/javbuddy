using Javbuddy.Models;
using Javbuddy.Services.Movies;
using Javbuddy.Tests.TestSupport;
using Microsoft.EntityFrameworkCore;

namespace Javbuddy.Tests.Services.Movies;

public class BrowserPlaybackTests
{
    /// <summary>Container and codec as MediaInfo names them, checked with sample files in Chromium. What only Chromium
    /// is known to refuse isn't unplayable.</summary>
    private static readonly (string? Container, string? Codec, string? Unplayable)[] Formats =
    [
        ("Windows Media", "VC-1", "VC-1 video"),
        ("Matroska", "VC-1", "VC-1 video"),
        ("Windows Media", "WMV2", "Windows Media video"),
        ("Windows Media", null, "Windows Media file"),
        ("AVI", "MPEG-4 Visual", "DivX or Xvid video in an AVI file"),
        ("AVI", "xvid", "DivX or Xvid video in an AVI file"),
        ("Matroska", "MPEG-4 Visual", "DivX or Xvid video in an MKV file"),
        ("Matroska", "MPEG Video", "MPEG-1 or MPEG-2 video in an MKV file"),
        ("MPEG-4", "MPEG-4 Visual", null),
        ("MPEG-4", "MPEG Video", null),
        ("MPEG-TS", "MPEG Video", null),
        ("AVI", "AVC", null),
        ("MPEG-4", "AVC", null),
        ("MPEG-4", "HEVC", null),
        ("Matroska", "AVC", null),
        ("WebM", "VP9", null),
        ("AVI", null, null),
        (null, "MPEG-4 Visual", null),
        (null, null, null),
    ];

    [Fact]
    public void UnplayableFormat_NamesWhatNoBrowserPlays() =>
        Assert.All(Formats, f => Assert.Equal(f.Unplayable, BrowserPlayback.UnplayableFormat(f.Container, f.Codec)));

    [Fact]
    public async Task WhereUnplayable_FindsTheMoviesWithTheBadge()
    {
        using var factory = new TestDbContextFactory();
        await factory.AddRangeAsync([.. Formats.Select((f, i) => new Movie { Code = $"FMT-{i:000}", LocalFileSizeBytes = 1, MediaContainerFormat = f.Container, MediaVideoCodec = f.Codec })]);
        // Its file is gone, so there is nothing to play.
        await factory.AddAsync(new Movie { Code = "FMT-900", MediaContainerFormat = "Windows Media", MediaVideoCodec = "VC-1" });
        await using var db = await factory.CreateDbContextAsync();
        var movies = await db.Movies.AsNoTracking().OrderBy(m => m.Code).ToListAsync();

        var found = await MovieFilterPredicates.WhereFeatures(db.Movies, [MovieFeatureFilterOption.UnplayableInBrowser], DateTime.UtcNow)
            .OrderBy(m => m.Code).Select(m => m.Code).ToListAsync();

        Assert.Equal(8, found.Count);
        Assert.Equal(movies.Where(m => BrowserPlayback.UnplayableFormat(m) is not null).Select(m => m.Code), found);
        // Actor Detail filters in memory.
        Assert.Equal(found, MovieFilterPredicates.WhereFeatures(movies.AsQueryable(), [MovieFeatureFilterOption.UnplayableInBrowser], DateTime.UtcNow).Select(m => m.Code));
    }
}
