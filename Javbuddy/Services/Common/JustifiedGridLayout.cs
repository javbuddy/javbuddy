namespace Javbuddy.Services.Common;

/// <summary>What the browser measured: the grid's width, a section's height above its grid and below it, and the
/// tile height the page's CSS resolved to.</summary>
public readonly record struct JustifiedGridMetrics(double Width, double HeadingHeight, double SectionGap, double TileHeight);

/// <summary>The rows of one group a window renders: <paramref name="Count"/> items from <paramref name="Start"/>, with
/// the height of the group's rows above and below them. <paramref name="IsCut"/>: rows below were left out.</summary>
public readonly record struct JustifiedGridSection(int Group, int Start, int Count, double SpaceAbove, double SpaceBelow, bool IsCut);

/// <summary>Consecutive sections, covering <paramref name="Top"/> to <paramref name="Bottom"/>, with the height of the
/// groups left out before and after them.</summary>
public sealed record JustifiedGridWindow(
    IReadOnlyList<JustifiedGridSection> Sections, double SpaceAbove, double SpaceBelow, double Top, double Bottom);

/// <summary>A scroll position expressed as an item, so it can be found again in a layout with other row breaks.</summary>
public readonly record struct JustifiedGridAnchor(int Group, int Item, double Offset);

/// <summary>A tile's flex-basis: <paramref name="Percent"/> of the grid's width less <paramref name="Inset"/> px.</summary>
public readonly record struct JustifiedGridTile(double Percent, double Inset);

/// <summary>Replicates the CSS flex-wrap line breaking of ActorPhotoGrid.razor.css's justified grid (fixed tile height,
/// width distributed via flex-grow/flex-basis) for a list of groups, each under a heading. It knows every row's exact
/// position, so the component can render only the rows around the viewport and reserve the height of the others.</summary>
public sealed class JustifiedGridLayout
{
    public const double DefaultTileHeight = 220;
    public const double TileGap = 4;

    // The grid's ::after (see the CSS) keeps a group's last row from stretching. It moves to a line of its own, of no
    // height but with a gap before it, when the last row has less than its min-width left.
    private const double FillerMinWidth = 150;

    // Taken off every tile's basis, so rounding in the browser can't make a row too wide; its flex-grow gives it back.
    private const double TileSlack = 0.05;

    private readonly record struct Group(double Top, int[] RowStarts, double[] Ratios, double GridHeight, bool FillerFits)
    {
        public int ItemCount => Ratios.Length;
    }

    private readonly JustifiedGridMetrics metrics;
    private readonly List<Group> groups = [];
    private readonly double rowHeight;

    public JustifiedGridLayout(IEnumerable<IEnumerable<double>> aspectRatios, JustifiedGridMetrics metrics)
    {
        this.metrics = metrics;
        rowHeight = metrics.TileHeight + TileGap;
        var top = 0.0;
        foreach (var group in aspectRatios)
        {
            var placed = Place(group, top);
            groups.Add(placed);
            top += metrics.HeadingHeight + placed.GridHeight + metrics.SectionGap;
        }
        TotalHeight = top;
    }

    public double TotalHeight { get; }

    private Group Place(IEnumerable<double> aspectRatios, double top)
    {
        // The component writes the ratio with four decimals.
        double[] ratios = [.. aspectRatios.Select(ratio => Math.Round(ratio, 4))];
        var rowStarts = new List<int>();
        var used = 0.0;
        var index = 0;
        foreach (var ratio in ratios)
        {
            var width = TileWidth(ratio);
            if (index == 0 || used + TileGap + width > metrics.Width)
            {
                rowStarts.Add(index);
                used = width;
            }
            else
            {
                used += TileGap + width;
            }
            index++;
        }

        var height = rowStarts.Count * rowHeight - TileGap;
        var fillerFits = used + TileGap + FillerMinWidth <= metrics.Width;
        if (!fillerFits) height += TileGap;
        return new Group(top, [.. rowStarts], ratios, height, fillerFits);
    }

    // Chromium and WebKit lay out in 1/64 px. Chromium rounds after applying zoom and display scaling though, and
    // Firefox uses 1/60 px, so a row that only just fits could break elsewhere there: TilesOf rules that out (#489).
    private double TileWidth(double ratio) => Math.Min(Math.Floor(ratio * metrics.TileHeight * 64) / 64, metrics.Width);

