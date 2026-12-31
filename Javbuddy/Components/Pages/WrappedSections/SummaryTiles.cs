namespace Javbuddy.Components.Pages.WrappedSections;

/// <summary>Where a tile is on the last card, counted from 0, and how many columns and rows it takes.</summary>
internal readonly record struct SummaryPlace(int Column, int Row, int Columns, int Rows);

/// <summary>Lays out the tiles of the last card so that they fill it without a hole, also when some are missing: others are
/// widened then.</summary>
internal static class SummaryTiles
{
    /// <param name="sizes">In the order to place them in. The first one stays first, the others as far as they fit.</param>
    /// <returns>The number of rows, and the place of each tile in the order given.</returns>
    public static (int Rows, IReadOnlyList<SummaryPlace> Places) Arrange(IReadOnlyList<(int Columns, int Rows)> sizes, int columns)
    {
        if (sizes.Count == 0) return (0, []);
        var area = sizes.Sum(s => s.Columns * s.Rows);
        var least = Math.Max(sizes.Max(s => s.Rows), (area + columns - 1) / columns);
        for (var rows = least; rows <= least + 1; rows++)
        {
            // By one column if that does it. The high ones go last: they hold a picture that suits their shape.
            foreach (var (most, highest) in new[] { (1, 1), (columns, 1), (columns, rows) })
            {
                var places = new SummaryPlace[sizes.Count];
                if (Fill(sizes, new bool[rows, columns], places, new bool[sizes.Count], rows * columns - area, most, highest)) return (rows, places);
            }
        }
        return WithHoles(sizes, columns);
    }

    /// <summary>Gives the first empty cell the first tile with which the rest still works out.</summary>
    /// <param name="free">The cells that are left for widening.</param>
    /// <param name="most">The columns one tile may be widened by.</param>
    /// <param name="highest">The rows of the highest tile that may be widened.</param>
    private static bool Fill(IReadOnlyList<(int Columns, int Rows)> sizes, bool[,] taken, SummaryPlace[] places, bool[] placed, int free, int most, int highest)
    {
        if (FirstEmpty(taken) is not var (column, row)) return true;
        // Another tile of the same size would fail the same way.
        var tried = new HashSet<(int Wider, (int, int) Size)>();
        for (var wider = 0; wider <= Math.Min(most, free); wider++)
        {
            for (var i = 0; i < sizes.Count; i++)
            {
                var (width, height) = (sizes[i].Columns + wider, sizes[i].Rows);
                // The first one stays in the corner.
                if (i > 0 && !placed[0]) break;
                if (placed[i] || (wider > 0 && (height > highest || wider * height > free)) || !tried.Add((wider, sizes[i]))) continue;
                var place = new SummaryPlace(column, row, width, height);
                if (!Fits(taken, place)) continue;
                Take(taken, place, true);
                placed[i] = true;
                places[i] = place;
                if (Fill(sizes, taken, places, placed, free - wider * height, most, highest)) return true;
                Take(taken, place, false);
                placed[i] = false;
            }
        }
        return false;
    }

    private static (int Rows, IReadOnlyList<SummaryPlace> Places) WithHoles(IReadOnlyList<(int Columns, int Rows)> sizes, int columns)
    {
        var taken = new bool[sizes.Sum(s => s.Rows), columns];
        var places = new List<SummaryPlace>();
        foreach (var size in sizes)
        {
            var place = Enumerable.Range(0, taken.Length)
                .Select(cell => new SummaryPlace(cell % columns, cell / columns, size.Columns, size.Rows))
                .First(p => Fits(taken, p));
            Take(taken, place, true);
            places.Add(place);
        }
        return (places.Max(p => p.Row + p.Rows), places);
    }

    private static (int Column, int Row)? FirstEmpty(bool[,] taken)
    {
        for (var row = 0; row < taken.GetLength(0); row++)
        {
            for (var column = 0; column < taken.GetLength(1); column++)
            {
                if (!taken[row, column]) return (column, row);
            }
        }
        return null;
    }

    private static bool Fits(bool[,] taken, SummaryPlace place)
    {
        if (place.Column + place.Columns > taken.GetLength(1) || place.Row + place.Rows > taken.GetLength(0)) return false;
        for (var row = place.Row; row < place.Row + place.Rows; row++)
        {
            for (var column = place.Column; column < place.Column + place.Columns; column++)
            {
                if (taken[row, column]) return false;
            }
        }
        return true;
    }

    private static void Take(bool[,] taken, SummaryPlace place, bool value)
    {
        for (var row = place.Row; row < place.Row + place.Rows; row++)
        {
            for (var column = place.Column; column < place.Column + place.Columns; column++) taken[row, column] = value;
        }
    }
}
