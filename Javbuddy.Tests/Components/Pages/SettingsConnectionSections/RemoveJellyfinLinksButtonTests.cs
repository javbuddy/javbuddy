using Bunit;
using Javbuddy.Components.Pages.SettingsConnectionSections;
using Javbuddy.Services.Jellyfin;
using Javbuddy.Tests.TestSupport;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;
using NSubstitute.ExceptionExtensions;

namespace Javbuddy.Tests.Components.Pages.SettingsConnectionSections;

public class RemoveJellyfinLinksButtonTests : InteractiveBunitContext
{
    private readonly IJellyfinLinkService links = Substitute.For<IJellyfinLinkService>();

    public RemoveJellyfinLinksButtonTests()
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        Services.AddSingleton(links);
    }

    private IRenderedComponent<RemoveJellyfinLinksButton> RenderAndAsk(int movies, int actors)
    {
        links.CountAsync(Arg.Any<CancellationToken>()).Returns(new JellyfinLinkCounts(movies, actors));
        var cut = Render<RemoveJellyfinLinksButton>();
        cut.Find("button.btn-outline-danger").Click();
        return cut;
    }

    [Fact]
    public void TheConfirmation_NamesWhatIsRemoved_AndConfirmingRemovesIt()
    {
        links.RemoveAllAsync(Arg.Any<CancellationToken>()).Returns(new JellyfinLinkCounts(12, 1));
        var cut = RenderAndAsk(12, 1);

        Assert.Contains("12 movies and 1 actor ", cut.Markup);
        Assert.Contains("Jellyfin itself is not changed", cut.Markup);
        Assert.Contains("entered by hand", cut.Markup);
        Assert.Contains("looks everything up again", cut.Markup);
        links.DidNotReceive().RemoveAllAsync(Arg.Any<CancellationToken>());

        cut.Find(".delete-confirm-confirm-btn").Click();

        links.Received(1).RemoveAllAsync(Arg.Any<CancellationToken>());
        Assert.Empty(cut.FindAll(".delete-confirm-confirm-btn"));
        Assert.Equal("Removed the links of 12 movies and 1 actor.", cut.Find("[role=status]").TextContent);
    }

    [Fact]
    public void Cancelling_RemovesNothing()
    {
        var cut = RenderAndAsk(1, 0);

        cut.Find(".delete-confirm-cancel-btn").Click();

        Assert.Empty(cut.FindAll(".delete-confirm-confirm-btn"));
        links.DidNotReceive().RemoveAllAsync(Arg.Any<CancellationToken>());
    }

    [Fact]
    public void WithoutLinks_SaysSoInsteadOfAsking()
    {
        var cut = RenderAndAsk(0, 0);

        Assert.Empty(cut.FindAll(".delete-confirm-confirm-btn"));
        Assert.Equal("No links are stored.", cut.Find("[role=status]").TextContent);
    }

    [Fact]
    public void AFailure_KeepsTheDialogOpenWithTheError()
    {
        links.RemoveAllAsync(Arg.Any<CancellationToken>()).ThrowsAsync(new InvalidOperationException("boom"));
        var cut = RenderAndAsk(1, 1);

        cut.Find(".delete-confirm-confirm-btn").Click();

        Assert.Contains("Couldn't remove the Jellyfin links", cut.Find("[role=alert]").TextContent);
        Assert.False(cut.Find(".delete-confirm-confirm-btn").HasAttribute("disabled"));
    }
}
