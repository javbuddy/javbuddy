using Bunit;
using Javbuddy.Components.Shared;

namespace Javbuddy.Tests.Components.Shared;

/// <summary>The 404 of a prerendered page is in Startup/NotFoundPagesTests.</summary>
public class NotFoundMessageTests : BunitContext
{
    [Fact]
    public void OnACircuit_ShowsAHeadingAndTheWayBack()
    {
        var cut = Render<NotFoundMessage>(p => p.Add(x => x.Title, "Actor not found").Add(x => x.Href, "/actors").Add(x => x.LinkText, "Back to actors"));

        Assert.Equal("Actor not found", cut.Find("h1").TextContent);
        Assert.Equal("Back to actors", cut.Find("a[href='/actors']").TextContent);
    }
}
