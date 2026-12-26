using Bunit;
using Javbuddy.Components.Pages.SystemStatisticsSections;
using Javbuddy.Services.Statistics;

namespace Javbuddy.Tests.Components.Pages.SystemStatisticsSections;

public class BarListTests : BunitContext
{
    private IRenderedComponent<BarList> RenderRows(params ChartRow[] rows) => Render<BarList>(p => p.Add(x => x.Rows, rows));

    [Fact]
    public void Render_ScalesBarsToTheLargestRow_AndShowsTheValues()
    {
        var cut = RenderRows(ChartRow.Bytes(new StatRow("A", 1, 4096)), ChartRow.Bytes(new StatRow("B", 9, 1024)));

        Assert.Equal(["width:100%", "width:25%"], cut.FindAll(".bar-list-fill").Select(f => f.GetAttribute("style")));
        Assert.Equal(["4 KB", "1 KB"], cut.FindAll(".bar-list-value").Select(v => v.TextContent));
        Assert.Empty(cut.FindAll(".bar-list-track-shown"));
    }

    [Fact]
    public void Render_WithMax_ScalesToIt()
    {
        var cut = Render<BarList>(p => p.Add(x => x.Rows, [new ChartRow("A", 5, "5")]).Add(x => x.Max, 20));

        Assert.Equal("width:25%", cut.Find(".bar-list-fill").GetAttribute("style"));
        Assert.Empty(cut.FindAll(".bar-list-track-shown"));
    }

    [Fact]
    public void Render_LinksOnlyTheLabelsThatHaveATarget()
    {
        var opened = 0;
        var cut = RenderRows(new ChartRow("A", 1, "1", Href: "/movies/A"), new ChartRow("B", 1, "1", OnOpen: () => opened++), new ChartRow("C", 1, "1"));

        Assert.Equal("/movies/A", Assert.Single(cut.FindAll("a")).GetAttribute("href"));
        var button = Assert.Single(cut.FindAll("button"));
        Assert.Equal("B", button.TextContent);
        button.Click();
        Assert.Equal(1, opened);
    }

    [Fact]
    public void Render_TellsLoadingFromEmpty()
    {
        var cut = Render<BarList>(p => p.Add(x => x.Rows, null));
        Assert.Equal(3, cut.FindAll(".skeleton").Count);
        Assert.DoesNotContain("No data", cut.Markup);
        cut.Render(p => p.Add(x => x.LoadingRows, 10));
        Assert.Equal(10, cut.FindAll(".skeleton").Count);

        cut = RenderRows();
        Assert.Empty(cut.FindAll(".skeleton, .bar-list"));
        Assert.Contains("No data", cut.Markup);
    }
}
