using System.Text;
using Javbuddy.Models;
using SkiaSharp;

namespace Javbuddy.Services.Actors;

/// <summary>A gallery upload's kind and the extension its original is stored under.</summary>
public sealed record ActorPhotoMediaFormat(ActorPhotoMediaKind Kind, string Extension);

/// <summary>Tells what an actor gallery upload is from its bytes, not its file name: a still (JPEG, PNG,
/// static WebP, single-frame GIF), an animated image (GIF or WebP with more than one frame) or a video clip
/// (MP4, WebM).</summary>
public static class ActorPhotoMedia
{
    /// <summary>How many leading bytes <see cref="DetectVideo"/> needs.</summary>
    public const int HeaderLength = 64;

    // ISO-BMFF brands that are still images (HEIF/AVIF), not MP4 video, though they share the "ftyp" box.
    private static readonly string[] ImageBrands = ["heic", "heix", "hevc", "hevx", "heim", "heis", "mif1", "msf1", "avif", "avis"];

    /// <summary>An MP4 (an ISO-BMFF "ftyp" box that isn't a HEIF/AVIF image) or a WebM (EBML with the "webm"
    /// doctype) from a file's first <see cref="HeaderLength"/> bytes; null for anything else.</summary>
    public static ActorPhotoMediaFormat? DetectVideo(ReadOnlySpan<byte> header)
    {
        if (header.Length >= 12 && header[4..8].SequenceEqual("ftyp"u8))
        {
            var brand = Encoding.ASCII.GetString(header[8..12]);
            return ImageBrands.Contains(brand) ? null : new ActorPhotoMediaFormat(ActorPhotoMediaKind.Video, ".mp4");
        }

        if (header.Length >= 4 && header[..4].SequenceEqual((ReadOnlySpan<byte>)[0x1A, 0x45, 0xDF, 0xA3])
            && header[..Math.Min(header.Length, HeaderLength)].IndexOf("webm"u8) >= 0)
        {
            return new ActorPhotoMediaFormat(ActorPhotoMediaKind.Video, ".webm");
        }

        return null;
    }

    /// <summary>A JPEG, PNG, WebP or GIF image; animated when it has more than one frame. Null when the bytes
    /// aren't one of those formats or can't be decoded.</summary>
    public static ActorPhotoMediaFormat? DetectImage(byte[] bytes)
    {
        using var stream = new MemoryStream(bytes, writable: false);
        using var codec = SKCodec.Create(stream);
        if (codec is null) return null;

        var animated = codec.FrameCount > 1;
        return codec.EncodedFormat switch
        {
            SKEncodedImageFormat.Jpeg => new ActorPhotoMediaFormat(ActorPhotoMediaKind.Still, ".jpg"),
            SKEncodedImageFormat.Png => new ActorPhotoMediaFormat(ActorPhotoMediaKind.Still, ".png"),
            SKEncodedImageFormat.Webp => new ActorPhotoMediaFormat(animated ? ActorPhotoMediaKind.AnimatedImage : ActorPhotoMediaKind.Still, ".webp"),
            SKEncodedImageFormat.Gif => new ActorPhotoMediaFormat(animated ? ActorPhotoMediaKind.AnimatedImage : ActorPhotoMediaKind.Still, ".gif"),
            _ => null,
        };
    }
}
