using Javbuddy.Services.Common;

namespace Javbuddy.Tests.Services.Common;

public class JustifiedGridLayoutTests
{
    private const double Row = JustifiedGridLayout.DefaultTileHeight + JustifiedGridLayout.TileGap;
    private const double Heading = 40;
    private const double Gap = 30;

    private static JustifiedGridLayout Layout(double width, params IEnumerable<double>[] groups) =>
        new(groups, new JustifiedGridMetrics(width, Heading, Gap, JustifiedGridLayout.DefaultTileHeight));

    private static IEnumerable<double> Squares(int count) => Enumerable.Repeat(1.0, count);

    // The height of one group's grid: everything but its heading and the gap below it.
    private static double GridHeight(double width, params double[] ratios) => Layout(width, ratios).TotalHeight - Heading - Gap;

    [Fact]
    public void NoGroups_HasNoHeight_AndAnEmptyWindow()
    {
        var layout = Layout(900);

        Assert.Equal(0, layout.TotalHeight);
        Assert.Empty(layout.Slice(0, 1000).Sections);
    }

    [Theory]
    [InlineData(100, new[] { 10.0 }, 224)] // wider than the grid: clamped to it, alone on its row
    [InlineData(444, new[] { 1.0, 1.0 }, 224)] // an exact fit doesn't wrap
    [InlineData(450, new[] { 1.0, 1.0, 1.0 }, 444)] // 220 + 4 + 220 fits, the third wraps
    [InlineData(374, new[] { 1.0 }, 220)] // the last row just leaves room for the 150px filler
    [InlineData(373, new[] { 1.0 }, 224)] // it doesn't: the filler's own line adds a gap
    public void Rows_BreakWhereTheBrowserBreaksThem(double width, double[] ratios, double expectedHeight)
    {
        Assert.Equal(expectedHeight, GridHeight(width, ratios));
    }

    [Fact]
    public void TotalHeight_AddsEveryGroupsHeadingAndGap()
    {
        // 900px fits four squares: 3 rows and 1 row, each last row leaving room for the filler.
        var layout = Layout(900, Squares(10), Squares(2));

        Assert.Equal(2 * (Heading + Gap) + (3 * Row - 4) + (Row - 4), layout.TotalHeight);
    }

    [Fact]
    public void Slice_KeepsWholeRows_AndReservesTheOthers()
    {
        var layout = Layout(900, Squares(400));

        var window = layout.Slice(Heading + 10 * Row + 5, Heading + 12 * Row + 5);

        var section = Assert.Single(window.Sections);
        Assert.Equal((40, 12, true), (section.Start, section.Count, section.IsCut));
        Assert.Equal(10 * Row, section.SpaceAbove);
        // The last four squares leave no room for the filler, whose own line adds a gap.
        Assert.Equal(87 * Row + JustifiedGridLayout.TileGap, section.SpaceBelow);
        Assert.Equal(Heading + 10 * Row, window.Top);
        Assert.Equal(Heading + 13 * Row - JustifiedGridLayout.TileGap, window.Bottom);
    }

    [Fact]
    public void Slice_LeavesOutWholeGroups()
    {
        var layout = Layout(900, Squares(4), Squares(4), Squares(4), Squares(4));
        var group = layout.TotalHeight / 4;

        var window = layout.Slice(group + 1, 2 * group + 1);

        Assert.Equal([1, 2], window.Sections.Select(s => s.Group));
        Assert.Equal((group, group), (window.SpaceAbove, window.SpaceBelow));
        Assert.Equal((group, 3 * group), (window.Top, window.Bottom));
    }

    [Theory]
    [InlineData(-5000, -4000, 0)]
    [InlineData(1e9, 2e9, 399)]
    public void Slice_OutsideTheTimeline_KeepsTheNearestRow(double top, double bottom, int item)
    {
        var section = Assert.Single(Layout(900, Squares(400)).Slice(top, bottom).Sections);

        Assert.InRange(item, section.Start, section.Start + section.Count - 1);
        Assert.Equal(4, section.Count);
    }

