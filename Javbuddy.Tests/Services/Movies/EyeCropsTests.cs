using Javbuddy.Models;
using Javbuddy.Services.Movies;

namespace Javbuddy.Tests.Services.Movies;

public class EyeCropsTests
{
    [Theory]
    [InlineData("VR180 SBS", 7680, 3840, EyeCrop.Left)]
    [InlineData("VR360 SBS", 7680, 3840, EyeCrop.Left)]
    [InlineData("Fisheye SBS", 7680, 3840, EyeCrop.Left)]
    [InlineData("VR180 TB", 4096, 4096, EyeCrop.Top)]
    [InlineData("VR360 TB", 4096, 4096, EyeCrop.Top)]
    [InlineData("Fisheye TB", 4096, 4096, EyeCrop.Top)]
    // One picture for both eyes, though a 360° one is as wide as a side-by-side frame.
    [InlineData("VR360", 7680, 3840, EyeCrop.None)]
    [InlineData("VR180", 3840, 3840, EyeCrop.None)]
    [InlineData("Fisheye", 3840, 3840, EyeCrop.None)]
    [InlineData("3D FSBS", 3840, 1080, EyeCrop.Left)]
    [InlineData("3D FTAB", 1920, 2160, EyeCrop.Top)]
    [InlineData("3D HSBS", 1920, 1080, EyeCrop.LeftHalfWidth)]
    [InlineData("3D HTAB", 1920, 1080, EyeCrop.TopHalfHeight)]
    // The frame's shape tells full from half size.
    [InlineData("3D SBS", 3840, 1080, EyeCrop.Left)]
    [InlineData("3D SBS", 1920, 1080, EyeCrop.LeftHalfWidth)]
    [InlineData("3D SBS", 1920, 800, EyeCrop.LeftHalfWidth)]
    [InlineData("3D SBS", 3840, 1920, EyeCrop.Left)]
    [InlineData("3D TAB", 1920, 2160, EyeCrop.Top)]
    [InlineData("3D TAB", 1920, 1080, EyeCrop.TopHalfHeight)]
    [InlineData("3D MVC", 1920, 1080, EyeCrop.None)]
    // The layout isn't known.
    [InlineData("VR", 3840, 1920, EyeCrop.Left)]
    [InlineData("VR", 1920, 1080, EyeCrop.None)]
    [InlineData("3D", 1920, 1080, EyeCrop.None)]
    [InlineData(null, 3840, 1920, EyeCrop.Left)]
    [InlineData(null, 1920, 1080, EyeCrop.None)]
    [InlineData(null, null, null, EyeCrop.None)]
    public void For_FollowsTheFormat_ElseTheFramesShape(string? vrType, int? width, int? height, EyeCrop expected) =>
        Assert.Equal(expected, EyeCrops.For(vrType, vrTypePinned: false, width, height));

    // Without a stored size the format stays bare, while the generator probes the frame itself.
    [Theory]
    [InlineData("VR180", false, EyeCrop.Left)]
    [InlineData("Fisheye", false, EyeCrop.Left)]
    [InlineData("VR180", true, EyeCrop.None)]
    public void For_ABareFormatOnAWideFrame_IsSideBySide_UnlessTheUserSetIt(string vrType, bool pinned, EyeCrop expected) =>
        Assert.Equal(expected, EyeCrops.For(vrType, pinned, 3840, 1920));

    [Theory]
    [InlineData("VR360 TB", false, "Top")]
    [InlineData("VR360", false, "None")]
    [InlineData("3D HTAB", false, "TopHalfHeight")]
    [InlineData("3D TAB", false, "Tab")]
    [InlineData("3D SBS", false, "Sbs")]
    [InlineData("VR180 SBS", false, null)]
    [InlineData("VR180", false, null)]
    [InlineData("VR180", true, "None")]
    [InlineData("VR", false, null)]
    [InlineData(null, false, null)]
    [InlineData(null, true, "None")]
    public void RuleOf_LeavesOutWhatTheShapeSays(string? vrType, bool pinned, string? expected) =>
        Assert.Equal(expected, EyeCrops.RuleOf(vrType, pinned));

    [Fact]
    public void For_AWideVideoTheUserSetToFlat_KeepsItsWholeFrame() =>
        Assert.Equal(EyeCrop.None, EyeCrops.For(new MovieFile { FileName = "a.mp4", Width = 1920, Height = 800, VrTypePinned = true }));
}
