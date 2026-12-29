using Javbuddy.Models;

namespace Javbuddy.Services.Movies;

/// <summary>Which video files no common browser can play, by the names MediaInfo gives their container and codec. A file only
/// some browsers play (HEVC, or MPEG-4 Part 2 in an MP4, which Safari takes) isn't one of them, nor is one without media
/// info.</summary>
public static class BrowserPlayback
{
    public const string Label = "Won't play in a browser";

    private const string Avi = "avi";
    private const string Matroska = "matroska";

    // Lower case, as compared. WMV3 is reported as VC-1.
    private static readonly string[] MicrosoftCodecs = ["vc-1", "wmv1", "wmv2", "wmv3"];
    private static readonly string[] MicrosoftContainers = ["windows media"];
    // DivX and Xvid, and MPEG-1 and 2. Safari may play them, but not from these containers.
    private static readonly string[] OldMpegCodecs = ["mpeg-4 visual", "xvid", "divx", "mpeg video"];
    private static readonly string[] OldMpegContainers = [Avi, Matroska];

    /// <summary>What no browser can play about the movie's primary version, or null. The same movies as
    /// <see cref="WhereUnplayable"/>.</summary>
    public static string? UnplayableFormat(Movie movie) =>
        movie.HasLocalVideo ? UnplayableFormat(movie.MediaContainerFormat, movie.MediaVideoCodec) : null;

    /// <summary>What no browser can play about a file with this container and video codec, or null.</summary>
    public static string? UnplayableFormat(string? container, string? codec)
    {
        container = container?.ToLowerInvariant();
        codec = codec?.ToLowerInvariant();
        if (MicrosoftCodecs.Contains(codec)) return codec == "vc-1" ? "VC-1 video" : "Windows Media video";
        if (MicrosoftContainers.Contains(container)) return "Windows Media file";
        if (!OldMpegCodecs.Contains(codec) || !OldMpegContainers.Contains(container)) return null;
        return $"{(codec == "mpeg video" ? "MPEG-1 or MPEG-2" : "DivX or Xvid")} video in an {(container == Avi ? "AVI" : "MKV")} file";
    }

    /// <summary>A tooltip for <see cref="Label"/>.</summary>
    public static string Tooltip(string format) => $"{format}: no common browser can play it";

    public static IQueryable<Movie> WhereUnplayable(IQueryable<Movie> query) => query.Where(m => m.LocalFileSizeBytes != null && (
        (m.MediaVideoCodec != null && MicrosoftCodecs.Contains(m.MediaVideoCodec.ToLower()))
        || (m.MediaContainerFormat != null && (MicrosoftContainers.Contains(m.MediaContainerFormat.ToLower())
            || (m.MediaVideoCodec != null && OldMpegCodecs.Contains(m.MediaVideoCodec.ToLower()) && OldMpegContainers.Contains(m.MediaContainerFormat.ToLower()))))));
}
