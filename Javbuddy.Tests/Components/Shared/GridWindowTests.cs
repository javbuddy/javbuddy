using Javbuddy.Components.Shared;

namespace Javbuddy.Tests.Components.Shared;

public class GridWindowTests
{
    [Theory]
    [InlineData(40, 0, 12)]
    [InlineData(5, 0, 5)]
    [InlineData(0, 0, 0)]
    public void Initial_IsTheFirstFewCandidates(int total, int expectedStart, int expectedCount)
    {
        Assert.Equal(new GridWindow(expectedStart, expectedCount), GridWindow.Initial(total, 12));
    }

    [Fact]
    public void Clamp_RangeInsideTheSection_IsKeptAsIs()
    {
        Assert.Equal(new GridWindow(12, 18), GridWindow.Clamp(12, 18, 6, 40));
    }

    [Fact]
    public void Clamp_RangeRunningPastTheEnd_StopsAtTheLastCandidate()
    {
        Assert.Equal(new GridWindow(36, 4), GridWindow.Clamp(36, 18, 6, 40));
    }

    [Fact]
    public void Clamp_SectionScrolledFarAbove_KeepsItsLastRow()
    {
        // A section far above the viewport asks for a start beyond its end.
        Assert.Equal(new GridWindow(36, 4), GridWindow.Clamp(120, 30, 6, 40));
    }

    [Fact]
    public void Clamp_SectionFarBelow_KeepsItsFirstRow()
    {
        // A section far below the viewport asks for a negative count.
        Assert.Equal(new GridWindow(0, 6), GridWindow.Clamp(0, -42, 6, 40));
    }

    [Fact]
    public void Clamp_StartMidRow_AlignsDownToTheRow()
    {
        Assert.Equal(new GridWindow(12, 12), GridWindow.Clamp(14, 12, 6, 40));
    }

    [Fact]
    public void Clamp_HugeCount_IsCappedAtTheBackstop()
    {
        Assert.Equal(new GridWindow(0, GridWindow.MaxItems), GridWindow.Clamp(0, int.MaxValue, 2, 10_000));
    }

    [Fact]
    public void Clamp_EmptySection_IsEmpty()
    {
        Assert.Equal(new GridWindow(0, 0), GridWindow.Clamp(5, 10, 3, 0));
    }

    [Fact]
    public void Clamp_ZeroColumns_IsTreatedAsOne()
    {
        Assert.Equal(new GridWindow(3, 1), GridWindow.Clamp(3, 0, 0, 10));
    }
}
