using System.Buffers.Binary;
using System.IO.Compression;
using SkiaSharp;

namespace Javbuddy.Tests.TestSupport;

/// <summary>Small encoded images for tests that need real image bytes.</summary>
public static class TestImages
{
    /// <summary>A real, one-colour PNG of this size, cornflower blue unless <paramref name="color"/> says otherwise.</summary>
    public static byte[] Png(int width = 4, int height = 3, SKColor? color = null) =>
        Solid(width, height, color ?? SKColors.CornflowerBlue, SKEncodedImageFormat.Png, 100);

    /// <summary>A real, one-colour JPEG of this size.</summary>
    public static byte[] Jpeg(int width, int height, SKColor color, int quality = 85) =>
        Solid(width, height, color, SKEncodedImageFormat.Jpeg, quality);

    private static byte[] Solid(int width, int height, SKColor color, SKEncodedImageFormat format, int quality)
    {
        using var bitmap = new SKBitmap(width, height);
        bitmap.Erase(color);
        using var encoded = bitmap.Encode(format, quality);
        return encoded.ToArray();
    }

    /// <summary>Images <see cref="Javbuddy.Services.Images.ImageConverter"/> can't convert.</summary>
    public static TheoryData<byte[]> Unconvertible => new()
    {
        PngHeaderOnly(30_000, 30_000), // too many pixels
        new byte[] { 1, 2, 3, 4 }, // damaged
    };

    /// <summary>A PNG that declares <paramref name="width"/> × <paramref name="height"/> pixels but holds almost no data:
    /// a decoder that trusts the header allocates the whole image.</summary>
    public static byte[] PngHeaderOnly(int width, int height)
    {
        var ihdr = new byte[13];
        BinaryPrimitives.WriteInt32BigEndian(ihdr, width);
        BinaryPrimitives.WriteInt32BigEndian(ihdr.AsSpan(4), height);
        ihdr[8] = 8; // bits per channel
        ihdr[9] = 6; // RGBA

        using var pixels = new MemoryStream();
        using (var zlib = new ZLibStream(pixels, CompressionLevel.Optimal, leaveOpen: true))
        {
            zlib.Write(new byte[1024]);
        }

        using var png = new MemoryStream();
        png.Write([0x89, (byte)'P', (byte)'N', (byte)'G', 0x0D, 0x0A, 0x1A, 0x0A]);
        WriteChunk(png, "IHDR"u8, ihdr);
        WriteChunk(png, "IDAT"u8, pixels.ToArray());
        WriteChunk(png, "IEND"u8, []);
        return png.ToArray();
    }

    private static void WriteChunk(Stream png, ReadOnlySpan<byte> type, ReadOnlySpan<byte> data)
    {
        Span<byte> number = stackalloc byte[4];
        BinaryPrimitives.WriteInt32BigEndian(number, data.Length);
        png.Write(number);
        png.Write(type);
        png.Write(data);
        BinaryPrimitives.WriteUInt32BigEndian(number, ~Crc32(Crc32(uint.MaxValue, type), data));
        png.Write(number);
    }

    private static uint Crc32(uint crc, ReadOnlySpan<byte> data)
    {
        foreach (var b in data)
        {
            crc ^= b;
            for (var bit = 0; bit < 8; bit++) crc = (crc & 1) != 0 ? (crc >> 1) ^ 0xEDB88320 : crc >> 1;
        }
        return crc;
    }
}
