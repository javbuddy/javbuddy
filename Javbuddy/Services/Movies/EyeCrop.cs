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

    // Two full-size pictures side by side are at least this wide (3840x1080 is 3.6); two half-width ones stay below it, even
    // of a cinemascope film (1920x800 is 2.4).
    private const double MinFullWidthAspect = 2.5;

    // VR frames are 2:1, and some are tagged as plain 3D.
    private const double MaxVrAspect = 2.1;

    public static EyeCrop For(MovieFile file) => For(file.VrType, file.VrTypePinned, file.Width, file.Height);

    /// <summary>The crop for a video's VrFormat. A format that doesn't tell the layout, or none, goes by the frame's shape,
    /// except when the user set the video to flat (none, pinned).</summary>
    public static EyeCrop For(string? vrType, bool vrTypePinned, int? width, int? height) => vrType switch
    {
        VrFormat.Vr180Sbs or VrFormat.Vr360Sbs or VrFormat.FisheyeSbs or VrFormat.ThreeDFsbs => EyeCrop.Left,
        VrFormat.Vr180Tb or VrFormat.Vr360Tb or VrFormat.FisheyeTb or VrFormat.ThreeDFtab => EyeCrop.Top,
        VrFormat.ThreeDHsbs => EyeCrop.LeftHalfWidth,
        VrFormat.ThreeDHtab => EyeCrop.TopHalfHeight,
        VrFormat.ThreeDSbs => Aspect(width, height) is >= MinFullWidthAspect or (>= SideBySideVideo.MinAspect and <= MaxVrAspect) ? EyeCrop.Left : EyeCrop.LeftHalfWidth,
        VrFormat.ThreeDTab => Aspect(width, height) < MinHalfHeightAspect ? EyeCrop.Top : EyeCrop.TopHalfHeight,
        VrFormat.Vr360 or VrFormat.ThreeDMvc => EyeCrop.None,
        // Detected, not set by the user: side by side on a 2:1 frame, as VrFormat.Detect has it once the size is known.
        VrFormat.Vr180 or VrFormat.Fisheye when vrTypePinned => EyeCrop.None,
        null when vrTypePinned => EyeCrop.None,
        _ => FromShape(width, height),
    };

    /// <summary>How a format picks the eye, for telling pictures of a file whose size isn't known apart; null where the
    /// frame's shape alone decides, or would come to the same: the left half.</summary>
    public static string? RuleOf(string? vrType, bool vrTypePinned)
    {
        // Full or half size, by the shape.
        if (vrType is VrFormat.ThreeDSbs) return "Sbs";
        if (vrType is VrFormat.ThreeDTab) return "Tab";
        if (vrType is VrFormat.Vr or VrFormat.ThreeD || (!vrTypePinned && (vrType is null or VrFormat.Vr180 or VrFormat.Fisheye))) return null;
        var crop = For(vrType, vrTypePinned, null, null);
        return crop == EyeCrop.Left ? null : crop.ToString();
    }

    private static double? Aspect(int? width, int? height) => width is > 0 && height is > 0 ? (double)width.Value / height.Value : null;

    /// <summary>The crop by the frame's shape alone, which every picture was made with before formats were looked at.</summary>
    public static EyeCrop FromShape(int? width, int? height) =>
        SideBySideVideo.IsSideBySide(width, height) ? EyeCrop.Left : EyeCrop.None;
}
