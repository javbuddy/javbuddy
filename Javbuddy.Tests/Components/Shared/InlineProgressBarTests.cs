using Bunit;
using Javbuddy.Components.Shared;

namespace Javbuddy.Tests.Components.Shared;

public class InlineProgressBarTests : BunitContext
{
    [Fact]
    public void FillsToThePercentage_AndCarriesTheHostsClass()
    {
        var cut = Render<InlineProgressBar>(p => p.Add(x => x.Percentage, 42).Add(x => x.CssClass, "mb-3"));

        var bar = cut.Find(".progress.mb-3 [role='progressbar']");
        Assert.Equal("42", bar.GetAttribute("aria-valuenow"));
        Assert.Contains("width: 42%", bar.GetAttribute("style"));
    }
}
