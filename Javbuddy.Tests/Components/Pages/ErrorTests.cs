using System.Diagnostics;
using Bunit;
using Javbuddy.Components.Pages;
using Microsoft.AspNetCore.Http;

namespace Javbuddy.Tests.Components.Pages;

public sealed class ErrorTests : BunitContext
{
    [Fact]
    public void ShowsTheRequestId_WhereTheLogIs_AndALinkHome()
    {
        // The page prefers the current trace's id over the request's.
        Activity.Current = null;
        AddBunitPersistentComponentState();

        var cut = Render<Error>(p => p.AddCascadingValue<HttpContext>(new DefaultHttpContext { TraceIdentifier = "request-1" }));

        Assert.Contains(cut.FindAll("code"), c => c.TextContent == "request-1");
        Assert.Contains("standard output", cut.Markup);
        Assert.Contains(cut.FindAll("code"), c => c.TextContent == "docker compose logs javbuddy");
        Assert.Equal("", cut.Find("a").GetAttribute("href"));
        Assert.DoesNotContain("Development", cut.Markup);
    }
}
