namespace Javbuddy.Components.Shared;

/// <summary>The dropdown menus a list page's toolbar can have open.</summary>
public enum ToolbarMenu { Filter, Sort, Density, Columns }

/// <summary>Which of a toolbar's <see cref="DropdownMenuButton"/>s is open: one at a time, so opening one closes the
/// others. The page renders its single backdrop while <see cref="AnyOpen"/>.</summary>
public sealed class ToolbarMenus
{
    private ToolbarMenu? open;

    public bool AnyOpen => open is not null;

    public bool IsOpen(ToolbarMenu menu) => open == menu;

    public void Toggle(ToolbarMenu menu) => open = open == menu ? null : menu;

    public void Close() => open = null;
}
