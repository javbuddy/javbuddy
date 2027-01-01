using Javbuddy.Services.Infrastructure;
using Javbuddy.Services.Metrics;
using SkiaSharp;

namespace Javbuddy.Services.Images;

/// <summary>Decodes a source image and re-encodes it as WebP, optionally downscaling first —
/// the one place that touches SkiaSharp, shared by the background scan (ImageCacheTask) and
/// the on-demand cache-miss path (ILocalImageCacheService). Optimized for low memory footprint
/// via SKCodec scaled decoding, native GC memory pressure tracking, and single-pass multi-variant generation.</summary>
public static class ImageConverter
{
    public const int ThumbMaxEdge = 400;
    public const int FullMaxEdge = 2560; // Max edge for full WebP cache (avoids storing 8K bitmaps while keeping retina/4K quality)
    public const int WebPQualityFull = 82; // Visually lossless / high quality
    public const int WebPQualityThumb = 85; // Compact thumbnail quality

    /// <summary>The most pixels an image may have in its file, whatever its format: some decoders hold the whole image in
    /// memory even when decoding it smaller. Above a 108-megapixel phone photo and
    /// an A4 page scanned at 1200 dpi (139).</summary>
    public const long MaxSourcePixels = 150_000_000;

    /// <summary>The most pixels ever decoded into memory (4 bytes each). JPEG and WebP decode close to the size they are
    /// needed at, so in practice this limits PNG and GIF, which only decode at full size; an 8K poster is 33 megapixels
    /// and an A4 page scanned at 600 dpi 35.</summary>
    public const long MaxDecodedPixels = 64_000_000;

    /// <summary>Whether an image, going by its header, has too many pixels to be converted for the cache.</summary>
    public static bool ExceedsPixelLimit(SKCodec codec)
    {
        var size = codec.Info.Size;
        if (PixelCount(size) > MaxSourcePixels) return true;
        var longerEdge = Math.Max(size.Width, size.Height);
        return longerEdge > FullMaxEdge && PixelCount(codec.GetScaledDimensions((float)FullMaxEdge / longerEdge)) > MaxDecodedPixels;
    }

    /// <summary>Whether an exception means an image can't be read, decoded or written, for steps that do without it.
    /// Corrupt data gives no codec rather than an exception. A <see cref="TypeInitializationException"/> is SkiaSharp's
    /// native library failing to load (outside Docker, usually a missing libfontconfig): a rescan or a finished torrent
    /// sort must still go through then, only without the image.</summary>
    public static bool IsUnreadableImage(Exception ex) =>
        ex is IOException or UnauthorizedAccessException or InvalidOperationException or TypeInitializationException or DllNotFoundException;

    private static long PixelCount(SKSizeI size) => (long)size.Width * size.Height;

    /// <summary>Converts sourcePath to WebP bytes. If maxEdge is given and the source's longer
    /// edge exceeds it, downscales (preserving aspect ratio) — never upscales. Pass maxEdge: null
    /// for full variant (capped at FullMaxEdge to keep cache size reasonable).</summary>
    public static byte[] ConvertToWebP(string sourcePath, int? maxEdge)
    {
        using var span = JavbuddyTracing.StartImageConversion("to_webp");
        var targetMaxEdge = maxEdge ?? FullMaxEdge;
        using var bitmap = DecodeScaled(sourcePath, targetMaxEdge);

        var pressure = (long)bitmap.Width * bitmap.Height * 4;
        GC.AddMemoryPressure(pressure);
        try
        {
            return EncodeWebP(bitmap, maxEdge: null, QualityFor(maxEdge));
        }
        finally
        {
            GC.RemoveMemoryPressure(pressure);
        }
    }

