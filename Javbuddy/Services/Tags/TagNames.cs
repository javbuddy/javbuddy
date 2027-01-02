using System.Text.RegularExpressions;
using Javbuddy.Models;

namespace Javbuddy.Services.Tags;

/// <summary>What a tag's name can't hold, in one place: "##" and "›", which stand between a parent and its subtag in the
/// stored genres and in labels, line breaks and control characters. A name somebody gives a tag is refused
/// (<see cref="Refuse"/>), one from metadata is cleaned (<see cref="Clean"/>), since an import must not fail. A tag that
/// already has such a name keeps it.</summary>
public static partial class TagNames
{
    private const string SetItsParent = "set its parent tag instead";

    /// <summary>Why a tag can't be given this name, or null when it can. The message names the character but never repeats
    /// the name, which may hold control characters. <paramref name="forASubtag"/> says what to do for a subtag.</summary>
    public static string? Refuse(string name, string forASubtag = SetItsParent)
    {
        foreach (var separator in new[] { Tag.HierarchyDelimiter, TagLabel.Mark })
        {
            if (name.Contains(separator, StringComparison.Ordinal))
            {
                return $"A tag's name can't contain \"{separator}\", which stands between a parent tag and its subtag. To make a subtag, {forASubtag}.";
            }
        }
        foreach (var c in name)
        {
            if (IsLineBreak(c)) return "A tag's name can't contain a line break.";
            if (char.IsControl(c)) return $"A tag's name can't contain a control character (U+{(int)c:X4}).";
        }
        return null;
    }

    /// <summary><see cref="Refuse"/> for a genre typed into metadata, where "Parent##Name" is how a subtag is
    /// written. A part that <paramref name="isTag"/> says is a tag's name already is fine.</summary>
    public static string? RefuseGenre(string genre, Func<string, bool>? isTag = null)
    {
        const string writeIt = $"write Parent{Tag.HierarchyDelimiter}Name";
        var parts = genre.Split(Tag.HierarchyDelimiter, 2, StringSplitOptions.TrimEntries);
        return parts.Contains("")
            ? $"A genre needs a name on both sides of \"{Tag.HierarchyDelimiter}\": {writeIt}."
            : parts.Where(part => isTag?.Invoke(part) != true).Select(part => Refuse(part, writeIt)).FirstOrDefault(refusal => refusal is not null);
    }

    /// <summary>A name from metadata with its line breaks and control characters turned into spaces, one for several in a
    /// row; empty when it holds nothing else.</summary>
    public static string Clean(string name) =>
        name.Any(IsUnwanted)
            ? Spacing().Replace(name, run => run.Value.Any(IsUnwanted) ? " " : run.Value).Trim()
            : name;

    /// <summary>A genre from metadata with both parts of "Parent##Name" cleaned on their own (<see cref="Clean"/>), except
    /// one that <paramref name="isTag"/> says is a tag's name as it is. Unchanged when there's nothing to clean.</summary>
    public static string CleanGenre(string genre, Func<string, bool>? isTag = null) =>
        Clean(genre) == genre
            ? genre
            : string.Join(Tag.HierarchyDelimiter, genre.Split(Tag.HierarchyDelimiter, 2, StringSplitOptions.TrimEntries)
                .Select(part => isTag?.Invoke(part) == true ? part : Clean(part)));

    /// <summary>Whether an .nfo's genres are the movie's, whatever the order and case. Both sides are cleaned: the file can
    /// hold a line break that the import took out, and a tag from before that can hold one itself.</summary>
    public static bool AreSameGenres(IEnumerable<string> canonical, IEnumerable<string> onDisk)
    {
        return Cleaned(canonical).SetEquals(Cleaned(onDisk));

        static HashSet<string> Cleaned(IEnumerable<string> genres) =>
            genres.Select(genre => CleanGenre(genre)).Where(genre => genre.Length > 0).ToHashSet(StringComparer.OrdinalIgnoreCase);
    }

    private static bool IsUnwanted(char c) => char.IsControl(c) || IsLineBreak(c);

    private static bool IsLineBreak(char c) => c is '\n' or '\r' or '\v' or '\f' or '\u0085' or '\u2028' or '\u2029';

    [GeneratedRegex(@"[\s\p{Cc}]+")]
    private static partial Regex Spacing();
}
