using Javbuddy.Models;

namespace Javbuddy.Services.Mcp;

/// <summary>Finds the library's names that one the library doesn't have may have meant, for a tool's error.</summary>
public static class McpCloseNames
{
    public const int Max = 5;

    private const int MaxEdits = 3;

    /// <summary>At most <see cref="Max"/> of <paramref name="names"/>, the closest first, else in the order given: those with the same
    /// letters and digits, then those that hold <paramref name="name"/> or are held in it, then those a few letters away (one
    /// per three, at most three). Case, spaces and punctuation don't count. A genre "Parent##Name" is also compared by its
    /// name alone.</summary>
    public static IReadOnlyList<string> Find(string name, IEnumerable<string> names)
    {
        var forms = Forms(name).ToList();
        return
        [
            .. names
                .Select(n => (Name: n, Rank: Forms(n).SelectMany(_ => forms, Rank).Min()))
                .Where(n => n.Rank is not null)
                .OrderBy(n => n.Rank)
                .Take(Max)
                .Select(n => n.Name),
        ];
    }

    private static IEnumerable<string> Forms(string name)
    {
        yield return Simplify(name);
        if (name.LastIndexOf(Tag.HierarchyDelimiter, StringComparison.Ordinal) is >= 0 and var index)
        {
            yield return Simplify(name[(index + Tag.HierarchyDelimiter.Length)..]);
        }
    }

    // How far apart the two are, or null for not close. Min() passes over a null.
    private static (int Kind, int Difference)? Rank(string a, string b)
    {
        var (shorter, difference) = (Math.Min(a.Length, b.Length), Math.Abs(a.Length - b.Length));
        // A single letter is in nearly every name.
        if (shorter < 2) return a.Length > 0 && a == b ? (0, 0) : null;
        if (a == b) return (0, 0);
        if (a.Contains(b, StringComparison.Ordinal) || b.Contains(a, StringComparison.Ordinal)) return (1, difference);

        var allowed = Math.Clamp(shorter / 3, 1, MaxEdits);
        return difference <= allowed && Distance(a, b) is var distance && distance <= allowed ? (2, distance) : null;
    }

    private static string Simplify(string name) => string.Concat(name.Where(char.IsLetterOrDigit)).ToLowerInvariant();

    /// <summary>The Levenshtein distance, with two swapped neighbors as one edit.</summary>
    public static int Distance(string a, string b)
    {
        var d = new int[a.Length + 1, b.Length + 1];
        for (var i = 0; i <= a.Length; i++) d[i, 0] = i;
        for (var j = 0; j <= b.Length; j++) d[0, j] = j;
        for (var i = 1; i <= a.Length; i++)
        {
            for (var j = 1; j <= b.Length; j++)
            {
                d[i, j] = Math.Min(Math.Min(d[i - 1, j], d[i, j - 1]) + 1, d[i - 1, j - 1] + (a[i - 1] == b[j - 1] ? 0 : 1));
                if (i > 1 && j > 1 && a[i - 1] == b[j - 2] && a[i - 2] == b[j - 1])
                {
                    d[i, j] = Math.Min(d[i, j], d[i - 2, j - 2] + 1);
                }
            }
        }
        return d[a.Length, b.Length];
    }
}
