using Bunit;
using Javbuddy.Components.Shared;
using Javbuddy.Tests.TestSupport;
using Microsoft.AspNetCore.Components;

namespace Javbuddy.Tests.Components.Shared;

public class ModalShellTests : BunitContext
{
    private readonly BunitJSModuleInterop module;

    public ModalShellTests()
    {
        module = JSInterop.AllowModalShell();
    }

    private IRenderedComponent<ModalShell> RenderShell(
        Action? onClose = null,
        bool busy = false,
        bool withFooter = true,
        string? maxWidth = null) =>
        Render<ModalShell>(p =>
        {
            p.Add(x => x.Title, "Edit things")
                .Add(x => x.Busy, busy)
                .Add(x => x.OnClose, () => onClose?.Invoke())
                .AddChildContent("<p id=\"body\">Body text</p>");
            if (withFooter) p.Add(x => x.FooterContent, (RenderFragment)(b => b.AddMarkupContent(0, "<button id=\"ok\">OK</button>")));
            if (maxWidth is not null) p.Add(x => x.MaxWidth, maxWidth);
        });

    [Fact]
    public void HeaderActions_RenderBesideTheCloseButton()
    {
        var cut = Render<ModalShell>(p => p
            .Add(x => x.Title, "Edit things")
            .Add(x => x.HeaderActions, (RenderFragment)(b => b.AddMarkupContent(0, "<span id=\"hint\">i</span>"))));

        var actions = cut.Find(".modal-shell-header-actions");
        Assert.NotNull(actions.QuerySelector("#hint"));
        Assert.NotNull(actions.QuerySelector(".modal-shell-close-btn"));
        Assert.True(actions.InnerHtml.IndexOf("hint", StringComparison.Ordinal) < actions.InnerHtml.IndexOf("modal-shell-close-btn", StringComparison.Ordinal));
    }

    [Fact]
    public void RendersTitleBodyAndFooter()
    {
        var cut = RenderShell();

        Assert.Equal("Edit things", cut.Find(".modal-shell-title").TextContent);
        Assert.NotNull(cut.Find(".modal-shell-body #body"));
        Assert.NotNull(cut.Find(".modal-shell-footer #ok"));
    }

    [Fact]
    public void Panel_IsAModalDialogLabelledByItsTitle()
    {
        var cut = RenderShell();

        var panel = cut.Find(".modal-shell-panel");
        Assert.Equal("dialog", panel.GetAttribute("role"));
        Assert.Equal("true", panel.GetAttribute("aria-modal"));
        Assert.Equal(cut.Find(".modal-shell-title").Id, panel.GetAttribute("aria-labelledby"));
    }

    [Fact]
    public void TitleContent_TakesPrecedenceOverTitle()
    {
        var cut = Render<ModalShell>(p => p
            .Add(x => x.Title, "plain")
            .Add(x => x.TitleContent, (RenderFragment)(b => b.AddMarkupContent(0, "<em>rich</em>"))));

        Assert.Equal("rich", cut.Find(".modal-shell-title em").TextContent);
    }

    [Fact]
    public void NoFooterContent_DrawsNoFooter()
    {
        var cut = RenderShell(withFooter: false);

        Assert.Empty(cut.FindAll(".modal-shell-footer"));
    }

    [Fact]
    public void MaxWidth_IsAppliedToThePanel()
    {
        var cut = RenderShell(maxWidth: "680px");

        Assert.Contains("max-width: 680px", cut.Find(".modal-shell-panel").GetAttribute("style"));
    }

    [Fact]
    public async Task CloseButton_BackdropClickAndEscape_RaiseOnClose()
    {
        var closed = 0;
        var cut = RenderShell(onClose: () => closed++);

        cut.Find(".modal-shell-close-btn").Click();
        cut.Find(".modal-shell-backdrop").Click();
        await cut.PressEscapeInModalAsync();

        Assert.Equal(3, closed);
    }

    [Fact]
    public async Task NoBlazorKeyHandler_OnlyTheForwardedEscapeCloses()
    {
        var closed = 0;
        var cut = RenderShell(onClose: () => closed++);

        // Every key typed in the dialog's fields would otherwise cost a round trip and re-render it.
        Assert.DoesNotContain(cut.Find(".modal-shell-backdrop").Attributes, a => a.Name.Equals("blazor:onkeydown", StringComparison.OrdinalIgnoreCase));
        await cut.InvokeAsync(() => cut.Instance.HandleBoundKey("Enter"));

        Assert.Equal(0, closed);
    }

    [Fact]
    public async Task Busy_BlocksEveryWayOfClosing()
    {
        var closed = 0;
        var cut = RenderShell(onClose: () => closed++, busy: true);

        Assert.True(cut.Find(".modal-shell-close-btn").HasAttribute("disabled"));
        cut.Find(".modal-shell-backdrop").Click();
        await cut.PressEscapeInModalAsync();

        Assert.Equal(0, closed);
    }

