using Bunit;
using Javbuddy.Components.Pages.SystemStatisticsSections;

namespace Javbuddy.Tests.Components.Pages.SystemStatisticsSections;

public class LineChartTests : BunitContext
{
    private IRenderedComponent<LineChart> RenderPoints(params ChartPoint[]? points) => Render<LineChart>(p => p
        .Add(x => x.Label, "Growth")
        .Add(x => x.Points, points)
        .Add(x => x.Format, v => $"{v:0.#} TB"));

    [Fact]
    public void Render_DrawsTheLineOnARoundScale_WithTheLabelsGiven()
    {
        var cut = RenderPoints(new("Jan 2024", 7, "7 TB", "2024"), new("Feb 2024", 7, "7 TB"), new("Dec 2026", 12.4, "12.4 TB", "Now"));

        Assert.Equal(["14 TB", "7 TB", "0"], cut.FindAll(".line-chart-scale span").Select(s => s.TextContent));
        Assert.Equal("M0 50L50 50L100 11.43", cut.Find(".line-chart-line").GetAttribute("d"));
        Assert.Equal([("2024", "left:0%"), ("Now", "left:100%")], cut.FindAll(".line-chart-axis span").Select(s => (s.TextContent, s.GetAttribute("style")!)));
        Assert.Equal(["Jan 2024: 7 TB", "Feb 2024: 7 TB", "Dec 2026: 12.4 TB"], cut.FindAll(".chart-hit").Select(h => h.GetAttribute("data-tip")));
    }

    [Fact]
    public void Render_ASinglePoint_IsALevelLine()
    {
        var cut = RenderPoints(new ChartPoint("Now", 4, "4 TB", "Now"));

        Assert.Equal("M0 0L100 0", cut.Find(".line-chart-line").GetAttribute("d"));
        Assert.Single(cut.FindAll(".chart-hit"));
    }

    [Fact]
    public void Render_TellsLoadingFromEmpty()
    {
        Assert.Single(RenderPoints(null).FindAll(".skeleton"));
        Assert.Equal("No data.", RenderPoints().Find("p").TextContent);
    }
}
