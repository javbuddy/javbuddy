using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace Javbuddy.Services.Nfo;

/// <summary>An .nfo whose text can't be read without guessing its encoding, so it is left alone: a wrong guess written back
/// would destroy the text. The message is worded to follow "couldn't be read:".</summary>
public sealed class NfoEncodingException(string message, Exception? innerException = null) : IOException(message, innerException);

/// <summary>An .nfo as loaded: its XML, and the text that came from, which tells a write whether the file changed since.</summary>
public sealed record NfoDocument(XDocument Xml, string Text);

/// <summary>Reads .nfo files. The only place that decides what encoding one is in, so the raw editor, the history and
/// the metadata parser all see the same text.</summary>
public static partial class NfoText
{
    private const int Latin1CodePage = 28591;
    private const int AsciiCodePage = 20127;

    private static readonly UTF8Encoding StrictUtf8 = new(false, throwOnInvalidBytes: true);

    /// <summary>The file's text, without a byte order mark. Throws <see cref="NfoEncodingException"/> when its encoding isn't
    /// certain.</summary>
    public static async Task<string> ReadAsync(string path, CancellationToken ct) => Decode(await File.ReadAllBytesAsync(path, ct));

    /// <summary>Reads and parses the file. A caller that writes the document back passes PreserveWhitespace, to keep the
    /// file's formatting.</summary>
    public static async Task<NfoDocument> LoadAsync(string path, LoadOptions options, CancellationToken ct)
    {
        var text = await ReadAsync(path, ct);
        return new NfoDocument(XDocument.Parse(text, options), text);
    }

    /// <summary>Decodes by the byte order mark, else by the encoding the XML declaration names, else as UTF-8. Bytes that
    /// aren't valid in that encoding, an unknown encoding, and UTF-8 text declared as something else are refused; UTF-8 text declared as UTF-16, UTF-32,
    /// Latin 1 or ASCII is read as UTF-8.</summary>
    public static string Decode(byte[] bytes) => bytes switch
    {
        [0xEF, 0xBB, 0xBF, ..] => Decode(bytes.AsSpan(3), StrictUtf8, "UTF-8"),
        [0xFF, 0xFE, 0, 0, ..] => Decode(bytes.AsSpan(4), new UTF32Encoding(false, false, true), "UTF-32"),
        [0, 0, 0xFE, 0xFF, ..] => Decode(bytes.AsSpan(4), new UTF32Encoding(true, false, true), "UTF-32"),
        [0xFF, 0xFE, ..] => Decode(bytes.AsSpan(2), new UnicodeEncoding(false, false, true), "UTF-16"),
        [0xFE, 0xFF, ..] => Decode(bytes.AsSpan(2), new UnicodeEncoding(true, false, true), "UTF-16"),
        // UTF-16 without a mark: the "<" an .nfo starts with, then another ASCII character.
        [(byte)'<', 0, not 0, 0, ..] => Decode(bytes, new UnicodeEncoding(false, false, true), "UTF-16"),
        [0, (byte)'<', 0, not 0, ..] => Decode(bytes, new UnicodeEncoding(true, false, true), "UTF-16"),
        _ => DecodeAsDeclared(bytes),
    };

    /// <summary>The text with its XML declaration naming UTF-8, which every .nfo is written as. Text that already does, or
    /// names no encoding, is returned as it is.</summary>
    public static string DeclareUtf8(string text)
    {
        var name = DeclaredEncoding().Match(text).Groups["name"];
        return !name.Success || name.Value.Equals("utf-8", StringComparison.OrdinalIgnoreCase)
            ? text
            : string.Concat(text.AsSpan(0, name.Index), "utf-8", text.AsSpan(name.Index + name.Length));
    }

    /// <summary>Whether both are the same .nfo. Writing changes the declared encoding, so that alone is no difference.</summary>
    public static bool AreSame(string a, string b) => string.Equals(DeclareUtf8(a), DeclareUtf8(b), StringComparison.Ordinal);

    private static string DecodeAsDeclared(byte[] bytes)
    {
        // The declaration is at the very start, and ASCII in every encoding that gets here.
        var declaration = DeclaredEncoding().Match(Encoding.Latin1.GetString(bytes, 0, Math.Min(bytes.Length, 1024)));
        var name = declaration.Groups["name"].Value;
        if (name.Length == 0) return Decode(bytes, StrictUtf8, null);
        if (name.ToLowerInvariant() is "utf-8" or "utf8") return Decode(bytes, StrictUtf8, "UTF-8");

        var encoding = FindEncoding(name) ?? throw new NfoEncodingException($"it names an encoding Javbuddy doesn't know ('{name}')");
        // Text with a declaration that reads as ASCII can't be UTF-16 or UTF-32: some programs write UTF-8 with that name.
        if (encoding is UnicodeEncoding or UTF32Encoding) return Decode(bytes, StrictUtf8, name);

        // Bytes above ASCII hardly ever form valid UTF-8 by chance, so the declaration is probably wrong. Taking it at its
        // word would garble the text for good on the next save. The names Western programs put there by default are read as
        // the UTF-8 they turn out to be; under any other name the file is refused.
        if (bytes.AsSpan().ContainsAnyExceptInRange((byte)0, (byte)0x7F) && System.Text.Unicode.Utf8.IsValid(bytes))
        {
            if (encoding.CodePage is Latin1CodePage or AsciiCodePage) return Decode(bytes, StrictUtf8, name);
            throw new NfoEncodingException($"it says its encoding is {name}, but its text looks like UTF-8");
        }

        var text = Decode(bytes, encoding, name);
        return text.StartsWith(declaration.Value, StringComparison.Ordinal)
            ? text
            : throw new NfoEncodingException($"its text isn't valid {name}, the encoding it names");
    }

    private static string Decode(ReadOnlySpan<byte> bytes, Encoding encoding, string? name)
    {
        try
        {
            return encoding.GetString(bytes);
        }
        catch (DecoderFallbackException ex)
        {
            throw new NfoEncodingException(
                name is null ? "its text isn't valid UTF-8, and it doesn't name another encoding" : $"its text isn't valid {name}, the encoding it names", ex);
        }
    }

    /// <summary>The encoding, set to fail on bytes that aren't valid in it. Null for a name .NET doesn't know or no longer
    /// supports.</summary>
    private static Encoding? FindEncoding(string name)
    {
        try
        {
            return CodePagesEncodingProvider.Instance.GetEncoding(name, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback)
                ?? Encoding.GetEncoding(name, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException)
        {
            return null;
        }
    }

    [GeneratedRegex("""^\s*<\?xml(?=\s)[^>]*?\sencoding\s*=\s*(?:"(?<name>[^"<>]+)"|'(?<name>[^'<>]+)')""")]
    private static partial Regex DeclaredEncoding();
}
