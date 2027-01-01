using Bunit;
using Javbuddy.Components.Pages.MovieDetailSections;
using Javbuddy.Tests.TestSupport;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;

namespace Javbuddy.Tests.Components.Pages.MovieDetailSections;

public class ToolbarMenuButtonTests : BunitContext
{

    public ToolbarMenuButtonTests()
    {
        JSInterop.AllowEscapeKeys();
    }

    private IRenderedComponent<ToolbarMenuButton> RenderMenu(Action? onFirst = null, bool secondDisabled = false) =>
        Render<ToolbarMenuButton>(p => p
            .Add(x => x.Label, "Tools")
            .Add(x => x.ChildContent, (RenderFragment)(b =>
            {
                b.OpenComponent<ToolbarMenuItem>(0);
                b.AddAttribute(1, nameof(ToolbarMenuItem.OnClick), EventCallback.Factory.Create(this, () => onFirst?.Invoke()));
                b.AddAttribute(2, nameof(ToolbarMenuItem.ChildContent), (RenderFragment)(c => c.AddContent(0, "Crop Cover")));
                b.CloseComponent();
                b.OpenComponent<ToolbarMenuItem>(3);
                b.AddAttribute(4, nameof(ToolbarMenuItem.Disabled), secondDisabled);
                b.AddAttribute(5, nameof(ToolbarMenuItem.ChildContent), (RenderFragment)(c => c.AddContent(0, "Repair Video")));
                b.CloseComponent();
            })));

    [Fact]
    public void RendersClosedByDefault()
    {
        var cut = RenderMenu();

        var trigger = cut.Find("button.toolbar-menu-btn");
        Assert.Contains("Tools", trigger.TextContent);
        Assert.Equal("false", trigger.GetAttribute("aria-expanded"));
        Assert.Empty(cut.FindAll(".toolbar-menu-list"));
    }

    [Fact]
    public void ClickingTrigger_OpensMenuWithItems_AndClickingAgainClosesIt()
    {
        var cut = RenderMenu();

        cut.Find("button.toolbar-menu-btn").Click();

        Assert.Equal("true", cut.Find("button.toolbar-menu-btn").GetAttribute("aria-expanded"));
        Assert.Equal(["Crop Cover", "Repair Video"], cut.FindAll(".toolbar-menu-item").Select(b => b.TextContent.Trim()));

        cut.Find("button.toolbar-menu-btn").Click();

        Assert.Empty(cut.FindAll(".toolbar-menu-list"));
    }

    [Fact]
    public void ClickingItem_RunsItsHandler_AndClosesMenu()
    {
        var clicks = 0;
        var cut = RenderMenu(onFirst: () => clicks++);

        cut.Find("button.toolbar-menu-btn").Click();
        cut.FindAll(".toolbar-menu-item")[0].Click();

        Assert.Equal(1, clicks);
        Assert.Empty(cut.FindAll(".toolbar-menu-list"));
    }

    [Theory]
    [InlineData(0, 1)] // Enter or Space
    [InlineData(1, 0)] // the mouse
    public void PickingAnItem_FocusesTheButton_OnlyWithTheKeyboard(long clickCount, int focused)
    {
        JSInterop.SetupVoid("Blazor._internal.domWrapper.focus", _ => true).SetVoidResult();
        var clicks = 0;
        var cut = RenderMenu(onFirst: () => clicks++);
        cut.Find("button.toolbar-menu-btn").Click();

        cut.FindAll(".toolbar-menu-item")[0].Click(new MouseEventArgs { Detail = clickCount });

        Assert.Equal(1, clicks);
        Assert.Empty(cut.FindAll(".toolbar-menu-list"));
        Assert.Equal(focused, JSInterop.Invocations.Count(i => i.Identifier == "Blazor._internal.domWrapper.focus"));
    }

    [Fact]
    public void ClickingBackdrop_ClosesMenu()
    {
        var cut = RenderMenu();

        cut.Find("button.toolbar-menu-btn").Click();
        cut.Find(".toolbar-menu-backdrop").Click();

        Assert.Empty(cut.FindAll(".toolbar-menu-list"));
    }

