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

    /// <summary>The value <see cref="ToBytes"/> wrote. Throws <see cref="JsonException"/>,
    /// <see cref="InvalidDataException"/> or <see cref="InvalidOperationException"/> (what Brotli's decoder throws) for bytes
    /// in another format.</summary>
    public static T? FromBytes<T>(byte[] bytes)
    {
        using var brotli = new BrotliStream(new MemoryStream(bytes), CompressionMode.Decompress);
        return JsonSerializer.Deserialize<T>(brotli, SerializerOptions);
    }

    /// <summary>What <see cref="ToHandoverBytes"/> may come to. Program.cs caps the circuit's start message at 128 KB, and
    /// the handed-over state reaches it encoded to about 2.4 times its size (base64 three times over), so this comes to
    /// about 97 KB.</summary>
    public const int HandoverBudgetBytes = 40 * 1024;

    /// <summary>A page's first screen for its [PersistentState] property, or null when it is over
    /// <see cref="HandoverBudgetBytes"/>: the interactive render then loads it again.</summary>
    public static byte[]? ToHandoverBytes<T>(T value) => ToBytes(value) is { Length: <= HandoverBudgetBytes } bytes ? bytes : null;

    /// <summary>The first screen <see cref="ToHandoverBytes"/> wrote, or null when there is none or it can't be read (a page
    /// prerendered by an older build, before a restart): an exception there would kill the circuit.</summary>
    public static T? FromHandoverBytes<T>(byte[]? bytes, ILogger logger) where T : class
    {
        if (bytes is null) return null;
        try
        {
            return FromBytes<T>(bytes);
        }
        catch (Exception ex) when (ex is JsonException or InvalidDataException or InvalidOperationException)
        {
            logger.LogWarning(ex, "Ignoring an unreadable prerendered first screen; loading it instead.");
            return null;
        }
    }
}