    /// <summary>Converts sourcePath to JPEG bytes, downscaled (never upscaled) to maxEdge on its
    /// longer edge — for consumers that can't decode WebP, such as DeoVR.</summary>
    public static byte[] ConvertToJpeg(string sourcePath, int maxEdge, int quality)
    {
        using var span = JavbuddyTracing.StartImageConversion("to_jpeg");
        using var bitmap = DecodeScaled(sourcePath, maxEdge);

        var pressure = (long)bitmap.Width * bitmap.Height * 4;
        GC.AddMemoryPressure(pressure);
        var resized = Downscale(bitmap, maxEdge);
        try
        {
            using var data = (resized ?? bitmap).Encode(SKEncodedImageFormat.Jpeg, quality);
            return data.ToArray();
        }
        finally
        {
            resized?.Dispose();
            GC.RemoveMemoryPressure(pressure);
        }
    }

    /// <summary>Converts source image to both Thumb and Full WebP bytes in a single decode pass,
    /// avoiding redundant disk/network reads and 8K uncompressed bitmap decodes.</summary>
    public static (byte[] ThumbBytes, byte[] FullBytes) ConvertToBothWebP(
        string sourcePath,
        int thumbMaxEdge = ThumbMaxEdge,
        int fullMaxEdge = FullMaxEdge,
        int qualityFull = WebPQualityFull,
        int qualityThumb = WebPQualityThumb)
    {
        using var span = JavbuddyTracing.StartImageConversion("to_both_webp");
        // Decoded at least as large as asked for: the nearest size a JPEG decodes at can be a third smaller than a thumbnail.
        using var bitmap = DecodeFileForCrop(sourcePath, fullMaxEdge, (width, height) => new SKRectI(0, 0, width, height));
        return EncodeBothWebP(bitmap, thumbMaxEdge, fullMaxEdge, qualityFull, qualityThumb);
    }

    /// <summary>Converts a local poster image to both Thumb and Full WebP bytes in a single decode/crop pass.</summary>
    public static (byte[] ThumbBytes, byte[] FullBytes) ConvertPosterToBothWebP(
        string sourcePath,
        int thumbMaxEdge = ThumbMaxEdge,
        int fullMaxEdge = FullMaxEdge,
        int qualityFull = WebPQualityFull,
        int qualityThumb = WebPQualityThumb)
    {
        using var span = JavbuddyTracing.StartImageConversion("poster_to_both_webp");
        using var original = DecodeFileForCrop(sourcePath, fullMaxEdge, LocalPosterCropRect);
        return CropAndEncodeBothWebP(original, LocalPosterCropRect(original.Width, original.Height), thumbMaxEdge, fullMaxEdge, qualityFull, qualityThumb);
    }

    /// <summary>Crops a downloaded cover image into a poster (see PosterCropGeometry), then
    /// generates both Thumb and Full WebP bytes in a single pass.</summary>
    public static (byte[] ThumbBytes, byte[] FullBytes) CropCoverToBothWebP(
        byte[] sourceBytes,
        int thumbMaxEdge = ThumbMaxEdge,
        int fullMaxEdge = FullMaxEdge,
        int qualityFull = WebPQualityFull,
        int qualityThumb = WebPQualityThumb)
    {
        using var span = JavbuddyTracing.StartImageConversion("crop_cover_to_both_webp");
        using var original = DecodeBytesForCrop(sourceBytes, fullMaxEdge, CoverCropRect);
        return CropAndEncodeBothWebP(original, CoverCropRect(original.Width, original.Height), thumbMaxEdge, fullMaxEdge, qualityFull, qualityThumb);
    }

    /// <summary>Converts an in-memory image to both Thumb and Full WebP bytes in a single decode pass.</summary>
    public static (byte[] ThumbBytes, byte[] FullBytes) ConvertBytesToBothWebP(
        byte[] sourceBytes,
        int thumbMaxEdge = ThumbMaxEdge,
        int fullMaxEdge = FullMaxEdge,
        int qualityFull = WebPQualityFull,
        int qualityThumb = WebPQualityThumb)
    {
        using var span = JavbuddyTracing.StartImageConversion("bytes_to_both_webp");
        // Decoded at least as large as asked for, as in ConvertToBothWebP.
        using var bitmap = DecodeBytesForCrop(sourceBytes, fullMaxEdge, (width, height) => new SKRectI(0, 0, width, height));
        return EncodeBothWebP(bitmap, thumbMaxEdge, fullMaxEdge, qualityFull, qualityThumb);
    }