    // Whatever is rendered, the page has to stay as tall as the whole timeline.
    [Fact]
    public void Slice_AlwaysAddsUpToTheTotalHeight()
    {
        var random = new Random(471);
        var groups = Enumerable.Range(0, 40)
            .Select(_ => (IEnumerable<double>)Enumerable.Range(0, random.Next(1, 90)).Select(_ => 0.5 + random.NextDouble() * 1.5).ToList())
            .ToArray();
        var layout = Layout(1137.5, groups);

        for (var top = -500.0; top < layout.TotalHeight + 500; top += 333)
        {
            var window = layout.Slice(top, top + 2000);
            var height = window.SpaceAbove + window.SpaceBelow;
            foreach (var section in window.Sections)
            {
                var full = GridHeight(1137.5, [.. groups[section.Group]]);
                var rendered = GridHeight(1137.5, [.. groups[section.Group].Skip(section.Start).Take(section.Count)]);
                // A cut grid has no filler that could add a line.
                if (section.IsCut) rendered = Math.Floor((rendered + 4) / Row) * Row - 4;
                Assert.Equal(full, section.SpaceAbove + rendered + section.SpaceBelow, 3);
                height += Heading + full + Gap;
            }

            Assert.Equal(layout.TotalHeight, height, 3);
            Assert.True(window.Top <= Math.Clamp(top, 0, layout.TotalHeight));
            Assert.True(window.Bottom >= Math.Min(top + 2000, layout.TotalHeight) - Heading - Gap - 4);
        }
    }

    // A full row's tiles are as wide as the grid but for a hair, so the browser can't fit another or push one out.
    [Fact]
    public void Tiles_FillTheirRow_AndLeaveTheLastOneAsItIs()
    {
        // 900px fits four squares (892px); the last row has two.
        var layout = Layout(900, Squares(10));

        var tiles = layout.TilesOf(Assert.Single(layout.Slice(0, layout.TotalHeight).Sections));

        Assert.Equal(10, tiles.Count);
        Assert.All(tiles.Take(8), tile => Assert.Equal((900 - 3 * 4) / 4.0 - 0.05, WidthIn(900, tile), 3));
        Assert.All(tiles.Skip(8), tile => Assert.Equal(220 - 0.05, WidthIn(900, tile), 3));
        // Also in a grid that has another width by now.
        Assert.Equal(700 - 3 * 4 - 4 * 0.05, tiles.Take(4).Sum(tile => WidthIn(700, tile)), 3);
    }

    [Theory]
    [InlineData(450, new[] { 1.0, 1.0 }, 446)] // no room for the filler: the last row fills the width too
    [InlineData(500, new[] { 10.0 }, 500)] // wider than the grid: clamped to it
    [InlineData(700, new[] { 1.0, 2.0 }, 696)]
    public void Tiles_FillTheLastRow_WhenTheFillerIsOnItsOwnLine(double width, double[] ratios, double expected)
    {
        var layout = Layout(width, ratios);

        var tiles = layout.TilesOf(Assert.Single(layout.Slice(0, 1000).Sections));

        Assert.Equal(expected - ratios.Length * 0.05, tiles.Sum(tile => WidthIn(width, tile)), 3);
    }

    [Fact]
    public void Tiles_AreThoseOfTheSection()
    {
        var layout = Layout(900, [.. Squares(8), 2.0, 1.0, .. Squares(400)]);
        var section = Assert.Single(layout.Slice(Heading + 2 * Row + 5, Heading + 4 * Row + 5).Sections);

        var tiles = layout.TilesOf(section);

        Assert.Equal((8, section.Count), (section.Start, tiles.Count));
        Assert.True(tiles[0].Percent > 1.9 * tiles[1].Percent);
    }

    private static double WidthIn(double gridWidth, JustifiedGridTile tile) => gridWidth * tile.Percent / 100 - tile.Inset;

    [Fact]
    public void Anchor_FindsTheSamePhoto_AfterAResize()
    {
        var wide = Layout(900, Squares(40), Squares(400));
        var narrow = Layout(450, Squares(40), Squares(400));

        var anchor = wide.AnchorAt(wide.PositionOf(new JustifiedGridAnchor(1, 80, 0)) + 50);

        Assert.Equal(new JustifiedGridAnchor(1, 80, 50), anchor);
        Assert.True(narrow.PositionOf(anchor) > wide.PositionOf(anchor));
        Assert.Equal(anchor, narrow.AnchorAt(narrow.PositionOf(anchor)));
    }

    [Theory]
    [InlineData(12, 2, 8, true, 444)] // 4 squares a row
    [InlineData(6, 2, 6, false, 444)]
    [InlineData(6, 5, 6, false, 444)] // fewer rows than asked for
    [InlineData(8, 2, 8, false, 444)] // without the gap the filler's own line would add
    public void Head_EndsAfterTheRowsAskedFor(int photos, int rows, int count, bool isCut, double height)
    {
        var window = Layout(900, Squares(photos)).Head(rows);

        var section = Assert.Single(window.Sections);
        Assert.Equal((0, count, isCut), (section.Start, section.Count, section.IsCut));
        Assert.Equal((0, Heading + height), (window.Top, window.Bottom));
    }
}
