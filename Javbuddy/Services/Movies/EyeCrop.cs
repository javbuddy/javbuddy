using Javbuddy.Models;

namespace Javbuddy.Services.Movies;

/// <summary>The part of a VR or 3D video's frame that holds one eye, which generated pictures show.</summary>
public enum EyeCrop
{
    /// <summary>The whole frame: flat video, or one picture for both eyes.</summary>
    None,

    /// <summary>The left half.</summary>
    Left,

    /// <summary>The top half.</summary>
    Top,

    /// <summary>The left half, stored at half its width.</summary>
    LeftHalfWidth,

    /// <summary>The top half, stored at half its height.</summary>
    TopHalfHeight,
}

public static class EyeCrops
{
    // A top-bottom frame that is wider than this holds half-height eyes: 1920x1080, where full ones are 1920x2160.
    private const double MinHalfHeightAspect = 1.3;

    public static EyeCrop For(MovieFile file) => For(file.VrType, file.VrTypePinned, file.Width, file.Height);

    /// <summary>The crop for a video's VrFormat. A format that doesn't tell the layout, or none, goes by the frame's shape,
    /// except when the user set the video to flat (none, pinned).</summary>
    public static EyeCrop For(string? vrType, bool vrTypePinned, int? width, int? height) => vrType switch
    {
        VrFormat.Vr180Sbs or VrFormat.Vr360Sbs or VrFormat.FisheyeSbs or VrFormat.ThreeDFsbs => EyeCrop.Left,
        VrFormat.Vr180Tb or VrFormat.Vr360Tb or VrFormat.FisheyeTb or VrFormat.ThreeDFtab => EyeCrop.Top,
        VrFormat.ThreeDHsbs => EyeCrop.LeftHalfWidth,
        VrFormat.ThreeDHtab => EyeCrop.TopHalfHeight,
        VrFormat.ThreeDSbs => SideBySideVideo.IsSideBySide(width, height) ? EyeCrop.Left : EyeCrop.LeftHalfWidth,
        VrFormat.ThreeDTab => width is > 0 && height is > 0 && (double)width.Value / height.Value < MinHalfHeightAspect ? EyeCrop.Top : EyeCrop.TopHalfHeight,
        VrFormat.Vr180 or VrFormat.Vr360 or VrFormat.Fisheye or VrFormat.ThreeDMvc => EyeCrop.None,
        null when vrTypePinned => EyeCrop.None,
        _ => FromShape(width, height),
    };

    /// <summary>The crop by the frame's shape alone, which every picture was made with before formats were looked at.</summary>
    public static EyeCrop FromShape(int? width, int? height) =>
        SideBySideVideo.IsSideBySide(width, height) ? EyeCrop.Left : EyeCrop.None;
}
