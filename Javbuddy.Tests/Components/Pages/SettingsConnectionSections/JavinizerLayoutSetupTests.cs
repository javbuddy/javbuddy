using Bunit;
using Javbuddy.Components.Pages.SettingsConnectionSections;
using Javbuddy.Services.Common;
using Javbuddy.Services.Javinizer;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;

namespace Javbuddy.Tests.Components.Pages.SettingsConnectionSections;

public class JavinizerLayoutSetupTests : BunitContext
{
    private readonly IJavinizerLayoutProfileService service = Substitute.For<IJavinizerLayoutProfileService>();

    public JavinizerLayoutSetupTests() => Services.AddSingleton(service);

    [Fact]
    public void NotSetUp_ButtonCreatesTheProfile_AndShowsErrors()
    {
        service.GetStatusAsync(Arg.Any<CancellationToken>()).Returns(new LayoutProfileStatus(false), new LayoutProfileStatus(true));
        service.SetUpAsync(Arg.Any<CancellationToken>()).Returns(OperationResult.Fail("403"), OperationResult.Ok());
        var cut = Render<JavinizerLayoutSetup>();

        cut.Find("button").Click();
        cut.WaitForAssertion(() => Assert.Contains("403", cut.Find("[role=alert]").TextContent));

        cut.Find("button").Click();
        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll("button")));
        Assert.Contains("set up", cut.Find(".javinizer-layout").TextContent);
    }

    [Fact]
    public void UnreadableStatus_SaysSo_WithoutAButton()
    {
        service.GetStatusAsync(Arg.Any<CancellationToken>()).Returns(new LayoutProfileStatus(false, "timed out"));

        var cut = Render<JavinizerLayoutSetup>();

        Assert.Contains("timed out", cut.Find(".alert").TextContent);
        Assert.Empty(cut.FindAll("button"));
    }
}
