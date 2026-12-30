using Bunit;
using Javbuddy.Components.Layout;
using Javbuddy.Components.Shared;
using Javbuddy.Tests.TestSupport;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Rendering;

namespace Javbuddy.Tests.Components.Shared;

/// <summary>A failing island (render, lifecycle or event handler) shows the small fallback instead of ending the
/// circuit, and Try again renders it afresh; the layout's page-level boundary shows its reload notice.</summary>
public class IslandErrorBoundaryTests : InteractiveBunitContext
{
    /// <summary>Throws while rendering as long as <see cref="Fail"/> is set.</summary>
    private sealed class Flaky : ComponentBase
    {
        public static bool Fail { get; set; }

        protected override void BuildRenderTree(RenderTreeBuilder builder)
        {
            if (Fail) throw new InvalidOperationException("boom");
            builder.AddMarkupContent(0, "<p class=\"flaky-ok\">fine</p>");
        }
    }

    /// <summary>A button whose click handler throws, like an unguarded page handler inside an island.</summary>
    private sealed class ThrowingButton : ComponentBase
    {
        protected override void BuildRenderTree(RenderTreeBuilder builder)
        {
            builder.OpenElement(0, "button");
            builder.AddAttribute(1, "class", "throwing");
            builder.AddAttribute(2, "onclick", EventCallback.Factory.Create(this, () => throw new InvalidOperationException("click failed")));
            builder.CloseElement();
        }
    }

    private IRenderedComponent<IslandErrorBoundary> RenderIsland<TChild>() where TChild : IComponent =>
        Render<IslandErrorBoundary>(p => p
            .Add(b => b.What, "The widget")
            .AddChildContent<TChild>());

    [Fact]
    public void ChildRenders_WhenNothingFails()
    {
        Flaky.Fail = false;

        var cut = RenderIsland<Flaky>();

        cut.Find(".flaky-ok");
        Assert.Empty(cut.FindAll(".island-error"));
    }

    [Fact]
    public void ThrowingChild_ShowsTheFallback_AndTryAgainRecovers()
    {
        Flaky.Fail = true;

        var cut = RenderIsland<Flaky>();

        Assert.Contains("The widget hit an unexpected error.", cut.Find(".island-error").TextContent);
        Assert.Empty(cut.FindAll(".flaky-ok"));

        Flaky.Fail = false;
        cut.Find(".island-error-recover").Click();

        cut.Find(".flaky-ok");
        Assert.Empty(cut.FindAll(".island-error"));
    }

    [Fact]
    public void ThrowingEventHandler_InsideTheIsland_ShowsTheFallback()
    {
        var cut = RenderIsland<ThrowingButton>();

        cut.Find("button.throwing").Click();

        cut.WaitForAssertion(() => cut.Find(".island-error"));
    }

    [Fact]
    public void MainLayout_ThrowingPage_ShowsTheReloadNotice()
    {
        ComponentFactories.AddStub<NavMenu>();
        ComponentFactories.AddStub<SearchBox>();
        ComponentFactories.AddStub<DatabaseMaintenanceNotice>();
        Flaky.Fail = true;

        var cut = Render<MainLayout>(p => p.Add(l => l.Body, (RenderFragment)(b =>
        {
            b.OpenComponent<Flaky>(0);
            b.CloseComponent();
        })));

        var notice = cut.Find(".page-error");
        Assert.Contains("This page hit an unexpected error", notice.TextContent);
        Assert.Equal("Reload the page", notice.QuerySelector("a")!.TextContent);
        // The app shell outside the page still renders.
        cut.Find(".app-header");
    }
}
