using Bunit;
using Javbuddy.Components.Shared;

namespace Javbuddy.Tests.Components.Shared;

public class VrViewMenuTests : BunitContext
{
    /// <summary>Opens the VR view menu and picks the item with this label.</summary>
    internal static void Pick<T>(IRenderedComponent<T> cut, string label) where T : Microsoft.AspNetCore.Components.IComponent
    {
        cut.Find(".player-menu-vr .player-menu-button").Click();
        cut.FindAll(".player-menu-vr .player-menu-item").Single(i => i.TextContent.Contains(label)).Click();
    }

    [Theory]
    [InlineData(null, 0, "VR view: off")]
    [InlineData("equirect", 1, "VR view: Equirectangular 180°")]
    [InlineData("fisheye", 2, "VR view: Fisheye 180°")]
    [InlineData("equirect360-tb", 3, "VR view: 360° top-bottom")]
    [InlineData("flat-tb", 4, "VR view: 3D full top-bottom")]
    [InlineData("flat-sbs", 5, "VR view: 3D full side-by-side")]
    public void TheMenu_TicksTheView_AndTheButtonNamesIt(string? view, int ticked, string title)
    {
        var cut = Render<VrViewMenu>(p => p.Add(x => x.View, view));
        var button = cut.Find(".player-menu-button");
        Assert.Equal(title, button.GetAttribute("aria-label"));
        Assert.Equal(view is not null, button.ClassList.Contains("player-menu-button-on"));

        button.Click();

        Assert.Equal(Enumerable.Range(0, 6).Select(i => i == ticked ? "true" : "false"),
            cut.FindAll(".player-menu-item").Select(i => i.GetAttribute("aria-checked")));
    }

    [Theory]
    [InlineData("Off", null)]
    [InlineData("Equirectangular", "equirect")]
    [InlineData("Fisheye", "fisheye")]
    [InlineData("360° top-bottom", "equirect360-tb")]
    [InlineData("3D full top-bottom", "flat-tb")]
    [InlineData("3D full side-by-side", "flat-sbs")]
    public void Picking_ReportsTheView_AndClosesTheMenu(string label, string? expected)
    {
        var picked = new List<string?>();
        var cut = Render<VrViewMenu>(p => p.Add(x => x.View, "equirect").Add(x => x.ViewChanged, picked.Add));

        Pick(cut, label);

        Assert.Equal([expected], picked);
        Assert.Empty(cut.FindAll(".player-menu-panel"));
    }

    [Fact]
    public void AClickBesideTheMenu_ClosesIt()
    {
        var cut = Render<VrViewMenu>();
        cut.Find(".player-menu-button").Click();

        cut.Find(".player-menu-backdrop").Click();

        Assert.Empty(cut.FindAll(".player-menu-panel"));
    }
}
