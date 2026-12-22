using System.IO.Compression;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace Javbuddy.Services.Infrastructure;

/// <summary>Brotli-compressed JSON for a list a prerendered page hands to its interactive render. Blazor's own
/// serializer escapes every non-ASCII character as \uXXXX (six bytes for one Japanese character, against three as
/// UTF-8) and repeats every property name per item, and a window of long Japanese titles and casts came to ~160KB,
/// over the hub's 128KB, that way.</summary>
public static class CompressedJson
{
    // Relaxed escaping is safe here: the JSON is only ever compressed, base64-encoded and data-protected into the
    // page, never embedded in HTML or script as it is.
    private static readonly JsonSerializerOptions SerializerOptions = new(JsonSerializerDefaults.Web)
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public static byte[] ToBytes<T>(T value)
    {
        using var output = new MemoryStream();
        using (var brotli = new BrotliStream(output, CompressionLevel.Optimal))
        {
            JsonSerializer.Serialize(brotli, value, SerializerOptions);
        }
        return output.ToArray();
    }

    /// <summary>The value <see cref="ToBytes"/> wrote. Throws <see cref="JsonException"/> or
    /// <see cref="InvalidDataException"/> for bytes in another format.</summary>
    public static T? FromBytes<T>(byte[] bytes)
    {
        using var brotli = new BrotliStream(new MemoryStream(bytes), CompressionMode.Decompress);
        return JsonSerializer.Deserialize<T>(brotli, SerializerOptions);
    }
}
