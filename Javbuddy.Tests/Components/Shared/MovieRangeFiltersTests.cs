using Bunit;
using Javbuddy.Components.Shared;
using Javbuddy.Services.Movies;
using Microsoft.AspNetCore.Components;

namespace Javbuddy.Tests.Components.Shared;

public class MovieRangeFiltersTests : BunitContext
{
    private static readonly MovieRangeOptions Full = new()
    {
        ReleaseYear = new RangeBounds(2000, 2020),
        RuntimeMinutes = new RangeBounds(60, 240),
        BitrateMbps = new RangeBounds(1, 40),
        FileSizeGb = new RangeBounds(1, 50),
        CastSize = new RangeBounds(0, 9),
    };

    private IRenderedComponent<MovieRangeFilters> RenderFilters(MovieRangeOptions options, MovieRangeSelection? selection = null,
        MovieRangeGroup group = MovieRangeGroup.General, Action<MovieRangeSelection>? onChanged = null) =>
        Render<MovieRangeFilters>(p => p
            .Add(x => x.Options, options)
            .Add(x => x.Selection, selection ?? MovieRangeSelection.Empty)
            .Add(x => x.Group, group)
            .Add(x => x.SelectionChanged, EventCallback.Factory.Create<MovieRangeSelection>(this, s => onChanged?.Invoke(s))));

    private static List<string> Labels(IRenderedComponent<MovieRangeFilters> cut) =>
        [.. cut.FindAll("button.sort-dropdown-item").Select(b => b.TextContent.Replace("▼", "").Trim())];

    [Fact]
    public void ShowsOnlyTheRangesTheMoviesSpan_PerGroup()
    {
        Assert.Equal(["Release year", "Runtime"], Labels(RenderFilters(Full)));
        Assert.Equal(["Bitrate", "File size"], Labels(RenderFilters(Full, group: MovieRangeGroup.Video)));
        Assert.Equal(["Runtime"], Labels(RenderFilters(new MovieRangeOptions { RuntimeMinutes = Full.RuntimeMinutes, CastSize = Full.CastSize })));
        Assert.Equal(["Cast size"], Labels(RenderFilters(Full, group: MovieRangeGroup.Cast)));
        Assert.Empty(Labels(RenderFilters(Full with { CastSize = null }, group: MovieRangeGroup.Cast)));
    }

    [Theory]
    [InlineData("Release year", "2005", "Release year (2005–2020)")]
    [InlineData("Runtime", "90", "Runtime (90–240 min)")]
    [InlineData("Bitrate", "5", "Bitrate (5–40 Mbps)")]
    [InlineData("File size", "10", "File size (10–50 GB)")]
    [InlineData("Cast size", "2", "Cast size (2–9)")]
    public void EachRangeEditsAndShowsItsOwnField(string label, string value, string shown)
    {
        var group = label switch { "Bitrate" or "File size" => MovieRangeGroup.Video, "Cast size" => MovieRangeGroup.Cast, _ => MovieRangeGroup.General };
        // Every range is narrowed at its top, so an edit that lands in another field, or drops one, shows.
        var before = new MovieRangeSelection
        {
            ReleaseYear = new IntRange(null, 2019),
            RuntimeMinutes = new IntRange(null, 239),
            BitrateMbps = new IntRange(null, 39),
            FileSizeGb = new IntRange(null, 49),
            CastSize = new IntRange(null, 8),
        };
        var min = int.Parse(value, System.Globalization.CultureInfo.InvariantCulture);
        var expected = label switch
        {
            "Release year" => before with { ReleaseYear = new IntRange(min, 2019) },
            "Runtime" => before with { RuntimeMinutes = new IntRange(min, 239) },
            "Bitrate" => before with { BitrateMbps = new IntRange(min, 39) },
            "File size" => before with { FileSizeGb = new IntRange(min, 49) },
            _ => before with { CastSize = new IntRange(min, 8) },
        };
        MovieRangeSelection? changed = null;
        var cut = RenderFilters(Full, before, group, s => changed = s);

        cut.FindAll("button.sort-dropdown-item").First(b => b.TextContent.StartsWith(label, StringComparison.Ordinal)).Click();
        cut.FindAll(".range-thumb-input")[0].Change(value);

        Assert.Equal(expected, changed);
        Assert.Contains(shown, Labels(RenderFilters(Full, Narrowed(label, min), group)));
    }

    private static MovieRangeSelection Narrowed(string label, int min) => label switch
    {
        "Release year" => new() { ReleaseYear = new IntRange(min, null) },
        "Runtime" => new() { RuntimeMinutes = new IntRange(min, null) },
        "Bitrate" => new() { BitrateMbps = new IntRange(min, null) },
        "File size" => new() { FileSizeGb = new IntRange(min, null) },
        _ => new() { CastSize = new IntRange(min, null) },
    };
}
