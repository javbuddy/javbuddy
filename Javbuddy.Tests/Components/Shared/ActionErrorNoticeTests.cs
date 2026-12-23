using Bunit;
using Javbuddy.Components.Shared;

namespace Javbuddy.Tests.Components.Shared;

public class ActionErrorNoticeTests : BunitContext
{
    [Fact]
    public void ShowsTheMessageUntilDismissed()
    {
        string? message = "Could not change the favorite";
        var cut = Render<ActionErrorNotice>(p => p.Bind(x => x.Message, message, value => message = value));

        Assert.Contains("Could not change the favorite", cut.Find("[role=alert]").TextContent);
        cut.Find("button[aria-label=Dismiss]").Click();

        Assert.Null(message);
    }

    [Fact]
    public void WithoutAMessage_ShowsNothing() =>
        Assert.Equal("", Render<ActionErrorNotice>(p => p.Add(x => x.Message, null)).Markup.Trim());
}