    /// <summary>Crops an in-memory image using normalized coordinates (0.0 to 1.0) and generates
    /// both Thumb and Full WebP bytes in a single pass.</summary>
    public static (byte[] ThumbBytes, byte[] FullBytes) CropAndConvertToBothWebP(
        byte[] sourceBytes,
        NormalizedCropRect cropRect,
        int thumbMaxEdge = ThumbMaxEdge,
        int fullMaxEdge = FullMaxEdge,
        int qualityFull = WebPQualityFull,
        int qualityThumb = WebPQualityThumb)
    {
        using var span = JavbuddyTracing.StartImageConversion("crop_to_both_webp");
        var clamped = cropRect.Clamp();
        using var original = DecodeBytesForCrop(sourceBytes, fullMaxEdge, (w, h) => NormalizedCropPixelRect(clamped, w, h));
        return CropAndEncodeBothWebP(original, NormalizedCropPixelRect(clamped, original.Width, original.Height), thumbMaxEdge, fullMaxEdge, qualityFull, qualityThumb);
    }

    /// <summary>Crops an in-memory image using normalized coordinates (0.0 to 1.0) and encodes
    /// the cropped result as JPEG bytes (default quality 92) for saving as a local poster.jpg.</summary>
    public static byte[] CropImageToJpeg(
        byte[] sourceBytes,
        NormalizedCropRect cropRect,
        int quality = 92)
    {
        using var span = JavbuddyTracing.StartImageConversion("crop_to_jpeg");
        var clamped = cropRect.Clamp();
        using var original = DecodeScaledFromBytes(sourceBytes, FullMaxEdge * 2);

        var pressure = (long)original.Width * original.Height * 4;
        GC.AddMemoryPressure(pressure);
        try
        {
            using var cropped = Crop(original, NormalizedCropPixelRect(clamped, original.Width, original.Height));
            using var data = cropped.Encode(SKEncodedImageFormat.Jpeg, quality);
            return data.ToArray();
        }
        finally
        {
            GC.RemoveMemoryPressure(pressure);
        }
    }

    /// <summary>Bakes an image's EXIF orientation into its pixels. Browsers show an oriented JPEG
    /// upright while SkiaSharp's decode returns the raw pixels, so a crop rect (or rotation) the
    /// browser computed would otherwise hit different pixels here. Returns the bytes unchanged when
    /// there is no orientation to apply, else a lossless PNG of the upright image, decoded at most
    /// <c>FullMaxEdge * 2</c> on the longer edge like <see cref="RotateQuarterTurnToPng"/>.</summary>
    public static byte[] ApplyExifOrientation(byte[] sourceBytes)
    {
        SKEncodedOrigin origin;
        try
        {
            using var stream = new MemoryStream(sourceBytes);
            using var codec = SKCodec.Create(stream);
            if (codec is null || codec.EncodedOrigin == SKEncodedOrigin.TopLeft) return sourceBytes;
            origin = codec.EncodedOrigin;
        }
        catch (Exception ex) when (IsUnreadableImage(ex))
        {
            return sourceBytes;
        }

        SKBitmap decoded;
        try
        {
            decoded = DecodeScaledFromBytes(sourceBytes, FullMaxEdge * 2);
        }
        catch (InvalidOperationException ex) when (ex is not ImageTooLargeException)
        {
            return sourceBytes;
        }

        using var original = decoded;
        float w = original.Width, h = original.Height;
        var (matrix, swap) = origin switch
        {
            SKEncodedOrigin.TopRight => (new SKMatrix(-1, 0, w, 0, 1, 0, 0, 0, 1), false),
            SKEncodedOrigin.BottomRight => (new SKMatrix(-1, 0, w, 0, -1, h, 0, 0, 1), false),
            SKEncodedOrigin.BottomLeft => (new SKMatrix(1, 0, 0, 0, -1, h, 0, 0, 1), false),
            SKEncodedOrigin.LeftTop => (new SKMatrix(0, 1, 0, 1, 0, 0, 0, 0, 1), true),
            SKEncodedOrigin.RightTop => (new SKMatrix(0, -1, h, 1, 0, 0, 0, 0, 1), true),
            SKEncodedOrigin.RightBottom => (new SKMatrix(0, -1, h, -1, 0, w, 0, 0, 1), true),
            SKEncodedOrigin.LeftBottom => (new SKMatrix(0, 1, 0, -1, 0, w, 0, 0, 1), true),
            _ => (SKMatrix.Identity, false),
        };

        var info = new SKImageInfo(swap ? original.Height : original.Width, swap ? original.Width : original.Height,
            original.ColorType, original.AlphaType, original.ColorSpace);
        using var upright = new SKBitmap(info);
        using (var canvas = new SKCanvas(upright))
        {
            canvas.SetMatrix(matrix);
            canvas.DrawBitmap(original, 0, 0, SKSamplingOptions.Default);
        }

        using var data = upright.Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }

    /// <summary>Rotates an in-memory image a quarter turn (clockwise or counter-clockwise) and
    /// re-encodes it as lossless PNG, so repeated rotations don't compound JPEG loss. Decodes at
    /// most <c>FullMaxEdge * 2</c> on the longer edge (like <see cref="CropImageToJpeg"/>), keeping
    /// the source's colour space.</summary>
    public static byte[] RotateQuarterTurnToPng(byte[] sourceBytes, bool clockwise)
    {
        using var original = DecodeScaledFromBytes(sourceBytes, FullMaxEdge * 2);

        var pressure = (long)original.Width * original.Height * 4 * 2;
        GC.AddMemoryPressure(pressure);
        try
        {
            var info = new SKImageInfo(original.Height, original.Width, original.ColorType, original.AlphaType, original.ColorSpace);
            using var rotated = new SKBitmap(info);
            using (var canvas = new SKCanvas(rotated))
            {
                canvas.Clear(SKColors.Transparent);
                if (clockwise)
                {
                    canvas.Translate(original.Height, 0);
                    canvas.RotateDegrees(90);
                }
                else
                {
                    canvas.Translate(0, original.Width);
                    canvas.RotateDegrees(-90);
                }
                canvas.DrawBitmap(original, 0, 0, SKSamplingOptions.Default);
            }

            using var data = rotated.Encode(SKEncodedImageFormat.Png, 100);
            return data.ToArray();
        }
        finally
        {
            GC.RemoveMemoryPressure(pressure);
        }
    }

    /// <summary>Rotates an in-memory image clockwise by an arbitrary angle (negative = counter-clockwise)
    /// onto the smallest axis-aligned canvas that holds it — the same "frame" the crop modal's
    /// straighten preview shows, so a normalized crop rect from that preview applies to this
    /// result. The corners the rotation uncovers are transparent. Decodes at most
    /// <c>FullMaxEdge * 2</c> on the longer edge and re-encodes as lossless PNG.</summary>
    public static byte[] RotateByDegreesToPng(byte[] sourceBytes, double degrees)
    {
        using var original = DecodeScaledFromBytes(sourceBytes, FullMaxEdge * 2);

        var rad = degrees * Math.PI / 180.0;
        var cos = Math.Abs(Math.Cos(rad));
        var sin = Math.Abs(Math.Sin(rad));
        var frameWidth = Math.Max(1, (int)Math.Round(original.Width * cos + original.Height * sin));
        var frameHeight = Math.Max(1, (int)Math.Round(original.Width * sin + original.Height * cos));

        var pressure = ((long)original.Width * original.Height + (long)frameWidth * frameHeight) * 4;
        GC.AddMemoryPressure(pressure);
        try
        {
            var info = new SKImageInfo(frameWidth, frameHeight, original.ColorType, SKAlphaType.Premul, original.ColorSpace);
            using var rotated = new SKBitmap(info);
            using (var canvas = new SKCanvas(rotated))
            using (var image = SKImage.FromBitmap(original))
            {
                canvas.Clear(SKColors.Transparent);
                canvas.Translate(frameWidth / 2f, frameHeight / 2f);
                canvas.RotateDegrees((float)degrees);
                canvas.DrawImage(image, -original.Width / 2f, -original.Height / 2f, new SKSamplingOptions(SKCubicResampler.CatmullRom));
            }

            using var data = rotated.Encode(SKEncodedImageFormat.Png, 100);
            return data.ToArray();
        }
        finally
        {
            GC.RemoveMemoryPressure(pressure);
        }
    }

