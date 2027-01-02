using System.Globalization;

namespace Javbuddy.Services.Mcp;

/// <summary>The parts a tool's summary line is made of. Every count goes through <see cref="Count"/>, every size through
/// <see cref="Size"/>, and every title, name, code or other text that Javbuddy doesn't word itself through
/// <see cref="Name"/>; an API value is written with <see cref="Api.ApiEnum.Name{T}"/>.</summary>
public static class McpSummary
{
    /// <summary>The most characters of one name.</summary>
    public const int MaxNameLength = 100;

    private static readonly string[] SizeUnits = ["bytes", "KB", "MB", "GB", "TB"];

    /// <summary>"1 movie", "0 movies"; <paramref name="plural"/> when it isn't the singular with an s.</summary>
    public static string Count(int count, string singular, string? plural = null) => $"{count} {Noun(count, singular, plural)}";

    public static string Noun(int count, string singular, string? plural = null) => count == 1 ? singular : plural ?? $"{singular}s";

    /// <summary>In decimal units (1 TB is 1,000,000,000,000 bytes), so that it can be compared with the bytes in the JSON. The
    /// web UI's <see cref="Common.ByteSizeFormatter"/> counts in 1024s.</summary>
    public static string Size(long bytes)
    {
        var (value, unit) = ((double)bytes, 0);
        // 999.95 would be rounded up to 1000.
        while (value >= (unit == 0 ? 1000 : 999.95) && unit < SizeUnits.Length - 1)
        {
            value /= 1000;
            unit++;
        }
        return string.Create(CultureInfo.InvariantCulture, $"{value:0.#} {SizeUnits[unit]}");
    }

    /// <summary>A name on one line, cut to <see cref="MaxNameLength"/> characters. Only for a summary: the JSON keeps the whole
    /// value.</summary>
    public static string Name(string name)
    {
        var line = OneLine(name).Trim();
        if (line.Length <= MaxNameLength) return line;

        var end = MaxNameLength - 1;
        // Not between the two halves of a character outside the BMP (an emoji, a rare kanji).
        if (char.IsHighSurrogate(line[end - 1])) end--;
        return $"{line[..end]}…";
    }

    /// <summary>A movie's or release's title, which it may not have.</summary>
    public static string Title(string? title) => string.IsNullOrWhiteSpace(title) ? "(no title)" : Name(title);

    /// <summary>A result's warning at the end of a summary, or nothing. <paramref name="code"/> is the movie's code it can
    /// hold.</summary>
    public static string Warning(string? warning, string code) =>
        warning is null ? "" : $" Warning: {(code.Length > 0 ? warning.Replace(code, Name(code), StringComparison.Ordinal) : warning)}";

    /// <summary>The summary with one of Javbuddy's own notes after it, if there is one.</summary>
    public static string WithNote(string summary, string? note) => note is null ? summary : $"{summary} {note}";

    /// <summary>The text with each control character, line break and invisible character that changes the reading
    /// direction as a space: names and codes are the caller's or a website's.</summary>
    public static string OneLine(string text) => string.Create(text.Length, text, static (span, source) =>
    {
        for (var i = 0; i < source.Length; i++)
        {
            span[i] = IsUnwanted(source[i]) ? ' ' : source[i];
        }
    });

    private static bool IsUnwanted(char c) =>
        char.IsControl(c) || c is '\u2028' or '\u2029' or '\u061C' or '\u200E' or '\u200F' or (>= '\u202A' and <= '\u202E') or (>= '\u2066' and <= '\u2069');
}
