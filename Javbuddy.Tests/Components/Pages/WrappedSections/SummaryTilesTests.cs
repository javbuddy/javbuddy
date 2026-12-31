using Javbuddy.Components.Pages.WrappedSections;

namespace Javbuddy.Tests.Components.Pages.WrappedSections;

public class SummaryTilesTests
{
    // As on the card: hours, streak, movie, actor, month, hour, tag, viewer, clips, added, record, new actors.
    private static readonly (int Columns, int Rows)[] All = [(2, 1), (1, 1), (2, 2), (1, 2), (1, 1), (1, 1), (1, 1), (2, 1), (1, 1), (1, 1), (1, 1), (1, 1)];

    /// <summary>Whichever cards a year has: no tile overlaps another, and none leaves a hole.</summary>
    [Theory]
    [InlineData(3)]
    [InlineData(6)]
    public void AnyChoiceOfThreeTilesOrMore_FillsTheCard(int columns)
    {
        for (var choice = 0; choice < 1 << (All.Length - 1); choice++)
        {
            (int Columns, int Rows)[] sizes = [All[0], .. All.Skip(1).Where((_, i) => (choice & (1 << i)) != 0)];
            if (sizes.Length < 3) continue;

            var (rows, places) = SummaryTiles.Arrange(sizes, columns);

            var cells = places.SelectMany(p => from row in Enumerable.Range(p.Row, p.Rows) from column in Enumerable.Range(p.Column, p.Columns) select (row, column)).ToList();
            Assert.True(cells.Count == cells.Distinct().Count(), $"{string.Join(' ', sizes)} overlap");
            Assert.True(cells.Count == rows * columns, $"{string.Join(' ', sizes)} leave a hole");
            Assert.Equal((0, 0), (places[0].Column, places[0].Row));
            Assert.All(places.Zip(sizes), p => Assert.True(p.First.Columns >= p.Second.Columns && p.First.Rows == p.Second.Rows));
        }
    }

    [Fact]
    public void NoTiles_TakeNoRows() => Assert.Equal(0, SummaryTiles.Arrange([], 6).Rows);
}