    /// <summary>Checks if a physical poster image on disk is landscape (aspect ratio > 1.05),
    /// and if so, crops it to the front cover and overwrites the file as JPEG. Returns true if cropped.
    /// A poster that needs no crop (nearly all of them, on every rescan) is only header-probed; the
    /// full decode a crop needs runs under <see cref="ImageConversionGate"/>.</summary>
    public static async Task<bool> EnsureLocalPosterCroppedAsync(string posterFilePath, CancellationToken ct = default) =>
        LocalPosterIsLandscape(posterFilePath)
        && await ImageConversionGate.RunAsync(() => CropLocalPoster(posterFilePath), ct);

    /// <summary>Whether the poster's aspect ratio calls for a crop, read from the image header alone
    /// (<see cref="SKCodec"/>) — no pixels are decoded.</summary>
    private static bool LocalPosterIsLandscape(string posterFilePath)
    {
        if (!File.Exists(posterFilePath)) return false;
        try
        {
            using var codec = SKCodec.Create(posterFilePath);
            return codec is not null && codec.Info.Height > 0 && (double)codec.Info.Width / codec.Info.Height > 1.05;
        }
        catch (Exception ex) when (IsUnreadableImage(ex))
        {
            return false;
        }
    }

    private static bool CropLocalPoster(string posterFilePath)
    {
        try
        {
            using var original = DecodeScaled(posterFilePath, maxEdge: null);

            var aspectRatio = (double)original.Width / original.Height;
            if (aspectRatio <= 1.05) return false;

            using var cropped = Crop(original, CoverCropRect(original.Width, original.Height));
            using var data = cropped.Encode(SKEncodedImageFormat.Jpeg, 92);
            if (data is null) return false;

            ReplaceThroughTempFile(posterFilePath, data.ToArray());
            return true;
        }
        catch (Exception ex) when (IsUnreadableImage(ex))
        {
            return false;
        }
    }

    /// <summary>Replaces a file in the media library by writing a temp file next to it and moving that over it, so an
    /// interrupted write never leaves it half written. The temp file is removed when either step fails. Its name is new
    /// every time, so one left behind by a killed process is neither in the way nor overwritten.</summary>
    public static void ReplaceThroughTempFile(string path, byte[] bytes)
    {
        var tempPath = $"{path}.{Guid.NewGuid():N}.tmp";
        try
        {
            File.WriteAllBytes(tempPath, bytes);
            LibraryFile.TryCopyUnixMode(path, tempPath);
            File.Move(tempPath, path, overwrite: true);
        }
        finally
        {
            BestEffortFile.TryDeleteFile(tempPath);
        }
    }

    private static int QualityFor(int? maxEdge) =>
        maxEdge.HasValue && maxEdge.Value <= ThumbMaxEdge ? WebPQualityThumb : WebPQualityFull;

    // A local poster.jpg is only cropped when it's landscape (an uncropped full DVD jacket);
    // anything else is used whole.
    private static SKRectI LocalPosterCropRect(int width, int height) =>
        (double)width / height > 1.05 ? CoverCropRect(width, height) : new SKRectI(0, 0, width, height);

