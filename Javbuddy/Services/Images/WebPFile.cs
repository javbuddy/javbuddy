using System.Buffers.Binary;

namespace Javbuddy.Services.Images;

/// <summary>Finds WebP files that were cut off while they were written, by the length in their header: it needs the first
/// bytes only, no decoding.</summary>
public static class WebPFile
{
    // "RIFF", the length of what follows, "WEBP".
    private const int HeaderLength = 12;

    /// <summary>Whether the file is shorter than its header says. False for one that can't be read.</summary>
    public static bool IsTruncated(string path)
    {
        try
        {
            using var file = File.OpenRead(path);
            Span<byte> header = stackalloc byte[HeaderLength];
            var length = file.Length;
            return IsTruncated(header[..file.ReadAtLeast(header, HeaderLength, throwOnEndOfStream: false)], length);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>Whether <paramref name="bytes"/>, the start of a file of <paramref name="fileLength"/> bytes, belongs to a
    /// truncated WebP. Another format is never one, but a file too short for any image is.</summary>
    public static bool IsTruncated(ReadOnlySpan<byte> bytes, long fileLength) =>
        bytes.Length < HeaderLength
        || (bytes.StartsWith("RIFF"u8) && bytes[8..].StartsWith("WEBP"u8)
            && fileLength < 8L + BinaryPrimitives.ReadUInt32LittleEndian(bytes[4..]));
}
