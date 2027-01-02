namespace Javbuddy.Services.Common;

public static class TextCut
{
    /// <summary>The text, or its start with "…" when it has more than <paramref name="maxLength"/> characters.</summary>
    public static string To(string text, int maxLength)
    {
        if (text.Length <= maxLength) return text;

        var end = maxLength - 1;
        // Not between the two halves of a character outside the BMP (an emoji, a rare kanji).
        if (char.IsHighSurrogate(text[end - 1])) end--;
        return $"{text[..end]}…";
    }
}