    private static SKRectI CoverCropRect(int width, int height)
    {
        var (left, top, right, bottom) = PosterCropGeometry.ComputeCropRect(width, height);
        return new SKRectI(left, top, right, bottom);
    }

    private static SKRectI NormalizedCropPixelRect(NormalizedCropRect clamped, int width, int height)
    {
        var left = (int)Math.Clamp(Math.Round(clamped.X * width), 0, width - 1);
        var top = (int)Math.Clamp(Math.Round(clamped.Y * height), 0, height - 1);
        var cropWidth = (int)Math.Clamp(Math.Round(clamped.Width * width), 1, width - left);
        var cropHeight = (int)Math.Clamp(Math.Round(clamped.Height * height), 1, height - top);
        return new SKRectI(left, top, left + cropWidth, top + cropHeight);
    }

    private static (byte[] ThumbBytes, byte[] FullBytes) CropAndEncodeBothWebP(
        SKBitmap original, SKRectI rect, int thumbMaxEdge, int fullMaxEdge, int qualityFull, int qualityThumb)
    {
        var pressure = (long)original.Width * original.Height * 4;
        GC.AddMemoryPressure(pressure);
        try
        {
            using var cropped = Crop(original, rect);
            var fullBytes = EncodeWebP(cropped, fullMaxEdge, qualityFull);
            var thumbBytes = EncodeWebP(cropped, thumbMaxEdge, qualityThumb);
            return (thumbBytes, fullBytes);
        }
        finally
        {
            GC.RemoveMemoryPressure(pressure);
        }
    }

    private static (byte[] ThumbBytes, byte[] FullBytes) EncodeBothWebP(
        SKBitmap bitmap, int thumbMaxEdge, int fullMaxEdge, int qualityFull, int qualityThumb)
    {
        var pressure = (long)bitmap.Width * bitmap.Height * 4;
        GC.AddMemoryPressure(pressure);
        try
        {
            // Full variant straight from the decoded bitmap, thumb downscaled from it in memory.
            var fullBytes = EncodeWebP(bitmap, fullMaxEdge, qualityFull);
            var thumbBytes = EncodeWebP(bitmap, thumbMaxEdge, qualityThumb);
            return (thumbBytes, fullBytes);
        }
        finally
        {
            GC.RemoveMemoryPressure(pressure);
        }
    }

    /// <summary>Encodes source as WebP, downscaled first only when it exceeds maxEdge — a source
    /// that already fits is encoded as-is rather than copied into a second full bitmap. Like every
    /// encode in this class, it encodes straight from the bitmap's pixels — byte-identical output
    /// to SKImage.FromBitmap(..).Encode, minus the full pixel copy FromBitmap makes of a mutable
    /// bitmap first.</summary>
    private static byte[] EncodeWebP(SKBitmap source, int? maxEdge, int quality)
    {
        var resized = Downscale(source, maxEdge);
        try
        {
            using var data = (resized ?? source).Encode(SKEncodedImageFormat.Webp, quality)
                // For instance one with only an alpha channel.
                ?? throw new UnconvertibleImageException("The image can't be encoded as WebP.");
            return data.ToArray();
        }
        finally
        {
            resized?.Dispose();
        }
    }

    /// <summary>A view of rect within source that shares its pixels (no copy) — source must
    /// outlive the returned bitmap. The same pixels a 1:1 DrawBitmap copy would produce.</summary>
    private static SKBitmap Crop(SKBitmap source, SKRectI rect)
    {
        var subset = new SKBitmap();
        if (source.ExtractSubset(subset, rect)) return subset;
        subset.Dispose();

        var cropped = new SKBitmap(rect.Width, rect.Height);
        using var canvas = new SKCanvas(cropped);
        canvas.DrawBitmap(source, rect, new SKRect(0, 0, rect.Width, rect.Height), SKSamplingOptions.Default);
        return cropped;
    }

