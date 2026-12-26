using Bunit;
using Javbuddy.Components.Pages.SystemStatisticsSections;
using Javbuddy.Services.Statistics;

namespace Javbuddy.Tests.Components.Pages.SystemStatisticsSections;

public class BarListTests : BunitContext
{
    [Fact]
    public void Render_ScalesBarsToTheLargestRow()
    {
        var cut = Render<BarList>(p => p.Add(x => x.Rows, new[] { new StatRow("A", 10), new StatRow("B", 5) }));

        var fills = cut.FindAll(".bar-list-fill");
        Assert.Contains("width:100%", fills[0].GetAttribute("style"));
        Assert.Contains("width:50%", fills[1].GetAttribute("style"));
    }

    [Fact]
    public void Render_WithShowBytes_AppendsTheSize()
    {
        var cut = Render<BarList>(p => p
            .Add(x => x.Rows, new[] { new StatRow("A", 2, 2048) })
            .Add(x => x.ShowBytes, true));

        Assert.Contains("2 ·", cut.Find(".bar-list-value").TextContent);
    }

    [Fact]
    public void Render_ByBytes_ComparesAndShowsTheSizes()
    {
        var cut = Render<BarList>(p => p
            .Add(x => x.Rows, new[] { new StatRow("A", 1, 4096), new StatRow("B", 9, 1024) })
            .Add(x => x.ByBytes, true));

        Assert.Equal(["4 KB", "1 KB"], cut.FindAll(".bar-list-value").Select(v => v.TextContent));
        Assert.Contains("width:25%", cut.FindAll(".bar-list-fill")[1].GetAttribute("style"));
    }

    [Fact]
    public void Render_WithNoRows_ShowsEmptyMessage()
    {
        var cut = Render<BarList>(p => p.Add(x => x.Rows, Array.Empty<StatRow>()));

        Assert.Empty(cut.FindAll(".bar-list"));
        Assert.Contains("No data", cut.Markup);
    }
}
