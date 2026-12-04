namespace Javbuddy.Models;

/// <summary>What an actor gallery photo's original is. Every kind keeps static WebP thumb/full variants (the
/// first frame for an animated image, a poster frame for a video) for grids and placeholders.</summary>
public enum ActorPhotoMediaKind
{
    /// <summary>A JPEG, PNG or static WebP.</summary>
    Still,

    /// <summary>An animated GIF or animated WebP, kept and served as uploaded.</summary>
    AnimatedImage,

    /// <summary>An MP4 or WebM clip, kept and served as uploaded and always played muted.</summary>
    Video,
}