    /// <summary>Uses SKCodec to decode an image at a scale close to maxEdge if possible, avoiding
    /// allocating 100MB+ uncompressed 8K bitmaps in memory just to downscale them.</summary>
    private static SKBitmap DecodeScaled(string sourcePath, int? maxEdge) =>
        DecodeFile(sourcePath, codec => DecodeWithCodec(codec, maxEdge), maxEdge);

    private static SKBitmap DecodeScaledFromBytes(byte[] sourceBytes, int? maxEdge) =>
        DecodeBytes(sourceBytes, codec => DecodeWithCodec(codec, maxEdge), maxEdge);

    /// <summary>Decodes only as large as needed for cropRect's region of the decoded image to
    /// still reach maxEdge on its longer edge — rather than a fixed 2×maxEdge for
    /// the whole image — so the crop is then downscaled to exactly the same size as before.</summary>
    private static SKBitmap DecodeFileForCrop(string sourcePath, int maxEdge, Func<int, int, SKRectI> cropRect) =>
        DecodeFile(sourcePath, codec => DecodeWithCodecForCrop(codec, maxEdge, cropRect), fallbackMaxEdge: null);

    private static SKBitmap DecodeBytesForCrop(byte[] sourceBytes, int maxEdge, Func<int, int, SKRectI> cropRect) =>
        DecodeBytes(sourceBytes, codec => DecodeWithCodecForCrop(codec, maxEdge, cropRect), fallbackMaxEdge: null);

    private static SKBitmap DecodeFile(string sourcePath, Func<SKCodec, SKBitmap?> decode, int? fallbackMaxEdge) =>
        Decode(() => new FileStream(sourcePath, FileMode.Open, FileAccess.Read, FileShare.Read, bufferSize: 65536, useAsync: false),
            decode, fallbackMaxEdge, $"Could not decode image: {sourcePath}");

    private static SKBitmap DecodeBytes(byte[] sourceBytes, Func<SKCodec, SKBitmap?> decode, int? fallbackMaxEdge) =>
        Decode(() => new MemoryStream(sourceBytes), decode, fallbackMaxEdge, "Could not decode image bytes.");

    private static SKBitmap Decode(Func<Stream> open, Func<SKCodec, SKBitmap?> decode, int? fallbackMaxEdge, string error)
    {
        if (TryDecode(open, decode) is { } bitmap) return bitmap;

        // An image that fails to decode at a reduced size may still decode at its own.
        var full = TryDecode(open, codec => DecodeAt(codec, codec.Info)) ?? throw new UnconvertibleImageException(error);
        return DownscaleOwned(full, fallbackMaxEdge);
    }

    /// <summary>Null when the source can't be opened or decoded. Throws <see cref="ImageTooLargeException"/>, from the
    /// header alone, when it has too many pixels.</summary>
    private static SKBitmap? TryDecode(Func<Stream> open, Func<SKCodec, SKBitmap?> decode)
    {
        try
        {
            using var stream = open();
            using var codec = SKCodec.Create(stream);
            if (codec is null) return null;
            if (PixelCount(codec.Info.Size) > MaxSourcePixels) throw new ImageTooLargeException(codec.Info.Size);
            return decode(codec);
        }
        catch (Exception ex) when (ex is not ImageTooLargeException)
        {
            return null;
        }
    }

    private static SKBitmap? DecodeWithCodec(SKCodec codec, int? maxEdge)
    {
        var origInfo = codec.Info;
        if (maxEdge is not int max || max <= 0 || Math.Max(origInfo.Width, origInfo.Height) <= max)
        {
            return DecodeAt(codec, origInfo);
        }

        var longerEdge = Math.Max(origInfo.Width, origInfo.Height);
        var scale = (float)max / longerEdge;
        var scaledDimensions = codec.GetScaledDimensions(scale);
        var decodedBitmap = DecodeAt(codec, WithSize(origInfo, scaledDimensions));
        return decodedBitmap is null ? null : DownscaleOwned(decodedBitmap, max);
    }

