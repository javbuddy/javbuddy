using Bunit;
using Javbuddy.Components.Shared;

namespace Javbuddy.Tests.Components.Shared;

public class PlayAllButtonsTests : BunitContext
{
    [Fact]
    public void PlayAll_RaisesFalse_AndShuffle_RaisesTrue()
    {
        var raised = new List<bool>();
        var cut = Render<PlayAllButtons>(p => p.Add(c => c.OnPlay, (bool shuffle) => raised.Add(shuffle)));

        cut.FindAll("button").Single(b => b.TextContent.Contains("Play all")).Click();
        cut.FindAll("button").Single(b => b.TextContent.Contains("Shuffle")).Click();

        Assert.Equal([false, true], raised);
    }

    [Fact]
    public void Disabled_DisablesBothButtons_AndNounNamesTheClipsInTheTooltips()
    {
        var cut = Render<PlayAllButtons>(p => p.Add(c => c.Disabled, true).Add(c => c.Noun, "apex"));

        var buttons = cut.FindAll("button");
        Assert.Equal(2, buttons.Count);
        Assert.All(buttons, b => Assert.True(b.HasAttribute("disabled")));
        Assert.All(buttons, b => Assert.Contains("every apex shown", b.GetAttribute("title")));
    }

    [Fact]
    public void Which_SaysInTheTooltipsWhatIsPlayed()
    {
        var cut = Render<PlayAllButtons>(p => p.Add(c => c.Which, "movie shown that has a file"));

        Assert.Equal(["Play every movie shown that has a file, in this order", "Play every movie shown that has a file, in random order"],
            cut.FindAll("button").Select(b => b.GetAttribute("title")));
    }
}
