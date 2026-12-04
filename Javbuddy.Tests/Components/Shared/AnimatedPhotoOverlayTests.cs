using Bunit;
using Javbuddy.Components.Shared;
using Javbuddy.Models;

namespace Javbuddy.Tests.Components.Shared;

public class AnimatedPhotoOverlayTests : BunitContext
{
    [Fact]
    public void Still_RendersNothing()
    {
        var cut = Render<AnimatedPhotoOverlay>(p => p.Add(x => x.Src, "/actor-photo/1/original").Add(x => x.Kind, ActorPhotoMediaKind.Still));

        Assert.Empty(cut.Markup.Trim());
    }

    [Theory]
    [InlineData(ActorPhotoMediaKind.AnimatedImage, "image", "Animated")]
    [InlineData(ActorPhotoMediaKind.Video, "video", "Video clip")]
    public void Animated_RendersAnEmptyLiveSlotAndABadge(ActorPhotoMediaKind kind, string expectedKind, string expectedLabel)
    {
        var cut = Render<AnimatedPhotoOverlay>(p => p.Add(x => x.Src, "/actor-photo/7/original").Add(x => x.Kind, kind));

        var live = cut.Find(".animated-photo-live");
        Assert.Equal("/actor-photo/7/original", live.GetAttribute("data-animated-src"));
        Assert.Equal(expectedKind, live.GetAttribute("data-animated-kind"));
        // Left empty: the browser's hover script owns its contents.
        Assert.Empty(live.Children);
        Assert.Equal(expectedLabel, cut.Find(".animated-photo-badge").GetAttribute("title"));
    }
}