    private static SKBitmap? DecodeWithCodecForCrop(SKCodec codec, int maxEdge, Func<int, int, SKRectI> cropRect)
    {
        var origInfo = codec.Info;
        var cropLongerEdge = LongerEdge(cropRect(origInfo.Width, origInfo.Height));
        // Codecs only decode at the scales they support (JPEG: n/8) and round to the nearest one,
        // which can land below the requested scale — step up until the crop still covers maxEdge.
        var scale = Math.Min(1f, (float)maxEdge / cropLongerEdge);
        var dimensions = scale < 1f ? codec.GetScaledDimensions(scale) : origInfo.Size;
        while (scale < 1f && LongerEdge(cropRect(dimensions.Width, dimensions.Height)) < maxEdge)
        {
            scale = Math.Min(1f, scale + (1f / 32));
            dimensions = codec.GetScaledDimensions(scale);
        }

        // A small crop of a huge JPEG would need it whole: settle for a less sharp crop over too large a decode.
        while (PixelCount(dimensions) > MaxDecodedPixels && scale > 1f / 8)
        {
            scale -= 1f / 8;
            dimensions = codec.GetScaledDimensions(scale);
        }

        return DecodeAt(codec, WithSize(origInfo, dimensions));
    }

    private static SKBitmap? DecodeAt(SKCodec codec, SKImageInfo info)
    {
        if (PixelCount(info.Size) > MaxDecodedPixels) throw new ImageTooLargeException(codec.Info.Size);

        var bitmap = new SKBitmap(info);
        var result = codec.GetPixels(info, bitmap.GetPixels());
        if (result == SKCodecResult.Success || result == SKCodecResult.IncompleteInput) return bitmap;
        bitmap.Dispose();
        return null;
    }

    private static SKImageInfo WithSize(SKImageInfo info, SKSizeI size) =>
        new(size.Width, size.Height, info.ColorType, info.AlphaType, info.ColorSpace);

    private static int LongerEdge(SKRectI rect) => Math.Max(rect.Width, rect.Height);

    /// <summary>Downscales source (preserving aspect ratio) so its longer edge is maxEdge, or
    /// returns null when it already fits — never upscales.</summary>
    private static SKBitmap? Downscale(SKBitmap source, int? maxEdge)
    {
        if (maxEdge is not int max || max <= 0) return null;

        var longerEdge = Math.Max(source.Width, source.Height);
        if (longerEdge <= max) return null;

        var scale = (double)max / longerEdge;
        var width = Math.Max(1, (int)Math.Round(source.Width * scale));
        var height = Math.Max(1, (int)Math.Round(source.Height * scale));

        // SKSamplingOptions.Default is nearest-neighbour, which leaves fine detail jagged; mipmaps average it. Without the
        // source's colour space the result is untagged, and a wide-gamut image then shows in duller colours.
        return source.Resize(WithSize(source.Info, new SKSizeI(width, height)), new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear));
    }

    /// <summary>Like Downscale, but takes ownership of source: returns it unchanged when it
    /// already fits, or disposes it and returns the downscaled copy.</summary>
    private static SKBitmap DownscaleOwned(SKBitmap source, int? maxEdge)
    {
        var resized = Downscale(source, maxEdge);
        if (resized is null) return source;
        source.Dispose();
        return resized;
    }
}

/// <summary>An image that can't be converted or stored: its file is damaged or can't be read, its format isn't supported, or
/// it is too large (<see cref="ImageTooLargeException"/>).</summary>
public class UnconvertibleImageException(string message) : InvalidOperationException(message);

/// <summary>An image with more pixels than <see cref="ImageConverter"/> decodes.</summary>
public sealed class ImageTooLargeException(SKSizeI size)
    : UnconvertibleImageException($"The image has too many pixels ({size.Width} × {size.Height}).");
