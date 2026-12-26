using Bunit;
using Javbuddy.Components.Pages.SystemStatisticsSections;
using Microsoft.AspNetCore.Components.Web;

namespace Javbuddy.Tests.Components.Pages.SystemStatisticsSections;

public class ColumnChartTests : BunitContext
{
    private static ChartPoint Point(string label, double value) => new(label, value, $"{value} GB");

    private static string[] Tips(IRenderedComponent<ColumnChart> cut) => [.. cut.FindAll(".chart-hit").Select(h => h.GetAttribute("data-tip")!)];

    [Fact]
    public void Render_ScalesTheColumns_AndShowsAFewValuesAtOnce()
    {
        var cut = Render<ColumnChart>(p => p.Add(x => x.Label, "Sizes").Add(x => x.Points, [Point("A", 10), Point("B", 5), Point("C", 0)]));

        Assert.Equal(["height:88%", "height:44%"], cut.FindAll(".column-chart-bar").Select(b => b.GetAttribute("style")));
        Assert.Equal(["10 GB", "5 GB", "0 GB"], cut.FindAll(".column-chart-value").Select(v => v.TextContent));
        Assert.Equal(["A: 10 GB", "B: 5 GB", "C: 0 GB"], Tips(cut));
        Assert.Equal("Sizes", cut.Find("[role=group]").GetAttribute("aria-label"));
    }

    [Fact]
    public void Render_ManyColumns_ShowsTheHighestValue_AndEveryThirdLabel()
    {
        var points = Enumerable.Range(1, 9).Select(i => new ChartPoint($"Year {i}", i, $"{i}", $"{i}")).ToList();

        var cut = Render<ColumnChart>(p => p.Add(x => x.Label, "Years").Add(x => x.Points, points).Add(x => x.LabelEvery, 3));

        Assert.Equal("9", Assert.Single(cut.FindAll(".column-chart-value")).TextContent);
        Assert.Equal(["1", "", "", "4", "", "", "7", "", ""], cut.FindAll(".column-chart-axis span").Select(s => s.TextContent));
        Assert.Equal("Year 9: 9", Tips(cut)[^1]);
    }

    [Fact]
    public void Render_ManyColumns_ShowsATiedHighestValueOnce()
    {
        var cut = Render<ColumnChart>(p => p.Add(x => x.Label, "Years").Add(x => x.Points, Enumerable.Range(1, 9).Select(i => Point($"{i}", 5)).ToList()));

        Assert.Single(cut.FindAll(".column-chart-value"));
    }

    [Fact]
    public void Render_Stacked_ScalesByTheSum_AndNamesBothParts()
    {
        var cut = Render<ColumnChart>(p => p
            .Add(x => x.Label, "Freed")
            .Add(x => x.Points, [Point("Jan", 5), Point("Feb", 5)])
            .Add(x => x.SecondPoints, [Point("Jan", 5), Point("Feb", 0)])
            .Add(x => x.Name, "Scenes")
            .Add(x => x.SecondName, "Movies"));

        Assert.Equal(["height:44%", "height:44%", "height:44%"], cut.FindAll(".column-chart-bar").Select(b => b.GetAttribute("style")));
        Assert.Single(cut.FindAll(".column-chart-bar.column-chart-second"));
        Assert.Equal("Jan\nScenes: 5 GB\nMovies: 5 GB", Tips(cut)[0]);
        Assert.Equal(["Scenes", "Movies"], cut.FindAll(".column-chart-legend span").Select(s => s.TextContent));
    }

    [Fact]
    public void AColumnWithSomethingInIt_CanBeClicked()
    {
        var opened = "";
        var cut = Render<ColumnChart>(p => p.Add(x => x.Label, "Ages").Add(x => x.Points,
            [Point("A", 0) with { OnOpen = () => opened += "A" }, Point("B", 2) with { OnOpen = () => opened += "B" }, Point("C", 1)]));

        var hit = Assert.Single(cut.FindAll("button.chart-hit"));
        Assert.Equal("B", hit.GetAttribute("aria-label")![..1]);
        hit.Click();

        Assert.Equal("B", opened);
        Assert.Equal(3, cut.FindAll(".chart-hit").Count);
    }

    [Fact]
    public void Render_TellsLoadingFromEmpty()
    {
        var cut = Render<ColumnChart>(p => p.Add(x => x.Label, "Sizes").Add(x => x.Points, null));
        Assert.Single(cut.FindAll(".skeleton"));

        cut = Render<ColumnChart>(p => p.Add(x => x.Label, "Sizes").Add(x => x.Points, [Point("A", 0)]));
        Assert.Equal("No data.", cut.Find("p").TextContent);
        Assert.Empty(cut.FindAll(".chart-hit"));
    }

    [Fact]
    public async Task ArrowKeys_GoFromValueToValue()
    {
        var cut = Render<ColumnChart>(p => p.Add(x => x.Label, "Sizes").Add(x => x.Points, [Point("A", 1), Point("B", 2)]));
        Assert.Equal(["0", "-1"], cut.FindAll(".chart-hit").Select(h => h.GetAttribute("tabindex")));

        await cut.FindAll(".chart-hit")[0].KeyDownAsync(new KeyboardEventArgs { Key = "ArrowRight" });
        await cut.FindAll(".chart-hit")[1].KeyDownAsync(new KeyboardEventArgs { Key = "ArrowRight" });
        await cut.FindAll(".chart-hit")[0].KeyDownAsync(new KeyboardEventArgs { Key = "ArrowLeft" });

        JSInterop.VerifyFocusAsyncInvoke(calledTimes: 1);

        // The focused value takes over the tab stop.
        await cut.FindAll(".chart-hit")[1].FocusAsync(new FocusEventArgs());
        Assert.Equal(["-1", "0"], cut.FindAll(".chart-hit").Select(h => h.GetAttribute("tabindex")));
    }
}
