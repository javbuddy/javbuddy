using Bunit;
using Javbuddy.Components.Shared;

namespace Javbuddy.Tests.Components.Shared;

public class InfoTipTests : BunitContext
{
    [Fact]
    public void RendersTheTextAsTooltipAndAccessibleName_OnAFocusableGlyph()
    {
        var cut = Render<InfoTip>(p => p.Add(x => x.Text, "Scroll to zoom."));

        var tip = cut.Find("span.info-tip");
        Assert.Equal("i", tip.TextContent);
        Assert.Equal("Scroll to zoom.", tip.GetAttribute("data-tip"));
        Assert.Equal("Scroll to zoom.", tip.GetAttribute("aria-label"));
        Assert.Equal("img", tip.GetAttribute("role"));
        Assert.Equal("0", tip.GetAttribute("tabindex"));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, true)]
    public void PageHeader_AddsThePageVariantClass(bool pageHeader, bool expected)
    {
        var cut = Render<InfoTip>(p => p.Add(x => x.Text, "About.").Add(x => x.PageHeader, pageHeader));

        Assert.Equal(expected, cut.Find("span.info-tip").ClassList.Contains("info-tip-page"));
    }
}
