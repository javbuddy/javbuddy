using Javbuddy.Models;
using Javbuddy.Services.Actors;
using Javbuddy.Tests.TestSupport;
using SkiaSharp;

namespace Javbuddy.Tests.Services.Actors;

public class ActorPhotoMediaTests
{
    [Fact]
    public void DetectVideo_RecognisesMp4AndWebm()
    {
        Assert.Equal(new ActorPhotoMediaFormat(ActorPhotoMediaKind.Video, ".mp4"), ActorPhotoMedia.DetectVideo(AnimatedImageFixtures.Mp4Header));
        Assert.Equal(new ActorPhotoMediaFormat(ActorPhotoMediaKind.Video, ".webm"), ActorPhotoMedia.DetectVideo(AnimatedImageFixtures.WebmHeader));
    }

    [Fact]
    public void DetectVideo_RejectsHeifAvifAndMatroskaAndImages()
    {
        var heic = AnimatedImageFixtures.Mp4Header.ToArray();
        "heic"u8.CopyTo(heic.AsSpan(8));
        var avif = AnimatedImageFixtures.Mp4Header.ToArray();
        "avif"u8.CopyTo(avif.AsSpan(8));
        var matroska = AnimatedImageFixtures.WebmHeader.ToArray();
        "mkv "u8.CopyTo(matroska.AsSpan(24));

        Assert.Null(ActorPhotoMedia.DetectVideo(heic));
        Assert.Null(ActorPhotoMedia.DetectVideo(avif));
        Assert.Null(ActorPhotoMedia.DetectVideo(matroska));
        Assert.Null(ActorPhotoMedia.DetectVideo(AnimatedImageFixtures.AnimatedGif));
        Assert.Null(ActorPhotoMedia.DetectVideo([]));
    }

    [Fact]
    public void DetectImage_AnimatedGifAndWebpAreAnimated()
    {
        Assert.Equal(new ActorPhotoMediaFormat(ActorPhotoMediaKind.AnimatedImage, ".gif"), ActorPhotoMedia.DetectImage(AnimatedImageFixtures.AnimatedGif));
        Assert.Equal(new ActorPhotoMediaFormat(ActorPhotoMediaKind.AnimatedImage, ".webp"), ActorPhotoMedia.DetectImage(AnimatedImageFixtures.AnimatedWebp));
    }

    [Fact]
    public void DetectImage_StillsAndSingleFrameGifAreStills()
    {
        Assert.Equal(new ActorPhotoMediaFormat(ActorPhotoMediaKind.Still, ".gif"), ActorPhotoMedia.DetectImage(AnimatedImageFixtures.SingleFrameGif));
        Assert.Equal(new ActorPhotoMediaFormat(ActorPhotoMediaKind.Still, ".png"), ActorPhotoMedia.DetectImage(Encode(SKEncodedImageFormat.Png)));
        Assert.Equal(new ActorPhotoMediaFormat(ActorPhotoMediaKind.Still, ".jpg"), ActorPhotoMedia.DetectImage(Encode(SKEncodedImageFormat.Jpeg)));
        Assert.Equal(new ActorPhotoMediaFormat(ActorPhotoMediaKind.Still, ".webp"), ActorPhotoMedia.DetectImage(Encode(SKEncodedImageFormat.Webp)));
    }

    [Fact]
    public void DetectImage_ReturnsNullForUndecodableBytes()
    {
        Assert.Null(ActorPhotoMedia.DetectImage([1, 2, 3, 4]));
        Assert.Null(ActorPhotoMedia.DetectImage(AnimatedImageFixtures.Mp4Header));
    }

    private static byte[] Encode(SKEncodedImageFormat format)
    {
        using var bitmap = new SKBitmap(4, 2);
        bitmap.Erase(SKColors.CornflowerBlue);
        using var image = SKImage.FromBitmap(bitmap);
        using var data = image.Encode(format, 90);
        return data.ToArray();
    }
}
