using Bunit;
using Javbuddy.Components.Shared;

namespace Javbuddy.Tests.Components.Shared;

public class SkeletonTests : BunitContext
{
    [Fact]
    public void ByDefault_IsOneLineOfText_HiddenFromAssistiveTech()
    {
        var slot = Render<Skeleton>().Find("span.skeleton");

        Assert.Equal("width:100%;height:1em", slot.GetAttribute("style"));
        Assert.Equal("true", slot.GetAttribute("aria-hidden"));
        Assert.Empty(slot.TextContent);
    }

    [Fact]
    public void TakesItsSizeShapeAndClass()
    {
        var slot = Render<Skeleton>(p => p
            .Add(c => c.Width, "96px")
            .Add(c => c.Height, "96px")
            .Add(c => c.Circle, true)
            .Add(c => c.Block, true)
            .Add(c => c.CssClass, "extra")).Find("span.skeleton");

        Assert.Equal("width:96px;height:96px", slot.GetAttribute("style"));
        Assert.Contains("skeleton-circle", slot.ClassList);
        Assert.Contains("skeleton-block", slot.ClassList);
        Assert.Contains("extra", slot.ClassList);
    }
}
