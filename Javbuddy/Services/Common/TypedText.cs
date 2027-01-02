using System.Globalization;

namespace Javbuddy.Services.Common;

/// <summary>What the names and texts somebody types can't have, whatever they are for. Each check gives the rest of a
/// sentence that starts with what the text is ("The title", "An alias"), or null when the text is fine. None repeats the
/// text, which can be long or hold control characters. Only for what a person or an assistant saves: metadata is neither
/// refused nor cut.</summary>
public static class TypedText
{
    public static string? RefuseLength(string text, int maxLength) =>
        text.Length > maxLength ? string.Create(CultureInfo.InvariantCulture, $"can be at most {maxLength:N0} characters.") : null;

    /// <summary>For a text on one line: a line break or a control character in it.</summary>
    public static string? RefuseCharacters(string text)
    {
        foreach (var c in text)
        {
            if (IsLineBreak(c)) return "can't contain a line break.";
            if (char.IsControl(c)) return RefusedControl(c);
        }
        return null;
    }

    /// <summary>For a text of several lines: a control character other than the line breaks <c>\r</c> and <c>\n</c> and a tab.
    /// Neither an .nfo nor PostgreSQL can hold all of the others.</summary>
    public static string? RefuseCharactersInLines(string text)
    {
        foreach (var c in text)
        {
            if (char.IsControl(c) && c is not ('\r' or '\n' or '\t')) return RefusedControl(c);
        }
        return null;
    }

    private static string RefusedControl(char c) => $"can't contain a control character (U+{(int)c:X4}).";

    /// <summary>Whether <see cref="RefuseCharacters"/> refuses the character.</summary>
    public static bool IsLineBreakOrControl(char c) => char.IsControl(c) || IsLineBreak(c);

    private static bool IsLineBreak(char c) => c is '\n' or '\r' or '\v' or '\f' or '\u0085' or '\u2028' or '\u2029';
}
