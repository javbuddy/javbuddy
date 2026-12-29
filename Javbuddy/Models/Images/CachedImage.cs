using System.ComponentModel.DataAnnotations;

namespace Javbuddy.Models;

/// <summary>Tracks one converted/resized local-library image (WebP) in the local image cache.
/// The actual bytes live on disk at LocalImageCache.GetStoragePath(StorageId) — an opaque,
/// hash-sharded path, not the movie's code/original filename (see ILocalImageCacheService).</summary>
public sealed class CachedImage
{
    public int Id { get; set; }

    /// <summary>The movie's code, e.g. "IPX-535".</summary>
    [Required]
    [StringLength(50)]
    public string Code { get; set; } = string.Empty;

    /// <summary>"poster", "fanart", "extrafanart", "scene", "highlight", "deovr-timeline" or
    /// "deovr-thumb".</summary>
    [Required]
    [StringLength(20)]
    public string Role { get; set; } = string.Empty;

    /// <summary>0 for poster/fanart; the natural-sort position (0-based) within the movie's
    /// extrafanart folder for that role.</summary>
    public int Index { get; set; }

    /// <summary>"thumb" (resized, small) or "full" (original resolution, WebP re-encode only).</summary>
    [Required]
    [StringLength(20)]
    public string Variant { get; set; } = string.Empty;

    /// <summary>Opaque key used to build the on-disk cache path — never the movie code/filename.</summary>
    public Guid StorageId { get; set; }

    /// <summary>Size/last-write time of the *source* file this was converted from, used to detect
    /// a changed source without re-reading/re-converting every scan. Unused (left at their
    /// defaults) for a row populated from SourceUrl instead — see below.</summary>
    public long SourceLength { get; set; }

    public DateTime SourceLastWriteUtc { get; set; }

    /// <summary>Set only for a poster cropped from a Missing (non-local) movie's remote cover image
    /// — see RemotePosterCropService. Freshness for these rows is "does this still match the
    /// movie's current MetaCoverUrl", not a local file's size/last-write time. "custom" for the variants of a cover
    /// the user cropped (see MovieCoverCropCache); null for every locally-sourced row.</summary>
    [StringLength(2000)]
    public string? SourceUrl { get; set; }

    /// <summary>Set only for a scene screenshot/preview (Role "scene", Index = Scene.Id),
    /// a highlight's (Role "highlight", Index = MovieHighlight.Id) or an apex's (Role "apex", Index = MovieApex.Id):
    /// the start, in milliseconds, the media was generated for. One whose start has since moved no
    /// longer matches, so its media is regenerated.</summary>
    public long? SceneStartMs { get; set; }

    /// <summary>With SceneStartMs: the scene's effective end, in milliseconds, the media was sampled
    /// for (null when it was unknown). A scene whose end moved — its own, or through a following
    /// scene being added, moved or deleted — no longer matches either.</summary>
    public long? SceneEndMs { get; set; }

    /// <summary>What the media was made from: for a DeoVR timeline mosaic (Role "deovr-timeline"),
    /// the identity of its trickplay set; for scene, highlight and apex media, the movie's main video
    /// file (ClipMediaSource.Key). One made from something else no longer matches, so it's rebuilt.
    /// Null for other roles, and for clip media cached before it was recorded.</summary>
    [StringLength(64)]
    public string? SourceIdentity { get; set; }

    /// <summary>The video codec a scene, highlight or apex hover preview (Variant "preview") was
    /// encoded with (ClipMediaGenerator.PreviewCodec, e.g. "av1"). A preview made with another codec,
    /// or before this was recorded (null: VP9), is regenerated. Null for every other row.</summary>
    [StringLength(20)]
    public string? PreviewCodec { get; set; }

    /// <summary>A BlurHash (blurha.sh) of the thumbnail (see BlurHashes) — a ~28-character blurred stand-in
    /// that a poster card paints behind its image while it loads, whose first component is also the average colour. Null until computed: set when a poster is converted, backfilled by ImageCacheTask
    /// for a thumbnail cached before this column existed.</summary>
    [StringLength(40)]
    public string? BlurHash { get; set; }

    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
}
