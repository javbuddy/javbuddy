using Bunit;
using Javbuddy.Components.Pages.SystemStatisticsSections;
using Javbuddy.Services.Statistics;

namespace Javbuddy.Tests.Components.Pages.SystemStatisticsSections;

public class ShareMetersTests : BunitContext
{
    [Theory]
    [InlineData(200, "50 · 25%", "width:25%")]
    [InlineData(0, "50 · 0%", "width:0%")]
    public void Render_FillsEachMeterToItsShareOfTheTotal(int total, string text, string width)
    {
        var cut = Render<ShareMeters>(p => p.Add(x => x.Rows, [new StatRow("Scenes", 50)]).Add(x => x.Total, total));

        Assert.Equal(text, cut.Find(".bar-list-value").TextContent);
        Assert.Equal(width, cut.Find(".bar-list-track-shown .bar-list-fill").GetAttribute("style"));
    }

    [Fact]
    public void ARowOfZero_OpensNothing()
    {
        var cut = Render<ShareMeters>(p => p
            .Add(x => x.Rows, [new StatRow("Scenes", 50), new StatRow("Apexes", 0)])
            .Add(x => x.Total, 100)
            .Add(x => x.OnOpen, _ => () => { }));

        Assert.Equal("Scenes", Assert.Single(cut.FindAll("button")).TextContent);
    }

    [Fact]
    public void ForRanges_ALoneColumn_OpensNothing()
    {
        ChartPoint full = new("20–24", 4, "4", OnOpen: () => { }), empty = full with { Value = 0 };

        Assert.All(ChartPoint.ForRanges([full, empty]), p => Assert.Null(p.OnOpen));
        Assert.All(ChartPoint.ForRanges([full, full, empty]), p => Assert.NotNull(p.OnOpen));
    }
}
