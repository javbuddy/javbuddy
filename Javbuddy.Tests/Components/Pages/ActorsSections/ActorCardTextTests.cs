using Javbuddy.Components.Pages.ActorsSections;

namespace Javbuddy.Tests.Components.Pages.ActorsSections;

public class ActorCardTextTests
{
    [Fact]
    public void TableMinWidth_AddsEachColumnsPixelsToTheFixedColumns_AndLeavesGapsAndPaddingInRem()
    {
        var columns = ActorCardText.TableColumns.Where(c => c.Key is "owned" or "state").ToList();

        // Favorite 32 + name 180 + owned 75 + state's minimum 160; four columns have three gaps.
        Assert.Equal("calc(447px + 3 * 0.75rem + 1rem)", ActorCardText.TableMinWidth(columns));
    }

    [Fact]
    public void EveryTableColumn_StatesItsMinimumWidthInPixels() =>
        Assert.All(ActorCardText.TableColumns, c => Assert.True(c.MinWidthPx > 0, c.Key));
}
