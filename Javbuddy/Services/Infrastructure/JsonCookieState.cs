using System.Buffers.Text;
using System.IO.Compression;
using System.Text.Encodings.Web;
using System.Text.Json;
using Microsoft.JSInterop;

namespace Javbuddy.Services.Infrastructure;

/// <summary>Reads a per-browser preference JSON-encoded in a cookie, tolerant of a missing or
/// stale cookie (no cookie, or one written before a property existed/was renamed) by falling
/// back to null rather than throwing — callers keep their own field defaults in that case. Mirrors
/// the pattern every page that persists a UI preference this way (poster options, grid scroll
/// window) already hand-rolled individually before this was extracted.</summary>
public static class JsonCookieState
{
    public static T? TryLoad<T>(IHttpContextAccessor? httpContextAccessor, string cookieName) where T : class =>
        TryParse<T>(httpContextAccessor?.HttpContext?.Request.Cookies[cookieName]);

    /// <summary>The same, for a cookie value read from the browser instead of the request.</summary>
    public static T? TryParse<T>(string? raw) where T : class
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;

        try
        {
            return raw.StartsWith(CompressedPrefix, StringComparison.Ordinal)
                ? JsonSerializer.Deserialize<T>(Decompress(raw[CompressedPrefix.Length..]))
                : JsonSerializer.Deserialize<T>(raw);
        }
        // InvalidOperationException is what Brotli's decoder throws for bytes that aren't its own.
        catch (Exception ex) when (ex is JsonException or FormatException or InvalidDataException or InvalidOperationException)
        {
            return null;
        }
    }

    private const int OneYearSeconds = 31536000;

    // Browsers refuse a cookie over 4096 bytes, its name and attributes included.
    private const int MaxLength = 3800;

    // No JSON starts with it.
    private const string CompressedPrefix = "z:";

    /// <summary>Whether the browser takes a cookie with <paramref name="state"/>, compressed if need be.</summary>
    public static bool Fits<T>(T state) => Uri.EscapeDataString(Encode(state)).Length <= MaxLength;

    // The JSON, compressed when it is too long: in a cookie a Japanese character takes eight bytes.
    private static string Encode<T>(T state)
    {
        var json = JsonSerializer.Serialize(state);
        if (Uri.EscapeDataString(json).Length <= MaxLength) return json;

        using var compressed = new MemoryStream();
        using (var brotli = new BrotliStream(compressed, CompressionLevel.Optimal))
        {
            brotli.Write(JsonSerializer.SerializeToUtf8Bytes(state, Unescaped));
        }
        return CompressedPrefix + Base64Url.EncodeToString(compressed.ToArray());
    }

    private static readonly JsonSerializerOptions Unescaped = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    // A cookie is the browser's to send, so what it unpacks to is limited.
    private static byte[] Decompress(string value)
    {
        using var brotli = new BrotliStream(new MemoryStream(Base64Url.DecodeFromChars(value)), CompressionMode.Decompress);
        var buffer = new byte[256 * 1024];
        var length = brotli.ReadAtLeast(buffer, buffer.Length, throwOnEndOfStream: false);
        return length < buffer.Length ? buffer[..length] : throw new InvalidDataException("The cookie is too large.");
    }

    /// <summary>Writes <paramref name="state"/> to the cookie through the global
    /// <c>lsJsonCookie.set</c> (App.razor), so a page needs no JS module of its own for it. A circuit
    /// already gone is ignored: the preference is best-effort.</summary>
    public static async Task SaveAsync<T>(IJSRuntime js, string cookieName, T state)
    {
        try
        {
            await js.InvokeVoidAsync("lsJsonCookie.set", cookieName, Encode(state), OneYearSeconds);
        }
        catch (JSDisconnectedException)
        {
        }
    }
}
