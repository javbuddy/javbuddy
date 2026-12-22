using Javbuddy.Components.Shared;

namespace Javbuddy.Tests.Components.Shared;

public class ToolbarMenusTests
{
    [Fact]
    public void OpeningOneMenu_ClosesTheOther_AndTogglingItAgainClosesIt()
    {
        var menus = new ToolbarMenus();

        menus.Toggle(ToolbarMenu.Filter);
        menus.Toggle(ToolbarMenu.Sort);

        Assert.False(menus.IsOpen(ToolbarMenu.Filter));
        Assert.True(menus.IsOpen(ToolbarMenu.Sort));

        menus.Toggle(ToolbarMenu.Sort);

        Assert.False(menus.AnyOpen);
    }

    [Fact]
    public void Close_ClosesTheOpenMenu()
    {
        var menus = new ToolbarMenus();
        menus.Toggle(ToolbarMenu.Columns);

        menus.Close();

        Assert.False(menus.AnyOpen);
    }
}
