using Bunit;
using Javbuddy.Components.Shared;
using Javbuddy.Tests.TestSupport;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.JSInterop;

namespace Javbuddy.Tests.Components.Shared;

public class SlideOverDrawerTests : BunitContext
{

    public SlideOverDrawerTests()
    {
        JSInterop.AllowModalShell();
    }

    [Fact]
    public void ShowFalse_RendersNothing()
    {
        var cut = Render<SlideOverDrawer>(p =>
        {
            p.Add(x => x.Show, false);
            p.Add(x => x.Title, "javinizer-go");
            p.Add(x => x.OnClose, EventCallback.Empty);
        });

        Assert.Empty(cut.FindAll(".slide-over-drawer-overlay"));
    }

    [Fact]
    public void ShowTrue_RendersTitleAndChildContent()
    {
        var cut = Render<SlideOverDrawer>(p =>
        {
            p.Add(x => x.Show, true);
            p.Add(x => x.Title, "javinizer-go");
            p.Add(x => x.OnClose, EventCallback.Empty);
            p.AddChildContent("<div class=\"drawer-content-marker\">form here</div>");
        });

        Assert.NotEmpty(cut.FindAll(".slide-over-drawer-overlay"));
        Assert.Contains("javinizer-go", cut.Find(".slide-over-drawer-head h2").TextContent);
        Assert.NotEmpty(cut.FindAll(".drawer-content-marker"));
    }

    [Theory]
    [InlineData(".slide-over-drawer-close-btn")]
    [InlineData(".slide-over-drawer-overlay")]
    public void ClickingTheCloseButtonOrOverlay_InvokesOnClose(string selector)
    {
        var closed = false;

        var cut = Render<SlideOverDrawer>(p =>
        {
            p.Add(x => x.Show, true);
            p.Add(x => x.Title, "javinizer-go");
            p.Add(x => x.OnClose, EventCallback.Factory.Create(this, () => closed = true));
        });

        cut.Find(selector).Click();

        Assert.True(closed);
    }

    [Fact]
    public void ReRenderWhileShown_PreservesOverlay()
    {
        var cut = Render<SlideOverDrawer>(p =>
        {
            p.Add(x => x.Show, true);
            p.Add(x => x.Title, "minnano-av.com");
            p.Add(x => x.OnClose, EventCallback.Empty);
            p.AddChildContent("<input id=\"test-input\" />");
        });

        // Re-render (simulating state update or typing while open)
        cut.Render();

        Assert.NotEmpty(cut.FindAll(".slide-over-drawer-overlay"));
    }

    [Fact]
    public async Task Wide_AddsWideClass_AndCtrlEnterRaisesCallback_EscapeCloses()
    {
        var ctrlEnter = 0;
        var closed = 0;
        var cut = Render<SlideOverDrawer>(p =>
        {
            p.Add(x => x.Show, true);
            p.Add(x => x.Title, "T");
            p.Add(x => x.Wide, true);
            p.Add(x => x.OnClose, () => closed++);
            p.Add(x => x.OnCtrlEnter, () => ctrlEnter++);
        });

        Assert.Contains("slide-over-drawer-panel-wide", cut.Find(".slide-over-drawer-panel").ClassList);
        // The keys are heard in the browser (javbuddyKeys), bound to the overlay with Ctrl+Enter on; only those two reach .NET.
        var bind = Assert.Single(JSInterop.Invocations, i => i.Identifier == EscapeKeyTestExtensions.BindEscape);
        Assert.Contains("ctrlEnter = True", bind.Arguments[2]?.ToString());
        Assert.DoesNotContain(cut.Find(".slide-over-drawer-overlay").Attributes, a => a.Name.Equals("blazor:onkeydown", StringComparison.OrdinalIgnoreCase));
        await cut.InvokeAsync(() => cut.Instance.HandleBoundKey("Ctrl+Enter"));
        await cut.InvokeAsync(() => cut.Instance.HandleBoundKey("Escape"));

        Assert.Equal(1, ctrlEnter);
        Assert.Equal(1, closed);
    }

    [Fact]
    public void ReopeningTheDrawer_BindsTheNewOverlayAgain()
    {
        var cut = Render<SlideOverDrawer>(p => p.Add(x => x.Show, true).Add(x => x.Title, "T").Add(x => x.OnClose, EventCallback.Empty));
        cut.Render(p => p.Add(x => x.Show, false));
        cut.Render(p => p.Add(x => x.Show, true));
        cut.Render(p => p.Add(x => x.Title, "T2"));

        Assert.Equal(2, JSInterop.Invocations.Count(i => i.Identifier == EscapeKeyTestExtensions.BindEscape));
    }

    [Fact]
    public void NotWide_HasNoWideClass()
    {
        var cut = Render<SlideOverDrawer>(p =>
        {
            p.Add(x => x.Show, true);
            p.Add(x => x.Title, "T");
            p.Add(x => x.OnClose, EventCallback.Empty);
        });

        Assert.DoesNotContain("slide-over-drawer-panel-wide", cut.Find(".slide-over-drawer-panel").ClassList);
    }

    [Fact]
    public void Panel_IsAModalDialogLabelledByItsTitle()
    {
        var cut = Render<SlideOverDrawer>(p => p.Add(x => x.Show, true).Add(x => x.Title, "T").Add(x => x.OnClose, EventCallback.Empty));

        var panel = cut.Find(".slide-over-drawer-panel");
        Assert.Equal("dialog", panel.GetAttribute("role"));
        Assert.Equal("true", panel.GetAttribute("aria-modal"));
        Assert.Equal(cut.Find("h2").Id, panel.GetAttribute("aria-labelledby"));
        Assert.True(cut.Find(".slide-over-drawer-overlay").HasAttribute("data-modal-root"));
    }

    // Focusing the overlay from .NET threw when the page had been left right after the drawer opened, which broke the page
    // the user went to. The browser does it now, for an overlay that is still there.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task GoneWhileItsScriptsStart_MakesNoFurtherCalls(bool left)
    {
        var js = new HeldJsRuntime(EscapeKeyTestExtensions.BindEscape, "InertBackground.razor.js");
        Services.AddSingleton<IJSRuntime>(js);
        var cut = Render<SlideOverDrawer>(p => p.Add(x => x.Show, true).Add(x => x.Title, "T").Add(x => x.OnClose, EventCallback.Empty));

        if (left) await DisposeComponentsAsync();
        else cut.Render(p => p.Add(x => x.Show, false));
        await cut.InvokeAsync(js.Answer);

        Assert.Equal([EscapeKeyTestExtensions.BindEscape, BunitJSInteropExtensions.InertBackgroundModule], js.Calls);
        Assert.Empty(js.ReferenceCalls);
    }
}