    [Fact]
    public void SpreadFooter_AddsTheSpreadClass_OnlyWhenAsked()
    {
        Assert.Empty(RenderShell().FindAll(".modal-shell-footer-spread"));

        var cut = Render<ModalShell>(p => p
            .Add(x => x.SpreadFooter, true)
            .Add(x => x.FooterContent, (RenderFragment)(b => b.AddMarkupContent(0, "<button>OK</button>"))));

        Assert.Single(cut.FindAll(".modal-shell-footer.modal-shell-footer-spread"));
    }

    [Fact]
    public void BindsEscapeAndTakesTheFocusOnOpen_AndOnlyThen()
    {
        var cut = RenderShell();

        Assert.Single(module.Invocations, i => i.Identifier == "init");
        Assert.True(cut.Find(".modal-shell-backdrop").HasAttribute("data-modal-root"));
        var bind = Assert.Single(JSInterop.Invocations, i => i.Identifier == EscapeKeyTestExtensions.BindEscape);
        Assert.Contains("stopPropagation = False", bind.Arguments[2]?.ToString());

        // A re-render (the host's state changing while it's open) must not pull focus back.
        cut.Render(p => p.Add(x => x.Title, "Another title"));
        cut.Render(p => p.Add(x => x.Busy, true));

        Assert.Single(module.Invocations, i => i.Identifier == "init");
        Assert.Single(JSInterop.Invocations, i => i.Identifier == EscapeKeyTestExtensions.BindEscape);
    }

    [Fact]
    public void BindsEscapeBeforeTakingTheFocus_AndPassesStopPropagation()
    {
        Render<ModalShell>(p => p.Add(x => x.Title, "t").Add(x => x.StopPropagation, true));

        // An Escape pressed once the dialog has the focus must be heard.
        var identifiers = JSInterop.Invocations.Select(i => i.Identifier).ToList();
        Assert.True(identifiers.IndexOf(EscapeKeyTestExtensions.BindEscape) < identifiers.IndexOf("import"));
        Assert.Contains("stopPropagation = True", JSInterop.Invocations.Single(i => i.Identifier == EscapeKeyTestExtensions.BindEscape).Arguments[2]?.ToString());
    }

    [Fact]
    public void Height_SetsThePanelHeightVariable_OnlyWhenGiven()
    {
        Assert.DoesNotContain("--modal-shell-height", RenderShell().Find(".modal-shell-panel").GetAttribute("style"));

        var cut = Render<ModalShell>(p => p.Add(x => x.Title, "t").Add(x => x.Height, "85vh"));

        Assert.Contains("--modal-shell-height: 85vh", cut.Find(".modal-shell-panel").GetAttribute("style"));
    }

    // app.css gives Bootstrap's muted text and outline buttons the dark theme's colours in there (#725).
    [Fact]
    public void ADialogThatIsAlwaysDark_IsMarkedAsSuch_AndAThemedOneIsNot()
    {
        Assert.Contains("modal-shell-dark", RenderShell().Find(".modal-shell-backdrop").ClassList);
        var themed = Render<ModalShell>(p => p.Add(x => x.Title, "t").Add(x => x.Themed, true));
        Assert.DoesNotContain("modal-shell-dark", themed.Find(".modal-shell-backdrop").ClassList);
    }

    [Fact]
    public void ZIndexAndBackdropClass_AreAppliedToTheBackdrop_OnlyWhenGiven()
    {
        var plain = RenderShell().Find(".modal-shell-backdrop");
        Assert.DoesNotContain("z-index", plain.GetAttribute("style") ?? "");

        var cut = Render<ModalShell>(p => p.Add(x => x.Title, "t").Add(x => x.ZIndex, 1060).Add(x => x.BackdropClass, "my-backdrop"));
        var backdrop = cut.Find(".modal-shell-backdrop");

        Assert.Contains("z-index: 1060", backdrop.GetAttribute("style"));
        Assert.Contains("my-backdrop", backdrop.ClassName);
    }

    [Fact]
    public void StopPropagation_StopsBackdropClicksAndKeysBubbling_OnlyWhenAsked()
    {
        static string Attrs(IRenderedComponent<ModalShell> c) => string.Join(",", c.Find(".modal-shell-backdrop").Attributes.Select(a => a.Name));

        var off = Attrs(RenderShell());
        Assert.DoesNotContain("onkeydown:stopPropagation", off, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("onclick:stopPropagation", off, StringComparison.OrdinalIgnoreCase);

        var on = Attrs(Render<ModalShell>(p => p.Add(x => x.Title, "t").Add(x => x.StopPropagation, true)));
        Assert.Contains("onkeydown:stopPropagation", on, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("onclick:stopPropagation", on, StringComparison.OrdinalIgnoreCase);
    }
}