    /// <summary>The flex-basis of each tile in <paramref name="section"/>: the width it ends up with, so its row is full
    /// and the browser can't break it elsewhere. Relative to the grid's width, so the rows also stay as they are while
    /// the grid is resized, until there is a layout for its new width.</summary>
    public IReadOnlyList<JustifiedGridTile> TilesOf(JustifiedGridSection section)
    {
        var group = groups[section.Group];
        var tiles = new List<JustifiedGridTile>(section.Count);
        var end = section.Start + section.Count;
        for (var row = Array.BinarySearch(group.RowStarts, section.Start); row < group.RowStarts.Length && group.RowStarts[row] < end; row++)
        {
            var isLast = row + 1 == group.RowStarts.Length;
            var ratios = group.Ratios.AsSpan(group.RowStarts[row]..(isLast ? group.ItemCount : group.RowStarts[row + 1]));
            var gaps = (ratios.Length - 1) * TileGap;
            var used = 0.0;
            var ratioSum = 0.0;
            foreach (var ratio in ratios)
            {
                used += TileWidth(ratio);
                ratioSum += ratio;
            }

            // The filler takes what the group's last row leaves, unless it's on a line of its own.
            var stretches = !(isLast && group.FillerFits);
            var free = metrics.Width - gaps - used;
            foreach (var ratio in ratios)
            {
                if (stretches)
                {
                    var share = (TileWidth(ratio) + free * ratio / ratioSum) / (metrics.Width - gaps);
                    tiles.Add(new(share * 100, share * gaps + TileSlack));
                }
                else
                {
                    tiles.Add(new(TileWidth(ratio) / metrics.Width * 100, TileSlack));
                }
            }
        }
        return tiles;
    }

    /// <summary>The whole rows that touch <paramref name="top"/> to <paramref name="bottom"/>, always at least one.</summary>
    public JustifiedGridWindow Slice(double top, double bottom)
    {
        if (groups.Count == 0) return new([], 0, 0, 0, 0);

        var first = GroupAt(top);
        var last = Math.Max(first, GroupAt(bottom));
        var sections = new List<JustifiedGridSection>(last - first + 1);
        for (var i = first; i <= last; i++)
        {
            var group = groups[i];
            var firstRow = RowAt(group, top);
            var endRow = Math.Max(firstRow, RowAt(group, bottom)) + 1;
            var isCut = endRow < group.RowStarts.Length;
            var end = isCut ? group.RowStarts[endRow] : group.ItemCount;
            var start = group.RowStarts[firstRow];
            // Without its last row the grid has no filler either, so what's left of its height is all below.
            var spaceBelow = isCut ? group.GridHeight - (endRow * rowHeight - TileGap) : 0;
            sections.Add(new(i, start, end - start, firstRow * rowHeight, spaceBelow, isCut));
        }

        var above = groups[first].Top;
        var sectionsEnd = last + 1 < groups.Count ? groups[last + 1].Top : TotalHeight;
        var windowTop = sections[0].SpaceAbove > 0 ? above + metrics.HeadingHeight + sections[0].SpaceAbove : above;
        var windowBottom = sections[^1].IsCut ? sectionsEnd - metrics.SectionGap - sections[^1].SpaceBelow : sectionsEnd;
        return new(sections, above, TotalHeight - sectionsEnd, windowTop, windowBottom);
    }

    /// <summary>Only the first <paramref name="rows"/> rows of the first group, for a grid that ends there.</summary>
    public JustifiedGridWindow Head(int rows)
    {
        if (groups.Count == 0) return new([], 0, 0, 0, 0);

        var group = groups[0];
        var isCut = rows < group.RowStarts.Length;
        var count = isCut ? group.RowStarts[rows] : group.ItemCount;
        var bottom = metrics.HeadingHeight + Math.Min(group.GridHeight, rows * rowHeight - TileGap);
        return new([new(0, 0, count, 0, 0, isCut)], 0, 0, 0, bottom);
    }

    /// <summary>The first item of the row at <paramref name="y"/>, and how far below that row's top it is.</summary>
    public JustifiedGridAnchor AnchorAt(double y)
    {
        if (groups.Count == 0) return default;
        var index = GroupAt(y);
        var group = groups[index];
        var row = RowAt(group, y);
        return new(index, group.RowStarts[row], y - RowTop(group, row));
    }

    /// <summary>Where <paramref name="anchor"/> is in this layout, which must hold the same groups and items.</summary>
    public double PositionOf(JustifiedGridAnchor anchor)
    {
        if (groups.Count == 0) return 0;
        var group = groups[anchor.Group];
        var row = Array.BinarySearch(group.RowStarts, anchor.Item);
        if (row < 0) row = ~row - 1;
        return RowTop(group, row) + Math.Min(anchor.Offset, rowHeight);
    }

    private double RowTop(Group group, int row) => group.Top + metrics.HeadingHeight + row * rowHeight;

    private int RowAt(Group group, double y) =>
        (int)Math.Clamp(Math.Floor((y - RowTop(group, 0)) / rowHeight), 0, group.RowStarts.Length - 1);

    // The last group that starts at or above y.
    private int GroupAt(double y)
    {
        var low = 0;
        var high = groups.Count - 1;
        while (low < high)
        {
            var middle = (low + high + 1) / 2;
            if (groups[middle].Top <= y) low = middle;
            else high = middle - 1;
        }
        return low;
    }
}