    [Fact]
    public async Task Escape_ClosesMenu()
    {
        var cut = RenderMenu();
        Assert.Empty(JSInterop.Invocations);

        cut.Find("button.toolbar-menu-btn").Click();
        cut.Find("button.toolbar-menu-btn").Click();
        cut.Find("button.toolbar-menu-btn").Click();
        // Bound once, on the first opening: the wrapper it listens on outlives the menu.
        Assert.Single(JSInterop.Invocations, i => i.Identifier == EscapeKeyTestExtensions.BindEscape);
        await cut.InvokeAsync(() => cut.Instance.HandleBoundKey("Escape"));

        Assert.Empty(cut.FindAll(".toolbar-menu-list"));
    }

    // app-shell.js keeps an Escape pressed in a marked menu until the menu is bound.
    [Fact]
    public void OnlyAnOpenMenu_IsMarkedForEscape()
    {
        var cut = RenderMenu();
        Assert.Empty(cut.FindAll("[data-escape-menu]"));

        cut.Find("button.toolbar-menu-btn").Click();

        Assert.Single(cut.FindAll(".toolbar-menu[data-escape-menu]"));
    }

    /// <summary>Otherwise the focus goes with the entry that had it. A click elsewhere closes the menu too, and keeps the focus
    /// where that put it.</summary>
    [Fact]
    public async Task ClosingWithEscape_FocusesTheButton_ButClickingElsewhereDoesNot()
    {
        JSInterop.SetupVoid("Blazor._internal.domWrapper.focus", _ => true).SetVoidResult();
        var cut = RenderMenu();
        cut.Find("button.toolbar-menu-btn").Click();
        cut.Find(".toolbar-menu-backdrop").Click();
        // The menu is closed by now.
        await cut.InvokeAsync(() => cut.Instance.HandleBoundKey("Escape"));
        Assert.DoesNotContain(JSInterop.Invocations, i => i.Identifier == "Blazor._internal.domWrapper.focus");

        cut.Find("button.toolbar-menu-btn").Click();
        await cut.InvokeAsync(() => cut.Instance.HandleBoundKey("Escape"));

        Assert.Empty(cut.FindAll(".toolbar-menu-list"));
        Assert.Single(JSInterop.Invocations, i => i.Identifier == "Blazor._internal.domWrapper.focus");
    }

    [Fact]
    public void DisabledItem_RendersDisabled()
    {
        var cut = RenderMenu(secondDisabled: true);

        cut.Find("button.toolbar-menu-btn").Click();

        var items = cut.FindAll(".toolbar-menu-item");
        Assert.False(items[0].HasAttribute("disabled"));
        Assert.True(items[1].HasAttribute("disabled"));
    }

    private IRenderedComponent<ToolbarMenuGroup> RenderGroup() =>
        Render<ToolbarMenuGroup>(p => p.Add(x => x.ChildContent, (RenderFragment)(b =>
        {
            b.OpenComponent<ToolbarMenuButton>(0);
            b.AddAttribute(1, nameof(ToolbarMenuButton.Label), "Refresh");
            b.AddAttribute(2, nameof(ToolbarMenuButton.ChildContent), (RenderFragment)(c => c.AddContent(0, "Refresh item")));
            b.CloseComponent();
            b.OpenComponent<ToolbarMenuButton>(3);
            b.AddAttribute(4, nameof(ToolbarMenuButton.Label), "Tools");
            b.AddAttribute(5, nameof(ToolbarMenuButton.ChildContent), (RenderFragment)(c => c.AddContent(0, "Tools item")));
            b.CloseComponent();
        })));

    [Fact]
    public void InAGroup_OpeningAnotherMenuClosesTheOpenOne_InASingleClick()
    {
        var cut = RenderGroup();
        var buttons = cut.FindAll("button.toolbar-menu-btn");

        buttons[0].Click();
        Assert.Single(cut.FindAll(".toolbar-menu-list"));

        // The second button is clicked directly (it sits above the first menu's backdrop).
        buttons[1].Click();

        var lists = cut.FindAll(".toolbar-menu-list");
        Assert.Single(lists);
        Assert.Contains("Tools item", lists[0].TextContent);
        var expanded = cut.FindAll("button.toolbar-menu-btn").Select(b => b.GetAttribute("aria-expanded") ?? "").ToArray();
        Assert.Equal(["false", "true"], expanded);
    }

    [Fact]
    public void InAGroup_BackdropClickStillClosesTheMenu()
    {
        var cut = RenderGroup();

        cut.FindAll("button.toolbar-menu-btn")[0].Click();
        cut.Find(".toolbar-menu-backdrop").Click();

        Assert.Empty(cut.FindAll(".toolbar-menu-list"));
    }
}
