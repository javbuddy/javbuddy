using Bunit;
using Javbuddy.Components.Pages.SystemStatisticsSections;

namespace Javbuddy.Tests.Components.Pages.SystemStatisticsSections;

public class StatCardTests : BunitContext
{
    [Fact]
    public void Switch_StartsOnTheFirstOption_AndChangesTheContent()
    {
        var cut = Render<StatCard>(p => p
            .Add(x => x.Title, "Space hogs")
            .Add(x => x.Options, ["Biggest", "GB per hour"])
            .Add(x => x.ChildContent, option => $"<p class=\"content\">{option}</p>"));

        Assert.Equal("Biggest", cut.Find(".content").TextContent);
        cut.FindAll("button")[1].Click();

        Assert.Equal("GB per hour", cut.Find(".content").TextContent);
        Assert.Equal(["false", "true"], cut.FindAll("button").Select(b => b.GetAttribute("aria-pressed")));
    }

    [Fact]
    public void WithoutOptions_HasNoSwitch()
    {
        var cut = Render<StatCard>(p => p.Add(x => x.Title, "Status").Add(x => x.Note, "A note.").Add(x => x.ChildContent, _ => "content"));

        Assert.Empty(cut.FindAll("button"));
        Assert.Equal("A note.", cut.Find(".stat-card-note").TextContent);
        Assert.Contains("content", cut.Markup);
    }
}
